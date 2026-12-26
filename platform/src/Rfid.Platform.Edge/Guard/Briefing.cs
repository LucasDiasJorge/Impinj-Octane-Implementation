using Rfid.Platform.Edge.Versions;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge.Guard;

/// <summary>
/// O que o guardião conta ao programa ao ligá-lo. Vai em uma variável de ambiente, em JSON: os dois
/// podem ser de versões diferentes, então campo novo aqui precisa funcionar quando falta.
/// </summary>
internal sealed record Briefing
{
    public const string Variable = "RFID_EDGE_BRIEFING";

    /// <summary>Pasta do programa instalado, onde ficam o rfid-edge.json e os dados.</summary>
    public required string Home { get; init; }

    /// <summary>Pacote que está rodando; nulo se é o programa instalado.</summary>
    public string? Package { get; init; }

    public bool OnTrial { get; init; }
    public bool WasReading { get; init; }
    public bool SafeMode { get; init; }
    public int Restarts { get; init; }
    public string? RestartReason { get; init; }
    public RejectedPackage? Rejected { get; init; }
}

/// <summary>Conversa do programa com o guardião.</summary>
internal interface IGuardLink
{
    Briefing Briefing { get; }

    /// <summary>"Estou andando." Sem isto por um minuto, o guardião religa o programa.</summary>
    void Pulse();

    /// <summary>A versão em teste funciona.</summary>
    void Confirm();

    /// <summary>Há uma versão aberta e conferida: pare este programa e ligue o outro.</summary>
    void Install(InstalledPackage package, bool wasReading);

    /// <summary>Pede para começar do zero.</summary>
    void Restart(string reason);

    /// <summary>Vai cair, e por quê.</summary>
    void Fail(string reason);
}

/// <summary>
/// Linhas que o programa escreve na saída padrão. Também atravessam versões: acrescentar é seguro,
/// mudar o que existe não.
/// </summary>
internal static class GuardMessages
{
    public const string Prefix = "@edge ";
    public const string Pulse = "pulso";
    public const string Confirm = "confirmo";
    public const string Install = "instalar";
    public const string Restart = "recomecar";
    public const string Fail = "falhei";
}

internal sealed record InstallRequest(InstalledPackage Package, bool WasReading);
