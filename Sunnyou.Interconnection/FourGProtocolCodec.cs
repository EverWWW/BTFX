namespace Sunnyou.Interconnection;

internal readonly record struct FourGProtocolFrame(byte Channel, byte Command, byte[] Data);

internal static class FourGProtocolCodec
{
    internal const byte Header1 = 0xAB;
    internal const byte Header2 = 0xBA;
    internal const byte Footer1 = 0xCD;
    internal const byte Footer2 = 0xDC;

    internal static byte[] BuildFrame(byte channel, byte command, ReadOnlySpan<byte> data)
    {
        var payloadLength = checked((byte)(data.Length + 6));
        var frame = new byte[3 + payloadLength];
        frame[0] = Header1;
        frame[1] = Header2;
        frame[2] = payloadLength;
        frame[3] = channel;
        frame[4] = command;
        data.CopyTo(frame.AsSpan(5));

        var crc = CalculateCrc(frame.AsSpan(0, frame.Length - 4));
        frame[^4] = (byte)(crc >> 8);
        frame[^3] = (byte)(crc & 0xFF);
        frame[^2] = Footer1;
        frame[^1] = Footer2;
        return frame;
    }

    internal static bool TryReadFrame(List<byte> buffer, out FourGProtocolFrame frame)
    {
        frame = default;
        while (true)
        {
            while (buffer.Count >= 2 && (buffer[0] != Header1 || buffer[1] != Header2))
            {
                buffer.RemoveAt(0);
            }

            if (buffer.Count < 3)
            {
                if (buffer.Count == 1 && buffer[0] != Header1)
                    buffer.Clear();
                return false;
            }

            var totalLength = 3 + buffer[2];
            if (totalLength < 9)
            {
                buffer.RemoveAt(0);
                continue;
            }

            if (buffer.Count < totalLength)
            {
                return false;
            }

            var candidate = buffer.GetRange(0, totalLength).ToArray();
            if (candidate[^2] != Footer1 || candidate[^1] != Footer2)
            {
                buffer.RemoveAt(0);
                continue;
            }

            var crc = CalculateCrc(candidate.AsSpan(0, candidate.Length - 4));
            if (candidate[^4] != (byte)(crc >> 8) || candidate[^3] != (byte)(crc & 0xFF))
            {
                buffer.RemoveAt(0);
                continue;
            }

            buffer.RemoveRange(0, totalLength);
            var dataLength = candidate.Length - 9;
            frame = new FourGProtocolFrame(
                candidate[3],
                candidate[4],
                dataLength == 0 ? [] : candidate.AsSpan(5, dataLength).ToArray());
            return true;
        }
    }

    internal static ushort CalculateCrc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xFFFF;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0
                    ? (ushort)((crc >> 1) ^ 0xA001)
                    : (ushort)(crc >> 1);
            }
        }

        return crc;
    }
}
