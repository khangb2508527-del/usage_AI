using System.Text;
using System.Text.RegularExpressions;

namespace AiUsage.Core;

public static class Log
{
    private static readonly object Sync = new();
    private static string _dir = "";
    private static string _file = "";
    private static int _maxFiles = 5;
    private static long _maxBytes = 1_048_576;
    private static bool _initialized;

    public static void Init(string directory)
    {
        lock (Sync)
        {
            _dir = directory;
            Directory.CreateDirectory(_dir);
            _file = Path.Combine(_dir, "app.log");
            _initialized = true;
            Write("---- session start " + DateTimeOffset.Now.ToString("O") + " ----");
        }
    }

    public static void Info(string message) => Write("INFO  " + message);
    public static void Warn(string message) => Write("WARN  " + message);
    public static void Debug(string message) => Write("DEBUG " + message);

    public static void Error(string message, Exception? ex = null)
    {
        string line = "ERROR " + message;
        if (ex != null) line += " | " + ex.GetType().Name + ": " + ex.Message + Environment.NewLine + ex.StackTrace;
        Write(line);
    }

    public static void Write(string message)
    {
        string safe = SecretRedactor.Redact(message);
        lock (Sync)
        {
            if (!_initialized)
            {
                try
                {
                    _dir = Path.Combine(AppContext.BaseDirectory, "data", "logs");
                    Directory.CreateDirectory(_dir);
                    _file = Path.Combine(_dir, "app.log");
                    _initialized = true;
                }
                catch { return; }
            }

            try
            {
                RotateIfNeeded();
                File.AppendAllText(_file,
                    DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + safe + Environment.NewLine,
                    Encoding.UTF8);
            }
            catch
            {
                // Logging must never take the app down.
            }
        }
    }

    private static void RotateIfNeeded()
    {
        var info = new FileInfo(_file);
        if (!info.Exists || info.Length < _maxBytes) return;
        for (int i = _maxFiles - 1; i >= 1; i--)
        {
            string from = Path.Combine(_dir, i == 1 ? "app.log" : $"app.{i - 1}.log");
            string to = Path.Combine(_dir, $"app.{i}.log");
            if (File.Exists(from))
            {
                if (File.Exists(to)) File.Delete(to);
                File.Move(from, to);
            }
        }
    }
}

public static class SecretRedactor
{
    private static readonly Regex[] Patterns =
    {
        new(@"(?i)(authorization\s*[:=]\s*)(bearer\s+)?[^\s""',}]+", RegexOptions.Compiled),
        new(@"(?i)((?:api[_-]?key|access[_-]?token|refresh[_-]?token|secret|passphrase|password)\s*[""']?\s*[:=]\s*[""']?)[^""'\s,}]+", RegexOptions.Compiled),
        new(@"(?i)(bearer\s+)[A-Za-z0-9._\-]{8,}", RegexOptions.Compiled),
        new(@"sk-[A-Za-z0-9_\-]{6,}", RegexOptions.Compiled),
        new(@"(?i)(x-api-key\s*[:=]\s*)[^\s,}]+", RegexOptions.Compiled),
    };

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        string result = text;
        result = Patterns[0].Replace(result, m => m.Groups[1].Value + "***");
        result = Patterns[1].Replace(result, m => m.Groups[1].Value + "***");
        result = Patterns[2].Replace(result, m => m.Groups[1].Value + "***");
        result = Patterns[3].Replace(result, m => MaskToken(m.Value));
        result = Patterns[4].Replace(result, m => m.Groups[1].Value + "***");
        return result;
    }

    public static string MaskToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return "***";
        string t = token.Trim();
        if (t.Length <= 8) return "***";
        return t[..Math.Min(3, t.Length)] + "…" + t[^Math.Min(4, t.Length)..];
    }
}
