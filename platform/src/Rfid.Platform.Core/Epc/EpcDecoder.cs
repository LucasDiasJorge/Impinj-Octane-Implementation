using System.Globalization;
using System.Text;

namespace Rfid.Platform.Core.Epc;

/// <summary>
/// Decodifica EPCs binários do GS1 Tag Data Standard.
/// Um EPC que não valida contra a tabela de partições nunca é "adivinhado":
/// volta como <see cref="EpcSchemes.Unknown"/>.
/// </summary>
public static class EpcDecoder
{
    private const int PartitionOffset = 11;
    private const int CompanyPrefixOffset = 14;

    /// <summary>Bits do prefixo de empresa por partição; os dígitos são 12 - partição.</summary>
    private static readonly int[] CompanyPrefixBits = [40, 37, 34, 30, 27, 24, 20];

    /// <summary>Prefixo + referência somam sempre um total fixo de bits em cada esquema.</summary>
    private const int SgtinFieldBits = 44;
    private const int SsccFieldBits = 58;
    private const int SglnFieldBits = 41;
    private const int GraiFieldBits = 44;
    private const int GiaiFieldBits = 82;

    public static TagIdentity Decode(string epc)
    {
        string hex = HexText.Normalize(epc);

        if (hex.Length == 0 || hex.All(digit => digit == '0'))
        {
            return Plain(hex, EpcSchemes.Blank);
        }

        if (!HexText.IsHex(hex) || hex.Length % 2 != 0)
        {
            return Plain(hex, EpcSchemes.Unknown);
        }

        byte[] bytes = Convert.FromHexString(hex);

        TagIdentity? decoded = bytes[0] switch
        {
            0x30 when bytes.Length == 12 => DecodeSgtin(hex, bytes, EpcSchemes.Sgtin96),
            0x36 when bytes.Length >= 25 => DecodeSgtin(hex, bytes, EpcSchemes.Sgtin198),
            0x31 when bytes.Length == 12 => DecodeSscc(hex, bytes),
            0x32 when bytes.Length == 12 => DecodeSgln(hex, bytes),
            0x33 when bytes.Length == 12 => DecodeGrai(hex, bytes),
            0x34 when bytes.Length == 12 => DecodeGiai(hex, bytes),
            0x35 when bytes.Length == 12 => DecodeGid(hex, bytes),
            _ => null
        };

        if (decoded != null)
        {
            return decoded;
        }

        // Tags saem de fábrica com o EPC copiado do TID, que sempre começa com E2.
        return Plain(hex, bytes[0] == 0xE2 ? EpcSchemes.Unprogrammed : EpcSchemes.Unknown);
    }

    private static TagIdentity? DecodeSgtin(string hex, byte[] bytes, string scheme)
    {
        if (!TryReadCompany(bytes, out Company company))
        {
            return null;
        }

        int referenceDigits = 13 - company.Digits;
        ulong reference = ReadBits(bytes, company.EndOffset, SgtinFieldBits - company.Bits);

        if (!TryPad(reference, referenceDigits, out string itemReference))
        {
            return null;
        }

        const int serialOffset = CompanyPrefixOffset + SgtinFieldBits;
        string serial = scheme == EpcSchemes.Sgtin96
            ? ReadBits(bytes, serialOffset, 38).ToString(CultureInfo.InvariantCulture)
            : ReadAscii7(bytes, serialOffset, 20);

        return new TagIdentity
        {
            Epc = hex,
            Scheme = scheme,
            CompanyPrefix = company.Prefix,
            Gtin = AppendCheckDigit(itemReference[0] + company.Prefix + itemReference[1..]),
            Serial = serial,
            Uri = $"urn:epc:id:sgtin:{company.Prefix}.{itemReference}.{serial}"
        };
    }

    private static TagIdentity? DecodeSscc(string hex, byte[] bytes)
    {
        if (!TryReadCompany(bytes, out Company company))
        {
            return null;
        }

        ulong reference = ReadBits(bytes, company.EndOffset, SsccFieldBits - company.Bits);

        if (!TryPad(reference, 17 - company.Digits, out string serialReference))
        {
            return null;
        }

        return new TagIdentity
        {
            Epc = hex,
            Scheme = EpcSchemes.Sscc96,
            CompanyPrefix = company.Prefix,
            Sscc = AppendCheckDigit(serialReference[0] + company.Prefix + serialReference[1..]),
            Serial = serialReference,
            Uri = $"urn:epc:id:sscc:{company.Prefix}.{serialReference}"
        };
    }

