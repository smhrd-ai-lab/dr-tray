using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DailyReflectionTray;

internal sealed record UpdateFiles(string App)
{
    // Keep the swap on one volume, even for a portable copy on a different drive.
    internal string Folder => Path.Combine(Path.GetDirectoryName(App)!, "." + Path.GetFileName(App) + ".update");
    internal string Package => Path.Combine(Folder, "new.exe");
    internal string Worker => Path.Combine(Folder, "helper.exe");
    internal string Backup => Path.Combine(Folder, "previous.exe");
    internal string Manifest => Path.Combine(Folder, "update.json");
    internal string Failed => Path.Combine(Folder, "failed.txt");

    internal void Prepare()
    {
        if ((Directory.CreateDirectory(Folder).Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Unexpected update directory.");
    }

    internal static void Discard(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    internal void CleanWorker()
    {
        if (!Directory.Exists(Folder) || (File.GetAttributes(Folder) & FileAttributes.ReparsePoint) != 0) return;
        Discard(Worker);
        try { Directory.Delete(Folder, false); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

internal sealed record ReleaseManifest(string Version, string File, long Size, string Sha256, string Signature)
{
    // Only the public verification key is shipped. See tools/Build-Release.ps1 for the signed format.
    internal const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEHidUZju9zBKU56a1SaOFuDugbHsun7hbzNdl/ZV+fhJ5Oy3spHwkP4w/BQR1aKdiV6f7XqWXVnGPVtatdXXtkg==";
    internal const string Asset = "DailyReflectionTray.exe";
    internal const int MaxMetadata = 4096;
    internal const string Releases = "https://github.com/smhrd-ai-lab/dr-tray/releases/";
    internal const string Latest = Releases + "latest/download/update.json";
    internal string Download => Releases + $"download/v{Version}/{Asset}";
    internal System.Version Number => System.Version.Parse(Version);
    internal static System.Version Installed => System.Version.Parse(AppInfo.Version.TrimStart('v'));
    private static readonly JsonSerializerOptions Format = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal byte[] SignedBytes() => Encoding.UTF8.GetBytes(FormattableString.Invariant(
        $"DailyReflectionTray/win-x64/v1\n{Version}\n{File}\n{Size}\n{Sha256}\n"));

    internal static ReleaseManifest Parse(byte[] bytes, string publicKey = PublicKey)
    {
        if (bytes.Length > MaxMetadata) throw new InvalidDataException();
        var m = JsonSerializer.Deserialize<ReleaseManifest>(bytes, Format) ?? throw new InvalidDataException();
        if (!System.Version.TryParse(m.Version, out var v) || v.Build < 0 || v.Revision >= 0 ||
            v.ToString(3) != m.Version || m.File != Asset || m.Size is <= 0 or > 512L * 1024 * 1024 ||
            m.Sha256 is not { Length: 64 } || !m.Sha256.All(char.IsAsciiHexDigitLower) ||
            m.Signature is not { Length: 88 }) throw new InvalidDataException();

        using var signer = ECDsa.Create();
        signer.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
        if (!signer.VerifyData(m.SignedBytes(), Convert.FromBase64String(m.Signature), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
            throw new CryptographicException();
        return m;
    }

    internal static ReleaseManifest FromDisk(string path)
    {
        using var file = System.IO.File.OpenRead(path);
        if (file.Length > MaxMetadata) throw new InvalidDataException();
        byte[] data = new byte[file.Length];
        file.ReadExactly(data);
        return Parse(data);
    }

    internal void VerifyFile(string path)
    {
        using var stream = System.IO.File.OpenRead(path);
        if (stream.Length != Size || Convert.ToHexStringLower(SHA256.HashData(stream)) != Sha256 ||
            FileVersionInfo.GetVersionInfo(path).ProductVersion != "v" + Version)
            throw new InvalidDataException("Unexpected executable.");
    }
}

internal sealed class UpdateFeed(HttpClient client, UpdateFiles files)
{
    private async Task CopyBounded(string url, Stream output, long limit, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("DailyReflectionTray/" + ReleaseManifest.Installed);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps ||
            response.Content.Headers.ContentLength > limit) throw new InvalidDataException();
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        byte[] buffer = new byte[64 * 1024];
        long received = 0;
        int count;
        while ((count = await stream.ReadAsync(buffer, cancel)) > 0)
        {
            received += count;
            if (received > limit) throw new InvalidDataException();
            await output.WriteAsync(buffer.AsMemory(0, count), cancel);
        }
    }

    // The app never accepts a URL, file path or command from remote metadata.
    internal async Task<ReleaseManifest?> Check(bool manual, CancellationToken cancel)
    {
        using var json = new MemoryStream();
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            await CopyBounded(ReleaseManifest.Latest, json, ReleaseManifest.MaxMetadata, timeout.Token);
        }
        var bytes = json.ToArray();
        var manifest = ReleaseManifest.Parse(bytes);
        if (manifest.Number <= ReleaseManifest.Installed) return null;
        files.Prepare();
        if (!manual && File.Exists(files.Failed) && File.ReadAllText(files.Failed) == manifest.Sha256)
            return null;

        if (File.Exists(files.Package))
        {
            try { manifest.VerifyFile(files.Package); }
            catch (InvalidDataException) { File.Delete(files.Package); }
        }
        if (!File.Exists(files.Package))
        {
            var part = files.Package + ".part";
            File.Delete(part);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(TimeSpan.FromMinutes(15));
                await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    await CopyBounded(manifest.Download, output, manifest.Size, timeout.Token);
                manifest.VerifyFile(part);
                File.Move(part, files.Package);
            }
            finally { UpdateFiles.Discard(part); }
        }
        File.Delete(files.Manifest);
        using (var output = new FileStream(files.Manifest, FileMode.CreateNew))
        {
            output.Write(bytes);
            output.Flush(true);
        }
        return manifest;
    }
}
