using System.Text.Json;
using System.Text.Json.Serialization;
using Vantage.Core.Models;
using Vantage.Core.Services;

namespace Vantage.Cli;

/// <summary>
/// Headless CLI twin of the Vantage GUI (BLUEPRINT P10).
/// Exit codes: 0 success, 1 usage error, 2 not found, 3 apply failed/unverified.
/// </summary>
internal static class Program
{
    private static readonly JsonSerializerOptions JsonOut = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static async Task<int> Main(string[] args)
    {
        var json = args.Contains("--json");
        args = args.Where(a => a != "--json").ToArray();

        if (args.Length == 0)
            return Usage();

        var displayService = new DisplayService();
        var store = new ProfileStore();

        try
        {
            switch (args[0].ToLowerInvariant())
            {
                case "list":
                    return List(displayService, json);
                case "profiles":
                    return Profiles(displayService, store, json);
                case "capture":
                    return Capture(displayService, store, args.Skip(1).ToArray());
                case "apply":
                    return await Apply(displayService, store, args.Skip(1).ToArray());
                case "active":
                    return Active(displayService, store, json);
                case "delete":
                    return Delete(store, args.Skip(1).ToArray());
                case "archive":
                    return Archive(store, args.Skip(1).ToArray());
                case "archived":
                    return Archived(store, json);
                case "restore":
                    return Restore(store, args.Skip(1).ToArray());
                case "hdr":
                    return await Hdr(displayService, args.Skip(1).ToArray());
                case "modes":
                    return Modes(displayService, args.Skip(1).ToArray());
                case "brightness":
                    return await Brightness(displayService, args.Skip(1).ToArray(), json);
                case "input":
                    return await Input(displayService, args.Skip(1).ToArray());
                case "snapshot":
                    // Full SystemSnapshot dump — used to record test fixtures and for diagnostics.
                    Console.WriteLine(JsonSerializer.Serialize(displayService.Capture(includeInactive: true), JsonOut));
                    return 0;
                case "variant":
                    return Variant(displayService, store, args.Skip(1).ToArray());
                default:
                    return Usage();
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 3;
        }
    }

    private static int Usage()
    {
        Console.WriteLine("""
            Vantage Display Manager CLI

            usage:
              vantagectl list [--json]              Show connected displays and their state
              vantagectl profiles [--json]          Show saved profiles and whether each is active
              vantagectl capture <name>             Save the current configuration as a profile
              vantagectl apply <name-or-id>         Apply a saved profile (verified)
              vantagectl active [--json]            Show which profile matches the current state
              vantagectl delete <name-or-id>        Delete a profile
              vantagectl archive <name-or-id>|--all --to <folder>
                                                    Move profiles into an archive folder
              vantagectl archived [--json]          Show archive folders and what is in them
              vantagectl restore <folder>[/<name>]  Bring back a whole folder, or one profile
              vantagectl hdr <on|off> [display#]    Toggle HDR (all HDR-capable displays, or one)
              vantagectl modes [display#]           List supported resolutions/refresh rates
              vantagectl brightness [display#|all] [0-100]
                                                    Show brightness, or set it on one display or all.
                                                    DDC/CI for monitors; SDR content level in HDR
              vantagectl input <display#> [input]   Show a monitor's input, or switch it over DDC/CI
                                                    (hdmi1, hdmi2, dp1, dp2, usbc, or a value like 0x11)
              vantagectl variant <name> --display <n> [--res WxH] [--hz N] [--hdr on|off]
                                                    Create a profile from the current setup with
                                                    a different mode/HDR on one display
              vantagectl snapshot                   Full display-state dump (diagnostics/fixtures)
            """);
        return 1;
    }

    private static int List(DisplayService displayService, bool json)
    {
        var snapshot = displayService.Capture(includeInactive: true);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(snapshot.Displays, JsonOut));
            return 0;
        }

