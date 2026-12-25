using Rfid.Platform.Core.Epc;

namespace Rfid.Platform.Tests;

public sealed class EpcDecoderTests
{
    /// <summary>Exemplos publicados no GS1 EPC Tag Data Standard.</summary>
    [Theory]
    [InlineData("3074257BF7194E4000001A85", EpcSchemes.Sgtin96, "urn:epc:id:sgtin:0614141.812345.6789")]
    [InlineData("3174257BF4499602D2000000", EpcSchemes.Sscc96, "urn:epc:id:sscc:0614141.1234567890")]
    [InlineData("3274257BF46072000000162E", EpcSchemes.Sgln96, "urn:epc:id:sgln:0614141.12345.5678")]
    [InlineData("3374257BF40C0E400000162E", EpcSchemes.Grai96, "urn:epc:id:grai:0614141.12345.5678")]
    [InlineData("3474257BF40000000000162E", EpcSchemes.Giai96, "urn:epc:id:giai:0614141.5678")]
    [InlineData("3500E86F8000A9E000000586", EpcSchemes.Gid96, "urn:epc:id:gid:952056.2718.1414")]
    public void DecodesStandardExamples(string epc, string scheme, string uri)
    {
        TagIdentity identity = EpcDecoder.Decode(epc);

        Assert.Equal(scheme, identity.Scheme);
        Assert.Equal(uri, identity.Uri);
    }

    [Fact]
    public void ComputesGtinAndSsccWithCheckDigit()
    {
        Assert.Equal("80614141123458", EpcDecoder.Decode("3074257BF7194E4000001A85").Gtin);
        Assert.Equal("106141412345678908", EpcDecoder.Decode("3174257BF4499602D2000000").Sscc);
    }

    [Theory]
    [InlineData("E28011606000020400001234", EpcSchemes.Unprogrammed)]
    [InlineData("000000000000000000000000", EpcSchemes.Blank)]
    [InlineData("", EpcSchemes.Blank)]
    [InlineData("ABCD", EpcSchemes.Unknown)]
    [InlineData("não-hex", EpcSchemes.Unknown)]
    public void ClassifiesTagsWithoutStandardCode(string epc, string scheme)
    {
        Assert.Equal(scheme, EpcDecoder.Decode(epc).Scheme);
    }

    [Theory]
    [InlineData("303C257BF7194E4000001A85")] // partição 7 não existe
    [InlineData("3017FFFFFFFFFE4000001A85")] // prefixo maior do que os dígitos da partição comportam
    public void NeverGuessesInvalidGs1Codes(string epc)
    {
        TagIdentity identity = EpcDecoder.Decode(epc);

        Assert.Equal(EpcSchemes.Unknown, identity.Scheme);
        Assert.Null(identity.Gtin);
    }

    [Fact]
    public void NormalizesTheGroupedFormatOfTheOctaneSdk()
    {
        Assert.Equal("E28011606000", HexText.Normalize("e280 1160 6000"));
        Assert.Equal("E280 1160 60", HexText.ToWordString("E280116060"));
    }

    [Theory]
    [InlineData("E2801160200012345678ABCD", "Impinj Monza R6")]
    [InlineData("E280689420001234", "NXP UCODE 8")]
    [InlineData("E200341201234567", "Alien Higgs-3")]
    [InlineData("E2801FFF", "Impinj (modelo FFF)")]
    [InlineData("3074257B", null)]
    [InlineData(null, null)]
    public void DescribesTheChipFromTheTid(string? tid, string? expected)
    {
        Assert.Equal(expected, TidDecoder.DescribeChip(tid));
    }
}
