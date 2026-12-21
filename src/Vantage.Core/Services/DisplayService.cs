using System.Runtime.InteropServices;
using Vantage.Core.Models;
using Vantage.Interop;
using Vantage.Interop.Ccd;
using Vantage.Interop.Edid;

namespace Vantage.Core.Services;

/// <summary>
/// Captures the live display configuration into the normalized model + raw replay payload.
/// Pure reads — never mutates system state.
/// </summary>
public sealed class DisplayService
{
    /// <summary>The desktop as it is: active displays only. Cheap enough to poll.</summary>
    public SystemSnapshot Capture() => Capture(includeInactive: false);

    /// <summary>
    /// The desktop as it is, plus — with <paramref name="includeInactive"/> — every monitor that is
    /// plugged in but switched off (<see cref="SystemSnapshot.Inactive"/>), so a profile that needs
    /// one can tell it apart from one that is really gone. That costs an extra all-paths query and
    /// an EDID read per switched-off monitor, so polling loops leave it out.
    /// </summary>
    public SystemSnapshot Capture(bool includeInactive)
    {
        var (paths, modes) = CcdApi.QueryActive();

        var adapterPathCache = new Dictionary<ulong, string>();
        var displays = new List<DisplayState>();

        foreach (var path in paths)
        {
            if ((path.Flags & DISPLAYCONFIG_PATH_INFO.PATH_ACTIVE) == 0)
                continue;

            var sourceLuid = path.SourceInfo.AdapterId;
            var targetLuid = path.TargetInfo.AdapterId;

            var targetName = CcdApi.GetTargetName(targetLuid, path.TargetInfo.Id);
            var sourceName = CcdApi.GetSourceName(sourceLuid, path.SourceInfo.Id);
            var adapterPath = GetAdapterPathCached(adapterPathCache, targetLuid);

            // Identity (P3): device instance ID from the monitor device path, enriched with EDID.
            var (identity, edid) = ReadIdentity(targetName, targetLuid, path.TargetInfo.Id);
            var friendlyName = identity.FriendlyName;

            // Source mode: position + desktop resolution. Indices are 16-bit halves because
            // we always query with QDC_VIRTUAL_MODE_AWARE.
            DISPLAYCONFIG_SOURCE_MODE? sourceMode = null;
            var srcIdx = path.SourceInfo.SourceModeInfoIdx;
            if (srcIdx != DISPLAYCONFIG_PATH_SOURCE_INFO.PATH_SOURCE_MODE_IDX_INVALID && srcIdx < modes.Length
                && modes[srcIdx].InfoType == DISPLAYCONFIG_MODE_INFO_TYPE.Source)
                sourceMode = modes[srcIdx].SourceMode;

            DISPLAYCONFIG_VIDEO_SIGNAL_INFO? signal = null;
            var tgtIdx = path.TargetInfo.TargetModeInfoIdx;
            if (tgtIdx != DISPLAYCONFIG_PATH_TARGET_INFO.TARGET_MODE_IDX_INVALID && tgtIdx < modes.Length
                && modes[tgtIdx].InfoType == DISPLAYCONFIG_MODE_INFO_TYPE.Target)
                signal = modes[tgtIdx].TargetMode.TargetVideoSignalInfo;

            var refreshMillihertz = signal is { } s && s.VSyncFreq.Denominator != 0
                ? (uint)Math.Round(s.VSyncFreq.Numerator * 1000.0 / s.VSyncFreq.Denominator)
                : (uint)Math.Round(path.TargetInfo.RefreshRate.ToDouble() * 1000.0);

            // HDR (P4): 24H2 info-2 first, legacy advanced color as fallback.
            var hdr = CaptureHdr(targetLuid, path.TargetInfo.Id);

            // DPI (undocumented; fail soft).
            DpiInfo? dpi = null;
            var dpiScale = CcdApi.GetSourceDpiScale(sourceLuid, path.SourceInfo.Id);
            if (dpiScale.Succeeded)
            {
                var v = dpiScale.Value;
                // curScaleRel is relative to recommended; recommended sits at index -minScaleRel.
                var steps = CcdApi.DpiScaleSteps;
                var recIdx = Math.Clamp(-v.MinScaleRel, 0, steps.Length - 1);
                var curIdx = Math.Clamp(recIdx + v.CurScaleRel, 0, steps.Length - 1);
                var maxIdx = Math.Clamp(recIdx + v.MaxScaleRel, 0, steps.Length - 1);
                dpi = new DpiInfo
                {
                    RecommendedPercent = steps[recIdx],
                    CurrentPercent = steps[curIdx],
                    MinPercent = steps[0],
                    MaxPercent = steps[maxIdx],
                };
            }

            // NVIDIA output color depth (bpc) — the piece CCD can't see or set.
            int? outputBpc = null;
            var gdiName = sourceName.Succeeded ? sourceName.Value.ViewGdiDeviceName : null;
            if (gdiName is { Length: > 0 } && Vantage.Interop.Nvidia.NvApi.TryGetDisplayId(gdiName, out var nvDisplayId))
                outputBpc = Vantage.Interop.Nvidia.NvApi.GetOutputBpc(nvDisplayId);

            displays.Add(new DisplayState
            {
                Identity = identity,
                Address = new CcdAddress
                {
                    AdapterLuid = targetLuid.ToUInt64(),
                    SourceId = path.SourceInfo.Id,
                    TargetId = path.TargetInfo.Id,
                },
                GdiDeviceName = sourceName.Succeeded ? sourceName.Value.ViewGdiDeviceName : null,
                AdapterDevicePath = adapterPath,
                OutputTechnology = path.TargetInfo.OutputTechnology.ToString(),
                IsPrimary = sourceMode is { Position.X: 0, Position.Y: 0 },
                PositionX = sourceMode?.Position.X ?? 0,
                PositionY = sourceMode?.Position.Y ?? 0,
                Width = sourceMode?.Width ?? 0,
                Height = sourceMode?.Height ?? 0,
                RefreshMillihertz = refreshMillihertz,
                Rotation = (DisplayRotation)(uint)path.TargetInfo.Rotation,
                Scaling = path.TargetInfo.Scaling.ToString(),
                Hdr = hdr,
                Dpi = dpi,
                PhysicalWidthMm = edid?.PhysicalWidthMm ?? 0,
                PhysicalHeightMm = edid?.PhysicalHeightMm ?? 0,
                OutputBpc = outputBpc,
                AudioOnly = AudioOnlyDisplays.LooksAudioOnly(friendlyName, edid),
            });
        }

        // Identity is only unique once the whole set is known: panels that share an EDID serial
        // (common on identical monitors — issue #9) need a connector discriminator appended.
        // Must run before the replay payload is built, so it records the resolved ids.
        ResolveIdentities(displays);

        var inactive = new List<InactiveDisplay>();
        if (includeInactive)
        {
            try
            {
                inactive = CaptureInactive(displays, adapterPathCache);
            }
            catch (CcdException ex)
            {
                // Only a nicety on top of the desktop itself: never fail a capture over it.
                AppLog.Write(nameof(DisplayService), $"Could not list switched-off monitors: {ex.Message}");
            }
        }

        return new SystemSnapshot
        {
            CapturedAt = DateTimeOffset.Now,
            Displays = displays,
            Replay = BuildReplayPayload(paths, modes, displays, adapterPathCache),
            Inactive = inactive,
        };
    }

