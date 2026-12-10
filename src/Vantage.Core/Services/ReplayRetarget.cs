using Vantage.Core.Models;
using Vantage.Interop.Ccd;

namespace Vantage.Core.Services;

/// <summary>
/// Points a profile's stored CCD paths at the connectors its monitors are plugged into now.
///
/// A replay payload records each monitor by connector (adapter + CCD target id). Monitors are
/// matched by identity, so a profile still matches after a cable moves to another port — but the
/// replay would drive the old port, where that monitor no longer is. This rewrites the target ids
/// (in the paths and in the mode table entries keyed by them) so replaying lands on the right
/// connector. Swaps are fine: every id is rewritten from its original value in one pass.
///
/// Conservative by design: a move is only planned for a path whose monitor the matcher paired
/// with a live connector on the same adapter, and any plan that would make two paths share a
/// connector is dropped whole, leaving the replay exactly as it was recorded.
/// </summary>
public static class ReplayRetarget
{
    /// <summary>
    /// Works out which connectors move. <paramref name="paths"/> must be <see cref="DisplayService.ToNative"/>'s
    /// output for <paramref name="profile"/>'s replay (same order, LUIDs already translated) and
    /// <paramref name="match"/> the matcher's result for the profile. <paramref name="note"/>
    /// explains what was decided when there is something worth logging.
    /// </summary>
    public static Dictionary<(ulong Adapter, uint Target), uint> Plan(
        VantageProfile profile, ProfileMatchResult match, DISPLAYCONFIG_PATH_INFO[] paths, out string? note)
    {
        note = null;
        var moves = new Dictionary<(ulong Adapter, uint Target), uint>();
        var stays = new HashSet<(ulong Adapter, uint Target)>();
        var names = new List<string>();

        for (var i = 0; i < paths.Length && i < profile.Replay.Paths.Count; i++)
        {
            if ((paths[i].Flags & DISPLAYCONFIG_PATH_INFO.PATH_ACTIVE) == 0)
                continue;

            var from = (paths[i].TargetInfo.AdapterId.ToUInt64(), paths[i].TargetInfo.Id);
            var k = ProfileIndex(profile, profile.Replay.Paths[i].MonitorStableId);
            var live = k >= 0 && k < match.Displays.Count ? match.Displays[k].LiveTarget : null;

            if (live is null || live.AdapterLuid != from.Item1 || live.TargetId == from.Item2)
            {
                stays.Add(from);
                continue;
            }

            if (moves.TryGetValue(from, out var already) && already != live.TargetId)
            {
                note = "Not re-pointing the saved layout at new connectors: two monitors claim the same saved connector";
                return [];
            }
            moves[from] = live.TargetId;
            names.Add(profile.Displays[k].Identity.FriendlyName ?? profile.Displays[k].Identity.StableId);
        }

        if (moves.Count == 0)
            return moves;

        // After the rewrite, no two connectors may coincide: not two moved ones, and not a moved
        // one landing on a connector some other path keeps.
        var finalTargets = new HashSet<(ulong, uint)>();
        foreach (var stay in stays.Where(s => !moves.ContainsKey(s)))
            finalTargets.Add(stay);
        foreach (var ((adapter, _), to) in moves.GroupBy(m => m.Key).Select(g => g.First()))
        {
            if (!finalTargets.Add((adapter, to)))
            {
                note = "Not re-pointing the saved layout at new connectors: the result would drive one connector twice";
                return [];
            }
        }

        note = $"{string.Join(", ", names.Distinct())} moved to another connector since this profile was saved, so the new one is used";
        return moves;
    }

    /// <summary>Rewrites target ids in <paramref name="paths"/> and in the target / desktop-image entries of <paramref name="modes"/>.</summary>
    public static void Apply(
        DISPLAYCONFIG_PATH_INFO[] paths, DISPLAYCONFIG_MODE_INFO[] modes,
        IReadOnlyDictionary<(ulong Adapter, uint Target), uint> moves)
    {
        for (var i = 0; i < paths.Length; i++)
        {
            if (moves.TryGetValue((paths[i].TargetInfo.AdapterId.ToUInt64(), paths[i].TargetInfo.Id), out var to))
                paths[i].TargetInfo.Id = to;
        }

        for (var i = 0; i < modes.Length; i++)
        {
            if (modes[i].InfoType is not (DISPLAYCONFIG_MODE_INFO_TYPE.Target or DISPLAYCONFIG_MODE_INFO_TYPE.DesktopImage))
                continue;
            if (moves.TryGetValue((modes[i].AdapterId.ToUInt64(), modes[i].Id), out var to))
                modes[i].Id = to;
        }
    }

    /// <summary>The profile entry a replay path drove: by exact id, else by EDID id when only one entry has it.</summary>
    private static int ProfileIndex(VantageProfile profile, string? monitorStableId)
    {
        if (string.IsNullOrEmpty(monitorStableId))
            return -1;

        for (var k = 0; k < profile.Displays.Count; k++)
            if (string.Equals(profile.Displays[k].Identity.StableId, monitorStableId, StringComparison.OrdinalIgnoreCase))
                return k;

        // Ids re-keyed by ProfileStore.RepairIdentities after the replay was recorded.
        var baseId = MonitorIdentityResolver.BaseId(monitorStableId);
        var hits = Enumerable.Range(0, profile.Displays.Count)
            .Where(k => string.Equals(MonitorIdentityResolver.BaseId(profile.Displays[k].Identity.StableId), baseId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return hits.Count == 1 ? hits[0] : -1;
    }
}
