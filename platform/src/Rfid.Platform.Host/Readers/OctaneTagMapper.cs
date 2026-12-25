using Impinj.OctaneSdk;
using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Host.Readers;

internal static class OctaneTagMapper
{
    public static TagRead ToTagRead(string readerId, Tag tag, DateTimeOffset receivedAt)
    {
        return new TagRead
        {
            ReaderId = readerId,
            Epc = HexText.Normalize(tag.Epc.ToHexString()),
            Tid = ReadTid(tag),
            Antenna = tag.IsAntennaPortNumberPresent ? tag.AntennaPortNumber : 0,
            RssiDbm = tag.IsPeakRssiInDbmPresent ? tag.PeakRssiInDbm : null,
            ReceivedAt = receivedAt,
            ReaderTimestamp = tag.IsFirstSeenTimePresent ? FromMicroseconds(tag.FirstSeenTime.Utc) : null
        };
    }

    private static string? ReadTid(Tag tag)
    {
        if (!tag.IsFastIdPresent)
        {
            return null;
        }

        string tid = HexText.Normalize(tag.Tid.ToHexString());
        return tid.Length == 0 ? null : tid;
    }

    private static DateTimeOffset FromMicroseconds(ulong microseconds)
    {
        return DateTimeOffset.UnixEpoch.AddTicks((long)microseconds * TimeSpan.TicksPerMicrosecond);
    }
}