    /// <summary>Identity (P3) of the monitor on a target: PnP instance path, enriched with EDID.</summary>
    private static (MonitorIdentity Identity, EdidInfo? Edid) ReadIdentity(
        CcdResult<DISPLAYCONFIG_TARGET_DEVICE_NAME> targetName, LUID adapter, uint targetId)
    {
        var devicePath = targetName.Succeeded ? targetName.Value.MonitorDevicePath : string.Empty;
        var instanceId = EdidReader.DevicePathToInstanceId(devicePath) ?? $"UNKNOWN\\{adapter.ToUInt64():X}_{targetId}";
        var edid = string.IsNullOrEmpty(devicePath) ? null : EdidReader.TryReadFromDevicePath(devicePath);

        var friendlyName = targetName.Succeeded && !string.IsNullOrWhiteSpace(targetName.Value.MonitorFriendlyDeviceName)
            ? targetName.Value.MonitorFriendlyDeviceName
            : edid?.DisplayName;

        var identity = new MonitorIdentity
        {
            StableId = edid?.StableId ?? $"NOEDID_{instanceId.Replace('\\', '_')}",
            DeviceInstanceId = instanceId,
            FriendlyName = friendlyName,
            EdidManufacturer = edid?.ManufacturerCode,
            EdidProductCode = edid?.ProductCode ?? 0,
            EdidSerial = edid?.SerialText ?? edid?.SerialNumber.ToString(),
        };
        return (identity, edid);
    }

