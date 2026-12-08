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
        if (key is null) return SubsonicResult.Error(0, "Choose a leaf folder containing songs. Parent folders get artwork from their earliest imported child with an image.");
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

    private sealed record ArtTrack(int Id, int AlbumId, int FolderId, string Root, string Path, DateTime Created);
    private sealed record ArtFolder(int FolderId, string Root, string Relative, List<ArtTrack> Tracks)
    {
        public string Id => DirectoryId(FolderId, Relative);
        public string Path => System.IO.Path.GetFullPath(System.IO.Path.Combine(Root, Relative.Replace('/', System.IO.Path.DirectorySeparatorChar)));
        public DateTime Added => Tracks.Min(t => t.Created);
    }

    private static Task<List<ArtTrack>> ArtRows(IQueryable<Sonara.Core.Entities.Track> tracks, CancellationToken ct) =>
        tracks.AsNoTracking().Select(t => new ArtTrack(t.Id,t.AlbumId,t.MusicFolderId,t.MusicFolder.Path,t.Path,t.CreatedUtc)).ToListAsync(ct);

    private static List<ArtFolder> ArtFolders(IEnumerable<ArtTrack> rows) => rows
        .Select(t => new { Track=t, Relative=FolderMetadata.FromPath(t.Root,t.Path).Relative })
        .Where(t => t.Relative is not null)
        .GroupBy(t => new { t.Track.FolderId,t.Track.Root,Relative=t.Relative! })
        .Select(g => new ArtFolder(g.Key.FolderId,g.Key.Root,g.Key.Relative,g.Select(t=>t.Track).ToList())).ToList();

    private static bool DescendantOf(ArtFolder child, ArtFolder parent) => child.FolderId == parent.FolderId
        && child.Relative != parent.Relative && (parent.Relative.Length == 0 || child.Relative.StartsWith(parent.Relative + "/",StringComparison.Ordinal));

    private static async Task<string?> CoverTarget(string id, SonaraDbContext db, CancellationToken ct)
    {
        IQueryable<Sonara.Core.Entities.Track> tracks;
        (int Folder,string Relative)? requested = null;
        if (id.StartsWith("dir-",StringComparison.Ordinal))
        {
            requested=ParseDirectoryId(id);
            if (requested is null) return null;
            tracks=DirectoryTracks(id,db);
        }
        else
        {
            var raw=id.StartsWith("al-",StringComparison.Ordinal)?id[3..]:id;
            if(!int.TryParse(raw,out var album)) return null;
            tracks=db.Tracks.Where(t=>t.AlbumId==album);
        }
        var folders=ArtFolders(await ArtRows(tracks,ct));
        if(folders.Count != 1) return null;
        var folder=folders[0];
        if(requested is { } dir && (folder.FolderId!=dir.Folder || folder.Relative!=dir.Relative)) return null;
        // An album can contain only a parent's own tracks while other albums occupy its children.
        var subtree=ArtFolders(await ArtRows(DirectoryTracks(folder.Id,db),ct));
        return subtree.Any(f=>DescendantOf(f,folder)) ? null : folder.Id;
    }

    private static async Task<CoverImage?> ResolveLibraryArtwork(string id, HttpContext h, SonaraDbContext db, CoverArtOverrides covers)
    {
        var tracks=ScopedTracks(h,db);
        if(id.StartsWith("dir-",StringComparison.Ordinal)) tracks=tracks.Where(t=>DirectoryTracks(id,db).Any(d=>d.Id==t.Id));
        else if(id.StartsWith("ar-",StringComparison.Ordinal))
        {
            if(!int.TryParse(id[3..],out var artist)) return null;
            tracks=tracks.Where(t=>t.Album.ArtistId==artist);
        }
        else
        {
            var raw=id.StartsWith("al-",StringComparison.Ordinal)?id[3..]:id;
            if(!int.TryParse(raw,out var album)) return null;
            tracks=tracks.Where(t=>t.AlbumId==album);
        }
        var folders=ArtFolders(await ArtRows(tracks,h.RequestAborted));
        // Only music-bearing leaves can supply artwork. Old explicit year/artist/month covers are ignored.
        // Try leaves in first-imported order; skip those with no image, with stable ties by folder ID/path.
        var leaves=folders.Where(f=>!folders.Any(other=>DescendantOf(other,f)))
            .OrderBy(f=>f.Added).ThenBy(f=>f.FolderId).ThenBy(f=>f.Relative,StringComparer.Ordinal);
        var checkedAlbums=new HashSet<int>();
        foreach(var folder in leaves)
        {
            if(await covers.ReadAsync(folder.Id,h.RequestAborted) is { } custom) return custom;
            // Preserve old album-level edits only if that album belongs exclusively to this physical folder.
            // Never let a shared Unknown Album leak an unrelated folder's cover into this one.
            foreach(var album in folder.Tracks.Select(t=>t.AlbumId).Distinct().Order())
            {
                if(!checkedAlbums.Add(album) || await covers.ReadAsync("al-"+album,h.RequestAborted) is not { } legacy) continue;
                var all=await db.Tracks.IgnoreQueryFilters().Where(t=>t.AlbumId==album)
                    .Select(t=>new {t.MusicFolderId,t.Path}).ToListAsync(h.RequestAborted);
                if(all.Count>0 && all.All(t=>t.MusicFolderId==folder.FolderId && System.IO.Path.GetDirectoryName(t.Path)==folder.Path)) return legacy;
            }
            if(await Task.Run(()=>CoverArtFinder.FromFolder(folder.Path),h.RequestAborted) is { } file) return file;
            foreach(var track in folder.Tracks.OrderBy(t=>t.Path,StringComparer.Ordinal).Take(20))
                if(await Task.Run(()=>CoverArtFinder.FromTag(track.Path),h.RequestAborted) is { } embedded) return embedded;
        }
        return null;
    }
}