        Console.WriteLine($"{snapshot.Displays.Count} active display(s):");
        Console.WriteLine();
        var i = 0;
        foreach (var d in snapshot.Displays)
        {
            Console.WriteLine($"  [{i++}] {d.Identity.FriendlyName ?? "(unnamed)"}  {(d.IsPrimary ? "· PRIMARY" : "")}");
            Console.WriteLine($"      Identity     {d.Identity.StableId}");
            Console.WriteLine($"      Mode         {d.Width}x{d.Height} @ {d.RefreshHz:0.###} Hz, {d.Rotation}, pos ({d.PositionX},{d.PositionY})");
            Console.WriteLine($"      Connection   {d.OutputTechnology} via {d.GdiDeviceName}");
            var hdrDesc = d.Hdr.Supported
                ? $"{(d.Hdr.Enabled ? "ON" : "off")} (mode {d.Hdr.ActiveColorMode ?? "n/a"}, {d.Hdr.BitsPerColorChannel}-bit {d.Hdr.ColorEncoding}{(d.Hdr.SdrWhiteLevelNits is { } n ? $", SDR white {n:0} nits" : "")})"
                : "not supported";
            Console.WriteLine($"      HDR          {hdrDesc}");
            if (d.OutputBpc is { } bpc)
                Console.WriteLine($"      Output       {bpc} bpc (GPU)");
            if (d.Dpi is { } dpi)
                Console.WriteLine($"      Scale        {dpi.CurrentPercent}% (recommended {dpi.RecommendedPercent}%)");
            if (d.PhysicalWidthMm > 0)
                Console.WriteLine($"      Physical     {d.PhysicalWidthMm}x{d.PhysicalHeightMm} mm");
            Console.WriteLine();
        }

