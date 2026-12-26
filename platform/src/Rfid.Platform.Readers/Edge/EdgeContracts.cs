using Rfid.Platform.Core.Filtering;

namespace Rfid.Platform.Readers.Edge;

/// <summary>
/// Conversa entre o edge e a central. Só o edge inicia: um POST leva leituras e situação, e a
/// resposta traz a configuração quando ela mudou. Assim o leitor não precisa de porta aberta.
/// </summary>
public static class EdgeProtocol
{
    public const string SyncPath = "/edge/v1/sync";

    /// <summary>De onde o edge baixa a versão que a central ofereceu, seguido do resumo do pacote.</summary>
    public const string ReleasesPath = "/edge/v1/releases";

    /// <summary>Prefixo das chaves, para reconhecer uma se ela aparecer onde não devia.</summary>
    public const string KeyPrefix = "rfe_";

    /// <summary>Tetos de um envio. Também são o tamanho de cada arquivo guardado no edge.</summary>
    public const int MaxBatches = 60;
    public const int MaxReads = 2_000;

    /// <summary>Teto de um motivo ou erro em texto.</summary>
    public const int MaxTextLength = 500;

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

    /// <summary>Configuração em uso, mesmo que ainda em teste; nulo se não recebeu nenhuma.</summary>
    public string? Revision { get; init; }

    /// <summary>A configuração em uso ainda não provou que o leitor lê com ela.</summary>
    public bool ConfigOnTrial { get; init; }

    /// <summary>Configuração que o edge largou para voltar à anterior.</summary>
    public string? RejectedRevision { get; init; }

    /// <summary>Por que a última configuração recebida não ficou.</summary>
    public string? ConfigError { get; init; }

    /// <summary>Nulo em um edge anterior ao guardião.</summary>
    public EdgeHealth? Health { get; init; }

    /// <summary>Nulo em um edge anterior à atualização à distância.</summary>
    public EdgePackageReport? Package { get; init; }

    /// <summary>O que está esperando em disco pela rede.</summary>
    public long StoredBytes { get; init; }

    public DateTimeOffset? StoredSince { get; init; }

    /// <summary>Contadores desde a partida.</summary>
    public long RawReads { get; init; }

    public long Records { get; init; }
    public long LostReads { get; init; }
}

/// <summary>Como o edge vem se mantendo de pé.</summary>
public sealed record EdgeHealth
{
    /// <summary>Quantas vezes o guardião religou o programa desde que o aparelho ligou.</summary>
    public int Restarts { get; init; }

    /// <summary>Por que religou da última vez.</summary>
    public string? RestartReason { get; init; }

    /// <summary>Caiu vezes demais: fala com a central, mas não mexe no leitor.</summary>
    public bool SafeMode { get; init; }

    /// <summary>O disco do aparelho não aceita gravação; tudo funciona em memória.</summary>
    public string? StorageError { get; init; }
}

/// <summary>Qual programa está rodando e o que aconteceu com o último que a central ofereceu.</summary>
public sealed record EdgePackageReport
{
    /// <summary>Sistema e processador, como <c>linux-arm64</c>: diz qual pacote serve.</summary>
    public required string Runtime { get; init; }

    /// <summary>Resumo do pacote em uso; nulo se é o programa instalado à mão.</summary>
    public string? Sha256 { get; init; }

    /// <summary>A versão em uso ainda não provou que funciona.</summary>
    public bool OnTrial { get; init; }

    public RejectedPackage? Rejected { get; init; }
}

/// <summary>Versão que não serviu. A mesma tentativa não se repete sozinha.</summary>
public sealed record RejectedPackage(string Sha256, long Attempt, string Reason);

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

    /// <summary>Alguém pediu para tentar de novo a configuração que o edge tinha largado.</summary>
    public bool RetryConfig { get; init; }

    /// <summary>Versão que este edge deveria rodar; nulo se tanto faz.</summary>
    public EdgeUpdateOffer? Update { get; init; }
}

public sealed record EdgeUpdateOffer
{
    public required string Version { get; init; }
    public required string Sha256 { get; init; }
    public required long Bytes { get; init; }

    /// <summary>Espaço que o pacote ocupa depois de aberto.</summary>
    public required long UnpackedBytes { get; init; }

    /// <summary>Cresce a cada pedido, para uma versão recusada poder ser tentada outra vez.</summary>
    public required long Attempt { get; init; }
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
