namespace Sunnyou.Interconnection;

internal static class FourGDownlinkValidation
{
    public static bool IsValid(FourGProtocolFrame frame, byte channel)
    {
        if (frame.Channel != 0 && frame.Channel != channel)
            return false;

        var expected = frame.Command switch
        {
            0x85 or 0x88 or 0x96 => 1,
            0x91 => 7,
            0x92 => 6,
            0x94 or 0x95 => 3,
            _ => -1
        };
        if (frame.Data.Length != expected)
            return false;

        if (frame.Command == 0x91)
        {
            try
            {
                _ = new DateTime((frame.Data[0] << 8) | frame.Data[1], frame.Data[2], frame.Data[3],
                    frame.Data[4], frame.Data[5], frame.Data[6]);
                return true;
            }
            catch (ArgumentOutOfRangeException) { return false; }
        }

        var reservedStart = frame.Command == 0x92 ? 2 : frame.Command == 0x85 ? 1 : 0;
        return frame.Data.Skip(reservedStart).All(value => value == 0);
    }

    public static bool IsPlatformCommand(byte command) => command is 0x85 or 0x88 or 0x92 or 0x94 or 0x95 or 0x96;
}
