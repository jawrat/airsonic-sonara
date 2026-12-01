using System.Text.Json.Nodes;
using System.Xml.Linq;
using Sonara.Api.Subsonic;
using static Sonara.Api.Subsonic.SubsonicJson;

namespace Sonara.Tests;

public class SubsonicXmlTests
{
    private static readonly XNamespace Ns = "http://subsonic.org/restapi";

    [Fact]
    public void Scalars_become_attributes_and_objects_become_children()
    {
        var envelope = Obj(
            ("status", "ok"),
            ("openSubsonic", true),
            ("musicFolders", Obj(("musicFolder", Arr([Obj(("id", 1), ("name", "Music"))])))));

        var doc = XDocument.Parse(SubsonicXml.ToXml(envelope));

        Assert.Equal(Ns + "subsonic-response", doc.Root!.Name);
        Assert.Equal("ok", (string?)doc.Root.Attribute("status"));
        Assert.Equal("true", (string?)doc.Root.Attribute("openSubsonic"));

        var folder = doc.Root.Element(Ns + "musicFolders")!.Element(Ns + "musicFolder")!;
        Assert.Equal("1", (string?)folder.Attribute("id"));
        Assert.Equal("Music", (string?)folder.Attribute("name"));
    }

    [Fact]
    public void Arrays_repeat_the_element_per_item()
    {
        var envelope = Obj(("album", Arr([Obj(("id", "1")), Obj(("id", "2")), Obj(("id", "3"))])));

        var doc = XDocument.Parse(SubsonicXml.ToXml(envelope));

        Assert.Equal(3, doc.Root!.Elements(Ns + "album").Count());
    }

    [Fact]
    public void Null_values_are_skipped_by_Obj()
    {
        var o = Obj(("a", "x"), ("b", null));
        Assert.False(o.ContainsKey("b"));
    }

    [Fact]
    public void Illegal_xml_control_characters_are_stripped_but_emoji_survive()
    {
        Assert.Equal("ab", SubsonicXml.StripInvalidXmlChars("a\u0001b"));
        Assert.Equal("hi 🎵", SubsonicXml.StripInvalidXmlChars("hi 🎵"));
    }

    [Fact]
    public void Output_parses_even_when_tags_contain_control_characters()
    {
        var envelope = Obj(("title", "bad\u0000name"));
        var doc = XDocument.Parse(SubsonicXml.ToXml(envelope));
        Assert.Equal("badname", (string?)doc.Root!.Attribute("title"));
    }
    [Fact]
    public void Typed_dates_in_directory_children_serialize_as_XML_dates_matching_JSON()
    {
        var created = new DateTime(2026, 11, 23, 21, 28, 0, DateTimeKind.Utc);
        var offset = new DateTimeOffset(2026, 11, 23, 16, 28, 0, TimeSpan.FromHours(-5));
        var directory = Obj(("id", "dir-7-QQ"), ("child", Arr([
            Obj(("id", "dir-7-QQvQg"), ("title", "Show & friends 🎵"), ("isDir", true),
                ("created", JsonValue.Create(created)), ("changed", JsonValue.Create(offset)),
                ("songCount", 24), ("rating", JsonValue.Create(4.5m))) ])));
        var envelope = Obj(("directory", directory));
        var json = JsonNode.Parse(envelope.ToJsonString())!;
        var doc = XDocument.Parse(SubsonicXml.ToXml(envelope));
        var child = doc.Root!.Element(Ns + "directory")!.Element(Ns + "child")!;
        Assert.Equal(json["directory"]!["child"]![0]!["created"]!.GetValue<string>(), (string?)child.Attribute("created"));
        Assert.Equal(json["directory"]!["child"]![0]!["changed"]!.GetValue<string>(), (string?)child.Attribute("changed"));
        Assert.Equal("Show & friends 🎵", (string?)child.Attribute("title"));
        Assert.Equal("true", (string?)child.Attribute("isDir"));
        Assert.Equal("24", (string?)child.Attribute("songCount"));
        Assert.Equal("4.5", (string?)child.Attribute("rating"));
    }

    [Fact]
    public void Typed_string_scalars_and_array_values_match_parsed_JSON_values()
    {
        var id = Guid.Parse("d612c71e-8330-4a78-96d7-70fe41542178");
        var date = new DateTime(2026, 12, 1, 14, 8, 0, DateTimeKind.Utc);
        var envelope = new JsonObject { ["id"] = JsonValue.Create(id), ["empty"] = JsonValue.Create((string?)null),
            ["created"] = new JsonArray(JsonValue.Create(date)), ["title"] = "bad\u0001name & 🎵" };
        var typed = SubsonicXml.ToXml(envelope);
        var parsed = SubsonicXml.ToXml(JsonNode.Parse(envelope.ToJsonString())!.AsObject());
        Assert.Equal(parsed, typed);
        var doc = XDocument.Parse(typed);
        Assert.Equal(id.ToString(), (string?)doc.Root!.Attribute("id"));
        Assert.Equal("badname & 🎵", (string?)doc.Root.Attribute("title"));
        Assert.Equal("2026-12-01T14:08:00Z", doc.Root.Element(Ns + "created")!.Value);
    }

}
