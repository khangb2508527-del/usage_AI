using System.IO.Pipes;
using System.Text;

namespace AiUsage.Core;

/// <summary>
/// One instance per user, independent of the folder. A second launch asks the running
/// instance to show its control panel and reports the running instance's folder.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\AiUsageOverlay.SingleInstance";
    private const string PipeName = "AiUsageOverlay.Pipe.v1";

    private Mutex? _mutex;
    private CancellationTokenSource? _cts;
    private Task? _server;

    public bool IsOwner { get; private set; }
    public event Action<string>? CommandReceived;

    public static bool TryAcquire(out SingleInstance instance)
    {
        instance = new SingleInstance();
        try
        {
            instance._mutex = new Mutex(true, MutexName, out bool createdNew);
            instance.IsOwner = createdNew;
            if (createdNew)
            {
                instance.StartServer();
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Single-instance mutex", ex);
            instance.IsOwner = true;
            instance.StartServer();
            return true;
        }
        return false;
    }

    public static string? NotifyExisting(string command, int timeoutMs = 1500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
            client.Connect(timeoutMs);
            using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8);
            writer.WriteLine(command);
            string? response = reader.ReadLine();
            return response ?? "";
        }
        catch
        {
            return null;
        }
    }

    private void StartServer()
    {
        _cts = new CancellationTokenSource();
        _server = Task.Run(() => ServerLoopAsync(_cts.Token));
    }

    private async Task ServerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server, Encoding.UTF8);
                using var writer = new StreamWriter(server, new UTF8Encoding(false)) { AutoFlush = true };
                string? line = await reader.ReadLineAsync(ct);
                if (!string.IsNullOrWhiteSpace(line))
                {
                    writer.WriteLine(AppPaths.BaseDirectory);
                    CommandReceived?.Invoke(line.Trim().ToLowerInvariant());
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log.Warn("Pipe server: " + ex.Message);
                await Task.Delay(500, ct);
            }
        }
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _cts?.Dispose();
        try { _server?.Wait(500); } catch { }
    }
}