    /// <summary>
    /// Monitors Windows can see on a connector that no active path drives. An all-paths query
    /// lists every source × target pairing; a target counts once, and only when Windows reports
    /// something plugged into it (<c>targetAvailable</c>) and can name the monitor.
    /// </summary>
    private static List<InactiveDisplay> CaptureInactive(List<DisplayState> active, Dictionary<ulong, string> adapterPathCache)
    {
        var (all, _) = CcdApi.QueryActive(QueryDisplayFlags.AllPaths);
        var activeTargets = active.Select(d => (d.Address.AdapterLuid, d.Address.TargetId)).ToHashSet();
        var seen = new HashSet<(ulong, uint)>();
        var found = new List<(InactiveDisplay Display, string BaseId)>();

        foreach (var p in all)
        {
            if ((p.Flags & DISPLAYCONFIG_PATH_INFO.PATH_ACTIVE) != 0 || p.TargetInfo.TargetAvailable == 0)
                continue;
            var key = (p.TargetInfo.AdapterId.ToUInt64(), p.TargetInfo.Id);
            if (activeTargets.Contains(key) || !seen.Add(key))
                continue;

            var name = CcdApi.GetTargetName(p.TargetInfo.AdapterId, p.TargetInfo.Id);
            if (!name.Succeeded || string.IsNullOrEmpty(name.Value.MonitorDevicePath))
                continue;

            var (identity, edid) = ReadIdentity(name, p.TargetInfo.AdapterId, p.TargetInfo.Id);
            found.Add((new InactiveDisplay
            {
                Identity = identity,
                AdapterLuid = key.Item1,
                TargetId = key.Item2,
                AdapterDevicePath = GetAdapterPathCached(adapterPathCache, p.TargetInfo.AdapterId),
                OutputTechnology = p.TargetInfo.OutputTechnology.ToString(),
                AudioOnly = AudioOnlyDisplays.LooksAudioOnly(identity.FriendlyName, edid),
            }, identity.StableId));
        }

        return ResolveInactiveIdentities(active, found.Select(f => f.Display).ToList());
    }

    /// <summary>
    /// Gives switched-off monitors ids that are distinct from each other and from the active ones.
    /// Active ids are left exactly as <see cref="ResolveIdentities"/> made them, so nothing that
    /// works today changes. A switched-off monitor whose EDID id is shared by any other connected
    /// monitor carries its connector discriminator — the same id it gets once it is switched on
    /// beside its twins, which is how profiles saved with all of them on recorded it.
    /// </summary>
    internal static List<InactiveDisplay> ResolveInactiveIdentities(IReadOnlyList<DisplayState> active, List<InactiveDisplay> inactive)
    {
        if (inactive.Count == 0)
            return inactive;

        var seeds = active.Select(d => new MonitorIdentitySeed(d.Identity.StableId, d.Identity.DeviceInstanceId))
            .Concat(inactive.Select(d => new MonitorIdentitySeed(d.Identity.StableId, d.Identity.DeviceInstanceId)))
            .ToArray();
        var resolved = MonitorIdentityResolver.Resolve(seeds);

        var taken = new HashSet<string>(active.Select(d => d.Identity.StableId), StringComparer.OrdinalIgnoreCase);
        var result = new List<InactiveDisplay>(inactive.Count);
        for (var i = 0; i < inactive.Count; i++)
        {
            var id = resolved[active.Count + i];
            // Backstop: Resolve keeps ids distinct within its input, but active ids were resolved
            // on their own and could in theory coincide with one minted here.
            for (var n = 2; !taken.Add(id); n++)
                id = $"{resolved[active.Count + i]}-{n}";
            result.Add(inactive[i] with { Identity = inactive[i].Identity with { StableId = id } });
        }
        return result;
    }

    /// <summary>Rewrites each display's <c>StableId</c> so the snapshot holds no duplicates (P3).</summary>
    internal static void ResolveIdentities(List<DisplayState> displays)
    {
        if (displays.Count < 2)
            return;

        var seeds = new MonitorIdentitySeed[displays.Count];
        for (var i = 0; i < displays.Count; i++)
            seeds[i] = new MonitorIdentitySeed(displays[i].Identity.StableId, displays[i].Identity.DeviceInstanceId);

        var resolved = MonitorIdentityResolver.Resolve(seeds);
        for (var i = 0; i < displays.Count; i++)
        {
            if (string.Equals(resolved[i], displays[i].Identity.StableId, StringComparison.Ordinal))
                continue;

            AppLog.Write(nameof(DisplayService),
                $"Shared EDID identity '{displays[i].Identity.StableId}' on {displays[i].Identity.DeviceInstanceId} " +
                $"resolved to '{resolved[i]}'.");
            displays[i] = displays[i] with { Identity = displays[i].Identity with { StableId = resolved[i] } };
        }
    }

