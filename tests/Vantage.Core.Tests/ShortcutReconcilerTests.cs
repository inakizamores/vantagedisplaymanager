using System.IO;
using Vantage.App.Services;
using Vantage.Core.Models;
using Vantage.Core.Services;
using Xunit;

namespace Vantage.Core.Tests;

/// <summary>
/// Runs over real .lnk files in a temp folder. The reconciler edits files the user made and
/// pinned, so the cases that matter are as much about what it must leave alone as what it fixes.
/// Every profile here carries an icon of its own, which keeps these clear of the signed-in
/// user's real icon folder.
/// </summary>
public sealed class ShortcutReconcilerTests : IDisposable
{
    private static readonly string Exe = Environment.ProcessPath!;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vantage-tests-" + Guid.NewGuid());
    private readonly ProfileStore _store;
    private readonly string _presetIcon;
    private readonly string _lnk;

    public ShortcutReconcilerTests()
    {
        Directory.CreateDirectory(_dir);
        _store = new ProfileStore(Path.Combine(_dir, "profiles.json"));
        _presetIcon = IconFile("preset.ico");
        _lnk = Path.Combine(_dir, "Wide.lnk");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string IconFile(string name)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, [0, 0, 1, 0, 0, 0]);
        return path;
    }

    private VantageProfile Preset(string? icon, string shortcutIcon)
    {
        var profile = new VantageProfile
        {
            Id = Guid.NewGuid(),
            Name = "Wide",
            IconPath = icon,
            ShortcutPaths = [_lnk],
            Displays = [],
            Replay = new ReplayPayload { Paths = [], Modes = [], AdapterPaths = [] },
        };
        _store.Upsert(profile);
        ShortcutService.CreateAt(_lnk, $"--apply {profile.Id}", "Switch", shortcutIcon);
        return profile;
    }

    private static void AssertPath(string expected, string? actual) =>
        Assert.Equal(expected, actual, ignoreCase: true);

    [Fact]
    public void Reconcile_IconResetToTheApps_PutsThePresetsBack()
    {
        Preset(_presetIcon, shortcutIcon: Exe); // what Velopack leaves behind

        ShortcutReconciler.Reconcile(_store);

        AssertPath(_presetIcon, ShortcutService.IconOf(_lnk));
        AssertPath(Exe, ShortcutService.TargetOf(_lnk));
    }

    [Fact]
    public void Restore_IconResetToTheApps_PutsThePresetsBack_ThenReportsIntact()
    {
        Preset(_presetIcon, shortcutIcon: Exe);

        Assert.Equal(new ShortcutRestoreResult(0, 1, 0), ShortcutReconciler.Restore(_store));
        AssertPath(_presetIcon, ShortcutService.IconOf(_lnk));
        Assert.Equal(new ShortcutRestoreResult(0, 0, 1), ShortcutReconciler.Restore(_store));
    }

    [Fact]
    public void Reconcile_DeadIcon_IsReplaced()
    {
        Preset(_presetIcon, shortcutIcon: Path.Combine(_dir, "gone.ico"));

        ShortcutReconciler.Reconcile(_store);

        AssertPath(_presetIcon, ShortcutService.IconOf(_lnk));
    }

    [Fact]
    public void IconPickedInExplorer_IsLeftAlone()
    {
        var theirs = IconFile("theirs.ico");
        Preset(_presetIcon, shortcutIcon: theirs);

        ShortcutReconciler.Reconcile(_store);

        AssertPath(theirs, ShortcutService.IconOf(_lnk));
        Assert.Equal(new ShortcutRestoreResult(0, 0, 1), ShortcutReconciler.Restore(_store));
    }

    [Fact]
    public void ProfileThatChoseTheAppsIcon_IsNotRepairedForever()
    {
        Preset(Exe, shortcutIcon: Exe);

        Assert.Equal(new ShortcutRestoreResult(0, 0, 1), ShortcutReconciler.Restore(_store));
        AssertPath(Exe, ShortcutService.IconOf(_lnk));
    }

    [Fact]
    public void Reconcile_NothingToPutBack_KeepsTheAppsIcon()
    {
        // No icon of its own and none on disk: the background pass may not render one.
        Preset(icon: null, shortcutIcon: Exe);
        var before = File.ReadAllBytes(_lnk);

        ShortcutReconciler.Reconcile(_store);

        Assert.Equal(before, File.ReadAllBytes(_lnk));
    }

    // --- The launch-time pass runs on a background thread while the window is already usable,
    // so whatever the user does during it has to survive it.

    /// <summary>
    /// Runs Reconcile over enough damaged shortcuts to keep it busy, and calls
    /// <paramref name="meanwhile"/> once it is provably under way. One profile has also lost its
    /// shortcut, so the pass has something to write back at the end.
    /// </summary>
    private void DuringReconcile(Action meanwhile)
    {
        Preset(_presetIcon, shortcutIcon: Exe);
        for (var i = 0; i < 60; i++)
            AddProfile($"Filler {i}", Path.Combine(_dir, $"Filler {i}.lnk"), createFile: true);
        AddProfile("Lost", Path.Combine(_dir, "Lost.lnk"), createFile: false);

        // Watched by timestamp: opening the file to look inside could block the repair itself.
        File.SetLastWriteTimeUtc(_lnk, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var pass = Task.Run(() => ShortcutReconciler.Reconcile(_store));
        Assert.True(SpinWait.SpinUntil(
            () => File.GetLastWriteTimeUtc(_lnk).Year > 2020, TimeSpan.FromSeconds(30)));
        meanwhile();
        Assert.True(pass.Wait(TimeSpan.FromSeconds(60)));

        // It did do its own job, not just stay out of the way.
        Assert.Null(_store.Find("Lost")!.ShortcutPaths);
    }

    private VantageProfile AddProfile(string name, string? shortcut, bool createFile)
    {
        var profile = new VantageProfile
        {
            Id = Guid.NewGuid(),
            Name = name,
            IconPath = _presetIcon,
            ShortcutPaths = shortcut is null ? null : [shortcut],
            Displays = [],
            Replay = new ReplayPayload { Paths = [], Modes = [], AdapterPaths = [] },
        };
        if (shortcut is not null && createFile)
            ShortcutService.CreateAt(shortcut, "", "", Exe);
        _store.Upsert(profile);
        return profile;
    }

    [Fact]
    public void ProfileRestoredDuringReconcile_IsNotLost()
    {
        var archive = new ProfileArchive(_store);
        var parked = AddProfile("Parked", shortcut: null, createFile: false);
        archive.Archive(parked.Id, "Desk");

        // Restoring deletes the archive file, so a lost profile here is gone for good.
        DuringReconcile(() => archive.Restore(archive.Load()[0].Profiles[0]));

        Assert.NotNull(_store.Find(parked.Id.ToString()));
    }

    [Fact]
    public void ProfileArchivedDuringReconcile_DoesNotComeBack()
    {
        var archive = new ProfileArchive(_store);
        var leaving = AddProfile("Leaving", shortcut: null, createFile: false);

        DuringReconcile(() => archive.Archive(leaving.Id, "Desk"));

        Assert.Null(_store.Find(leaving.Id.ToString()));
        Assert.Equal(leaving.Id, Assert.Single(Assert.Single(archive.Load()).Profiles).Profile.Id);
    }

    [Fact]
    public void ProfileEditedDuringReconcile_KeepsTheEdit()
    {
        DuringReconcile(() =>
        {
            var edited = _store.Find("Lost")!;
            edited.Hotkey = "Ctrl+Alt+9";
            _store.Upsert(edited);
        });

        Assert.Equal("Ctrl+Alt+9", _store.Find("Lost")!.Hotkey);
    }

    [Fact]
    public void Reconcile_ForgetsOnlyTheShortcutThatIsGone()
    {
        var profile = AddProfile("Two", Path.Combine(_dir, "Two.lnk"), createFile: true);
        profile.ShortcutPaths!.Add(Path.Combine(_dir, "Deleted.lnk"));
        _store.Upsert(profile);

        ShortcutReconciler.Reconcile(_store);

        AssertPath(Path.Combine(_dir, "Two.lnk"), Assert.Single(_store.Find("Two")!.ShortcutPaths!));
    }

    [Fact]
    public void Reconcile_NothingForgotten_DoesNotRewriteTheStore()
    {
        Preset(_presetIcon, shortcutIcon: Exe); // repaired on disk, nothing to record
        var before = File.ReadAllBytes(_store.FilePath);

        ShortcutReconciler.Reconcile(_store);

        AssertPath(_presetIcon, ShortcutService.IconOf(_lnk));
        Assert.Equal(before, File.ReadAllBytes(_store.FilePath));
    }
}
