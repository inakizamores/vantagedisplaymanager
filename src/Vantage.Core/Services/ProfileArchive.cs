using System.Text;
using System.Text.Json;
using Vantage.Core.Models;

namespace Vantage.Core.Services;

/// <summary>On-disk shape of one archived profile. Versioned like everything else (BLUEPRINT P8).</summary>
public sealed record ArchivedProfileEnvelope
{
    public int SchemaVersion { get; init; } = ProfileStore.CurrentSchemaVersion;
    public DateTimeOffset ArchivedAt { get; init; } = DateTimeOffset.Now;
    public required VantageProfile Profile { get; init; }
}

/// <summary>A profile sitting in the archive, and the file it lives in.</summary>
public sealed record ArchivedProfile(string Folder, string FilePath, DateTimeOffset ArchivedAt, VantageProfile Profile);

/// <summary>One archive folder — typically one physical desk setup.</summary>
public sealed record ArchiveFolder(string Name, string Path, IReadOnlyList<ArchivedProfile> Profiles);

/// <summary>What <see cref="ProfileArchive.Restore"/> put back, and anything it had to adjust to do so.</summary>
public sealed record RestoreResult(VantageProfile Profile, bool Renamed, bool HotkeyDropped);

/// <summary>
/// Profiles for setups that aren't on the desk right now: one real folder per setup, one JSON
/// file per profile, under <c>Documents\Vantage Display Manager\Archive</c>.
///
/// Deliberately separate files rather than a flag inside profiles.json. Everything that walks
/// the profile list — matching, hotkeys, the tray menu, shortcuts, the CLI — ignores archived
/// profiles without having to know they exist, an older build that rewrites profiles.json
/// cannot drop or resurrect them, and a folder can be copied, renamed or backed up in Explorer.
///
/// Moves always write the destination before removing the source, so an interruption leaves a
/// duplicate behind, never a hole.
/// </summary>
public sealed class ProfileArchive
{
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private readonly ProfileStore _store;

