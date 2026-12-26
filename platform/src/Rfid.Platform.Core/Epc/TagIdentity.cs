namespace Rfid.Platform.Core.Epc;

public static class EpcSchemes
{
    public const string Sgtin96 = "sgtin-96";
    public const string Sgtin198 = "sgtin-198";
    public const string Sscc96 = "sscc-96";
    public const string Sgln96 = "sgln-96";
    public const string Grai96 = "grai-96";
    public const string Giai96 = "giai-96";
    public const string Gid96 = "gid-96";

    /// <summary>EPC de fábrica, ainda não gravado com um código próprio.</summary>
    public const string Unprogrammed = "unprogrammed";

    /// <summary>EPC vazio ou todo zerado.</summary>
    public const string Blank = "blank";

    /// <summary>Codificação proprietária ou não reconhecida.</summary>
    public const string Unknown = "unknown";

    public static readonly IReadOnlyList<string> All =
        [Sgtin96, Sgtin198, Sscc96, Sgln96, Grai96, Giai96, Gid96, Unprogrammed, Blank, Unknown];
}

/// <summary>
/// O que o EPC diz sobre o item, segundo o GS1 Tag Data Standard.
/// </summary>
public sealed record TagIdentity
{
    public required string Epc { get; init; }
    public required string Scheme { get; init; }

    /// <summary>URI canônico (urn:epc:id:...).</summary>
    public string? Uri { get; init; }

    public string? CompanyPrefix { get; init; }

    /// <summary>GTIN-14, para tags SGTIN.</summary>
    public string? Gtin { get; init; }

    /// <summary>SSCC-18, para tags de unidade logística.</summary>
    public string? Sscc { get; init; }

    public string? Serial { get; init; }
}
