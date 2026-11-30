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
}
