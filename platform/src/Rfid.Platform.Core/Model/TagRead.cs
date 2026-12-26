namespace Rfid.Platform.Core.Model;

/// <summary>
/// Uma leitura bruta, já desacoplada do SDK do leitor.
/// </summary>
public sealed record TagRead
{
    public required string ReaderId { get; init; }

    /// <summary>EPC normalizado: hexadecimal maiúsculo, sem espaços.</summary>
    public required string Epc { get; init; }

    public string? Tid { get; init; }
    public int Antenna { get; init; }
    public double? RssiDbm { get; init; }

    /// <summary>
    /// Relógio da plataforma. Toda a lógica usa este valor, porque os relógios
    /// dos leitores divergem entre si.
    /// </summary>
    public required DateTimeOffset ReceivedAt { get; init; }

    /// <summary>Relógio do leitor, usado só para medir desvio.</summary>
    public DateTimeOffset? ReaderTimestamp { get; init; }

    /// <summary>
    /// Quantas leituras brutas este registro resume. Um edge agrupa as leituras seguidas da mesma
    /// tag na mesma antena; <see cref="ReceivedAt"/> é a última e <see cref="RssiDbm"/> a média.
    /// </summary>
    public int Count { get; init; } = 1;
}
