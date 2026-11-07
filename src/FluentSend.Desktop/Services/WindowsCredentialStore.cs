using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentSend.Core.Authentication;

namespace FluentSend.Desktop.Services;

internal sealed class WindowsCredentialStore : IRefreshCredentialStore, IDisposable
{
    private readonly string _path;
    private readonly byte[] _scope;
    private readonly FileStream _lock;

    public WindowsCredentialStore(Uri backend, string? directory = null)
    {
        _scope = SHA256.HashData(Encoding.UTF8.GetBytes(backend.GetLeftPart(UriPartial.Authority)));
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FluentSend", "Sessions");
        Directory.CreateDirectory(directory);
        _path = Path.Combine(directory, Convert.ToHexString(_scope) + ".bin");
        // A second process must never rotate the same refresh credential concurrently.
        _lock = new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    public RefreshCredential? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var plaintext = ProtectedData.Unprotect(File.ReadAllBytes(_path), _scope, DataProtectionScope.CurrentUser);
            try
            {
                return JsonSerializer.Deserialize<RefreshCredential>(plaintext);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            Clear();
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new WindowsApiException("Could not read the protected Windows session.");
        }
    }

    public void Save(RefreshCredential credential)
    {
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(credential);
        var pendingPath = _path + ".new";
        try
        {
            var encrypted = ProtectedData.Protect(plaintext, _scope, DataProtectionScope.CurrentUser);
            using (var file = File.Create(pendingPath))
            {
                file.Write(encrypted);
                file.Flush(flushToDisk: true);
            }
            File.Move(pendingPath, _path, overwrite: true);
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException)
        {
            throw new WindowsApiException("Could not save the protected Windows session.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public void Clear()
    {
        var failed = false;
        foreach (var path in new[] { _path, _path + ".new" })
        {
            try { File.Delete(path); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failed = true;
            }
        }
        if (failed) throw new WindowsApiException("Could not remove the protected Windows session.");
    }

    public void Dispose() => _lock.Dispose();
}
