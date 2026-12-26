namespace Rfid.Platform.Core.Epc;

/// <summary>
/// Identifica fabricante e modelo do chip a partir do TID (requer FastID).
/// </summary>
public static class TidDecoder
{
    private static readonly Dictionary<int, string> Vendors = new()
    {
        [0x001] = "Impinj",
        [0x003] = "Alien",
        [0x006] = "NXP",
        [0x00B] = "EM Microelectronic",
        [0x010] = "Fujitsu"
    };

    private static readonly Dictionary<(int Vendor, int Model), string> Models = new()
    {
        [(0x001, 0x100)] = "Monza 4D",
        [(0x001, 0x105)] = "Monza 4QT",
        [(0x001, 0x130)] = "Monza 5",
        [(0x001, 0x160)] = "Monza R6",
        [(0x001, 0x170)] = "Monza R6-P",
        [(0x001, 0x190)] = "M750",
        [(0x001, 0x191)] = "M730",
        [(0x003, 0x412)] = "Higgs-3",
        [(0x003, 0x414)] = "Higgs-4",
        [(0x006, 0x810)] = "UCODE 7",
        [(0x006, 0x894)] = "UCODE 8",
        [(0x006, 0x995)] = "UCODE 9"
    };

    /// <summary>TID de 96 bits inclui número de série; só ele identifica o chip individual.</summary>
    public static bool IsSerialized(string? tid)
    {
        return tid is { Length: >= 24 };
    }

    public static string? DescribeChip(string? tid)
    {
        string hex = HexText.Normalize(tid);

        if (hex.Length < 8 || !HexText.IsHex(hex) || !hex.StartsWith("E2", StringComparison.Ordinal))
        {
            return null;
        }

        int body = Convert.ToInt32(hex[2..8], 16);
        int vendor = (body >> 12) & 0x1FF;
        int model = body & 0xFFF;

        if (!Vendors.TryGetValue(vendor, out string? vendorName))
        {
            return null;
        }

        return Models.TryGetValue((vendor, model), out string? modelName)
            ? $"{vendorName} {modelName}"
            : $"{vendorName} (modelo {model:X3})";
    }
}
