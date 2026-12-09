using Vantage.Core.Models;

namespace Vantage.Core.Services;

/// <summary>
/// Semantic, tolerance-aware profile matching (BLUEPRINT P1). Compares the normalized
/// model only — never the raw replay payload.
/// </summary>
public static class ProfileMatcher
{
    /// <summary>Refresh rates within 0.5% are the same user-intended mode (59.94 ≈ 60, 239.76 ≈ 240).</summary>
    private const double RefreshRelativeTolerance = 0.005;

    public static ProfileMatchResult Match(VantageProfile profile, SystemSnapshot snapshot)
    {
        var candidates = Candidates(snapshot);
        var assignment = Assign(profile, candidates);
        var results = new List<DisplayMatchResult>();

        for (var i = 0; i < profile.Displays.Count; i++)
        {
            var wanted = profile.Displays[i];
            if (assignment[i] is not { } candidate)
            {
                results.Add(new DisplayMatchResult
                {
                    ProfileIdentity = wanted.Identity,
                    Kind = wanted.Enabled ? DisplayMatchKind.DisplayMissing : DisplayMatchKind.Match,
                });
                continue;
            }

            if (candidate.Active is not { } actual)
            {
                // Connected but switched off: exactly right for an entry that wants it off, and
                // one apply away for an entry that wants it on.
                results.Add(new DisplayMatchResult
                {
                    ProfileIdentity = wanted.Identity,
                    Kind = wanted.Enabled ? DisplayMatchKind.DisplayOff : DisplayMatchKind.Match,
                    LiveStableId = candidate.Identity.StableId,
                    LiveTarget = candidate.Target,
                });
                continue;
            }

            var diffs = new List<FieldDiff>();
            var toleranceOnly = false;

            if (!wanted.Enabled)
            {
                // Profile wants this display off, but it is active.
                results.Add(new DisplayMatchResult
                {
                    ProfileIdentity = wanted.Identity,
                    Kind = DisplayMatchKind.Mismatch,
                    Diffs = [new FieldDiff("enabled", "false", "true")],
                    LiveStableId = candidate.Identity.StableId,
                    LiveTarget = candidate.Target,
                });
                continue;
            }

            Check(diffs, "position", $"{wanted.PositionX},{wanted.PositionY}", $"{actual.PositionX},{actual.PositionY}",
                wanted.PositionX == actual.PositionX && wanted.PositionY == actual.PositionY);
            Check(diffs, "resolution", $"{wanted.Width}x{wanted.Height}", $"{actual.Width}x{actual.Height}",
                wanted.Width == actual.Width && wanted.Height == actual.Height);
            Check(diffs, "rotation", wanted.Rotation.ToString(), actual.Rotation.ToString(),
                wanted.Rotation == actual.Rotation);
            Check(diffs, "primary", wanted.Primary.ToString(), actual.IsPrimary.ToString(),
                wanted.Primary == actual.IsPrimary);

            // Refresh: exact match preferred, tolerance accepted.
            if (wanted.RefreshMillihertz != actual.RefreshMillihertz)
            {
                var rel = Math.Abs((double)wanted.RefreshMillihertz - actual.RefreshMillihertz)
                          / Math.Max(wanted.RefreshMillihertz, 1);
                if (rel <= RefreshRelativeTolerance)
                    toleranceOnly = true;
                else
                    diffs.Add(new FieldDiff("refresh", $"{wanted.RefreshMillihertz}mHz", $"{actual.RefreshMillihertz}mHz"));
            }

            if (wanted.HdrEnabled is { } hdrWanted && actual.Hdr.Supported)
                Check(diffs, "hdr", hdrWanted.ToString(), actual.Hdr.Enabled.ToString(), hdrWanted == actual.Hdr.Enabled);

            if (wanted.DpiScalePercent is { } dpiWanted && actual.Dpi is { } actualDpi)
                Check(diffs, "dpiScale", $"{dpiWanted}%", $"{actualDpi.CurrentPercent}%", dpiWanted == actualDpi.CurrentPercent);

            if (wanted.ColorDepthBpc is { } bpcWanted && actual.OutputBpc is { } bpcActual)
                Check(diffs, "colorDepth", $"{bpcWanted} bpc", $"{bpcActual} bpc", bpcWanted == bpcActual);

            results.Add(new DisplayMatchResult
            {
                ProfileIdentity = wanted.Identity,
                Kind = diffs.Count > 0 ? DisplayMatchKind.Mismatch
                     : toleranceOnly ? DisplayMatchKind.MatchWithTolerance
                     : DisplayMatchKind.Match,
                Diffs = diffs,
                LiveStableId = candidate.Identity.StableId,
                LiveTarget = candidate.Target,
            });
        }

        var claimed = assignment.Where(a => a?.Active is not null).Select(a => a!.Identity.StableId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        // An audio-only screen the profile doesn't list is kept on beside every profile, so it
        // never makes one look inactive.
        var keepAudioOnly = AudioOnlyDisplays.KeepConnected;
        var unexpected = snapshot.Displays
            .Where(d => !claimed.Contains(d.Identity.StableId) && !(keepAudioOnly && d.AudioOnly))
            .Select(d => d.Identity.StableId)
            .ToList();

        return new ProfileMatchResult
        {
            ProfileId = profile.Id,
            Displays = results,
            UnexpectedActiveDisplays = unexpected,
        };
    }

    /// <summary>
    /// The live display each enabled profile entry is paired with, by profile index — the same
    /// pairing <see cref="Match"/> uses. The apply engine goes through this rather than looking
    /// displays up by id, so identical panels whose ids differ between profile and hardware
    /// (saved before they were told apart, or while some were switched off) still get their
    /// modes, HDR and color applied.
    /// </summary>
    public static DisplayState?[] LiveDisplays(VantageProfile profile, SystemSnapshot snapshot) =>
        Assign(profile, Candidates(snapshot)).Select(c => c?.Active).ToArray();

    /// <summary>
    /// The display among <paramref name="displays"/> that <paramref name="identity"/> names: by
    /// stable id, then PnP instance path, then EDID id when only one display has it. For things
    /// keyed by monitor outside the profile's own display list, such as monitor settings.
    /// </summary>
    public static DisplayState? Find(MonitorIdentity identity, IReadOnlyList<DisplayState> displays)
    {
        var exact = displays.FirstOrDefault(d => string.Equals(d.Identity.StableId, identity.StableId, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact;
        if (identity.DeviceInstanceId.Length > 0)
        {
            var byPath = displays.FirstOrDefault(d => string.Equals(d.Identity.DeviceInstanceId, identity.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));
            if (byPath is not null)
                return byPath;
        }
        var baseId = MonitorIdentityResolver.BaseId(identity.StableId);
        var sameModel = displays.Where(d => string.Equals(MonitorIdentityResolver.BaseId(d.Identity.StableId), baseId, StringComparison.OrdinalIgnoreCase)).ToList();
        return sameModel.Count == 1 ? sameModel[0] : null;
    }

    /// <summary>A monitor a profile entry can pair with: an active display, or a connected one that is switched off.</summary>
    private sealed record Candidate(MonitorIdentity Identity, DisplayState? Active, TargetLocation Target)
    {
        /// <summary>A plain EDID id that another connected monitor shares (only possible while some are switched off).</summary>
        public bool AmbiguousId { get; init; }
    }

    private static List<Candidate> Candidates(SystemSnapshot snapshot)
    {
        var list = new List<Candidate>(snapshot.Displays.Count + snapshot.Inactive.Count);
        foreach (var d in snapshot.Displays)
            list.Add(new Candidate(d.Identity, d, new TargetLocation(d.Address.AdapterLuid, d.Address.TargetId)));
        foreach (var d in snapshot.Inactive)
            list.Add(new Candidate(d.Identity, null, new TargetLocation(d.AdapterLuid, d.TargetId)));

        if (snapshot.Inactive.Count == 0)
            return list;

        // Ids are resolved among the active displays alone, so with identical panels partly
        // switched off an active one can carry the plain EDID id its switched-off twins share.
        // That id says nothing about which panel it is, so it must not win an exact-id match.
        var shared = list.GroupBy(c => MonitorIdentityResolver.BaseId(c.Identity.StableId), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < list.Count; i++)
        {
            var id = list[i].Identity.StableId;
            if (shared.Contains(id) && !MonitorIdentityResolver.IsDisambiguated(id))
                list[i] = list[i] with { AmbiguousId = true };
        }
        return list;
    }

    /// <summary>
    /// Pairs each profile display with at most one candidate, and each candidate with at most
    /// one profile display. Three passes, strongest signal first, so a weak signal can never
    /// steal a monitor from an exact match:
    /// <list type="number">
    /// <item>the resolved stable id — the normal path;</item>
    /// <item>the PnP instance path — for a panel whose EDID id changed under it (firmware update),
    /// and for identical panels, where it names the connector;</item>
    /// <item>the EDID id alone, best geometric fit — for identical panels whose ids only differ
    /// by connector, covering a moved cable and profiles written before ids were disambiguated.
    /// Active displays win over switched-off ones here.</item>
    /// </list>
    /// </summary>
    private static Candidate?[] Assign(VantageProfile profile, List<Candidate> candidates)
    {
        var assignment = new Candidate?[profile.Displays.Count];
        var claimed = new bool[candidates.Count];

        // Enabled entries pick first: a display the profile wants switched off must never take
        // a monitor away from one it wants switched on.
        var order = Enumerable.Range(0, profile.Displays.Count)
            .OrderByDescending(i => profile.Displays[i].Enabled)
            .ThenBy(i => i)
            .ToArray();

        void Pass(Func<ProfileDisplay, Candidate, bool> isCandidate, bool byBestFit = false)
        {
            foreach (var i in order)
            {
                if (assignment[i] is not null)
                    continue;

                var wanted = profile.Displays[i];
                var bestScore = int.MinValue;
                var best = -1;

                for (var j = 0; j < candidates.Count; j++)
                {
                    if (claimed[j] || !isCandidate(wanted, candidates[j]))
                        continue;

                    var score = byBestFit ? FitScore(wanted, candidates[j]) : 0;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = j;
                    }
                }

                if (best < 0)
                    continue;

                claimed[best] = true;
                assignment[i] = candidates[best];
            }
        }

        Pass(static (w, c) => string.Equals(w.Identity.StableId, c.Identity.StableId, StringComparison.OrdinalIgnoreCase)
            && !(c.AmbiguousId && w.Identity.DeviceInstanceId.Length > 0));
        Pass(static (w, c) => w.Identity.DeviceInstanceId.Length > 0
            && string.Equals(w.Identity.DeviceInstanceId, c.Identity.DeviceInstanceId, StringComparison.OrdinalIgnoreCase));
        Pass(static (w, c) => string.Equals(
            MonitorIdentityResolver.BaseId(w.Identity.StableId),
            MonitorIdentityResolver.BaseId(c.Identity.StableId),
            StringComparison.OrdinalIgnoreCase), byBestFit: true);

        return assignment;
    }

    /// <summary>Best-fit score for the base-id pass: any active display beats any switched-off one.</summary>
    private static int FitScore(ProfileDisplay wanted, Candidate candidate) =>
        candidate.Active is { } live ? 16 + FitScore(wanted, live) : 0;

    /// <summary>
    /// How well a live display fits a profile entry, used only to pick among interchangeable
    /// panels of the same model. Position dominates: it is what tells the left monitor from
    /// the right one, and choosing by it means the fallback lands on the assignment that needs
    /// the fewest mode changes instead of shuffling three identical screens at random.
    /// </summary>
    private static int FitScore(ProfileDisplay wanted, DisplayState live)
    {
        var score = 0;
        if (wanted.PositionX == live.PositionX && wanted.PositionY == live.PositionY)
            score += 8;
        if (wanted.Width == live.Width && wanted.Height == live.Height)
            score += 4;
        if (wanted.Rotation == live.Rotation)
            score += 2;
        if (wanted.Primary == live.IsPrimary)
            score += 1;
        return score;
    }

    private static void Check(List<FieldDiff> diffs, string field, string expected, string actualValue, bool ok)
    {
        if (!ok)
            diffs.Add(new FieldDiff(field, expected, actualValue));
    }
}
