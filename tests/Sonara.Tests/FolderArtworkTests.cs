using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sonara.Api.Media;
using Sonara.Api.Subsonic;
using Sonara.Core.Entities;
using Sonara.Data;

namespace Sonara.Tests;

public class FolderPresentationTests
{
    [Theory]
    [InlineData("Phish/ph1998-11-02/disc 2", "Phish/ph1998-11-02")]
    [InlineData("Phish/Show/CD01", "Phish/Show")]
    [InlineData("Phish/Show/Disk-3", "Phish/Show")]
    [InlineData("Artist/Show/disc 2 of 3", "Artist/Show")]
    [InlineData("Crazy Fingers/2026/11/cf2026-11-21", "Crazy Fingers/2026/11/cf2026-11-21")]
    [InlineData("Artist/Discipline", "Artist/Discipline")]
    [InlineData("Artist/Disc 1 Live", "Artist/Disc 1 Live")]
    [InlineData("disc 1", "disc 1")]
    public void Only_numbered_disc_containers_collapse(string path,string expected) => Assert.Equal(expected,FolderPresentation.HomeDirectory(path));
}

[Collection("PostgreSQL integration")]
public class FolderArtworkTests(ParityHost host) : IClassFixture<ParityHost>
{
    [DatabaseFact]
    public async Task Physical_covers_bubble_through_year_month_and_disc_folders_even_when_all_tracks_share_unknown_tags()
    {
        using var scope=host.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<SonaraDbContext>();
        var original=await db.Tracks.Include(t=>t.Album).SingleAsync(t=>t.Id==host.PublicTrack);
        original.Album.Title="[Unknown Album]";
        var root=await db.MusicFolders.SingleAsync(f=>f.Id==host.Folder);
        var show="Crazy Fingers/2026/11/cf2026-11-21";
        var multi="Phish/ph1998-11-02";
        async Task Add(string folder,int number)
        {
            var path=Path.Combine(root.Path,folder);Directory.CreateDirectory(path);
            var file=Path.Combine(path,"song"+number+".flac");await File.WriteAllTextAsync(file,"No embedded artwork or readable tags");
            db.Add(new Track {AlbumId=original.AlbumId,ArtistId=original.ArtistId,MusicFolderId=root.Id,Title="Unknown",Path=file,Suffix="flac",CreatedUtc=new DateTime(2026,11,number,0,0,0,DateTimeKind.Utc),LastModifiedUtc=DateTime.UtcNow});
        }
        await Add(show,21);await Add("Crazy Fingers/2026/11/cf2026-11-22",22);
        await Add(multi+"/disc 1",23);await Add(multi+"/disc 2",24);await Add(multi+"/disc 3",25);
        foreach(var disc in new[]{"disc 1","disc 2"}) await File.WriteAllBytesAsync(Path.Combine(root.Path,multi,disc,"cover.jpg"),CoverImageFixture.OtherPng);
        await File.WriteAllBytesAsync(Path.Combine(root.Path,show,"cover.jpg"),CoverImageFixture.Jpeg);
        await File.WriteAllBytesAsync(Path.Combine(root.Path,multi,"cover.jpg"),CoverImageFixture.OtherPng); // Detect bytes, not extension.
        await db.SaveChangesAsync();
        using var client=host.CreateClient();
        foreach(var relative in new[]{show,"Crazy Fingers/2026/11","Crazy Fingers/2026","Crazy Fingers"})
        {
            using var response=await client.GetAsync(host.Url("getCoverArt",extra:"&id="+SubsonicEndpoints.DirectoryId(root.Id,relative)));
            Assert.Equal(HttpStatusCode.OK,response.StatusCode);Assert.Equal<byte>(CoverImageFixture.Jpeg,await response.Content.ReadAsByteArrayAsync());
        }
        foreach(var relative in new[]{multi,multi+"/disc 1",multi+"/disc 2","Phish"})
        {
            using var response=await client.GetAsync(host.Url("getCoverArt",extra:"&id="+SubsonicEndpoints.DirectoryId(root.Id,relative)));
            Assert.Equal(HttpStatusCode.OK,response.StatusCode);Assert.Equal<byte>(CoverImageFixture.OtherPng,await response.Content.ReadAsByteArrayAsync());
        }
        using var noSiblingArt=await client.GetAsync(host.Url("getCoverArt",extra:"&id="+SubsonicEndpoints.DirectoryId(root.Id,"Crazy Fingers/2026/11/cf2026-11-22")));
        Assert.Equal(HttpStatusCode.NotFound,noSiblingArt.StatusCode);
        // An artist cover can find a later physical folder even though every file shares one tag album.
        using var artist=await client.GetAsync(host.Url("getCoverArt",extra:"&id=ar-"+original.Album.ArtistId));Assert.Equal(HttpStatusCode.OK,artist.StatusCode);
        var home=await host.Call("getFolderList",extra:"&size=500");var entries=home["directory"]!["child"]!.AsArray();
        var combined=Assert.Single(entries,n=>n!["title"]!.ToString()=="ph1998-11-02");
        Assert.Equal(3,combined!["songCount"]!.GetValue<int>());Assert.Equal(23,combined["created"]!.GetValue<DateTime>().Day);
        Assert.DoesNotContain(entries,n=>n!["title"]!.ToString().StartsWith("disc ",StringComparison.Ordinal));
        var nested=await host.Call("getMusicDirectory",extra:"&id="+SubsonicEndpoints.DirectoryId(root.Id,multi));Assert.Equal(3,nested["directory"]!["child"]!.AsArray().Count);
        Assert.Empty(CoverArtFinder.DirectoriesInTree(root.Path,"../two",new[]{Path.Combine(root.Path,"Artist/Album/first.wav")}));
        // Custom cover on a show folder bubbles to its artist; another subtree cannot supply it.
        using var upload=new MultipartFormDataContent();upload.Add(new StringContent(SubsonicEndpoints.DirectoryId(root.Id,multi+"/disc 1")),"id");upload.Add(new ByteArrayContent(CoverImageFixture.Png),"file","cover.png");
        using var saved=await client.PostAsync(host.Url("setCoverArt","admin"),upload);Assert.Contains("\"ok\"",await saved.Content.ReadAsStringAsync());
        using var bubbled=await client.GetAsync(host.Url("getCoverArt",extra:"&id="+SubsonicEndpoints.DirectoryId(root.Id,"Phish")));Assert.Equal("image/jpeg",bubbled.Content.Headers.ContentType!.MediaType);
        using var sibling=await client.GetAsync(host.Url("getCoverArt",extra:"&id="+SubsonicEndpoints.DirectoryId(root.Id,show)));Assert.Equal<byte>(CoverImageFixture.Jpeg,await sibling.Content.ReadAsByteArrayAsync());
    }
}
