using System.Text.RegularExpressions;

namespace Vantage.Core.Services;

/// <summary>One release in the short "What's new" list: its version, date and one line per change.</summary>
public sealed record ReleaseDigest(string Version, string Date, IReadOnlyList<string> Changes, int MoreCount = 0)
{
    /// <summary>"And 5 more" when changes were left out, otherwise empty.</summary>
    public string MoreText => MoreCount > 0 ? $"And {MoreCount} more" : "";

    public bool HasMore => MoreCount > 0;
}

/// <summary>
/// Boils CHANGELOG.md down to what fits in Settings: the newest releases, each change cut to its
/// bold lead (or its first sentence when it has none). The full text stays on the releases page.
/// </summary>
public static partial class ChangelogDigest
{
    public static IReadOnlyList<ReleaseDigest> Parse(string markdown, int releases, int changesPerRelease = int.MaxValue)
    {
        var result = new List<ReleaseDigest>();
        string? version = null, date = null;
        var changes = new List<string>();
        string? bullet = null;

        void EndBullet()
        {
            if (bullet is not null)
                changes.Add(Headline(bullet));
            bullet = null;
        }

        void EndRelease()
        {
            EndBullet();
            if (version is not null && changes.Count > 0)
                result.Add(new ReleaseDigest(version, date ?? "", changes.Take(changesPerRelease).ToArray(),
                    Math.Max(0, changes.Count - changesPerRelease)));
            version = null;
            changes.Clear();
        }

        foreach (var raw in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var heading = ReleaseHeading().Match(raw);
            if (heading.Success)
            {
                EndRelease();
                if (result.Count == releases)
                    break;
                version = heading.Groups["v"].Value;
                date = heading.Groups["d"].Value;
                // Work not yet released isn't news for the copy that's running.
                if (version.Equals("Unreleased", StringComparison.OrdinalIgnoreCase))
                    version = null;
                continue;
            }
            if (version is null)
                continue;
            if (raw.StartsWith("- "))
            {
                EndBullet();
                bullet = raw[2..].Trim();
            }
            else if (bullet is not null && raw.StartsWith("  ") && raw.Trim().Length > 0)
                bullet += " " + raw.Trim();
            else
                EndBullet();
        }
        if (result.Count < releases)
            EndRelease();
        return result;
    }

    private static string Headline(string bullet)
    {
        var bold = LeadingBold().Match(bullet);
        var text = bold.Success ? bold.Groups["t"].Value : FirstSentence(bullet);
        text = text.Replace("**", "").Replace("`", "").Trim();
        return text.EndsWith('.') ? text[..^1] : text;
    }

    private static string FirstSentence(string text)
    {
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        return end < 0 ? text : text[..(end + 1)];
    }

    [GeneratedRegex(@"^## \[(?<v>[^\]]+)\](?:\s*-\s*(?<d>\S+))?")]
    private static partial Regex ReleaseHeading();

    [GeneratedRegex(@"^\*\*(?<t>.+?)\*\*")]
    private static partial Regex LeadingBold();
}
