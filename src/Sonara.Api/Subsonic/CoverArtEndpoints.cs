using Microsoft.EntityFrameworkCore;
using Sonara.Api.Media;
using Sonara.Api.Security;
using Sonara.Data;

namespace Sonara.Api.Subsonic;

public static partial class SubsonicEndpoints
{
    private static void MapCoverEditing(RouteGroupBuilder rest)
    {
        rest.MapPost("/setCoverArt", SetCoverArt).WithMetadata(new SubsonicOperation("setCoverArt"));
        rest.MapPost("/setCoverArt.view", SetCoverArt).WithMetadata(new SubsonicOperation("setCoverArt"));
    }

    private static async Task<IResult> SetCoverArt(string? id, string? url, HttpContext h, SonaraDbContext db, CoverArtOverrides covers)
    {
        if (SubsonicAuthFilter.CurrentUser(h)?.IsAdmin != true) return Forbidden();
        if (string.IsNullOrEmpty(id) || id.Length > 4096) return MissingParam();
        var key = await CoverTarget(id, db, h.RequestAborted);
        if (key is null) return NotFound();
        var form = h.Request.HasFormContentType ? await h.Request.ReadFormAsync(h.RequestAborted) : null;
        var files = form?.Files;
        var count = files?.Count ?? 0;
        if (count > 1 || (count == 1) == !string.IsNullOrWhiteSpace(url))
            return SubsonicResult.Error(0, "Choose exactly one image file or an image URL.");
        if (count == 1 && files![0].Length is < 1 or > CoverArtOverrides.MaxBytes)
            return SubsonicResult.Error(0, "Choose one PNG or JPEG image up to 10 MB.");
        try
        {
            await using var upload = count == 1 ? files![0].OpenReadStream() : null;
            await covers.SaveAsync(key, upload, url, h.RequestAborted);
            return SubsonicResult.Ok();
        }
        catch (InvalidDataException ex) { return SubsonicResult.Error(0, ex.Message); }
        catch (HttpRequestException) { return SubsonicResult.Error(0, "Could not fetch that image. Use a publicly accessible image URL; private network addresses are blocked."); }
        catch (OperationCanceledException) when (!h.RequestAborted.IsCancellationRequested) { return SubsonicResult.Error(0, "Fetching or processing the image timed out. Try uploading the file instead."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return SubsonicResult.Error(0, "Could not save the cover. Check Sonara's data volume permissions and free space."); }
    }

    private static async Task<string?> CoverTarget(string id, SonaraDbContext db, CancellationToken ct)
    {
        if (id.StartsWith("dir-", StringComparison.Ordinal))
        {
            if (ParseDirectoryId(id) is not { } dir || !await DirectoryTracks(id, db).AnyAsync(ct)) return null;
            return DirectoryId(dir.Folder, dir.Relative);
        }
        var raw = id.StartsWith("al-", StringComparison.Ordinal) ? id[3..] : id;
        return int.TryParse(raw, out var album) && await db.Tracks.AnyAsync(t => t.AlbumId == album, ct) ? "al-" + album : null;
    }
    private static async Task<CoverImage?> RepresentativeOverride(IQueryable<Sonara.Core.Entities.Track> tracks, SonaraDbContext db, CoverArtOverrides covers, CancellationToken ct)
    {
        var roots = await db.MusicFolders.AsNoTracking().ToDictionaryAsync(f => f.Id, ct);
        var rows = await tracks.AsNoTracking().Select(t => new { t.Path, t.MusicFolderId, t.AlbumId }).ToListAsync(ct);
        foreach (var group in rows.GroupBy(t => t.MusicFolderId).OrderBy(g => g.Key))
        {
            if (!roots.TryGetValue(group.Key, out var root)) continue;
            foreach (var directory in CoverArtFinder.DirectoriesInTree(root.Path, "", group.Select(t => t.Path)))
            {
                var relative = Path.GetRelativePath(root.Path, directory).Replace('\\', '/');
                if (relative == ".") relative = "";
                if (await covers.ReadAsync(DirectoryId(root.Id, relative), ct) is { } directoryArt) return directoryArt;
            }
            foreach (var album in group.Select(t => t.AlbumId).Distinct().Order())
                if (await covers.ReadAsync("al-" + album, ct) is { } albumArt) return albumArt;
        }
        return null;
    }

}
