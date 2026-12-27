namespace WriteTagData;

/// <summary>
/// Uma linha do arquivo: em que tag gravar e o quê.
/// </summary>
public sealed class TagEncodeInfo
{
    public required string Tid { get; init; }
    public required string CurrentEpc { get; init; }
    public required string NewEpc { get; init; }

    /// <summary>O leitor já recebeu a ordem e ainda não respondeu.</summary>
    public bool Requested { get; set; }

    public bool Encoded { get; set; }

    /// <summary>Por que ainda não foi gravada.</summary>
    public string Problem { get; set; } = "não apareceu na antena";
}
