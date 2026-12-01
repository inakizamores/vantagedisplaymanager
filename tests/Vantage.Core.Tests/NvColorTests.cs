using Vantage.Interop.Nvidia;
using Xunit;

namespace Vantage.Core.Tests;

/// <summary>
/// What a color-depth change writes to the NVIDIA driver. The driver keeps whatever it is given,
/// so a field that belongs to the current mode must not be written back.
/// </summary>
public class NvColorTests
{
    private static NvApi.NV_COLOR_DATA_V5 Read(byte colorimetry, byte format = 0, byte range = 0)
    {
        var data = NvApi.NV_COLOR_DATA_V5.Create(1);
        (data.ColorFormat, data.Colorimetry, data.DynamicRange) = (format, colorimetry, range);
        (data.Depth, data.SelectionPolicy, data.DesktopDepth) = (3, 1, 2);
        return data;
    }

    [Theory]
    [InlineData(0)] // RGB, as read in SDR
    [InlineData(2)] // YCC 709
    [InlineData(8)] // BT.2020 RGB, as read in HDR
    [InlineData(9)] // BT.2020 YCC
    public void DepthChange_NeverPinsTheColorimetryItRead(byte colorimetry) =>
        Assert.Equal(NvApi.ColorimetryAuto, NvApi.WithDepth(Read(colorimetry), 2).Colorimetry);

    [Theory]
    [InlineData(0, 0)] // RGB, full
    [InlineData(0, 1)] // RGB, limited
    [InlineData(1, 1)] // YCbCr 4:2:2, limited
    [InlineData(2, 0)] // YCbCr 4:4:4
    public void DepthChange_KeepsTheUsersFormatAndRange(byte format, byte range)
    {
        var written = NvApi.WithDepth(Read(8, format, range), 2);

        Assert.Equal(format, written.ColorFormat);
        Assert.Equal(range, written.DynamicRange);
        Assert.Equal(2u, written.DesktopDepth);
    }

    [Fact]
    public void DepthChange_IsAUserSetOfTheRequestedDepth()
    {
        var read = Read(0);
        var written = NvApi.WithDepth(read, 2);

        Assert.Equal(2, written.Cmd);
        Assert.Equal(2u, written.Depth);
        Assert.Equal(0u, written.SelectionPolicy);
        Assert.Equal(read.Version, written.Version);
        Assert.Equal(read.Size, written.Size);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(2, false)]
    [InlineData(7, false)]
    [InlineData(8, true)]
    [InlineData(9, true)]
    [InlineData(10, true)]
    [InlineData(0xFE, false)]
    [InlineData(0xFF, false)]
    public void Bt2020_IsRecognized(byte colorimetry, bool expected) =>
        Assert.Equal(expected, NvApi.IsBt2020Colorimetry(colorimetry));
}
