using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Sonara.Api.Media;
using Sonara.Api.Options;
using Sonara.Api.Subsonic;

namespace Sonara.Tests;

public class CoverArtInputTests
{
    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("ftp://example.com/art.png")]
    [InlineData("https://user:password@example.com/art.png")]
    [InlineData("http://example.com:8080/art.png")]
    public void Rejects_unsupported_URLs(string url) => Assert.False(CoverArtOverrides.AllowedUrl(url, out _));

    [Theory]
    [InlineData("https://example.com/art.png")]
    [InlineData("http://example.com/art.jpg")]
    public void Accepts_normal_web_URLs(string url) => Assert.True(CoverArtOverrides.AllowedUrl(url, out _));
}

[Collection("PostgreSQL integration")]
public class CoverArtEditTests(ParityHost host) : IClassFixture<ParityHost>
{
    private async Task<JsonNode> Send(string id, byte[]? bytes = null, string? url = null, string user = "admin", string operation = "setCoverArt")
    {
        using var client = host.CreateClient();
        using var form = new MultipartFormDataContent();form.Add(new StringContent(id),"id");
        if(bytes is not null) form.Add(new ByteArrayContent(bytes),"file","cover.png");
        if(url is not null) form.Add(new StringContent(url),"url");
        using var response = await client.PostAsync(host.Url(operation,user),form);
        var text=await response.Content.ReadAsStringAsync();Assert.True(response.IsSuccessStatusCode,text);
        return JsonNode.Parse(text)!["subsonic-response"]!;
    }
    [DatabaseFact]
    public async Task Admin_can_replace_album_and_folder_art_without_writing_music_and_invalid_edits_preserve_it()
    {
        using var client = host.CreateClient();
        var id="al-"+host.PublicAlbum;
        Assert.Equal("failed",(await Send(id,CoverImageFixture.Png,user:"listener"))["status"]!.ToString());
        Assert.Equal("ok",(await Send(id,CoverImageFixture.Png))["status"]!.ToString());
        using var response=await client.GetAsync(host.Url("getCoverArt",extra:"&id="+host.PublicAlbum));
        Assert.Equal(HttpStatusCode.OK,response.StatusCode);Assert.Equal("image/jpeg",response.Content.Headers.ContentType!.MediaType);
        var original=await response.Content.ReadAsByteArrayAsync();Assert.True(original.Length>2);
        Assert.Equal("failed",(await Send(id,"<html>not an image</html>"u8.ToArray()))["status"]!.ToString());
        Assert.Equal("failed",(await Send(id,CoverImageFixture.OtherPng,"https://example.com/ambiguous"))["status"]!.ToString());
        Assert.Equal("failed",(await Send(id))["status"]!.ToString());
        foreach(var url in new[]{"http://127.0.0.1/art.png","http://169.254.169.254/latest/meta-data/","http://[::1]/art.png"})
            Assert.Equal("failed",(await Send(id,url:url))["status"]!.ToString());
        using var preserved=await client.GetAsync(host.Url("getCoverArt",extra:"&id="+id));
        Assert.Equal<byte>(original,await preserved.Content.ReadAsByteArrayAsync());
        var directory=SubsonicEndpoints.DirectoryId(host.Folder,"Artist/Album");
        Assert.Equal("ok",(await Send(directory,CoverImageFixture.OtherPng,operation:"setCoverArt.view"))["status"]!.ToString());
        using var folder=await client.GetAsync(host.Url("getCoverArt",extra:"&id="+directory+"&size=160"));
        Assert.Equal(HttpStatusCode.OK,folder.StatusCode);
        Assert.False(File.Exists(Path.Combine(host.Root,"one","Artist","Album","cover.jpg")));
        var unknown=await Send(SubsonicEndpoints.DirectoryId(host.Folder,"../two"),CoverImageFixture.Png);Assert.Equal("failed",unknown["status"]!.ToString());
        // A saved override must still be inaccessible when the target is outside the caller's folder grants.
        Assert.Equal("ok",(await Send("al-"+host.HiddenAlbum,CoverImageFixture.Png))["status"]!.ToString());
        using var hidden=await client.GetAsync(host.Url("getCoverArt",extra:"&id=al-"+host.HiddenAlbum));Assert.Equal(HttpStatusCode.NotFound,hidden.StatusCode);
        var data=Directory.GetFiles(Path.Combine(host.Root,"cover-art"));Assert.Equal(2,data.Length);Assert.All(data,p=>Assert.EndsWith(".jpg",p));
    }
}