    private static HdrInfo CaptureHdr(LUID adapterId, uint targetId)
    {
        double? sdrNits = null;
        var white = CcdApi.GetSdrWhiteLevel(adapterId, targetId);
        if (white.Succeeded)
            sdrNits = CcdApi.SdrWhiteLevelToNits(white.Value.SDRWhiteLevel);

        if (WindowsVersion.IsWindows11_24H2OrGreater)
        {
            var info2 = CcdApi.GetAdvancedColorInfo2(adapterId, targetId);
            if (info2.Succeeded)
            {
                var v = info2.Value;
                return new HdrInfo
                {
                    Supported = v.HighDynamicRangeSupported,
                    // Crucial 24H2 distinction: only mode==HDR is really HDR (ACM sets the old bits for SDR too).
                    Enabled = v.ActiveColorMode == DISPLAYCONFIG_ADVANCED_COLOR_MODE.Hdr,
                    ActiveColorMode = v.ActiveColorMode.ToString(),
                    BitsPerColorChannel = v.BitsPerColorChannel,
                    ColorEncoding = v.ColorEncoding.ToString(),
                    SdrWhiteLevelNits = sdrNits,
                    AutoColorManagement = v.WideColorSupported ? v.WideColorUserEnabled : null,
                };
            }
        }

        var info = CcdApi.GetAdvancedColorInfo(adapterId, targetId);
        if (info.Succeeded)
        {
            var v = info.Value;
            return new HdrInfo
            {
                Supported = v.AdvancedColorSupported && !v.AdvancedColorForceDisabled,
                Enabled = v.AdvancedColorEnabled,
                BitsPerColorChannel = v.BitsPerColorChannel,
                ColorEncoding = v.ColorEncoding.ToString(),
                SdrWhiteLevelNits = sdrNits,
            };
        }

        return new HdrInfo();
    }

    private static string? GetAdapterPathCached(Dictionary<ulong, string> cache, LUID adapterId)
    {
        var key = adapterId.ToUInt64();
        if (cache.TryGetValue(key, out var cached))
            return cached;
        var result = CcdApi.GetAdapterName(adapterId);
        if (!result.Succeeded)
            return null;
        cache[key] = result.Value.AdapterDevicePath;
        return result.Value.AdapterDevicePath;
    }

    private static ReplayPayload BuildReplayPayload(
        DISPLAYCONFIG_PATH_INFO[] paths,
        DISPLAYCONFIG_MODE_INFO[] modes,
        List<DisplayState> displays,
        Dictionary<ulong, string> adapterPathCache)
    {
        var byTarget = SafeIndex.By(displays, d => (d.Address.AdapterLuid, d.Address.TargetId),
            d => d.Identity.StableId, nameof(DisplayService));

        var replayPaths = new List<ReplayPath>(paths.Length);
        foreach (var p in paths)
        {
            // Also cache source adapter paths so the LUID map is complete.
            GetAdapterPathCached(adapterPathCache, p.SourceInfo.AdapterId);
            GetAdapterPathCached(adapterPathCache, p.TargetInfo.AdapterId);

            byTarget.TryGetValue((p.TargetInfo.AdapterId.ToUInt64(), p.TargetInfo.Id), out var stableId);
            replayPaths.Add(new ReplayPath
            {
                SourceAdapter = p.SourceInfo.AdapterId.ToUInt64(),
                SourceId = p.SourceInfo.Id,
                SourceModeInfoIdx = p.SourceInfo.ModeInfoIdx,
                SourceStatusFlags = p.SourceInfo.StatusFlags,
                TargetAdapter = p.TargetInfo.AdapterId.ToUInt64(),
                TargetId = p.TargetInfo.Id,
                TargetModeInfoIdx = p.TargetInfo.ModeInfoIdx,
                OutputTechnology = (uint)p.TargetInfo.OutputTechnology,
                Rotation = (uint)p.TargetInfo.Rotation,
                Scaling = (uint)p.TargetInfo.Scaling,
                RefreshNumerator = p.TargetInfo.RefreshRate.Numerator,
                RefreshDenominator = p.TargetInfo.RefreshRate.Denominator,
                ScanLineOrdering = (uint)p.TargetInfo.ScanLineOrdering,
                TargetAvailable = p.TargetInfo.TargetAvailable,
                TargetStatusFlags = p.TargetInfo.StatusFlags,
                Flags = p.Flags,
                MonitorStableId = stableId,
            });
        }

        var replayModes = new List<ReplayMode>(modes.Length);
        foreach (var m in modes)
        {
            var union = new byte[48];
            unsafe
            {
                fixed (byte* dst = union)
                {
                    var tmp = m;
                    Buffer.MemoryCopy((byte*)&tmp + 16, dst, 48, 48);
                }
            }
            replayModes.Add(new ReplayMode
            {
                InfoType = (uint)m.InfoType,
                Id = m.Id,
                Adapter = m.AdapterId.ToUInt64(),
                UnionBytes = Convert.ToBase64String(union),
            });
        }

        return new ReplayPayload
        {
            Paths = replayPaths,
            Modes = replayModes,
            AdapterPaths = adapterPathCache.ToDictionary(kv => kv.Key.ToString("X"), kv => kv.Value),
        };
    }

