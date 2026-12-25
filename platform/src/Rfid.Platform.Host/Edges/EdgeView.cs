using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Host.Edges;

public enum EdgeState
{
    /// <summary>Cadastrado como remoto, mas ainda sem chave.</summary>
    NoKey,

    /// <summary>Tem chave e nunca falou com a central desde que ela ligou.</summary>
    Waiting,

    Connected,

    /// <summary>Parou de falar. Pode estar lendo e guardando.</summary>
    Lost
}

/// <summary>Situação do edge que cuida de um leitor remoto.</summary>
public sealed record EdgeView
{
    public required string ReaderId { get; init; }
    public required EdgeState State { get; init; }
    public string? KeyHint { get; init; }
    public DateTimeOffset? KeyCreatedAt { get; init; }

    public DateTimeOffset? LastContactAt { get; init; }

    /// <summary>Até quando a central sabe o que o leitor viu. Fica para trás enquanto há leituras a caminho.</summary>
    public DateTimeOffset? CoveredUntil { get; init; }

    public string? Version { get; init; }
    public string? Runtime { get; init; }
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>Configuração que a central quer.</summary>
    public required string Revision { get; init; }

    /// <summary>Configuração que o edge disse estar usando.</summary>
    public string? AppliedRevision { get; init; }

    /// <summary>A configuração da central está em uso e provou que funciona.</summary>
    public bool ConfigApplied => AppliedRevision == Revision && !ConfigTesting;

    /// <summary>Está em uso, mas o leitor ainda não voltou a ler com ela.</summary>
    public bool ConfigTesting { get; init; }

    /// <summary>O edge tentou, o leitor não voltou a ler, e ele ficou com a anterior.</summary>
    public bool ConfigRejected { get; init; }

    public string? ConfigError { get; init; }
    public EdgeHealth? Health { get; init; }
    public EdgePackageReport? Package { get; init; }

    /// <summary>Versão pedida para este edge e em que ponto ela está.</summary>
    public EdgeUpdateView? Update { get; init; }

    /// <summary>Leituras guardadas no disco do edge, esperando a rede.</summary>
    public long StoredBytes { get; init; }

    public DateTimeOffset? StoredSince { get; init; }

    /// <summary>Desde que o edge ligou: o que o leitor leu, os registros enviados e o que se perdeu.</summary>
    public long RawReads { get; init; }

    public long Records { get; init; }
    public long LostReads { get; init; }
}