        if (snapshot.Inactive.Count > 0)
        {
            Console.WriteLine($"{snapshot.Inactive.Count} connected but switched off (a profile that needs one switches it on):");
            Console.WriteLine();
            foreach (var d in snapshot.Inactive)
            {
                Console.WriteLine($"  [off] {d.Identity.FriendlyName ?? "(unnamed)"}{(d.AudioOnly ? "  · audio-only receiver" : "")}");
                Console.WriteLine($"      Identity     {d.Identity.StableId}");
                Console.WriteLine($"      Connection   {d.OutputTechnology}");
                Console.WriteLine();
            }
        }
        return 0;
    }

    private static int Profiles(DisplayService displayService, ProfileStore store, bool json)
    {
        var envelope = store.Load();
        var snapshot = displayService.Capture(includeInactive: true);
        if (json)
        {
            var rows = envelope.Profiles.Select(p =>
            {
                var m = ProfileMatcher.Match(p, snapshot);
                return new
                {
                    p.Id, p.Name, active = m.IsActive, possible = m.IsPossible, displays = p.Displays.Count,
                    switchesOn = m.SwitchedOff.Select(i => i.FriendlyName ?? i.StableId).ToList(),
                    missing = m.Missing.Select(i => i.FriendlyName ?? i.StableId).ToList(),
                };
            });
            Console.WriteLine(JsonSerializer.Serialize(rows, JsonOut));
            return 0;
        }

        if (envelope.Profiles.Count == 0)
        {
            Console.WriteLine("No profiles saved. Use: vantagectl capture <name>");
            return 0;
        }

        foreach (var p in envelope.Profiles)
        {
            var m = ProfileMatcher.Match(p, snapshot);
            var status = m.IsActive ? "ACTIVE" : m.IsPossible ? "available" : "displays missing";
            Console.WriteLine($"  {p.Name,-30} {status,-18} {p.Displays.Count} display(s)  {p.Id}");
            if (!m.IsActive && m.IsPossible && m.SwitchedOff.Any())
                Console.WriteLine($"      switches on: {string.Join(", ", m.SwitchedOff.Select(i => i.FriendlyName ?? i.StableId))}");
            if (!m.IsPossible)
                Console.WriteLine($"      not connected: {string.Join(", ", m.Missing.Select(i => i.FriendlyName ?? i.StableId))}");
        }
        return 0;
    }

    private static int Capture(DisplayService displayService, ProfileStore store, string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: vantagectl capture <name>");
            return 1;
        }

        var name = string.Join(' ', args);
        var snapshot = displayService.Capture();
        var (profile, replaced) = store.SaveByName(ProfileStore.FromSnapshot(snapshot, name));
        if (replaced)
            Console.WriteLine($"Updated existing profile '{name}'.");
        Console.WriteLine($"Saved profile '{name}' with {profile.Displays.Count} display(s) -> {store.FilePath}");
        return 0;
    }

    private static async Task<int> Apply(DisplayService displayService, ProfileStore store, string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: vantagectl apply <name-or-id>");
            return 1;
        }

        var profile = store.Find(string.Join(' ', args));
        if (profile is null)
        {
            Console.Error.WriteLine("Profile not found.");
            return 2;
        }

        var engine = new ApplyEngine(displayService, MonitorControls.Shared);
        // Stamp each step so the time actually goes somewhere visible: most of an apply is the
        // display re-training, and this shows which step is doing the waiting.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var progress = new Progress<ApplyProgress>(p =>
            Console.WriteLine($"  [{clock.ElapsedMilliseconds,6} ms] {p.Step}: {p.Message}"));
        var report = await engine.ApplyAsync(profile, progress);

        if (report.Succeeded)
        {
            Console.WriteLine($"Profile '{profile.Name}' applied and verified in {clock.ElapsedMilliseconds} ms.");
            return 0;
        }

        Console.Error.WriteLine($"Apply finished with problems: {report.FailureReason}");
        if (report.FinalMatch is { } match)
        {
            foreach (var d in match.Displays.Where(d => d.Kind == DisplayMatchKind.Mismatch))
                foreach (var diff in d.Diffs)
                    Console.Error.WriteLine($"    {d.ProfileIdentity.FriendlyName}: {diff.Field} expected {diff.Expected}, got {diff.Actual}");
        }
        return 3;
    }

    private static int Active(DisplayService displayService, ProfileStore store, bool json)
    {
        var snapshot = displayService.Capture();
        var envelope = store.Load();
        var active = envelope.Profiles.FirstOrDefault(p => ProfileMatcher.Match(p, snapshot).IsActive);
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { active = active?.Name, id = active?.Id }, JsonOut));
            return 0;
        }
        Console.WriteLine(active is null ? "No saved profile matches the current configuration." : $"Active profile: {active.Name}");
        return active is null ? 2 : 0;
    }

    private static int Delete(ProfileStore store, string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("usage: vantagectl delete <name-or-id>");
            return 1;
        }
        var profile = store.Find(string.Join(' ', args));
        if (profile is null)
        {
            Console.Error.WriteLine("Profile not found.");
            return 2;
        }
        store.Delete(profile.Id);
        Console.WriteLine($"Deleted '{profile.Name}'.");
        return 0;
    }

    private static int Archive(ProfileStore store, string[] args)
    {
        var to = Array.IndexOf(args, "--to");
        var folder = to >= 0 ? string.Join(' ', args[(to + 1)..]) : "";
        var what = to >= 0 ? string.Join(' ', args[..to]) : "";
        if (what.Length == 0 || folder.Length == 0)
        {
            Console.Error.WriteLine("usage: vantagectl archive <name-or-id>|--all --to <folder>");
            return 1;
        }
        if (ProfileArchive.NormalizeFolderName(folder) is null)
        {
            Console.Error.WriteLine($"'{folder}' can't be used as a folder name.");
            return 1;
        }

        var profiles = what == "--all" ? store.Load().Profiles : store.Find(what) is { } one ? [one] : [];
        if (profiles.Count == 0)
        {
            Console.Error.WriteLine("Profile not found.");
            return 2;
        }

        var archive = new ProfileArchive(store);
        foreach (var profile in profiles)
        {
            if (archive.Archive(profile.Id, folder) is { } archived)
                Console.WriteLine($"Archived '{profile.Name}' -> {archived.FilePath}");
        }
        return 0;
    }

    private static int Archived(ProfileStore store, bool json)
    {
        var folders = new ProfileArchive(store).Load();
        if (json)
        {
            var rows = folders.Select(f => new
            {
                folder = f.Name,
                profiles = f.Profiles.Select(p => new
                {
                    p.Profile.Id,
                    p.Profile.Name,
                    p.ArchivedAt,
                    displays = p.Profile.Displays.Count,
                }),
            });
            Console.WriteLine(JsonSerializer.Serialize(rows, JsonOut));
            return 0;
        }

        if (folders.Count == 0)
            Console.WriteLine("The archive is empty.");
        foreach (var folder in folders)
        {
            Console.WriteLine($"{folder.Name}/");
            foreach (var p in folder.Profiles)
                Console.WriteLine($"  {p.Profile.Name,-30} {p.Profile.Displays.Count} display(s)  archived {p.ArchivedAt:yyyy-MM-dd}");
        }
        return 0;
    }

    private static int Restore(ProfileStore store, string[] args)
    {
        // A folder name can't contain a slash, so the first one always ends it.
        var parts = string.Join(' ', args).Split('/', 2, StringSplitOptions.TrimEntries);
        if (parts[0].Length == 0)
        {
            Console.Error.WriteLine("usage: vantagectl restore <folder>[/<name>]");
            return 1;
        }

        var archive = new ProfileArchive(store);
        var matches = archive.Load()
            .Where(f => string.Equals(f.Name, parts[0], StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => f.Profiles)
            .Where(p => parts.Length < 2 || parts[1].Length == 0
                || string.Equals(p.Profile.Name, parts[1], StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 0)
        {
            Console.Error.WriteLine("Nothing in the archive matches (see: vantagectl archived).");
            return 2;
        }

        foreach (var match in matches)
        {
            var result = archive.Restore(match);
            Console.WriteLine($"Restored '{match.Profile.Name}'"
                + (result.Renamed ? $" as '{result.Profile.Name}' (the name was taken)" : "")
                + (result.HotkeyDropped ? ", without its hotkey (another profile uses it)" : ""));
        }
        return 0;
    }

    private static int Modes(DisplayService displayService, string[] args)
    {
        var snapshot = displayService.Capture();
        int? index = args.Length > 0 && int.TryParse(args[0], out var i) ? i : null;

        for (var n = 0; n < snapshot.Displays.Count; n++)
        {
            if (index is not null && n != index)
                continue;
            var d = snapshot.Displays[n];
            Console.WriteLine($"[{n}] {d.Identity.FriendlyName} ({d.GdiDeviceName})");
            if (d.GdiDeviceName is not { Length: > 0 } gdiName)
                continue;
            foreach (var group in Vantage.Interop.Gdi.GdiApi.EnumerateModes(gdiName)
                         .GroupBy(m => (m.Width, m.Height)))
            {
                var rates = string.Join(", ", group.Select(m => m.RefreshHz).Distinct().OrderDescending());
                Console.WriteLine($"    {group.Key.Width,5} x {group.Key.Height,-5}  @ {rates} Hz");
            }
            Console.WriteLine();
        }
        return 0;
    }

    private static int Variant(DisplayService displayService, ProfileStore store, string[] args)
    {
        string? name = null;
        int? displayIndex = null;
        uint? width = null, height = null, hz = null;
        bool? hdr = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--display" when i + 1 < args.Length && int.TryParse(args[++i], out var d):
                    displayIndex = d;
                    break;
                case "--res" when i + 1 < args.Length:
                    var parts = args[++i].Split('x', 'X');
                    if (parts.Length == 2 && uint.TryParse(parts[0], out var w) && uint.TryParse(parts[1], out var h))
                    {
                        width = w;
                        height = h;
                    }
                    break;
                case "--hz" when i + 1 < args.Length && uint.TryParse(args[++i], out var f):
                    hz = f;
                    break;
                case "--hdr" when i + 1 < args.Length:
                    hdr = args[++i] == "on";
                    break;
                default:
                    name = name is null ? args[i] : $"{name} {args[i]}";
                    break;
            }
        }

        if (name is null || displayIndex is null || (width is null && height is null && hz is null && hdr is null))
        {
            Console.Error.WriteLine("usage: vantagectl variant <name> --display <n> [--res WxH] [--hz N] [--hdr on|off]");
            return 1;
        }

        var snapshot = displayService.Capture();
        if (displayIndex < 0 || displayIndex >= snapshot.Displays.Count)
        {
            Console.Error.WriteLine($"Display #{displayIndex} does not exist (see: vantagectl list).");
            return 2;
        }

        var target = snapshot.Displays[displayIndex.Value];
        var profile = ProfileVariantBuilder.Build(snapshot, name,
        [
            new DisplayOverride
            {
                StableId = target.Identity.StableId,
                Width = width,
                Height = height,
                RefreshHz = hz,
                HdrEnabled = hdr,
            },
        ]);

        (profile, var replaced) = store.SaveByName(profile);
        if (replaced)
            Console.WriteLine($"Updated existing profile '{name}'.");

        var d0 = profile.Displays.First(p => p.Identity.StableId == target.Identity.StableId);
        Console.WriteLine($"Saved variant '{name}': {target.Identity.FriendlyName} -> {d0.Width}x{d0.Height} @ {Math.Round(d0.RefreshMillihertz / 1000.0)} Hz" +
                          (d0.HdrEnabled is { } hv ? $", HDR {(hv ? "on" : "off")}" : ""));
        return 0;
    }

    private static async Task<int> Brightness(DisplayService displayService, string[] args, bool json)
    {
        // brightness | brightness <display#> | brightness <display#|all> <0-100>
        int? index = args.Length > 0 && int.TryParse(args[0], out var i) ? i : null;
        if (args.Length > 0 && index is null && !args[0].Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("usage: vantagectl brightness [display#|all] [0-100]");
            return 1;
        }
        int? value = args.Length > 1 && int.TryParse(args[1].TrimEnd('%'), out var v) ? v : null;
        if (args.Length > 1 && value is null || value is < 0 or > 100)
        {
            Console.Error.WriteLine("Brightness is a percentage, 0-100.");
            return 1;
        }

        var snapshot = displayService.Capture();
        var targets = snapshot.Displays.Select((d, n) => (d, n))
            .Where(x => index is null || x.n == index)
            .Where(x => !(x.d.AudioOnly && AudioOnlyDisplays.KeepConnected))
            .ToList();
        if (targets.Count == 0)
        {
            Console.Error.WriteLine("No such display. See: vantagectl list");
            return 2;
        }

        var controls = MonitorControls.Shared;
        if (value is { } pct)
        {
            var failed = 0;
            foreach (var (d, n) in targets)
            {
                var state = await controls.ReadOneAsync(d);
                if (state.Brightness == BrightnessKind.None)
                {
                    Console.WriteLine($"  [{n}] {state.Name}: no brightness control ({state.Note})");
                    failed++;
                    continue;
                }
                var ok = await controls.SetBrightnessAsync(d, pct);
                Console.WriteLine($"  [{n}] {state.Name}: {(ok ? $"set to {pct}%" : "not confirmed")}{Describe(state.Brightness)}");
                if (!ok) failed++;
            }
            return failed == 0 ? 0 : 3;
        }

        var states = new List<MonitorControlState>();
        foreach (var (d, _) in targets)
            states.Add(await controls.ReadOneAsync(d));
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(states, JsonOut));
            return 0;
        }
        foreach (var ((_, n), state) in targets.Zip(states))
            Console.WriteLine(state.BrightnessPercent is { } b
                ? $"  [{n}] {state.Name}: {b}%{Describe(state.Brightness)}"
                : $"  [{n}] {state.Name}: no brightness control ({state.Note})");
        return 0;

        static string Describe(BrightnessKind kind) => kind switch
        {
            BrightnessKind.SdrContent => " (SDR content brightness, display is in HDR)",
            BrightnessKind.Panel => " (built-in display)",
            _ => "",
        };
    }

    private static async Task<int> Input(DisplayService displayService, string[] args)
    {
        if (args.Length == 0 || !int.TryParse(args[0], out var index))
        {
            Console.Error.WriteLine("usage: vantagectl input <display#> [hdmi1|hdmi2|dp1|dp2|usbc|0x..]");
            return 1;
        }
        var snapshot = displayService.Capture();
        if (index < 0 || index >= snapshot.Displays.Count)
        {
            Console.Error.WriteLine("No such display. See: vantagectl list");
            return 2;
        }
        var display = snapshot.Displays[index];
        var controls = MonitorControls.Shared;

        if (args.Length == 1)
        {
            var state = await controls.ReadOneAsync(display, askForInputs: true);
            if (!state.CanSwitchInput)
            {
                Console.WriteLine($"  {state.Name}: not reachable over DDC/CI ({state.Note})");
                return 3;
            }
            Console.WriteLine($"  {state.Name}: reports input {(state.CurrentInput is { } c ? $"{VcpCapabilities.InputName(c)} (0x{c:X2})" : "unknown")}" +
                              " — many monitors report this wrongly");
            Console.WriteLine(state.ListedInputs.Count > 0
                ? $"  It lists: {string.Join(", ", state.ListedInputs.Select(x => $"{VcpCapabilities.InputName(x)} (0x{x:X2})"))}"
                : "  It doesn't list its inputs; the standard ones are hdmi1 (0x11), hdmi2 (0x12), dp1 (0x0F), dp2 (0x10), usbc (0x1B)");
            return 0;
        }

        if (VcpCapabilities.ParseInput(args[1]) is not { } input)
        {
            Console.Error.WriteLine($"'{args[1]}' isn't an input. Use hdmi1, hdmi2, dp1, dp2, usbc, or a value like 0x11.");
            return 1;
        }
        var problem = await controls.SetInputAsync(display, input);
        Console.WriteLine(problem is null
            ? $"  {display.Identity.FriendlyName}: switched to {VcpCapabilities.InputName(input)}"
            : $"  {display.Identity.FriendlyName}: could not switch to {VcpCapabilities.InputName(input)} — {problem}");
        return problem is null ? 0 : 3;
    }

    private static async Task<int> Hdr(DisplayService displayService, string[] args)
    {
        if (args.Length == 0 || args[0] is not ("on" or "off"))
        {
            Console.Error.WriteLine("usage: vantagectl hdr <on|off> [display#]");
            return 1;
        }
        var enable = args[0] == "on";
        int? index = args.Length > 1 && int.TryParse(args[1], out var i) ? i : null;

        var snapshot = displayService.Capture();
        var targets = snapshot.Displays
            .Where((d, n) => d.Hdr.Supported && (index is null || n == index))
            .ToList();

        if (targets.Count == 0)
        {
            Console.Error.WriteLine(index is null ? "No HDR-capable displays found." : "That display is not HDR-capable or does not exist.");
            return 2;
        }

        // Reuse the engine's verified HDR path by building a minimal single-purpose profile.
        var engine = new ApplyEngine(displayService, MonitorControls.Shared);
        var pseudo = new VantageProfile
        {
            Id = Guid.NewGuid(),
            Name = "(hdr toggle)",
            Displays = snapshot.Displays.Select(d => new ProfileDisplay
            {
                Identity = d.Identity,
                Primary = d.IsPrimary,
                PositionX = d.PositionX,
                PositionY = d.PositionY,
                Width = d.Width,
                Height = d.Height,
                RefreshMillihertz = d.RefreshMillihertz,
                Rotation = d.Rotation,
                HdrEnabled = targets.Any(t => t.Identity.StableId == d.Identity.StableId) ? enable : null,
            }).ToList(),
            Replay = snapshot.Replay,
        };

        var report = await engine.ApplyAsync(pseudo);
        foreach (var line in report.Log.Where(l => l.Contains("ApplyHdr")))
            Console.WriteLine($"  {line}");
        Console.WriteLine(report.Succeeded ? "Done." : "Completed with warnings — check output above.");
        return report.Succeeded ? 0 : 3;
    }
}
