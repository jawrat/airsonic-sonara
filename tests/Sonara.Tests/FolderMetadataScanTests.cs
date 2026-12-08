using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sonara.Api.Scanning;
using Sonara.Core.Entities;
using Sonara.Data;

namespace Sonara.Tests;

[Collection("PostgreSQL integration")]
public class FolderMetadataScanTests(ParityHost host) : IClassFixture<ParityHost>
{
    [DatabaseFact]
    public async Task Normal_scan_repairs_unchanged_placeholders_and_indexes_new_untagged_files_without_overwriting_valid_tags()
    {
        int oldId,taggedId;string oldPath,newPath,taggedPath;DateTime created;
        using(var scope=host.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<SonaraDbContext>();
            var first=await db.Tracks.Include(t=>t.Album).Include(t=>t.Artist).SingleAsync(t=>t.Id==host.PublicTrack);
            var root=await db.MusicFolders.SingleAsync(f=>f.Id==host.Folder);
            var content=await File.ReadAllBytesAsync(first.Path);
            var show=Path.Combine(root.Path,"Crazy Fingers","2026","12","cf2026-12-06");Directory.CreateDirectory(show);
            oldPath=Path.Combine(show,"old.wav");await File.WriteAllBytesAsync(oldPath,content);
            newPath=Path.Combine(show,"new.wav");await File.WriteAllBytesAsync(newPath,content);
            first.Path=oldPath;first.Artist.Name="[Unknown Artist]";first.Album.Title="[Unknown Album]";
            first.Size=content.Length;first.LastModifiedUtc=File.GetLastWriteTimeUtc(oldPath);
            created=first.CreatedUtc;oldId=first.Id;
            // Known tags are in a physically different directory; the path must not replace them.
            taggedPath=Path.Combine(root.Path,"Different folder","Leaf","tagged.wav");Directory.CreateDirectory(Path.GetDirectoryName(taggedPath)!);await File.WriteAllBytesAsync(taggedPath,content);
            using(var media=TagLib.File.Create(taggedPath))
            {
                media.Tag.Performers=["Actual Performer"];media.Tag.AlbumArtists=["Actual Album Artist"];media.Tag.Album="Actual Album";media.Tag.Title="Tagged song";media.Save();
            }
            await db.SaveChangesAsync();
        }
        var scanner=host.Services.GetRequiredService<IMediaScanner>();Assert.True(scanner.TryStart(false));
        for(var i=0;i<400&&scanner.Status.Scanning;i++)await Task.Delay(25);
        Assert.False(scanner.Status.Scanning);
        using(var scope=host.Services.CreateScope())
        {
            var db=scope.ServiceProvider.GetRequiredService<SonaraDbContext>();
            var old=await db.Tracks.Include(t=>t.Artist).Include(t=>t.Album).SingleAsync(t=>t.Id==oldId);
            Assert.Equal("Crazy Fingers",old.Artist.Name);Assert.Equal("cf2026-12-06",old.Album.Title);Assert.Equal(created,old.CreatedUtc);Assert.Equal(oldPath,old.Path);Assert.True(old.Album.CreatedUtc<=created);
            var fresh=await db.Tracks.Include(t=>t.Artist).Include(t=>t.Album).SingleAsync(t=>t.Path==newPath);
            Assert.Equal("Crazy Fingers",fresh.Artist.Name);Assert.Equal(old.AlbumId,fresh.AlbumId);
            var tagged=await db.Tracks.Include(t=>t.Artist).Include(t=>t.Album).ThenInclude(a=>a.Artist).SingleAsync(t=>t.Path==taggedPath);
            Assert.Equal("Actual Performer",tagged.Artist.Name);Assert.Equal("Actual Album",tagged.Album.Title);Assert.Equal("Actual Album Artist",tagged.Album.Artist.Name);taggedId=tagged.Id;
        }
        var json=(await host.Call("getSong",extra:"&id="+taggedId))["song"]!;
        Assert.Equal("Actual Performer",json["artist"]!.ToString());Assert.Equal("Actual Album",json["album"]!.ToString());
    }
}
