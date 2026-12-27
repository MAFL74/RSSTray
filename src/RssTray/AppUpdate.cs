using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RssTray;

internal sealed record AppUpdate(Version Version, Uri Url, string Digest, long Size)
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(3) };

    internal static async Task<AppUpdate?> CheckAsync(Version installed, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://api.github.com/repos/MAFL74/RSSTray/releases/latest");
        request.Headers.UserAgent.ParseAdd($"RssTray/{BuildInfo.Version}");
        using var response = await Client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
        var release = document.RootElement;
        var tag = release.GetProperty("tag_name").GetString();
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()
            || tag is not ['v', ..] || !Version.TryParse(tag[1..], out var version) || tag != $"v{version}")
            throw new InvalidDataException();
        if (version <= installed)
            return null;

        var name = $"RssTray-{version}-win-x64-Setup.exe";
        var url = new Uri($"https://github.com/MAFL74/RSSTray/releases/download/{tag}/{name}");
        var asset = release.GetProperty("assets").EnumerateArray().Single(a =>
            a.GetProperty("name").GetString() == name && a.GetProperty("browser_download_url").GetString() == url.AbsoluteUri);
        var digest = asset.GetProperty("digest").GetString();
        var size = asset.GetProperty("size").GetInt64();
        if (digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal)
            || size is <= 0 or > 536870912)
            throw new InvalidDataException();
        return new(version, url, digest[7..], size);
    }

    internal async Task<string> DownloadAsync(CancellationToken token)
    {
        using var response = await Client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length != Size)
            throw new InvalidDataException();
        var folder = Directory.CreateTempSubdirectory("RssTray-");
        var path = Path.Combine(folder.FullName, Path.GetFileName(Url.AbsolutePath));
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(token);
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true);
            var buffer = new byte[81920];
            int count;
            while ((count = await source.ReadAsync(buffer, token)) > 0)
            {
                if (file.Position + count > Size)
                    throw new InvalidDataException();
                await file.WriteAsync(buffer.AsMemory(0, count), token);
            }
            file.Position = 0;
            var hash = await SHA256.HashDataAsync(file, token);
            if (file.Length != Size || !Convert.ToHexString(hash).Equals(Digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException();
            return path;
        }
        catch
        {
            File.Delete(path);
            folder.Delete();
            throw;
        }
    }
}
