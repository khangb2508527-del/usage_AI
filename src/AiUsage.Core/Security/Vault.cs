using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AiUsage.Core;

/// <summary>
/// Portable AES-256-GCM vault. The data key (DEK) is wrapped twice:
///  - PBKDF2-HMAC-SHA256(passphrase, salt, >=600k iterations)
///  - DPAPI CurrentUser (silent autostart on this machine/account)
/// The file can move with the app folder. Losing the passphrase means re-entering keys.
/// </summary>
public sealed class Vault : IDisposable
{
    private static readonly byte[] DekAad = Encoding.UTF8.GetBytes("AiUsageOverlay.vault.v1.dek");
    private static readonly byte[] DataAad = Encoding.UTF8.GetBytes("AiUsageOverlay.vault.v1.data");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _path;
    private readonly object _sync = new();
    private byte[]? _dek;
    private Dictionary<string, string> _secrets = new(StringComparer.OrdinalIgnoreCase);
    private VaultFile? _file;
    private int _iterations = 600_000;

    public Vault(string path, int iterations = 600_000)
    {
        _path = path;
        _iterations = Math.Max(100_000, iterations);
    }

    public bool Exists => File.Exists(_path);
    public bool IsUnlocked { get; private set; }
    public bool HasDpapiWrap => _file?.DpapiWrap is { Length: > 0 };
    public string? LastError { get; private set; }
    public int Iterations => _file?.Iterations ?? _iterations;
    public string PathOnDisk => _path;

    public static void ValidatePassphrase(string passphrase)
    {
        if (string.IsNullOrWhiteSpace(passphrase) || passphrase.Length < 12)
            throw new ArgumentException("Passphrase phải dài ít nhất 12 ký tự.");
    }

    public void Create(string passphrase)
    {
        ValidatePassphrase(passphrase);
        lock (_sync)
        {
            _dek = RandomNumberGenerator.GetBytes(32);
            _secrets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var file = new VaultFile { Iterations = _iterations };
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            file.Salt = Convert.ToBase64String(salt);
            byte[] passKey = DeriveKey(passphrase, salt, file.Iterations);
            try
            {
                file.PassWrap = WrapDekWithKey(_dek, passKey, file);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(passKey);
            }
            file.DpapiWrap = TryDpapiProtect(_dek);
            _file = file;
            IsUnlocked = true;
            SaveLocked();
            Log.Info("Vault đã tạo tại " + _path);
        }
    }

