using System.IO;
using Vantage.Core.Models;
using Vantage.Core.Services;
using Xunit;

namespace Vantage.Core.Tests;

/// <summary>
/// Archiving moves the user's only copy of a profile between files, so what matters most here
/// is that nothing is ever lost, and that restoring never takes anything from an active profile.
/// </summary>
public sealed class ProfileArchiveTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vantage-tests-" + Guid.NewGuid());
    private readonly ProfileStore _store;
    private readonly ProfileArchive _archive;

    public ProfileArchiveTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new ProfileStore(Path.Combine(_dir, "profiles.json"));
        _archive = new ProfileArchive(_store);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private VantageProfile Saved(string name, string? hotkey = null, params string[] shortcuts)
    {
        var profile = new VantageProfile
        {
            Id = Guid.NewGuid(),
            Name = name,
            Hotkey = hotkey,
            ShortcutPaths = shortcuts.Length > 0 ? [.. shortcuts] : null,
            Displays =
            [
                new ProfileDisplay
                {
                    Identity = new MonitorIdentity { StableId = "SAM_1", DeviceInstanceId = @"DISPLAY\SAM\1", FriendlyName = "Odyssey" },
                    Primary = true, Width = 5120, Height = 1440, RefreshMillihertz = 240000, HdrEnabled = true, ColorDepthBpc = 10,
                },
                new ProfileDisplay
                {
                    Identity = new MonitorIdentity { StableId = "ONK_0", DeviceInstanceId = @"DISPLAY\ONK\1", FriendlyName = "AV Receiver" },
                    PositionX = 5120, Width = 1920, Height = 1080, RefreshMillihertz = 120000,
                },
            ],
            Replay = new ReplayPayload { Paths = [], Modes = [], AdapterPaths = new() { ["F45C"] = "pci" } },
        };
        _store.Upsert(profile);
        return profile;
    }

    [Fact]
    public void RoundTrip_PreservesEverything()
    {
        var profile = Saved("Wide HDR", "Ctrl+Alt+1", @"C:\start\Wide HDR.lnk");

        _archive.Archive(profile.Id, "G9 + Receiver");

        Assert.Empty(_store.Load().Profiles);
        var folder = Assert.Single(_archive.Load());
        Assert.Equal("G9 + Receiver", folder.Name);
        Assert.True(File.Exists(Path.Combine(_dir, "Archive", "G9 + Receiver", "Wide HDR.json")));

        var result = _archive.Restore(Assert.Single(folder.Profiles));

        Assert.False(result.Renamed);
        Assert.False(result.HotkeyDropped);
        var back = Assert.Single(_store.Load().Profiles);
        Assert.Equal(profile.Id, back.Id);
        Assert.Equal("Ctrl+Alt+1", back.Hotkey);
        Assert.Equal(profile.ShortcutPaths, back.ShortcutPaths);
        Assert.Equal(profile.Displays, back.Displays);
        Assert.Equal(profile.Replay.AdapterPaths, back.Replay.AdapterPaths);
        Assert.Empty(_archive.Load());
        Assert.False(Directory.Exists(folder.Path)); // the emptied folder goes too
    }

    [Fact]
    public void Archive_LeavesOtherProfilesActive_AndUnknownIdAlone()
    {
        var a = Saved("A");
        var b = Saved("B");

        Assert.NotNull(_archive.Archive(a.Id, "Old desk"));
        Assert.Null(_archive.Archive(Guid.NewGuid(), "Old desk"));

        Assert.Equal(b.Id, Assert.Single(_store.Load().Profiles).Id);
        Assert.Single(Assert.Single(_archive.Load()).Profiles);
    }

    [Fact]
    public void Archive_SameNameTwice_KeepsBothFiles()
    {
        _archive.Archive(Saved("Wide").Id, "Desk");
        _archive.Archive(Saved("Wide").Id, "Desk");

        Assert.Equal(2, Assert.Single(_archive.Load()).Profiles.Count);
    }

    [Fact]
    public void Archive_InvalidFolder_ChangesNothing()
    {
        var profile = Saved("Wide");

        Assert.Throws<ArgumentException>(() => _archive.Archive(profile.Id, ".."));

        Assert.Single(_store.Load().Profiles);
        Assert.False(Directory.Exists(_archive.Root));
    }

    [Fact]
    public void Restore_NeverTakesFromAnActiveProfile()
    {
        var old = Saved("Wide", "Ctrl+Alt+1", @"C:\start\Wide.lnk", @"C:\desktop\Wide.lnk");
        _archive.Archive(old.Id, "Desk");
        var current = Saved("wide", "ctrl+alt+1", @"c:\START\wide.lnk");

        var result = _archive.Restore(_archive.Load()[0].Profiles[0]);

        Assert.True(result.Renamed);
        Assert.True(result.HotkeyDropped);
        var profiles = _store.Load().Profiles;
        Assert.Equal(2, profiles.Count);
        var kept = profiles.Single(p => p.Id == current.Id);
        Assert.Equal("wide", kept.Name);
        Assert.Equal("ctrl+alt+1", kept.Hotkey);
        var restored = profiles.Single(p => p.Id == old.Id);
        Assert.Equal("Wide (2)", restored.Name);
        Assert.Null(restored.Hotkey);
        Assert.Equal(@"C:\desktop\Wide.lnk", Assert.Single(restored.ShortcutPaths!));
    }

    [Fact]
    public void Restore_IdStillActive_GetsItsOwnId()
    {
        // What an interruption between "write archive file" and "remove from store" leaves.
        var profile = Saved("Wide");
        _archive.Add(profile, "Desk");

        _archive.Restore(_archive.Load()[0].Profiles[0]);

        var profiles = _store.Load().Profiles;
        Assert.Equal(2, profiles.Count);
        Assert.Equal(2, profiles.Select(p => p.Id).Distinct().Count());
    }

    [Fact]
    public void Restore_FileGone_Throws_AndChangesNothing()
    {
        _archive.Archive(Saved("Wide").Id, "Desk");
        var archived = _archive.Load()[0].Profiles[0];
        File.Delete(archived.FilePath);

        Assert.Throws<InvalidOperationException>(() => _archive.Restore(archived));
        Assert.Empty(_store.Load().Profiles);
    }

    [Fact]
    public void Load_SkipsUnreadableFiles_WithoutDeletingThem()
    {
        _archive.Archive(Saved("Good").Id, "Desk");
        var dir = Path.Combine(_archive.Root, "Desk");
        var bad = Path.Combine(dir, "Bad.json");
        var newer = Path.Combine(dir, "Newer.json");
        var hollow = Path.Combine(dir, "Hollow.json");
        File.WriteAllText(Path.Combine(dir, "Null.json"), "null");
        File.WriteAllText(hollow, $"{{\"profile\":{{\"id\":\"{Guid.NewGuid()}\",\"name\":\"x\",\"displays\":null,\"replay\":null}}}}");
        File.WriteAllText(bad, "{ nope");
        File.WriteAllText(newer, File.ReadAllText(Path.Combine(dir, "Good.json"))
            .Replace("\"schemaVersion\": 1", "\"schemaVersion\": 99"));

        var folder = Assert.Single(_archive.Load());

        Assert.Equal("Good", Assert.Single(folder.Profiles).Profile.Name);
        _archive.Restore(folder.Profiles[0]);
        Assert.True(File.Exists(bad));
        Assert.True(File.Exists(newer));
        Assert.True(File.Exists(hollow));
    }

    [Theory]
    [InlineData("Desk", "Desk")]
    [InlineData("  Desk.  ", "Desk")]
    [InlineData(@"..\..\evil", "..-..-evil")]
    [InlineData("a/b:c", "a-b-c")]
    [InlineData("..", null)]
    [InlineData("   ", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("nul", null)]
    [InlineData("COM1.txt", null)]
    public void NormalizeFolderName_YieldsOneSafeSegment(string? input, string? expected) =>
        Assert.Equal(expected, ProfileArchive.NormalizeFolderName(input));

    [Fact]
    public void SuggestFolderName_ListsDistinctDisplays_PrimaryFirst() =>
        Assert.Equal("Odyssey + AV Receiver", ProfileArchive.SuggestFolderName([Saved("A"), Saved("B")]));
}
