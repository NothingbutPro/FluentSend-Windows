using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using FluentSend.Core.Voice;

namespace FluentSend.Desktop.Services;

public sealed record ModelDownloadProgress(string FilePath, long BytesDownloaded, long TotalBytes);

/// <summary>
/// Resumable HTTPS model-pack downloader with strict SHA-256 verification and atomic install.
/// Stores assets under %LOCALAPPDATA%\FluentSend\Models\{modelId}\{version}\.
/// </summary>
internal sealed class ModelPackDownloader(HttpClient http, string? modelsRoot = null)
{
    private readonly string _modelsRoot = modelsRoot ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FluentSend", "Models");

    public string GetModelDirectory(string modelId, string version)
    {
        if (!ModelPackVerifier.TryValidateRelativePath(modelId, out var safeId) || safeId.Contains('/'))
            throw new ArgumentException("Invalid model identifier.", nameof(modelId));
        if (!ModelPackVerifier.TryValidateRelativePath(version, out var safeVersion) || safeVersion.Contains('/'))
            throw new ArgumentException("Invalid model version.", nameof(version));
        return Path.Combine(_modelsRoot, safeId, safeVersion);
    }

    public async Task<string> DownloadAndVerifyAsync(
        ModelPackManifest manifest,
        Uri baseUri,
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (baseUri.Scheme != Uri.UriSchemeHttps && !(baseUri.Scheme == Uri.UriSchemeHttp && baseUri.IsLoopback))
            throw new ArgumentException("Model downloads require HTTPS (or HTTP loopback for testing).", nameof(baseUri));

        var destinationDir = GetModelDirectory(manifest.ModelId, manifest.Version);
        var stagingDir = destinationDir + ".staging";
        Directory.CreateDirectory(stagingDir);

        foreach (var file in manifest.Files)
        {
            if (!ModelPackVerifier.TryValidateRelativePath(file.Path, out var rel))
                throw new InvalidDataException($"Unsafe model file path: {file.Path}");

            var targetPath = Path.Combine(stagingDir, rel.Replace('/', Path.DirectorySeparatorChar));
            var partPath = targetPath + ".part";
            var parent = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            if (File.Exists(targetPath) &&
                new FileInfo(targetPath).Length == file.SizeBytes &&
                string.Equals(ModelPackVerifier.ComputeFileSha256(targetPath), file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report(new ModelDownloadProgress(rel, file.SizeBytes, file.SizeBytes));
                continue;
            }

            var existingBytes = File.Exists(partPath) ? new FileInfo(partPath).Length : 0L;
            if (existingBytes > file.SizeBytes)
            {
                File.Delete(partPath);
                existingBytes = 0;
            }

            var fileUri = new Uri(baseUri, rel);
            using var request = new HttpRequestMessage(HttpMethod.Get, fileUri);
            if (existingBytes > 0)
                request.Headers.Range = new RangeHeaderValue(existingBytes, null);

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                File.Delete(partPath);
                existingBytes = 0;
            }
            else
            {
                response.EnsureSuccessStatusCode();
            }

            var append = response.StatusCode == HttpStatusCode.PartialContent && existingBytes > 0;
            await using (var remote = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            await using (var local = new FileStream(partPath, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var downloaded = append ? existingBytes : 0L;
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await remote.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    downloaded += read;
                    progress?.Report(new ModelDownloadProgress(rel, downloaded, file.SizeBytes));
                }
                await local.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(partPath, targetPath, overwrite: true);
        }

        var errors = ModelPackVerifier.VerifyDirectory(manifest, stagingDir);
        if (errors.Count > 0)
            throw new InvalidDataException("Downloaded model pack failed verification: " + string.Join("; ", errors));

        var manifestJson = System.Text.Json.JsonSerializer.Serialize(manifest, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(stagingDir, ModelPackVerifier.ManifestFileName), manifestJson, cancellationToken)
            .ConfigureAwait(false);

        if (Directory.Exists(destinationDir))
            Directory.Delete(destinationDir, recursive: true);
        Directory.Move(stagingDir, destinationDir);
        return destinationDir;
    }
}
