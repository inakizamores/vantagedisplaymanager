using System.IO;
using Vantage.Core.Services;
using Xunit;

namespace Vantage.Core.Tests;

public class ChangelogDigestTests
{
    private const string Sample = """
        # Changelog

        Intro text.

        ## [Unreleased]

        ### Added
        - **Not out yet.** Should not show.

        ## [2.1.0] - 2027-01-05

        ### Added
        - **Bold lead wins.** Then a longer explanation
          that runs onto a second line.
        - No bold here. Only the first sentence shows.
        - Uses `code` and **bold** in the middle
          of a wrapped line

        ### Fixed
        - **One.**
        - **Two.**

        ## [2.0.0] - 2026-12-01

        - **Only change.**

        ## [1.0.0] - 2026-01-01

        - **Old.**
        """;

    [Fact]
    public void Takes_bold_leads_and_first_sentences()
    {
        var releases = ChangelogDigest.Parse(Sample, releases: 2);

        Assert.Equal(["2.1.0", "2.0.0"], releases.Select(r => r.Version));
        Assert.Equal("2027-01-05", releases[0].Date);
        Assert.Equal(
            ["Bold lead wins", "No bold here", "Uses code and bold in the middle of a wrapped line", "One", "Two"],
            releases[0].Changes);
        Assert.Equal(["Only change"], releases[1].Changes);
    }

    [Fact]
    public void Skips_unreleased_work()
    {
        var releases = ChangelogDigest.Parse(Sample, releases: 10);
        Assert.DoesNotContain(releases, r => r.Version == "Unreleased");
        Assert.Equal(3, releases.Count);
    }

    [Fact]
    public void Caps_changes_and_counts_the_rest()
    {
        var release = ChangelogDigest.Parse(Sample, releases: 1, changesPerRelease: 2)[0];

        Assert.Equal(2, release.Changes.Count);
        Assert.Equal(3, release.MoreCount);
        Assert.True(release.HasMore);
        Assert.Equal("And 3 more", release.MoreText);
    }

    [Fact]
    public void Empty_or_odd_input_gives_nothing()
    {
        Assert.Empty(ChangelogDigest.Parse("", releases: 3));
        Assert.Empty(ChangelogDigest.Parse("# Changelog\n\nNothing yet.", releases: 3));
    }

    [Fact]
    public void Real_changelog_reads_cleanly()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CHANGELOG.md")))
            dir = dir.Parent;
        Assert.NotNull(dir);

        var releases = ChangelogDigest.Parse(File.ReadAllText(Path.Combine(dir!.FullName, "CHANGELOG.md")), releases: 3, changesPerRelease: 4);

        Assert.Equal(3, releases.Count);
        foreach (var r in releases)
        {
            Assert.Matches(@"^\d+\.\d+\.\d+$", r.Version);
            Assert.InRange(r.Changes.Count, 1, 4);
            Assert.All(r.Changes, c =>
            {
                Assert.False(string.IsNullOrWhiteSpace(c));
                Assert.DoesNotContain("**", c);
                Assert.DoesNotContain("`", c);
                Assert.DoesNotContain("\u2014", c);
                Assert.DoesNotContain("\u2013", c);
            });
        }
    }
}
