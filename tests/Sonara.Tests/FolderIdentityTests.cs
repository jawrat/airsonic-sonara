using System.Net;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Sonara.Api.Media;
using Sonara.Api.Scanning;
using Sonara.Api.Subsonic;
using Sonara.Core.Entities;
using Sonara.Data;

namespace Sonara.Tests;

public class FolderMetadataTests
{
    [Fact]
    public void Missing_tag_fallback_uses_top_level_artist_and_immediate_parent_album()
    {
        var root=Path.Combine(Path.GetTempPath(),"music");
        var names=FolderMetadata.FromPath(root,Path.Combine(root,"Crazy Fingers","2026","12","cf2026-12-06","song.flac"));
        Assert.Equal("Crazy Fingers",names.Artist);Assert.Equal("cf2026-12-06",names.Album);
        Assert.Null(FolderMetadata.Known(" [Unknown Artist] ","Artist"));Assert.Null(FolderMetadata.Known("unknown album","Album"));
        Assert.Equal("Tagged artist",FolderMetadata.Known("Tagged artist","Artist"));
        Assert.Null(FolderMetadata.FromPath(root,Path.Combine(root,"..","private","song.mp3")).Relative);
        Assert.Equal("",FolderMetadata.FromPath(root,Path.Combine(root,"loose.mp3")).Relative);
    }
}

