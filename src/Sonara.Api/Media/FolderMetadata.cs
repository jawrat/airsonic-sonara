namespace Sonara.Api.Media;

/// <summary>Fallbacks for missing tags, derived only from paths beneath a registered music root.</summary>
public static class FolderMetadata
{
    public static string? Known(string? value, string kind)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) || text.Equals("[Unknown " + kind + "]", StringComparison.OrdinalIgnoreCase)
            || text.Equals("Unknown " + kind, StringComparison.OrdinalIgnoreCase) ? null : text;
    }

    public static (string? Artist, string? Album, string? Relative) FromPath(string? root, string path)
    {
        if (string.IsNullOrWhiteSpace(root)) return (null,null,null);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is null) return (null,null,null);
        var relative = Path.GetRelativePath(Path.GetFullPath(root), directory).Replace('\\','/');
        if (relative == ".." || relative.StartsWith("../",StringComparison.Ordinal) || Path.IsPathRooted(relative)) return (null,null,null);
        if (relative == ".") return (null,null,"");
        var parts = relative.Split('/');
        return (parts[0],parts[^1],relative);
    }
}
