using BTFX.Services.Implementations;
using Xunit;

namespace BTFX.Tests;

public class DahengRecordingPreviewTests
{
    [Theory]
    [InlineData(2048, 1536, false, 640, 480)]
    [InlineData(2048, 1536, true, 480, 640)]
    [InlineData(1920, 1080, false, 640, 360)]
    [InlineData(320, 240, false, 320, 240)]
    public void PreviewSizeIsBoundedWithoutUpscaling(int width, int height, bool rotated, int expectedWidth, int expectedHeight)
    {
        Assert.Equal((expectedWidth, expectedHeight), DahengRecordingPreviewPixels.GetSize(width, height, rotated));
    }

    [Theory]
    [InlineData(false, false, new byte[] { 1, 2, 3, 4, 5, 6 })]
    [InlineData(false, true, new byte[] { 4, 5, 6, 1, 2, 3 })]
    [InlineData(true, false, new byte[] { 4, 1, 5, 2, 6, 3 })]
    [InlineData(true, true, new byte[] { 6, 3, 5, 2, 4, 1 })]
    public void PreservesExistingRotationAndFlip(bool rotated, bool flipped, byte[] expected)
    {
        var source = Enumerable.Range(1, 6).SelectMany(n => Enumerable.Repeat((byte)n, 3)).ToArray();
        var original = source.ToArray();
        var output = new byte[source.Length];
        DahengRecordingPreviewPixels.Copy(source, 3, 2, 9, output, rotated ? 2 : 3, rotated ? 3 : 2, rotated, flipped);
        Assert.Equal(expected.SelectMany(n => Enumerable.Repeat(n, 3)), output);
        Assert.Equal(original, source);
    }

    [Fact]
    public void SamplingSupportsPaddedStrideAndLeavesRecordingFrameUnchanged()
    {
        byte[] source = [1, 2, 3, 4, 5, 6, 99, 99, 7, 8, 9, 10, 11, 12, 99, 99];
        var original = source.ToArray();
        var output = new byte[3];
        DahengRecordingPreviewPixels.Copy(source, 2, 2, 8, output, 1, 1, true, true);
        Assert.Equal(new byte[] { 10, 11, 12 }, output);
        Assert.Equal(original, source);
    }
}
