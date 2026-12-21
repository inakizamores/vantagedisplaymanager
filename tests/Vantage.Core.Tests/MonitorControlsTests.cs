using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Vantage.Core.Models;
using Vantage.Core.Services;
using Vantage.Interop.Ccd;
using Vantage.Interop.Ddc;
using Xunit;

namespace Vantage.Core.Tests;

/// <summary>
/// Issues #18 and #19: brightness and input switching over DDC/CI. The worker is driven against
/// simulated monitors — a well-behaved one, one that is slow, one that never answers, one that
/// refuses, one whose handle goes stale — since a real monitor can't be made to misbehave on cue.
/// </summary>
[Collection(TimingSensitiveCollection.Name)]
public class MonitorControlsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vantage-ddc-" + Guid.NewGuid().ToString("N"));

    public MonitorControlsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ---- A simulated DDC/CI bus -----------------------------------------------------------

    private sealed class FakeMonitor
    {
        public required string Key { get; init; }
        public uint Max { get; init; } = 50;
        public uint Brightness { get; set; } = 38;
        public uint Input { get; set; } = 0x11;
        public string? Caps { get; init; }
        public bool AnswersDdc { get; init; } = true;
        public bool RefusesWrites { get; init; }
        public int DelayMs { get; init; }
        /// <summary>While unset, every call to this monitor blocks — a monitor that hangs the bus.</summary>
        public ManualResetEventSlim Gate { get; } = new(true);
        public ConcurrentQueue<(byte Code, uint Value, long AtMs)> Writes { get; } = new();
        public int Reads;
    }

    private sealed class FakeBus : IMonitorBus
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        public List<FakeMonitor> Monitors { get; } = [];
        public int Enumerations;
        /// <summary>Handles from enumerations before this number are stale (a re-plugged monitor).</summary>
        public int StaleBefore;
        public int Released;

        private readonly ConcurrentDictionary<IntPtr, (FakeMonitor Monitor, int Generation)> _handles = new();
        private int _next = 1;

        public IReadOnlyList<(string Key, IntPtr Handle)> Enumerate()
        {
            var generation = Interlocked.Increment(ref Enumerations);
            return Monitors.Select(m =>
            {
                var h = new IntPtr(Interlocked.Increment(ref _next));
                _handles[h] = (m, generation);
                return (m.Key, h);
            }).ToList();
        }

        public void Release(IntPtr handle) => Interlocked.Increment(ref Released);

        private FakeMonitor? Resolve(IntPtr handle, out bool stale)
        {
            var (m, generation) = _handles[handle];
            stale = generation < StaleBefore;
            m.Gate.Wait();
            if (m.DelayMs > 0)
                Thread.Sleep(m.DelayMs);
            return m;
        }

        public VcpValue? Get(IntPtr handle, byte code, out int error)
        {
            var m = Resolve(handle, out var stale)!;
            Interlocked.Increment(ref m.Reads);
            error = 0;
            if (!m.AnswersDdc || stale)
            {
                error = unchecked((int)0xC026258D);
                return null;
            }
            return code switch
            {
                0x10 => new VcpValue(m.Brightness, m.Max),
                0x60 => new VcpValue(m.Input, 0),
                _ => null,
            };
        }

        public bool Set(IntPtr handle, byte code, uint value, out int error)
        {
            var m = Resolve(handle, out var stale)!;
            error = 0;
            if (!m.AnswersDdc || stale || m.RefusesWrites)
            {
                error = unchecked((int)0xC0262584);
                return false;
            }
            m.Writes.Enqueue((code, value, _clock.ElapsedMilliseconds));
            if (code == 0x10) m.Brightness = value;
            if (code == 0x60) m.Input = value;
            return true;
        }

        public string? Capabilities(IntPtr handle) => Resolve(handle, out _)!.Caps;
    }

    private MonitorControlSafety Safety() => new(Path.Combine(_dir, "monitor-controls.json"));

    private MonitorControls Controls(FakeBus bus, MonitorControlSafety? safety = null, int timeoutMs = 1500) =>
        new(safety ?? Safety(), bus, TimeSpan.FromMilliseconds(timeoutMs), TimeSpan.FromMilliseconds(timeoutMs * 2));

    private static DisplayState Display(string key, string name = "Monitor", string tech = "Hdmi", bool hdr = false) => new()
    {
        Identity = new MonitorIdentity { StableId = key + "_SN", DeviceInstanceId = key, FriendlyName = name },
        Address = new CcdAddress { AdapterLuid = 1, SourceId = 0, TargetId = 1 },
        GdiDeviceName = @"\\.\DISPLAY1",
        AdapterDevicePath = @"\\?\PCI#GPU",
        OutputTechnology = tech,
        Width = 2560,
        Height = 1440,
        RefreshMillihertz = 60000,
        Rotation = DisplayRotation.Landscape,
        Hdr = hdr ? new HdrInfo { Supported = true, Enabled = true, SdrWhiteLevelNits = 280 } : new HdrInfo(),
    };

    private const string G9 = @"DISPLAY\SAM7463\5&35454913&0&UID4352";
    private const string Dell = @"DISPLAY\DEL41B9\5&1F256FFA&0&UID4353";

    // ---- Reading ----------------------------------------------------------------------------

    [Fact]
    public async Task Brightness_IsScaledFromTheMonitorsOwnRange()
    {
        // The real G9 answered 38 of 50 — that is 76%, not 38%.
        var bus = new FakeBus { Monitors = { new FakeMonitor { Key = G9, Max = 50, Brightness = 38 } } };
        var state = await Controls(bus).ReadOneAsync(Display(G9, "Odyssey G93SC"));

        Assert.Equal(BrightnessKind.Monitor, state.Brightness);
        Assert.Equal(76, state.BrightnessPercent);
        Assert.True(state.CanSwitchInput);
        Assert.Equal(0x11u, state.CurrentInput);
        Assert.Null(state.Note);
    }

    [Fact]
    public async Task Inputs_AreListedFromTheCapabilitiesString_OnlyWhenAskedFor()
    {
        var bus = new FakeBus
        {
            Monitors =
            {
                new FakeMonitor
                {
                    Key = G9,
                    Caps = "(prot(monitor)type(LCD)model(G9)cmds(01 02 03 07 0C E3 F3)vcp(02 04 05 08 10 12 14(05 08 0B) 16 18 1A 52 60( 11 12 0F) AC AE B2 B6 C6 C8 C9 D6(01 04 05) DF)mccs_ver(2.1))",
                },
            },
        };
        var controls = Controls(bus);

        var quick = await controls.ReadOneAsync(Display(G9));
        Assert.Empty(quick.ListedInputs);

        var full = await controls.ReadOneAsync(Display(G9), askForInputs: true);
        Assert.Equal([0x11u, 0x12u, 0x0Fu], full.ListedInputs);

        // Cached: the next quick read still knows them.
        Assert.Equal([0x11u, 0x12u, 0x0Fu], (await controls.ReadOneAsync(Display(G9))).ListedInputs);
    }

    [Fact]
    public async Task AMonitorWithoutDdc_SaysWhy_AndOffersNoSlider()
    {
        // The AV receiver on the real machine fails every VCP read.
        var bus = new FakeBus { Monitors = { new FakeMonitor { Key = G9, AnswersDdc = false } } };
        var state = await Controls(bus).ReadOneAsync(Display(G9));

        Assert.Equal(BrightnessKind.None, state.Brightness);
        Assert.False(state.CanSwitchInput);
        Assert.Contains("DDC/CI switched on in its own menu", state.Note);
    }

    [Fact]
    public async Task AMonitorDxvaDoesNotList_IsReportedUnreachable()
    {
        var bus = new FakeBus { Monitors = { new FakeMonitor { Key = Dell } } };
        var state = await Controls(bus).ReadOneAsync(Display(G9));

        Assert.Equal(BrightnessKind.None, state.Brightness);
        Assert.Contains("Couldn't reach", state.Note);
    }

    [Fact]
    public async Task InHdr_TheSliderIsSdrContentBrightness()
    {
        var bus = new FakeBus { Monitors = { new FakeMonitor { Key = G9 } } };
        var state = await Controls(bus).ReadOneAsync(Display(G9, hdr: true));

        Assert.Equal(BrightnessKind.SdrContent, state.Brightness);
        Assert.Equal(50, state.BrightnessPercent); // 280 nits sits halfway along 80–480
        Assert.True(state.CanSwitchInput);         // inputs still go over DDC/CI
    }

    // ---- Writing ----------------------------------------------------------------------------

    [Fact]
    public async Task SetBrightnessAsync_WritesTheMonitorsScale_AndReadsItBack()
    {
        var monitor = new FakeMonitor { Key = G9, Max = 50 };
        var bus = new FakeBus { Monitors = { monitor } };

        Assert.True(await Controls(bus).SetBrightnessAsync(Display(G9), 50));
        Assert.Equal((byte)0x10, monitor.Writes.Single().Code);
        Assert.Equal(25u, monitor.Writes.Single().Value);
    }

    [Fact]
    public async Task DraggingASlider_SendsOnlyAFewWrites_AndAlwaysEndsOnTheLastValue()
    {
        // Each write takes 60 ms, like a real monitor. A drag produces 101 values in a burst.
        var monitor = new FakeMonitor { Key = G9, Max = 100, DelayMs = 60 };
        var bus = new FakeBus { Monitors = { monitor } };
        var controls = Controls(bus);
        var landed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        controls.BrightnessApplied += (_, pct) => { if (pct == 100) landed.TrySetResult(pct); };

        var display = Display(G9);
        for (var p = 0; p <= 100; p++)
            controls.SetBrightness(display, p);

        Assert.Equal(100, await landed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        var writes = monitor.Writes.ToList();
        Assert.InRange(writes.Count, 1, 6);
        Assert.Equal(100u, writes[^1].Value);
        Assert.Equal(100u, monitor.Brightness);
    }

    [Fact]
    public async Task WritesToOneMonitor_AreSpacedOut()
    {
        var monitor = new FakeMonitor { Key = G9, Max = 100 };
        var bus = new FakeBus { Monitors = { monitor } };
        var controls = Controls(bus);

        foreach (var p in new[] { 10, 20, 30, 40 })
            Assert.True(await controls.SetBrightnessAsync(Display(G9), p));

        var at = monitor.Writes.Select(w => w.AtMs).ToList();
        for (var i = 1; i < at.Count; i++)
            Assert.True(at[i] - at[i - 1] >= MonitorControls.WriteSpacing.TotalMilliseconds - 15, $"writes {at[i - 1]} → {at[i]} ms");
    }

    [Fact]
    public async Task AStaleHandle_IsReplacedAndTheWriteRetried()
    {
        var monitor = new FakeMonitor { Key = G9, Max = 100 };
        var bus = new FakeBus { Monitors = { monitor } };
        var controls = Controls(bus);
        await controls.ReadOneAsync(Display(G9)); // caches a handle

        bus.StaleBefore = bus.Enumerations + 1;   // the monitor was re-plugged: old handles are dead
        Assert.True(await controls.SetBrightnessAsync(Display(G9), 40));
        Assert.Equal(2, bus.Enumerations);
        Assert.Equal(40u, monitor.Brightness);
    }

    [Fact]
    public async Task SwitchingInput_SendsVcp60WithTheLowByte()
    {
        var monitor = new FakeMonitor { Key = G9 };
        var bus = new FakeBus { Monitors = { monitor } };

        Assert.Null(await Controls(bus).SetInputAsync(Display(G9), 0x0F));
        Assert.Equal(((byte)0x60, 0x0Fu), (monitor.Writes.Single().Code, monitor.Writes.Single().Value));
    }

    [Fact]
    public async Task ARefusedInputSwitch_SaysSo()
    {
        var bus = new FakeBus { Monitors = { new FakeMonitor { Key = G9, RefusesWrites = true } } };
        var problem = await Controls(bus).SetInputAsync(Display(G9), 0x12);

        Assert.Contains("refused", problem);
    }

    // ---- Misbehaving monitors -------------------------------------------------------------

    [Fact]
    public async Task AHungMonitor_IsAbandoned_AndDoesNotTakeTheOthersDown()
    {
        var stuck = new FakeMonitor { Key = Dell };
        var fine = new FakeMonitor { Key = G9 };
        var bus = new FakeBus { Monitors = { stuck, fine } };
        var controls = Controls(bus, timeoutMs: 400);
        await controls.ReadOneAsync(Display(G9)); // handles enumerated while all is well

        stuck.Gate.Reset(); // from now on the Dell never answers
        try
        {
            var clock = Stopwatch.StartNew();
            var hung = controls.SetBrightnessAsync(Display(Dell, "Dell"), 30);
            var queuedBehind = controls.ReadOneAsync(Display(G9, "G9")); // waits in line behind the hung call

            Assert.False(await hung);
            var other = await queuedBehind;
            Assert.True(clock.ElapsedMilliseconds < 3000, $"took {clock.ElapsedMilliseconds} ms");

            // The healthy monitor still answers, and is not blamed for the wait.
            Assert.Equal(BrightnessKind.Monitor, other.Brightness);
            Assert.Equal(BrightnessKind.Monitor, (await controls.ReadOneAsync(Display(G9))).Brightness);

            // The hung one is left alone for the session — no new call reaches it.
            var reads = stuck.Reads;
            var again = await controls.ReadOneAsync(Display(Dell, "Dell"));
            Assert.Contains("Brightness sliders → Retry", again.Note);
            Assert.Equal("it stopped answering DDC/CI earlier", await controls.SetInputAsync(Display(Dell), 0x11));
            Assert.Equal(reads, stuck.Reads);
        }
        finally
        {
            stuck.Gate.Set();
        }
    }

    [Fact]
    public async Task ASlowCapabilitiesRead_DoesNotMakeTheMonitorQueuedBehindItLookDead()
    {
        // Capabilities can take seconds; the next monitor's time limit starts when its own call does.
        var slow = new FakeMonitor { Key = Dell, Caps = "vcp(10 60(11 12))", DelayMs = 250 };
        var fine = new FakeMonitor { Key = G9 };
        var bus = new FakeBus { Monitors = { slow, fine } };
        var controls = Controls(bus, timeoutMs: 600);

        var first = controls.ReadOneAsync(Display(Dell), askForInputs: true); // ~750 ms in all
        var second = controls.ReadOneAsync(Display(G9));

        Assert.Equal([0x11u, 0x12u], (await first).ListedInputs);
        Assert.Equal(BrightnessKind.Monitor, (await second).Brightness);
    }

    [Fact]
    public async Task AMonitorThatWasBeingProbedWhenTheAppDied_IsLeftAlone_UntilRetry()
    {
        var path = Path.Combine(_dir, "monitor-controls.json");
        // The previous run wrote the probe marker and never cleared it.
        new MonitorControlSafety(path).BeginProbe(G9.ToUpperInvariant());

        var restarted = new MonitorControlSafety(path);
        Assert.True(restarted.IsUnresponsive(G9));

        var monitor = new FakeMonitor { Key = G9 };
        var bus = new FakeBus { Monitors = { monitor } };
        var controls = Controls(bus, restarted);
        var state = await controls.ReadOneAsync(Display(G9));
        Assert.Equal(BrightnessKind.None, state.Brightness);
        Assert.Equal(0, monitor.Reads);
        Assert.False(await controls.SetBrightnessAsync(Display(G9), 50));

        controls.Retry();
        Assert.False(new MonitorControlSafety(path).IsUnresponsive(G9));
        Assert.Equal(BrightnessKind.Monitor, (await controls.ReadOneAsync(Display(G9))).Brightness);
    }

    [Fact]
    public async Task ANormalProbe_LeavesNoMarkerBehind()
    {
        var path = Path.Combine(_dir, "monitor-controls.json");
        var bus = new FakeBus { Monitors = { new FakeMonitor { Key = G9 } } };
        await Controls(bus, new MonitorControlSafety(path)).ReadOneAsync(Display(G9));

        Assert.False(File.Exists(path));
        Assert.Empty(new MonitorControlSafety(path).Unresponsive);
    }

    [Fact]
    public void AProbeStillRunningInAnotherProcess_IsNotMistakenForACrash()
    {
        // The app and vantagectl can run side by side; a live process's marker is not a crash.
        var path = Path.Combine(_dir, "monitor-controls.json");
        using var other = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 > nul")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        })!;
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(new { Unresponsive = Array.Empty<string>(), Probing = new[] { new { Key = "X", Process = other.Id } } }));
            Assert.False(new MonitorControlSafety(path).IsUnresponsive("X"));

            other.Kill();
            other.WaitForExit();
            Assert.True(new MonitorControlSafety(path).IsUnresponsive("X"));
        }
        finally
        {
            if (!other.HasExited)
                other.Kill();
        }
    }

    [Fact]
    public void EveryMonitorBeingProbedInACrash_IsRemembered_AndFinishingOneLeavesTheOthersMarked()
    {
        var path = Path.Combine(_dir, "monitor-controls.json");
        var safety = new MonitorControlSafety(path);
        safety.BeginProbe(G9);
        safety.BeginProbe(Dell);  // a hung call on G9, then a first contact with Dell
        safety.EndProbe(Dell);    // Dell answered; G9 never did

        var restarted = new MonitorControlSafety(path);
        Assert.True(restarted.IsUnresponsive(G9));
        Assert.False(restarted.IsUnresponsive(Dell));
    }

    [Fact]
    public async Task AStaleHandle_IsReplacedForAnInputSwitchToo()
    {
        // After a profile changes the arrangement, the handles from before can be dead.
        var monitor = new FakeMonitor { Key = G9 };
        var bus = new FakeBus { Monitors = { monitor } };
        var controls = Controls(bus);
        await controls.ReadOneAsync(Display(G9));

        bus.StaleBefore = bus.Enumerations + 1;
        Assert.Null(await controls.SetInputAsync(Display(G9), 0x11));
        Assert.Equal(0x11u, monitor.Input);
    }

    [Fact]
    public async Task AStaleHandle_IsReplacedForAReadToo()
    {
        var monitor = new FakeMonitor { Key = G9 };
        var bus = new FakeBus { Monitors = { monitor } };
        var controls = Controls(bus);
        await controls.ReadOneAsync(Display(G9));

        bus.StaleBefore = bus.Enumerations + 1;
        Assert.Equal(BrightnessKind.Monitor, (await controls.ReadOneAsync(Display(G9))).Brightness);
    }

    [Fact]
    public async Task ABrightnessAppliedHandler_CanCallBackIn()
    {
        // Raised outside the lock: a handler setting another monitor must not deadlock.
        var g9 = new FakeMonitor { Key = G9 };
        var dell = new FakeMonitor { Key = Dell };
        var bus = new FakeBus { Monitors = { g9, dell } };
        var controls = Controls(bus);
        var done = new TaskCompletionSource();
        controls.BrightnessApplied += (id, pct) =>
        {
            if (id == G9 + "_SN")
                controls.SetBrightness(Display(Dell), pct);
            else
                done.TrySetResult();
        };

        controls.SetBrightness(Display(G9), 30);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(30u, dell.Brightness * 100 / dell.Max);
    }

    [Fact]
    public void ADamagedSafetyFile_IsIgnored()
    {
        var path = Path.Combine(_dir, "monitor-controls.json");
        File.WriteAllText(path, "{ not json");
        Assert.Empty(new MonitorControlSafety(path).Unresponsive);
    }

    [Fact]
    public void TheSharedTimeLimits_AreRealDurations()
    {
        // Regression: Shared was once built before these statics were initialized, so every real
        // DDC call had a 0 s limit and every monitor read as unreachable — while these tests,
        // which pass their own limits, stayed green.
        Assert.True(MonitorControls.CallTimeout >= TimeSpan.FromSeconds(1));
        Assert.True(MonitorControls.CapabilitiesTimeout > MonitorControls.CallTimeout);
        Assert.True(MonitorControls.WriteSpacing > TimeSpan.Zero);
        _ = new MonitorControls(Safety()); // the production constructor accepts them
        Assert.Throws<ArgumentOutOfRangeException>(() => new MonitorControls(Safety(), new FakeBus(), TimeSpan.Zero, TimeSpan.FromSeconds(1)));
    }

    // ---- Capabilities strings and input names ----------------------------------------------

    [Fact]
    public void Capabilities_ParsesNestedValues()
    {
        var caps = VcpCapabilities.Parse("(prot(monitor)type(LCD)model(X)cmds(01 02)vcp(02 10 12 60(0F 11 12) D6(01 04 05))mccs_ver(2.2))")!;
        Assert.Equal([0x0Fu, 0x11u, 0x12u], caps[0x60]);
        Assert.Equal([1u, 4u, 5u], caps[0xD6]);
        Assert.Empty(caps[0x10]);
        Assert.False(caps.ContainsKey(0x01)); // cmds() isn't vcp()
    }

    [Fact]
    public void Capabilities_CopesWithCodesAndValuesRunTogether()
    {
        var caps = VcpCapabilities.Parse("vcp(021012 60(0F1112)B6)")!;
        Assert.True(caps.ContainsKey(0x02) && caps.ContainsKey(0x10) && caps.ContainsKey(0x12) && caps.ContainsKey(0xB6));
        Assert.Equal([0x0Fu, 0x11u, 0x12u], caps[0x60]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("(prot(monitor)type(LCD))")]
    public void Capabilities_WithoutAVcpSection_IsNull(string? text) => Assert.Null(VcpCapabilities.Parse(text));

    [Fact]
    public void Capabilities_Truncated_DoesNotThrow()
    {
        var caps = VcpCapabilities.Parse("(vcp(10 12 60(11 12")!;
        Assert.Contains((byte)0x60, caps.Keys);
    }

    [Theory]
    [InlineData("HDMI 1", 0x11u)]
    [InlineData("hdmi2", 0x12u)]
    [InlineData("hdmi", 0x11u)]
    [InlineData("dp1", 0x0Fu)]
    [InlineData("DisplayPort 2", 0x10u)]
    [InlineData("dp", 0x0Fu)]
    [InlineData("usbc", 0x1Bu)]
    [InlineData("USB-C", 0x1Bu)]
    [InlineData("0x11", 0x11u)]
    [InlineData("x0f", 0x0Fu)]
    [InlineData("17", 0x11u)]
    public void Input_ParsesNamesAndValues(string text, uint expected) => Assert.Equal(expected, VcpCapabilities.ParseInput(text));

    [Theory]
    [InlineData("banana")]
    [InlineData("0x1FF")]
    [InlineData("0")]
    [InlineData("")]
    public void Input_RejectsNonsense(string text) => Assert.Null(VcpCapabilities.ParseInput(text));

    [Fact]
    public void InputName_UsesTheLowByte()
    {
        Assert.Equal("HDMI 1", VcpCapabilities.InputName(0x0111));
        Assert.Equal("Input 0x05", VcpCapabilities.InputName(0x05));
    }

    [Fact]
    public void SdrContentBrightness_MapsLikeWindowsSlider()
    {
        Assert.Equal(80, MonitorControls.PercentToNits(0));
        Assert.Equal(280, MonitorControls.PercentToNits(50));
        Assert.Equal(480, MonitorControls.PercentToNits(100));
        for (var p = 0; p <= 100; p++)
            Assert.InRange(MonitorControls.NitsToPercent(MonitorControls.PercentToNits(p)), p - 1, p + 1);
        Assert.Equal(0, MonitorControls.NitsToPercent(40));
        Assert.Equal(100, MonitorControls.NitsToPercent(1000));
    }

    // ---- Profiles: what is sent before the switch, what after (issue #19) -------------------

    private static DisplayState Screen(string serial, uint target, int x) => new()
    {
        Identity = new MonitorIdentity
        {
            StableId = "DEL41B9_" + serial,
            DeviceInstanceId = @"DISPLAY\DEL41B9\5&1&0&UID" + target,
            FriendlyName = "Dell " + serial,
        },
        Address = new CcdAddress { AdapterLuid = 7, SourceId = target % 8, TargetId = target },
        GdiDeviceName = @"\\.\DISPLAY" + target % 8,
        AdapterDevicePath = @"\\?\PCI#GPU",
        OutputTechnology = "DisplayPortExternal",
        PositionX = x,
        Width = 2560,
        Height = 1440,
        RefreshMillihertz = 60000,
        Rotation = DisplayRotation.Landscape,
    };

    private static VantageProfile Profile(IEnumerable<DisplayState> on, IEnumerable<DisplayState> off, List<MonitorAction> actions) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Mac mode",
        Displays = on.Select(d => new ProfileDisplay { Identity = d.Identity, Width = d.Width, Height = d.Height, RefreshMillihertz = 60000, PositionX = d.PositionX })
            .Concat(off.Select(d => new ProfileDisplay { Identity = d.Identity, Enabled = false }))
            .ToList(),
        Replay = new ReplayPayload { Paths = [], Modes = [], AdapterPaths = [] },
        MonitorActions = actions,
    };

    [Fact]
    public void AMonitorTheProfileSwitchesOff_GetsItsInputSwitchBeforeItLeaves()
    {
        // #19: five monitors, the profile keeps two for Windows and hands three to the Mac.
        var screens = Enumerable.Range(1, 5).Select(i => Screen("S" + i, (uint)(4350 + i), (i - 1) * 2560)).ToArray();
        var actions = new List<MonitorAction>
        {
            new() { Identity = screens[2].Identity, InputSource = 0x0F },
            new() { Identity = screens[3].Identity, InputSource = 0x0F },
            new() { Identity = screens[4].Identity, InputSource = 0x10, BrightnessPercent = 70 },
            new() { Identity = screens[0].Identity, BrightnessPercent = 30 },
        };
        var profile = Profile(screens[..2], screens[2..], actions);
        var now = new SystemSnapshot
        {
            CapturedAt = DateTimeOffset.Now,
            Displays = screens,
            Replay = new ReplayPayload { Paths = [], Modes = [], AdapterPaths = [] },
        };

        var (before, after) = ApplyEngine.PlanMonitorActions(profile, actions, ProfileMatcher.Match(profile, now), now);

        Assert.Equal(["Dell S3", "Dell S4", "Dell S5"], before.Select(b => b.Live.Identity.FriendlyName));
        Assert.Equal(["Dell S1"], after.Select(a => a.Identity.FriendlyName));
    }

    [Fact]
    public void AMonitorTheProfileSwitchesOn_GetsItsSettingsAfterwards()
    {
        // Back from the Mac: the three monitors are on another input, so Windows can't see them.
        var screens = Enumerable.Range(1, 5).Select(i => Screen("S" + i, (uint)(4350 + i), (i - 1) * 2560)).ToArray();
        var actions = new List<MonitorAction>
        {
            new() { Identity = screens[2].Identity, InputSource = 0x11 },
            new() { Identity = screens[0].Identity, BrightnessPercent = 80 },
        };
        var profile = Profile(screens, [], actions);
        var now = new SystemSnapshot
        {
            CapturedAt = DateTimeOffset.Now,
            Displays = screens[..2],
            Replay = new ReplayPayload { Paths = [], Modes = [], AdapterPaths = [] },
        };

        var (before, after) = ApplyEngine.PlanMonitorActions(profile, actions, ProfileMatcher.Match(profile, now), now);

        Assert.Empty(before);
        Assert.Equal(2, after.Count);
    }

    [Fact]
    public void AConnectedMonitorOutsideTheProfile_IsSetBeforeTheSwitch()
    {
        var screens = Enumerable.Range(1, 2).Select(i => Screen("S" + i, (uint)(4350 + i), (i - 1) * 2560)).ToArray();
        var actions = new List<MonitorAction> { new() { Identity = screens[1].Identity, InputSource = 0x12 } };
        var profile = Profile(screens[..1], [], actions);
        var now = new SystemSnapshot
        {
            CapturedAt = DateTimeOffset.Now,
            Displays = screens,
            Replay = new ReplayPayload { Paths = [], Modes = [], AdapterPaths = [] },
        };

        var (before, _) = ApplyEngine.PlanMonitorActions(profile, actions, ProfileMatcher.Match(profile, now), now);

        Assert.Equal("Dell S2", before.Single().Live.Identity.FriendlyName);
    }

    [Fact]
    public void Find_PrefersStableId_ThenPnpPath_ThenAUniqueModel()
    {
        var a = Screen("S1", 4351, 0);
        var b = Screen("S2", 4352, 2560);
        var displays = new[] { a, b };

        Assert.Same(b, ProfileMatcher.Find(b.Identity, displays));
        Assert.Same(a, ProfileMatcher.Find(a.Identity with { StableId = "DEL41B9_OTHER" }, displays));
        // Saved under a resolver-suffixed id the monitor no longer carries: its EDID id still finds it.
        Assert.Same(a, ProfileMatcher.Find(new MonitorIdentity { StableId = "DEL41B9_S1#UID9999", DeviceInstanceId = "" }, displays));

        // Two identical panels (#9) and nothing exact to go on: don't guess.
        var twin1 = a with { Identity = a.Identity with { StableId = "DEL41B9_S1#UID4351" } };
        var twin2 = b with { Identity = b.Identity with { StableId = "DEL41B9_S1#UID4352" } };
        Assert.Null(ProfileMatcher.Find(new MonitorIdentity { StableId = "DEL41B9_S1", DeviceInstanceId = "" }, [twin1, twin2]));
    }

    [Fact]
    public void ASettingForOneOfIdenticalTwins_GoesToTheTwinTheProfileDrives()
    {
        // #9: two identical panels. The matcher paired the profile's entry with the twin on the
        // right; the setting follows that pairing, not whichever twin an id lookup finds first.
        var left = Screen("S1", 4351, 0);
        var right = Screen("S2", 4352, 2560);
        var profile = Profile([left], [], []);
        var action = new MonitorAction { Identity = left.Identity, InputSource = 0x11 };
        var match = new ProfileMatchResult
        {
            ProfileId = profile.Id,
            Displays = [new DisplayMatchResult { ProfileIdentity = left.Identity, LiveStableId = right.Identity.StableId, Kind = DisplayMatchKind.Match }],
        };

        Assert.Same(right, ApplyEngine.LiveFor(action, profile, match, [left, right]));
        // A monitor outside the profile is still found by its id.
        var outside = new MonitorAction { Identity = right.Identity, BrightnessPercent = 10 };
        Assert.Same(right, ApplyEngine.LiveFor(outside, profile, match, [left, right]));
    }

    [Fact]
    public void TheRollback_DoesNotExpectAMonitorHandedToAnotherInput()
    {
        // It may have dropped off the cable; a rollback demanding it back would refuse outright.
        var a = Screen("S1", 4351, 0);
        var b = Screen("S2", 4352, 2560);
        ReplayPath Path(DisplayState d) => new()
        {
            SourceAdapter = 7, SourceId = d.Address.SourceId, SourceModeInfoIdx = 0, SourceStatusFlags = 0,
            TargetAdapter = 7, TargetId = d.Address.TargetId, TargetModeInfoIdx = 1, OutputTechnology = 10,
            Rotation = 1, Scaling = 1, RefreshNumerator = 60, RefreshDenominator = 1, ScanLineOrdering = 1,
            TargetAvailable = 1, TargetStatusFlags = 1, Flags = 1, MonitorStableId = d.Identity.StableId,
        };
        var rollback = Profile([a, b], [], []) with
        {
            Replay = new ReplayPayload { Paths = [Path(a), Path(b)], Modes = [], AdapterPaths = [] },
        };

        var trimmed = ApplyEngine.Without(rollback, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { b.Identity.StableId })!;

        Assert.Equal([a.Identity.StableId], trimmed.Displays.Select(d => d.Identity.StableId));
        Assert.Equal([a.Identity.StableId], trimmed.Replay.Paths.Select(p => p.MonitorStableId));
        Assert.Same(rollback, ApplyEngine.Without(rollback, new HashSet<string>()));
    }

    [Fact]
    public void ADamagedMonitorSetting_DoesNotMakeTheProfileFileUnreadable()
    {
        var file = Path.Combine(_dir, "profiles.json");
        var store = new ProfileStore(file);
        var screen = Screen("S1", 4351, 0);
        store.Upsert(Profile([screen], [], [new MonitorAction { Identity = screen.Identity, InputSource = 0x11 }]));

        // Someone edits the file by hand and loses an entry's identity.
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))!;
        var action = json["profiles"]![0]!["monitorActions"]![0]!.AsObject();
        action.Remove("identity");
        File.WriteAllText(file, json.ToJsonString());

        var loaded = new ProfileStore(file).Load().Profiles.Single();
        Assert.True(loaded.MonitorActions!.Single().IsEmpty);
    }

    // ---- Stored profiles ----------------------------------------------------------------------

    [Fact]
    public void ProfilesWithoutMonitorSettings_StillLoad_AndNewOnesRoundTrip()
    {
        var file = Path.Combine(_dir, "profiles.json");
        var store = new ProfileStore(file);
        var screen = Screen("S1", 4351, 0);
        var plain = Profile([screen], [], []) with { MonitorActions = null };
        store.Upsert(plain);

        var json = File.ReadAllText(file);
        Assert.DoesNotContain("monitorActions\": [", json);

        var withSettings = store.Load().Profiles.Single();
        Assert.Null(withSettings.MonitorActions);

        withSettings.MonitorActions = [new MonitorAction { Identity = screen.Identity, InputSource = 0x11, BrightnessPercent = 40 }];
        store.Upsert(withSettings);

        var back = new ProfileStore(file).Load().Profiles.Single().MonitorActions!.Single();
        Assert.Equal(0x11u, back.InputSource);
        Assert.Equal(40, back.BrightnessPercent);
        Assert.Equal(screen.Identity.StableId, back.Identity.StableId);
        Assert.DoesNotContain("isEmpty", File.ReadAllText(file), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void OverwritingAProfile_KeepsItsMonitorSettings()
    {
        var file = Path.Combine(_dir, "profiles.json");
        var store = new ProfileStore(file);
        var screen = Screen("S1", 4351, 0);
        var profile = Profile([screen], [], [new MonitorAction { Identity = screen.Identity, InputSource = 0x0F }]);
        store.Upsert(profile);

        Assert.True(store.Overwrite(profile.Id, Profile([Screen("S2", 4352, 0)], [], [])));

        Assert.Equal(0x0Fu, store.Load().Profiles.Single().MonitorActions!.Single().InputSource);
    }
}
