using Sunnyou.Interconnection;
using Xunit;

namespace Sunnyou.Interconnection.Tests;

public sealed class FourGDownlinkValidationTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(7)]
    public void IncompleteOrOversizedGrantIsRejected(int size) =>
        Assert.False(FourGDownlinkValidation.IsValid(new(1, 0x92, new byte[size]), 1));

    [Fact]
    public void FullZeroCountGrantAcceptedOnlyForOurChannelOrBroadcast()
    {
        Assert.True(FourGDownlinkValidation.IsValid(new(1, 0x92, new byte[6]), 1));
        Assert.True(FourGDownlinkValidation.IsValid(new(0, 0x92, new byte[6]), 1));
        Assert.False(FourGDownlinkValidation.IsValid(new(2, 0x92, new byte[6]), 1));
    }

    [Fact]
    public void ReservedDataAndInvalidCalendarAreRejected()
    {
        Assert.False(FourGDownlinkValidation.IsValid(new(1, 0x94, [1, 0, 0]), 1));
        Assert.False(FourGDownlinkValidation.IsValid(new(0, 0x91, [7, 234, 13, 1, 0, 0, 0]), 1));
        Assert.True(FourGDownlinkValidation.IsValid(new(0, 0x91, [7, 234, 9, 5, 12, 0, 0]), 1));
    }

    [Fact]
    public void CalendarAndUnknownMessagesCannotProvePlatformContact()
    {
        Assert.False(FourGDownlinkValidation.IsPlatformCommand(0x91));
        Assert.False(FourGDownlinkValidation.IsPlatformCommand(0xFF));
        Assert.True(FourGDownlinkValidation.IsPlatformCommand(0x96));
    }

    [Fact]
    public void BadFrameDoesNotBlockFollowingValidFrameInSameRead()
    {
        var bad = FourGProtocolCodec.BuildFrame(1, 0x94, [0, 0, 0]);
        bad[5] ^= 1;
        var buffer = bad.Concat(FourGProtocolCodec.BuildFrame(1, 0x95, [0, 0, 0])).ToList();
        Assert.True(FourGProtocolCodec.TryReadFrame(buffer, out var frame));
        Assert.Equal(0x95, frame.Command);
        Assert.Empty(buffer);
    }
}
