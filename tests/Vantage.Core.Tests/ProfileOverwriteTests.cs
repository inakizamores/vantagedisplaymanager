using System.IO;
using System.Reflection;
using Vantage.Core.Models;
using Vantage.Core.Services;
using Xunit;

namespace Vantage.Core.Tests;

/// <summary>
/// Replacing a profile's arrangement must not cost the user anything they attached to it. These
/// compare every property by reflection, so one added to <see cref="VantageProfile"/> later is
/// covered without anyone remembering to list it here.
/// </summary>
public sealed class ProfileOverwriteTests : IDisposable
{
    private static readonly string[] Arrangement =
        [nameof(VantageProfile.Displays), nameof(VantageProfile.Replay), nameof(VantageProfile.UpdatedAt)];

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vantage-tests-" + Guid.NewGuid());
    private readonly ProfileStore _store;

    public ProfileOverwriteTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new ProfileStore(Path.Combine(_dir, "profiles.json"));
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static VantageProfile Built(string name, uint width) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Displays =
        [
            new ProfileDisplay
            {
                Identity = new MonitorIdentity { StableId = "SAM_1", DeviceInstanceId = "x" },
                Width = width, Height = 1440, RefreshMillihertz = 240000,
            },
        ],
        Replay = new ReplayPayload { Paths = [], Modes = [], AdapterPaths = new() { [$"{width}"] = "pci" } },
    };

    private VantageProfile Existing(string name = "Wide")
    {
        var profile = Built(name, 2560) with
        {
            CreatedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            Hotkey = "Ctrl+Alt+1",
            IconPath = @"C:\icons\wide.ico",
            ShortcutPaths = [@"C:\start\Wide.lnk", @"C:\desktop\Wide.lnk"],
        };
        _store.Upsert(profile);
        return profile;
    }

    private static void AssertOnlyArrangementChanged(VantageProfile before, VantageProfile after, VantageProfile built)
    {
        foreach (var property in typeof(VantageProfile).GetProperties(BindingFlags.Public | BindingFlags.Instance)
                     .Where(p => !Arrangement.Contains(p.Name)))
            Assert.Equal(property.GetValue(before), property.GetValue(after));

        Assert.Equal(built.Displays, after.Displays);
        Assert.Equal(built.Replay.AdapterPaths, after.Replay.AdapterPaths);
    }

    [Fact]
    public void SaveByName_TakenName_KeepsEverythingButTheArrangement()
    {
        var before = Existing();
        var built = Built("Wide", 5120);

        var (saved, replaced) = _store.SaveByName(built);

        Assert.True(replaced);
        Assert.Equal(before.Id, saved.Id);
        AssertOnlyArrangementChanged(before, Assert.Single(_store.Load().Profiles), built);
    }

    [Fact]
    public void SaveByName_MatchesIgnoringCase_AndTakesTheNewSpelling()
    {
        var before = Existing("wide");

        _store.SaveByName(Built("WIDE", 5120));

        var after = Assert.Single(_store.Load().Profiles);
        Assert.Equal(before.Id, after.Id);
        Assert.Equal("WIDE", after.Name);
        Assert.Equal(before.ShortcutPaths, after.ShortcutPaths);
    }

    [Fact]
    public void SaveByName_NewName_AddsAndLeavesOthersAlone()
    {
        var other = Existing();
        var built = Built("Cinema", 3840);

        var (saved, replaced) = _store.SaveByName(built);

        Assert.False(replaced);
        Assert.Equal(built.Id, saved.Id);
        Assert.Equal([other.Id, built.Id], _store.Load().Profiles.Select(p => p.Id));
    }

    [Fact]
    public void Overwrite_KeepsEverythingButTheArrangement()
    {
        var before = Existing();
        var built = Built("ignored", 5120);

        Assert.True(_store.Overwrite(before.Id, built));

        AssertOnlyArrangementChanged(before, Assert.Single(_store.Load().Profiles), built);
    }

    [Fact]
    public void Overwrite_UsesTheStoredProfile_NotAStaleCopy()
    {
        var stale = Existing();
        _store.Update(e => { e.Profiles[0].Hotkey = "Ctrl+Alt+9"; return true; });

        _store.Overwrite(stale.Id, Built("Wide", 5120));

        Assert.Equal("Ctrl+Alt+9", Assert.Single(_store.Load().Profiles).Hotkey);
    }

    [Fact]
    public void Overwrite_ProfileArchivedMeanwhile_DoesNotBringItBack()
    {
        var gone = Existing();
        new ProfileArchive(_store).Archive(gone.Id, "Desk");

        Assert.False(_store.Overwrite(gone.Id, Built("Wide", 5120)));
        Assert.Empty(_store.Load().Profiles);
    }

    [Fact]
    public void FreeName_NeverReturnsATakenName()
    {
        Assert.Equal("Profile 1", _store.FreeName());
        Existing("Profile 2");
        Existing("profile 3");

        // Two profiles, so the naive count+1 would be "Profile 3" and overwrite it.
        Assert.Equal("Profile 4", _store.FreeName());
    }

    [Fact]
    public void Update_ReturningFalse_WritesNothing()
    {
        Existing();
        var before = File.ReadAllBytes(_store.FilePath);

        Assert.False(_store.Update(e => { e.Profiles.Clear(); return false; }));

        Assert.Equal(before, File.ReadAllBytes(_store.FilePath));
    }
}
