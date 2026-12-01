using System.Net;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Sonara.Api.Subsonic;

namespace Sonara.Tests;

[Collection("PostgreSQL integration")]
public class XmlFolderBrowsingTests(ParityHost host) : IClassFixture<ParityHost>
{
    [DatabaseFact]
    public async Task XML_clients_can_follow_folder_indexes_into_dated_subfolders_and_tracks()
    {
        using var client = host.CreateClient();
        var ns = SubsonicXml.Ns;
        async Task<XElement> Xml(string operation, string extra = "", bool explicitXml = false)
        {
            // Omitted f is the Subsonic XML default used by clients such as play:Sub.
            var url = host.Url(operation, extra: extra).Replace("&f=json", explicitXml ? "&f=xml" : "");
            using var response = await client.GetAsync(url);
            var text = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.StartsWith("text/xml", response.Content.Headers.ContentType!.ToString());
            var root = XDocument.Parse(text).Root!;
            Assert.Equal("ok", (string?)root.Attribute("status"));
            return root;
        }
        var folders = await Xml("getMusicFolders.view");
        Assert.NotNull(folders.Element(ns+"musicFolders")!.Element(ns+"musicFolder"));
        var indexes = await Xml("getIndexes.view");
        var artist = indexes.Element(ns+"indexes")!.Elements(ns+"index").SelectMany(i=>i.Elements(ns+"artist")).First();
        var topId = artist.Attribute("id")!.Value;
        var top = await Xml("getMusicDirectory.view", "&id="+Uri.EscapeDataString(topId));
        var child = top.Element(ns+"directory")!.Elements(ns+"child").First(c=>(string?)c.Attribute("isDir")=="true");
        Assert.NotNull(child.Attribute("created"));
        var childId = child.Attribute("id")!.Value;
        var tracks = await Xml("getMusicDirectory", "&id="+Uri.EscapeDataString(childId), explicitXml:true);
        Assert.Contains(tracks.Element(ns+"directory")!.Elements(ns+"child"), c=>(string?)c.Attribute("id")==host.PublicTrack.ToString());
        foreach(var operation in new[]{"getMusicDirectory","getMusicDirectory.view","getFolderList","getFolderList.view"})
        {
            var extra = operation.StartsWith("getMusicDirectory") ? "&id="+Uri.EscapeDataString(topId) : "";
            var xml = await Xml(operation,extra,explicitXml:true);
            var dated = xml.Element(ns+"directory")!.Elements(ns+"child").First(c=>c.Attribute("created") is not null);
            var json = await host.Call(operation,extra:extra);
            var same = json["directory"]!["child"]!.AsArray().First(c=>c!["id"]!.ToString()==dated.Attribute("id")!.Value)!;
            Assert.Equal(same["created"]!.GetValue<string>(),dated.Attribute("created")!.Value);
        }
        // Denied roots remain empty rather than exposing metadata in the XML extension.
        var hidden = await Xml("getFolderList", "&musicFolderId="+host.HiddenFolder);
        Assert.Empty(hidden.Element(ns+"directory")!.Elements(ns+"child"));
    }
}