    /// <summary>Rebuilds native CCD arrays from a replay payload, translating stored adapter LUIDs to <paramref name="luidMap"/>.</summary>
    public static (DISPLAYCONFIG_PATH_INFO[] Paths, DISPLAYCONFIG_MODE_INFO[] Modes) ToNative(
        ReplayPayload replay, IReadOnlyDictionary<ulong, ulong> luidMap)
    {
        static LUID Translate(IReadOnlyDictionary<ulong, ulong> map, ulong stored)
        {
            var v = map.TryGetValue(stored, out var current) ? current : stored;
            return new LUID { LowPart = (uint)(v & 0xFFFFFFFF), HighPart = (int)(v >> 32) };
        }

        var paths = new DISPLAYCONFIG_PATH_INFO[replay.Paths.Count];
        for (var i = 0; i < paths.Length; i++)
        {
            var p = replay.Paths[i];
            paths[i] = new DISPLAYCONFIG_PATH_INFO
            {
                SourceInfo = new DISPLAYCONFIG_PATH_SOURCE_INFO
                {
                    AdapterId = Translate(luidMap, p.SourceAdapter),
                    Id = p.SourceId,
                    ModeInfoIdx = p.SourceModeInfoIdx,
                    StatusFlags = p.SourceStatusFlags,
                },
                TargetInfo = new DISPLAYCONFIG_PATH_TARGET_INFO
                {
                    AdapterId = Translate(luidMap, p.TargetAdapter),
                    Id = p.TargetId,
                    ModeInfoIdx = p.TargetModeInfoIdx,
                    OutputTechnology = (DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY)p.OutputTechnology,
                    Rotation = (DISPLAYCONFIG_ROTATION)p.Rotation,
                    Scaling = (DISPLAYCONFIG_SCALING)p.Scaling,
                    RefreshRate = new DISPLAYCONFIG_RATIONAL { Numerator = p.RefreshNumerator, Denominator = p.RefreshDenominator },
                    ScanLineOrdering = (DISPLAYCONFIG_SCANLINE_ORDERING)p.ScanLineOrdering,
                    TargetAvailable = p.TargetAvailable,
                    StatusFlags = p.TargetStatusFlags,
                },
                Flags = p.Flags,
            };
        }

        var modes = new DISPLAYCONFIG_MODE_INFO[replay.Modes.Count];
        for (var i = 0; i < modes.Length; i++)
        {
            var m = replay.Modes[i];
            var mode = new DISPLAYCONFIG_MODE_INFO
            {
                InfoType = (DISPLAYCONFIG_MODE_INFO_TYPE)m.InfoType,
                Id = m.Id,
                AdapterId = Translate(luidMap, m.Adapter),
            };
            var union = Convert.FromBase64String(m.UnionBytes);
            unsafe
            {
                fixed (byte* src = union)
                {
                    Buffer.MemoryCopy(src, (byte*)&mode + 16, 48, Math.Min(union.Length, 48));
                }
            }
            modes[i] = mode;
        }

        return (paths, modes);
    }
}
