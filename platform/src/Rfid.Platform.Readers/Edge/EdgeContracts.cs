using Rfid.Platform.Core.Filtering;

namespace Rfid.Platform.Readers.Edge;

/// <summary>
/// Conversa entre o edge e a central. Só o edge inicia: um POST leva leituras e situação, e a
/// resposta traz a configuração quando ela mudou. Assim o leitor não precisa de porta aberta.
/// </summary>
public static class EdgeProtocol
{
    public const string SyncPath = "/edge/v1/sync";

    /// <summary>Prefixo das chaves, para reconhecer uma se ela aparecer onde não devia.</summary>
    public const string KeyPrefix = "rfe_";

    /// <summary>Tetos de um envio. Também são o tamanho de cada arquivo guardado no edge.</summary>
    public const int MaxBatches = 60;
    public const int MaxReads = 2_000;

    /// <summary>Contato mínimo, mesmo sem nada lido. É o que a configuração nova demora para chegar.</summary>
    public static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(2);
}

public sealed record EdgeSync
{
    public required EdgeReport Edge { get; init; }

    /// <summary>Do mais antigo para o mais novo.</summary>
    public IReadOnlyList<EdgeBatch> Batches { get; init; } = [];
}

/// <summary>O que o edge conta sobre si mesmo a cada contato.</summary>
public sealed record EdgeReport
{
    /// <summary>Muda a cada partida do edge.</summary>
    public required string Session { get; init; }

    /// <summary>Hora do envio no relógio que carimba as leituras, que não salta durante a sessão.</summary>
    public required DateTimeOffset SentAt { get; init; }

    /// <summary>Relógio do sistema operacional, para avisar quando está fora de hora.</summary>
    public required DateTimeOffset Clock { get; init; }

    public required DateTimeOffset StartedAt { get; init; }
    public required string Version { get; init; }
    public required string Runtime { get; init; }

    /// <summary>Configuração em uso; nulo se ainda não recebeu nenhuma.</summary>
    public string? Revision { get; init; }

    /// <summary>Por que a última configuração recebida não foi aplicada.</summary>
    public string? ConfigError { get; init; }

    /// <summary>O que está esperando em disco pela rede.</summary>
    public long StoredBytes { get; init; }

    public DateTimeOffset? StoredSince { get; init; }

    /// <summary>Contadores desde a partida.</summary>
    public long RawReads { get; init; }

    public long Records { get; init; }
    public long LostReads { get; init; }
}

/// <summary>
/// Um trecho contínuo do que o leitor viu. Trecho sem leitura também é informação: diz que o
/// leitor estava ligado e que não havia nada ali.
/// </summary>
public sealed record EdgeBatch
{
    public required string Id { get; init; }

    /// <summary>Sessão que carimbou as horas deste trecho.</summary>
    public required string Session { get; init; }

    public required DateTimeOffset From { get; init; }
    public required DateTimeOffset Until { get; init; }

    /// <summary>Se o edge estava conectado ao leitor.</summary>
    public required bool Online { get; init; }

    public string? Error { get; init; }
    public IReadOnlyList<EdgeRead> Reads { get; init; } = [];
}

/// <summary>Leituras seguidas da mesma tag na mesma antena.</summary>
public sealed record EdgeRead
{
    public required string Epc { get; init; }
    public string? Tid { get; init; }
    public int Antenna { get; init; }
    public double? Rssi { get; init; }

    /// <summary>
    /// Última leitura do grupo, em milissegundos a partir de <see cref="EdgeBatch.From"/>. É negativo
    /// no que o filtro ignorou, que espera mais para ser enviado.
    /// </summary>
    public long At { get; init; }

    public int Count { get; init; } = 1;
}

public sealed record EdgeSyncReply
{
    public required DateTimeOffset Now { get; init; }

    /// <summary>Só vem quando difere da que o edge disse estar usando.</summary>
    public EdgeConfig? Config { get; init; }
}

/// <summary>Tudo de que o edge precisa para trabalhar, inclusive sem a central.</summary>
public sealed record EdgeConfig
{
    /// <summary>Resumo do conteúdo: mudou a configuração, muda a revisão.</summary>
    public required string Revision { get; init; }

    public required string ReaderId { get; init; }
    public required ReaderOptions Reader { get; init; }
    public required RuleAction DefaultAction { get; init; }
    public required IReadOnlyList<IgnoreRule> Rules { get; init; }
}