[Collection("PostgreSQL integration")]
public class FolderIdentityTests(ParityHost host) : IClassFixture<ParityHost>
{
    [DatabaseFact]
    public async Task Songs_use_own_folder_art_and_metadata_while_containers_use_first_imported_leaf_and_reject_edits()
    {
        using var scope=host.Services.CreateScope();var db=scope.ServiceProvider.GetRequiredService<SonaraDbContext>();
        var original=await db.Tracks.Include(t=>t.Album).Include(t=>t.Artist).SingleAsync(t=>t.Id==host.PublicTrack);
        original.Album.Title="[Unknown Album]";original.Artist.Name="[Unknown Artist]";
        var root=await db.MusicFolders.SingleAsync(f=>f.Id==host.Folder);
        const string year="Crazy Fingers/2026",nov=year+"/11/cf2026-11-21",dec=year+"/12/cf2026-12-06",empty=year+"/02/no-art";
        Track Add(string relative,DateTime added)
        {
            var directory=Path.Combine(root.Path,relative);Directory.CreateDirectory(directory);
            var path=Path.Combine(directory,"song.flac");File.WriteAllText(path,"no embedded tags");
            var t=new Track{AlbumId=original.AlbumId,ArtistId=original.ArtistId,MusicFolderId=root.Id,Path=path,Title="Song",CreatedUtc=added,Suffix="flac"};db.Add(t);return t;
        }
        var first=Add(nov,new DateTime(2026,11,23,0,0,0,DateTimeKind.Utc));
        var second=Add(dec,new DateTime(2026,12,7,0,0,0,DateTimeKind.Utc));
        Add(empty,new DateTime(2026,2,1,0,0,0,DateTimeKind.Utc));await db.SaveChangesAsync();
        await File.WriteAllBytesAsync(Path.Combine(root.Path,nov,"cover.jpg"),CoverImageFixture.Jpeg);
        await File.WriteAllBytesAsync(Path.Combine(root.Path,dec,"cover.jpg"),CoverImageFixture.OtherPng);
        await File.WriteAllBytesAsync(Path.Combine(root.Path,year,"cover.jpg"),CoverImageFixture.Png);
        var covers=scope.ServiceProvider.GetRequiredService<CoverArtOverrides>();
        await covers.SaveAsync(SubsonicEndpoints.DirectoryId(root.Id,year),new MemoryStream(CoverImageFixture.Png),null,default);
        await covers.SaveAsync("al-"+original.AlbumId,new MemoryStream(CoverImageFixture.Png),null,default);
        using var client=host.CreateClient();
        async Task<byte[]> Art(string id)
        {
            using var response=await client.GetAsync(host.Url("getCoverArt",extra:"&id="+id));Assert.Equal(HttpStatusCode.OK,response.StatusCode);return await response.Content.ReadAsByteArrayAsync();
        }
        var song=(await host.Call("getSong",extra:"&id="+second.Id))["song"]!;
        Assert.Equal("Crazy Fingers",song["artist"]!.ToString());Assert.Equal("cf2026-12-06",song["album"]!.ToString());
        var id=SubsonicEndpoints.DirectoryId(root.Id,dec);Assert.Equal(id,song["coverArt"]!.ToString());
        Assert.Equal<byte>(CoverImageFixture.OtherPng,await Art(song["coverArt"]!.ToString()));
        Assert.Equal<byte>(CoverImageFixture.Jpeg,await Art(SubsonicEndpoints.DirectoryId(root.Id,year)));
        using(var missing=await client.GetAsync(host.Url("getCoverArt",extra:"&id="+SubsonicEndpoints.DirectoryId(root.Id,empty))))Assert.Equal(HttpStatusCode.NotFound,missing.StatusCode);
        var directory=(await host.Call("getMusicDirectory",extra:"&id="+id))["directory"]!;
        Assert.True(directory["canEditCover"]!.GetValue<bool>());Assert.Equal(id,directory["child"]![0]!["coverArt"]!.ToString());
        var parent=(await host.Call("getMusicDirectory",extra:"&id="+SubsonicEndpoints.DirectoryId(root.Id,year)))["directory"]!;
        Assert.False(parent["canEditCover"]!.GetValue<bool>());
        foreach(var target in new[]{SubsonicEndpoints.DirectoryId(root.Id,year),"al-"+original.AlbumId})
        {
            using var form=new MultipartFormDataContent();form.Add(new StringContent(target),"id");form.Add(new ByteArrayContent(CoverImageFixture.Png),"file","cover.png");
            using var rejected=await client.PostAsync(host.Url("setCoverArt","admin"),form);Assert.Contains("\"failed\"",await rejected.Content.ReadAsStringAsync());
        }
        await covers.SaveAsync(id,new MemoryStream(CoverImageFixture.Png),null,default);
        var custom=await Art(id);Assert.NotEqual(CoverImageFixture.OtherPng,custom);
        Assert.Equal<byte>(custom,await Art(song["coverArt"]!.ToString()));
        Assert.Equal<byte>(CoverImageFixture.Jpeg,await Art(SubsonicEndpoints.DirectoryId(root.Id,year)));
        using var xml=await client.GetAsync(host.Url("getMusicDirectory.view",extra:"&id="+id).Replace("f=json","f=xml"));
        var node=XDocument.Parse(await xml.Content.ReadAsStringAsync()).Root!.Element(SubsonicXml.Ns+"directory")!.Element(SubsonicXml.Ns+"child")!;
        Assert.Equal("Crazy Fingers",(string?)node.Attribute("artist"));Assert.Equal("cf2026-12-06",(string?)node.Attribute("album"));Assert.Equal(id,(string?)node.Attribute("coverArt"));
        // Playlists, bookmarks and restored queues also use the same song shaper and folder root.
        var playlist=await host.Call("createPlaylist",extra:"&name=Folder+test&songId="+second.Id);
        var listed=(await host.Call("getPlaylist",extra:"&id="+playlist["playlist"]!["id"]))["playlist"]!["entry"]![0]!;
        Assert.Equal(id,listed["coverArt"]!.ToString());Assert.Equal("Crazy Fingers",listed["artist"]!.ToString());
        await host.Call("savePlayQueue",extra:"&id="+second.Id);
        var queued=(await host.Call("getPlayQueue"))["playQueue"]!["entry"]![0]!;Assert.Equal(id,queued["coverArt"]!.ToString());
        await host.Call("createBookmark",extra:"&id="+second.Id+"&position=1000");
        var bookmarked=(await host.Call("getBookmarks"))["bookmarks"]!["bookmark"]![0]!["entry"]!;Assert.Equal(id,bookmarked["coverArt"]!.ToString());
        using var hidden=await client.GetAsync(host.Url("getCoverArt",extra:"&id="+SubsonicEndpoints.DirectoryId(host.HiddenFolder,"")));Assert.Equal(HttpStatusCode.NotFound,hidden.StatusCode);
    }
}