    public bool TryUnlockWithDpapi()
    {
        lock (_sync)
        {
            try
            {
                LoadFileLocked();
                if (_file?.DpapiWrap is not { Length: > 0 }) return false;
                byte[] wrapped = Convert.FromBase64String(_file.DpapiWrap);
                byte[] dek = ProtectedData.Unprotect(wrapped, null, DataProtectionScope.CurrentUser);
                if (dek.Length != 32) return false;
                if (!TryDecryptDataLocked(dek)) return false;
                _dek = dek;
                IsUnlocked = true;
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }
    }

    public bool UnlockWithPassphrase(string passphrase)
    {
        lock (_sync)
        {
            try
            {
                LoadFileLocked();
                if (_file == null) { LastError = "Vault chưa tồn tại."; return false; }
                byte[] salt = Convert.FromBase64String(_file.Salt);
                byte[] passKey = DeriveKey(passphrase, salt, _file.Iterations);
                byte[] dek;
                try
                {
                    dek = UnwrapDekWithKey(_file.PassWrap, passKey, _file);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(passKey);
                }
                if (!TryDecryptDataLocked(dek)) { LastError = "Passphrase không đúng."; return false; }
                _dek = dek;
                IsUnlocked = true;
                LastError = null;
                // Re-wrap with DPAPI for silent autostart on this machine.
                _file.DpapiWrap = TryDpapiProtect(dek);
                SaveLocked();
                Log.Info("Vault đã mở bằng passphrase.");
                return true;
            }
            catch (Exception ex)
            {
                LastError = "Không mở được vault: " + ex.Message;
                return false;
            }
        }
    }

    public bool ChangePassphrase(string currentPassphrase, string newPassphrase)
    {
        ValidatePassphrase(newPassphrase);
        lock (_sync)
        {
            if (!IsUnlocked || _dek == null) return false;
            if (!UnlockWithPassphrase(currentPassphrase)) return false;
            byte[] salt = RandomNumberGenerator.GetBytes(16);
            _file!.Salt = Convert.ToBase64String(salt);
            _file.Iterations = _iterations;
            byte[] passKey = DeriveKey(newPassphrase, salt, _file.Iterations);
            try
            {
                _file.PassWrap = WrapDekWithKey(_dek, passKey, _file);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(passKey);
            }
            _file.DpapiWrap = TryDpapiProtect(_dek);
            SaveLocked();
            Log.Info("Vault đã đổi passphrase.");
            return true;
        }
    }

    public IReadOnlyList<string> SecretNames
    {
        get { lock (_sync) return _secrets.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToArray(); }
    }

    public string? GetSecret(string name)
    {
        lock (_sync)
        {
            if (!IsUnlocked) return null;
            return _secrets.TryGetValue(name, out var value) ? value : null;
        }
    }

    public bool HasSecret(string name)
    {
        lock (_sync) return IsUnlocked && _secrets.ContainsKey(name);
    }

    public void SetSecret(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Tên secret trống.");
        lock (_sync)
        {
            if (!IsUnlocked || _dek == null) throw new InvalidOperationException("Vault đang khoá.");
            _secrets[name] = value;
            SaveLocked();
        }
    }

    public bool RemoveSecret(string name)
    {
        lock (_sync)
        {
            if (!IsUnlocked) return false;
            bool removed = _secrets.Remove(name);
            if (removed) SaveLocked();
            return removed;
        }
    }

    public void Lock()
    {
        lock (_sync)
        {
            if (_dek != null) CryptographicOperations.ZeroMemory(_dek);
            _dek = null;
            _secrets.Clear();
            IsUnlocked = false;
        }
    }

    public void Reload()
    {
        lock (_sync)
        {
            LoadFileLocked();
        }
    }

    public void Delete()
    {
        lock (_sync)
        {
            Lock();
            try { if (File.Exists(_path)) File.Delete(_path); } catch (Exception ex) { Log.Warn("Xoá vault: " + ex.Message); }
            try { if (File.Exists(_path + ".bak")) File.Delete(_path + ".bak"); } catch { }
            _file = null;
        }
    }

    private void LoadFileLocked()
    {
        if (!File.Exists(_path))
        {
            _file = null;
            LastError = "Vault chưa tồn tại.";
            return;
        }
        string json = File.ReadAllText(_path, Encoding.UTF8);
        _file = JsonSerializer.Deserialize<VaultFile>(json, JsonOptions)
                ?? throw new InvalidDataException("Vault file rỗng hoặc sai định dạng.");
        if (_file.Version != 1) throw new InvalidDataException("Vault version không hỗ trợ: " + _file.Version);
        if (string.IsNullOrEmpty(_file.Salt) || string.IsNullOrEmpty(_file.PassWrap) ||
            string.IsNullOrEmpty(_file.DataNonce) || string.IsNullOrEmpty(_file.DataCipher))
            throw new InvalidDataException("Vault file thiếu trường bắt buộc.");
    }

    private bool TryDecryptDataLocked(byte[] dek)
    {
        if (_file == null) return false;
        try
        {
            byte[] nonce = Convert.FromBase64String(_file.DataNonce);
            byte[] blob = Convert.FromBase64String(_file.DataCipher);
            byte[] plain = Decrypt(dek, nonce, blob, DataAad);
            string json = Encoding.UTF8.GetString(plain);
            _secrets = JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                       ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _secrets = new Dictionary<string, string>(_secrets, StringComparer.OrdinalIgnoreCase);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void SaveLocked()
    {
        if (!IsUnlocked || _dek == null || _file == null) return;
        string json = JsonSerializer.Serialize(_secrets);
        byte[] plain = Encoding.UTF8.GetBytes(json);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] blob = Encrypt(_dek, nonce, plain, DataAad);
        _file.DataNonce = Convert.ToBase64String(nonce);
        _file.DataCipher = Convert.ToBase64String(blob);
        _file.UpdatedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        WriteAtomic(JsonSerializer.Serialize(_file, JsonOptions));
    }

    private void WriteAtomic(string json)
    {
        string dir = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(dir);
        string temp = _path + ".tmp";
        File.WriteAllText(temp, json, new UTF8Encoding(false));
        if (File.Exists(_path))
        {
            string bak = _path + ".bak";
            File.Replace(temp, _path, bak, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temp, _path);
        }
    }

    private static byte[] DeriveKey(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(passphrase), salt, iterations,
            HashAlgorithmName.SHA256, 32);

    private static string WrapDekWithKey(byte[] dek, byte[] key, VaultFile file)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        file.PassNonce = Convert.ToBase64String(nonce);
        byte[] blob = Encrypt(key, nonce, dek, DekAad);
        return Convert.ToBase64String(blob);
    }

    private byte[] UnwrapDekWithKey(string wrapped, byte[] key, VaultFile? file = null)
    {
        file ??= _file ?? throw new InvalidDataException("Vault file chưa nạp.");
        byte[] nonce = Convert.FromBase64String(file.PassNonce);
        byte[] blob = Convert.FromBase64String(wrapped);
        return Decrypt(key, nonce, blob, DekAad);
    }

    private static byte[] Encrypt(byte[] key, byte[] nonce, byte[] plain, byte[] aad)
    {
        byte[] cipher = new byte[plain.Length];
        byte[] tag = new byte[16];
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(nonce, plain, cipher, tag, aad);
        byte[] result = new byte[cipher.Length + tag.Length];
        Buffer.BlockCopy(cipher, 0, result, 0, cipher.Length);
        Buffer.BlockCopy(tag, 0, result, cipher.Length, tag.Length);
        return result;
    }

    private static byte[] Decrypt(byte[] key, byte[] nonce, byte[] blob, byte[] aad)
    {
        if (blob.Length < 17) throw new InvalidDataException("Cipher quá ngắn.");
        int cipherLen = blob.Length - 16;
        byte[] cipher = blob.AsSpan(0, cipherLen).ToArray();
        byte[] tag = blob.AsSpan(cipherLen, 16).ToArray();
        byte[] plain = new byte[cipherLen];
        using var aes = new AesGcm(key, 16);
        aes.Decrypt(nonce, cipher, tag, plain, aad);
        return plain;
    }

    private static string? TryDpapiProtect(byte[] dek)
    {
        try
        {
            byte[] wrapped = ProtectedData.Protect(dek, null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(wrapped);
        }
        catch (Exception ex)
        {
            Log.Warn("DPAPI wrap không khả dụng: " + ex.Message);
            return null;
        }
    }

    public void Dispose() => Lock();

    private sealed class VaultFile
    {
        public int Version { get; set; } = 1;
        public string Kdf { get; set; } = "PBKDF2-SHA256";
        public int Iterations { get; set; } = 600_000;
        public string Salt { get; set; } = "";
        public string PassNonce { get; set; } = "";
        public string PassWrap { get; set; } = "";
        public string? DpapiWrap { get; set; }
        public string DataNonce { get; set; } = "";
        public string DataCipher { get; set; } = "";
        public long UpdatedAtMs { get; set; }
    }
}
