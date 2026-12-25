using Impinj.OctaneSdk;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Readers;

namespace Rfid.Platform.Tests;

public sealed class OctaneTagMapperTests
{
    private static readonly DateTimeOffset ReceivedAt = new(2026, 3, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MapsAFullReport()
    {
        Tag tag = NewTag("E280 1160 6000 0204 0000 1234");
        tag.AntennaPortNumber = 3;
        tag.IsAntennaPortNumberPresent = true;
        tag.PeakRssiInDbm = -52.5;
        tag.IsPeakRssiInDbmPresent = true;
        tag.Tid = TagData.FromHexString("E2801160200012345678ABCD");
        tag.IsFastIdPresent = true;
        tag.FirstSeenTime = new ImpinjTimestamp((ulong)ReceivedAt.ToUnixTimeMilliseconds() * 1000);
        tag.IsFirstSeenTimePresent = true;

        TagRead read = OctaneTagMapper.ToTagRead("portal", tag, ReceivedAt);

        Assert.Equal("E28011606000020400001234", read.Epc);
        Assert.Equal("E2801160200012345678ABCD", read.Tid);
        Assert.Equal((3, -52.5, ReceivedAt), (read.Antenna, read.RssiDbm, read.ReaderTimestamp));
    }

    [Fact]
    public void MissingFieldsStayEmptyInsteadOfZero()
    {
        TagRead read = OctaneTagMapper.ToTagRead("portal", NewTag("AA01"), ReceivedAt);

        // Um RSSI 0 dBm inventado confirmaria qualquer leitura como sinal fortíssimo.
        Assert.Null(read.RssiDbm);
        Assert.Null(read.Tid);
        Assert.Null(read.ReaderTimestamp);
    }

    private static Tag NewTag(string epc)
    {
        // O SDK não expõe o construtor de Tag.
        Tag tag = (Tag)Activator.CreateInstance(typeof(Tag), nonPublic: true)!;
        tag.Epc = TagData.FromHexString(epc.Replace(" ", string.Empty));
        return tag;
    }
}