    private static TagIdentity? DecodeSgln(string hex, byte[] bytes)
    {
        const int serialOffset = CompanyPrefixOffset + SglnFieldBits;
        return DecodeReferenceAndSerial(
            hex, bytes, EpcSchemes.Sgln96, "sgln", SglnFieldBits, ReadBits(bytes, serialOffset, 41));
    }

    private static TagIdentity? DecodeGrai(string hex, byte[] bytes)
    {
        const int serialOffset = CompanyPrefixOffset + GraiFieldBits;
        return DecodeReferenceAndSerial(
            hex, bytes, EpcSchemes.Grai96, "grai", GraiFieldBits, ReadBits(bytes, serialOffset, 38));
    }

    private static TagIdentity? DecodeReferenceAndSerial(
        string hex, byte[] bytes, string scheme, string uriScheme, int fieldBits, ulong serial)
    {
        if (!TryReadCompany(bytes, out Company company))
        {
            return null;
        }

        ulong reference = ReadBits(bytes, company.EndOffset, fieldBits - company.Bits);

        if (!TryPad(reference, 12 - company.Digits, out string paddedReference))
        {
            return null;
        }

        return new TagIdentity
        {
            Epc = hex,
            Scheme = scheme,
            CompanyPrefix = company.Prefix,
            Serial = serial.ToString(CultureInfo.InvariantCulture),
            Uri = $"urn:epc:id:{uriScheme}:{company.Prefix}.{paddedReference}.{serial}"
        };
    }

    private static TagIdentity? DecodeGiai(string hex, byte[] bytes)
    {
        if (!TryReadCompany(bytes, out Company company))
        {
            return null;
        }

        ulong asset = ReadBits(bytes, company.EndOffset, GiaiFieldBits - company.Bits);

        return new TagIdentity
        {
            Epc = hex,
            Scheme = EpcSchemes.Giai96,
            CompanyPrefix = company.Prefix,
            Serial = asset.ToString(CultureInfo.InvariantCulture),
            Uri = $"urn:epc:id:giai:{company.Prefix}.{asset}"
        };
    }

    private static TagIdentity DecodeGid(string hex, byte[] bytes)
    {
        ulong manager = ReadBits(bytes, 8, 28);
        ulong objectClass = ReadBits(bytes, 36, 24);
        ulong serial = ReadBits(bytes, 60, 36);

        return new TagIdentity
        {
            Epc = hex,
            Scheme = EpcSchemes.Gid96,
            Serial = serial.ToString(CultureInfo.InvariantCulture),
            Uri = $"urn:epc:id:gid:{manager}.{objectClass}.{serial}"
        };
    }

    private static bool TryReadCompany(byte[] bytes, out Company company)
    {
        company = default;
        int partition = (int)ReadBits(bytes, PartitionOffset, 3);

        if (partition >= CompanyPrefixBits.Length)
        {
            return false;
        }

        int bits = CompanyPrefixBits[partition];
        int digits = 12 - partition;

        if (!TryPad(ReadBits(bytes, CompanyPrefixOffset, bits), digits, out string prefix))
        {
            return false;
        }

        company = new Company(prefix, bits, digits);
        return true;
    }

    private static bool TryPad(ulong value, int digits, out string text)
    {
        text = digits == 0 && value == 0
            ? string.Empty
            : value.ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');

        return text.Length == digits;
    }

    private static ulong ReadBits(byte[] bytes, int offset, int count)
    {
        ulong value = 0;

        for (int bit = offset; bit < offset + count; bit++)
        {
            int current = (bytes[bit / 8] >> (7 - (bit % 8))) & 1;
            value = (value << 1) | (uint)current;
        }

        return value;
    }

    private static string ReadAscii7(byte[] bytes, int offset, int maxCharacters)
    {
        StringBuilder builder = new();

        for (int index = 0; index < maxCharacters; index++)
        {
            char character = (char)ReadBits(bytes, offset + (index * 7), 7);

            if (character == '\0')
            {
                break;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private static string AppendCheckDigit(string digits)
    {
        int sum = 0;

        for (int index = 0; index < digits.Length; index++)
        {
            int weight = (digits.Length - index) % 2 == 1 ? 3 : 1;
            sum += (digits[index] - '0') * weight;
        }

        return digits + ((10 - (sum % 10)) % 10);
    }

    private static TagIdentity Plain(string hex, string scheme)
    {
        return new TagIdentity { Epc = hex, Scheme = scheme };
    }

    private readonly record struct Company(string Prefix, int Bits, int Digits)
    {
        public int EndOffset => CompanyPrefixOffset + Bits;
    }
}
