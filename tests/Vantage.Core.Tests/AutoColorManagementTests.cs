using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Vantage.Core.Models;
using Vantage.Core.Services;
using Xunit;

namespace Vantage.Core.Tests;

/// <summary>Windows' "Automatically manage color for apps" (ACM) travels with a profile.</summary>
public class AutoColorManagementTests
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static SystemSnapshot Snapshot(bool hdr, bool? autoColor)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "snapshot-xg438q-triple.json");
        var snapshot = JsonSerializer.Deserialize<SystemSnapshot>(File.ReadAllText(path), Json)!;
        return snapshot with
        {
            Displays = snapshot.Displays
                .Select(d => d with { Hdr = d.Hdr with { Supported = true, Enabled = hdr, AutoColorManagement = autoColor } })
                .ToList(),
        };
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    // HDR profiles record it too: Windows takes the switch in HDR and uses it once HDR goes off.
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void Capture_RecordsTheSetting(bool hdr, bool on)
    {
        var profile = ProfileStore.FromSnapshot(Snapshot(hdr, autoColor: on), "profile");
        Assert.All(profile.Displays, d => Assert.Equal(on, d.AutoColorManagement));
    }

    [Fact]
    public void Capture_WithoutWideColor_LeavesItAlone()
    {
        var profile = ProfileStore.FromSnapshot(Snapshot(hdr: false, autoColor: null), "old windows");
        Assert.All(profile.Displays, d => Assert.Null(d.AutoColorManagement));
    }

    [Fact]
    public void Variant_WithoutOverride_KeepsWhatTheDisplayHasNow()
    {
        var snapshot = Snapshot(hdr: false, autoColor: false);
        var profile = ProfileVariantBuilder.Build(snapshot, "variant",
            [new DisplayOverride { StableId = snapshot.Displays[0].Identity.StableId }]);
        Assert.All(profile.Displays, d => Assert.False(d.AutoColorManagement));
    }

    [Fact]
    public void OldProfileFile_ReadsAsLeaveItAlone()
    {
        // Profiles saved before this field existed must not start switching anything.
        var json = """{"identity":{"stableId":"X","deviceInstanceId":"X"},"hdrEnabled":false,"colorDepthBpc":8}""";
        var display = JsonSerializer.Deserialize<ProfileDisplay>(json, Json)!;
        Assert.Null(display.AutoColorManagement);
    }
}
