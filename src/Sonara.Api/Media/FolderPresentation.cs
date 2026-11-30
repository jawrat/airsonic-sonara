using System.Text.RegularExpressions;

namespace Sonara.Api.Media;

/// <summary>Keep numbered disc containers under their album/show in the recent-folder catalog.</summary>
public static partial class FolderPresentation
{
    [GeneratedRegex(@"^(?:cd|disc|disk)[\s._-]*\d+(?:\s*(?:of|/)\s*\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiscName();

    public static string HomeDirectory(string relative)
    {
        // Only recognizable disc names collapse; years, months, and real show folders stay distinct.
        while (relative.LastIndexOf('/') is var slash && slash > 0 && DiscName().IsMatch(relative[(slash + 1)..]))
            relative = relative[..slash];
        return relative;
    }
}
