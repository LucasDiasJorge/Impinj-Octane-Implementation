namespace Rfid.Platform.Core.Epc;

/// <summary>
/// Normalização de EPC/TID. O SDK Octane devolve o EPC agrupado
/// ("E280 1160 6000"), o que quebra comparações por prefixo com mais de 4 dígitos.
/// </summary>
public static class HexText
{
    public static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return string.Create(CountDigits(value), value, static (span, source) =>
        {
            int position = 0;

            foreach (char character in source)
            {
                if (!IsSeparator(character))
                {
                    span[position++] = char.ToUpperInvariant(character);
                }
            }
        });
    }

    public static bool IsHex(string value)
    {
        return value.Length > 0 && value.All(char.IsAsciiHexDigit);
    }

    /// <summary>Formato agrupado que o SDK Octane produz em <c>Epc.ToString()</c>.</summary>
    public static string ToWordString(string hex)
    {
        return string.Join(' ', hex.Chunk(4).Select(word => new string(word)));
    }

    private static int CountDigits(string value)
    {
        return value.Count(character => !IsSeparator(character));
    }

    private static bool IsSeparator(char character)
    {
        return char.IsWhiteSpace(character) || character == '-';
    }
}