    /// <param name="root">Defaults to an <c>Archive</c> folder beside the store's own file.</param>
    public ProfileArchive(ProfileStore store, string? root = null)
    {
        _store = store;
        Root = root ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(store.FilePath))!, "Archive");
    }

    public string Root { get; }

    /// <summary>
    /// Every archive folder holding at least one readable profile, by name. A file that can't
    /// be read is logged and skipped, never deleted.
    /// </summary>
    public IReadOnlyList<ArchiveFolder> Load()
    {
        if (!Directory.Exists(Root))
            return [];

        var folders = new List<ArchiveFolder>();
        foreach (var dir in Directory.EnumerateDirectories(Root).Order(StringComparer.CurrentCultureIgnoreCase))
        {
            var name = Path.GetFileName(dir);
            try
            {
                var profiles = Directory.EnumerateFiles(dir, "*.json")
                    .Select(file => TryRead(name, file))
                    .OfType<ArchivedProfile>()
                    .OrderBy(p => p.Profile.CreatedAt)
                    .ThenBy(p => p.Profile.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
                if (profiles.Count > 0)
                    folders.Add(new ArchiveFolder(name, dir, profiles));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder that can't be listed must not take the active profiles down with it.
                AppLog.Error(nameof(ProfileArchive), ex, $"Could not list archive folder '{dir}'");
            }
        }
        return folders;
    }

    /// <summary>
    /// Moves an active profile into <paramref name="folder"/>, creating the folder if needed.
    /// Returns null when the profile no longer exists. Its hotkey and shortcut paths stay
    /// recorded, so <see cref="Restore"/> can bring both back.
    /// </summary>
    public ArchivedProfile? Archive(Guid profileId, string folder)
    {
        using var _ = _store.AcquireFileLock();

        if (_store.Load().Profiles.FirstOrDefault(p => p.Id == profileId) is not { } profile)
            return null;

        var archived = Add(profile, folder);
        _store.Delete(profileId);
        return archived;
    }

    /// <summary>Writes a profile into the archive without touching the active list.</summary>
    public ArchivedProfile Add(VantageProfile profile, string folder)
    {
        using var _ = _store.AcquireFileLock();

        var name = NormalizeFolderName(folder)
            ?? throw new ArgumentException($"'{folder}' can't be used as a folder name.", nameof(folder));
        var dir = Path.Combine(Root, name);
        Directory.CreateDirectory(dir);

        var envelope = new ArchivedProfileEnvelope { Profile = profile };
        var path = FreePath(dir, SafeFileName(profile.Name) ?? "Profile");

        var tmp = path + ".tmp";
        using (var stream = File.Create(tmp))
            JsonSerializer.Serialize(stream, envelope, ProfileStore.JsonOptions);
        File.Move(tmp, path);

        return new ArchivedProfile(name, path, envelope.ArchivedAt, profile);
    }

    /// <summary>
    /// Moves an archived profile back into the active list. What it can't keep it gives up
    /// rather than taking it from an active profile: a taken name gets a number, a taken hotkey
    /// is dropped, and a shortcut path now owned by another profile is forgotten.
    /// </summary>
    public RestoreResult Restore(ArchivedProfile archived)
    {
        using var _ = _store.AcquireFileLock();

        // Re-read: the file may have been edited or moved since the caller listed it.
        var profile = (TryRead(archived.Folder, archived.FilePath)
            ?? throw new InvalidOperationException($"'{archived.Profile.Name}' is no longer in the archive.")).Profile;
        var active = _store.Load().Profiles;

        if (active.Any(p => p.Id == profile.Id))
            profile = profile with { Id = Guid.NewGuid() };

        var original = profile.Name;
        for (var n = 2; active.Any(p => string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase)); n++)
            profile.Name = $"{original} ({n})";

        var hotkeyDropped = profile.Hotkey is { Length: > 0 } hotkey
            && active.Any(p => string.Equals(p.Hotkey, hotkey, StringComparison.OrdinalIgnoreCase));
        if (hotkeyDropped)
            profile.Hotkey = null;

        var taken = active.SelectMany(p => p.ShortcutPaths ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = (profile.ShortcutPaths ?? []).Where(p => !taken.Contains(p)).ToList();
        profile.ShortcutPaths = free.Count > 0 ? free : null;

        _store.Upsert(profile);
        Delete(archived);
        return new RestoreResult(profile, profile.Name != original, hotkeyDropped);
    }

    /// <summary>Deletes one archived profile, and its folder once nothing at all is left in it.</summary>
    public void Delete(ArchivedProfile archived)
    {
        File.Delete(archived.FilePath);

        try
        {
            // Anything we don't recognize in there (notes, a file that won't parse) keeps the folder.
            var dir = Path.GetDirectoryName(archived.FilePath)!;
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An empty folder Explorer has open is harmless: Load() skips it.
        }
    }

    /// <summary>
    /// Tidies a user-typed name into one that is safe as a single path segment, or null when
    /// nothing usable is left ("..", reserved device names, only punctuation Windows rejects).
    /// </summary>
    public static string? NormalizeFolderName(string? name) => SafeFileName(name);

    /// <summary>A folder name describing the displays these profiles use, e.g. "Odyssey G93SC + AV Receiver".</summary>
    public static string SuggestFolderName(IEnumerable<VantageProfile> profiles)
    {
        var names = profiles
            .SelectMany(p => p.Displays.Where(d => d.Enabled).OrderByDescending(d => d.Primary))
            .Select(d => d.Identity.FriendlyName ?? d.Identity.StableId)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        return SafeFileName(string.Join(" + ", names)) ?? "My setup";
    }

    private static string? SafeFileName(string? name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new StringBuilder();
        foreach (var c in (name ?? "").Trim())
            cleaned.Append(Array.IndexOf(invalid, c) >= 0 ? '-' : c);

        if (cleaned.Length > 80)
            cleaned.Length = 80;

        // The filesystem silently drops trailing dots and spaces; dropping them here keeps the
        // recorded path honest and reduces "." and ".." to nothing.
        var result = cleaned.ToString().TrimEnd('.', ' ');
        return result.Length == 0 || ReservedNames.Contains(result.Split('.')[0]) ? null : result;
    }

    private static string FreePath(string dir, string name)
    {
        var path = Path.Combine(dir, name + ".json");
        for (var n = 2; File.Exists(path); n++)
            path = Path.Combine(dir, $"{name} ({n}).json");
        return path;
    }

    private static ArchivedProfile? TryRead(string folder, string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            var envelope = JsonSerializer.Deserialize<ArchivedProfileEnvelope>(stream, ProfileStore.JsonOptions);

            // These files are there to be copied and edited by hand, and "required" only
            // guarantees a property is present, not that it isn't null.
            if (envelope?.Profile is not { Name: not null, Displays: not null, Replay: not null } profile
                || profile.Displays.Any(d => d?.Identity?.StableId is null || d.Identity.DeviceInstanceId is null))
            {
                AppLog.Write(nameof(ProfileArchive), $"'{file}' is not a complete profile; skipped.");
                return null;
            }
            if (envelope.SchemaVersion > ProfileStore.CurrentSchemaVersion)
            {
                AppLog.Write(nameof(ProfileArchive), $"'{file}' was written by a newer Vantage; skipped.");
                return null;
            }

            ProfileStore.RepairIdentities(envelope.Profile, $"loading archived '{envelope.Profile.Name}'");
            return new ArchivedProfile(folder, file, envelope.ArchivedAt, envelope.Profile);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            AppLog.Error(nameof(ProfileArchive), ex, $"Could not read archived profile '{file}'");
            return null;
        }
    }
}
