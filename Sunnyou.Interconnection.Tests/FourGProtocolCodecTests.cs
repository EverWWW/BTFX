using Sunnyou.Interconnection;
using Xunit;

namespace Sunnyou.Interconnection.Tests;

public sealed class FourGProtocolCodecTests
{
    [Fact]
    public void BuildAndReadFrame_RoundTripsProtocolData()
    {
        var encoded = FourGProtocolCodec.BuildFrame(1, 0x94, [0x00, 0x00, 0x00]);
        var buffer = encoded.ToList();

        var parsed = FourGProtocolCodec.TryReadFrame(buffer, out var frame);

        Assert.True(parsed);
        Assert.Empty(buffer);
        Assert.Equal(1, frame.Channel);
        Assert.Equal(0x94, frame.Command);
        Assert.Equal([0x00, 0x00, 0x00], frame.Data);
    }

    [Fact]
    public void TryReadFrame_WaitsForFragmentedFrame()
    {
        var encoded = FourGProtocolCodec.BuildFrame(0, 0x96, [0x00]);
        var buffer = encoded.Take(4).ToList();

        Assert.False(FourGProtocolCodec.TryReadFrame(buffer, out _));

        buffer.AddRange(encoded.Skip(4));
        Assert.True(FourGProtocolCodec.TryReadFrame(buffer, out var frame));
        Assert.Equal(0x96, frame.Command);
    }

    [Fact]
    public void TryReadFrame_SkipsNoiseAndReadsMultipleFrames()
    {
        var first = FourGProtocolCodec.BuildFrame(1, 0x92, [0x00, 0x05, 0, 0, 0, 0]);
        var second = FourGProtocolCodec.BuildFrame(1, 0x95, [0, 0, 0]);
        var buffer = new List<byte> { 0x01, 0x02, 0x03 };
        buffer.AddRange(first);
        buffer.AddRange(second);

        Assert.True(FourGProtocolCodec.TryReadFrame(buffer, out var authorization));
        Assert.True(FourGProtocolCodec.TryReadFrame(buffer, out var disable));
        Assert.Equal(0x92, authorization.Command);
        Assert.Equal(0x95, disable.Command);
        Assert.Empty(buffer);
    }

    [Fact]
    public void TryReadFrame_RejectsInvalidCrc()
    {
        var encoded = FourGProtocolCodec.BuildFrame(1, 0x94, [0, 0, 0]);
        encoded[5] ^= 0xFF;
        var buffer = encoded.ToList();

        Assert.False(FourGProtocolCodec.TryReadFrame(buffer, out _));
        Assert.Empty(buffer);
    }
}
