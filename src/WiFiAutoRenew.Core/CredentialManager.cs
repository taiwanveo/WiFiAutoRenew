using System.Security.Cryptography;
using System.Text.Json;
using WiFiAutoRenew.Core.Models;

namespace WiFiAutoRenew.Core;

public enum CredentialStatus { Available, Missing, Unreadable }

public interface ICredentialStore
{
    CredentialStatus TryLoad(out PortalCredentials credentials);
}

/// <summary>以 Windows DPAPI（CurrentUser）保存帳密，只有同一個 Windows 使用者能解密。</summary>
public sealed class CredentialManager(string dataDirectory, SensitiveDataRedactor redactor, IAppLog log) : ICredentialStore
{
    private static readonly byte[] Entropy = "WiFiAutoRenew.credentials.v1"u8.ToArray();

    private string FilePath => Path.Combine(dataDirectory, "credentials.dat");

    public void Save(PortalCredentials credentials)
    {
        redactor.SetSecrets(credentials.Password, credentials.Username);
        var plain = JsonSerializer.SerializeToUtf8Bytes(credentials);
        try
        {
            JsonFile.WriteBytes(FilePath, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public CredentialStatus TryLoad(out PortalCredentials credentials)
    {
        credentials = null!;
        if (!File.Exists(FilePath))
        {
            return CredentialStatus.Missing;
        }

        byte[]? plain = null;
        try
        {
            plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
            var loaded = JsonSerializer.Deserialize<PortalCredentials>(plain);
            if (loaded is null || string.IsNullOrEmpty(loaded.Username) || string.IsNullOrEmpty(loaded.Password))
            {
                return CredentialStatus.Missing;
            }

            redactor.SetSecrets(loaded.Password, loaded.Username);
            credentials = loaded;
            return CredentialStatus.Available;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
        {
            log.Error($"Credential Decryption Failed ({ex.GetType().Name})");
            return CredentialStatus.Unreadable;
        }
        finally
        {
            if (plain is not null)
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
    }
}
