using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Sonara.Api.Options;
using Sonara.Api.Podcasts;

namespace Sonara.Api.Media;

/// <summary>User-selected art is durable application data, never written into read-only music mounts.</summary>
public sealed class CoverArtOverrides(IOptions<SonaraOptions> options, CoverArtResizer resizer) : IDisposable
{
    public const int MaxBytes = 10 * 1024 * 1024;
    private readonly string directory = Path.Combine(Path.GetFullPath(options.Value.DataDir), "cover-art");
    // Separate client: never inherit the podcast option allowing private addresses or its cookies.
    private readonly PodcastHttp http = new(allowPrivateAddresses: false, useCookies: false);
    private readonly SemaphoreSlim writers = new(2, 2);
    private string FilePath(string key) => Path.Combine(directory, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".jpg");

    public async Task<CoverImage?> ReadAsync(string key, CancellationToken ct)
    {
        try { return new CoverImage(await File.ReadAllBytesAsync(FilePath(key), ct), "image/jpeg"); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public static bool AllowedUrl(string? value, out Uri uri) =>
        PodcastHttp.IsAllowedUrl(value, out uri) && uri.Port is 80 or 443;

    public async Task SaveAsync(string key, Stream? upload, string? url, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        await writers.WaitAsync(token);
        try
        {
            byte[] source;
            if (upload is not null)
            {
                using var bytes = new MemoryStream();
                await PodcastHttp.CopyLimitedAsync(upload, bytes, MaxBytes, token);
                source = bytes.ToArray();
            }
            else
            {
                if (!AllowedUrl(url, out var uri)) throw new InvalidDataException("Use a public HTTP or HTTPS image URL on port 80 or 443, without credentials.");
                using var response = await http.Client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                source = await PodcastHttp.ReadLimitedAsync(response, MaxBytes, token);
            }
            // Check dimensions before invoking the decoder. Accept only PNG/JPEG, never SVG or HTML.
            if (!AvatarImages.ValidDimensions(source)) throw new InvalidDataException("Choose a PNG or JPEG up to 10 MB and 4096 × 4096 pixels.");
            var image = await resizer.GetAsync(source, 1200, token, "custom cover");
            if (image is null) throw new InvalidDataException("The image could not be decoded. Check the image and that ffmpeg is installed.");
            Directory.CreateDirectory(directory);
            var temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await File.WriteAllBytesAsync(temp, image, token);
                File.Move(temp, FilePath(key), overwrite: true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        finally { writers.Release(); }
    }
    public void Dispose() { http.Dispose(); writers.Dispose(); }
}
