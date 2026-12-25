namespace Rfid.Platform.Core.Presence;

/// <summary>
/// Parâmetros da máquina de presença. Os padrões assumem leitura contínua
/// (SearchMode DualTarget), em que uma tag presente responde várias vezes por segundo.
/// </summary>
public sealed class PresenceOptions
{
    /// <summary>Leituras necessárias dentro da janela para uma tag ser considerada real.</summary>
    public int MinReads { get; set; } = 3;

    public double ConfirmWindowSeconds { get; set; } = 3;

    /// <summary>Sinal forte assim dispensa a confirmação por repetição.</summary>
    public double InstantConfirmRssiDbm { get; set; } = -45;

    /// <summary>Limites do tempo de saída, que é aprendido por tag.</summary>
    public double MinTimeoutSeconds { get; set; } = 5;

    public double DefaultTimeoutSeconds { get; set; } = 10;
    public double MaxTimeoutSeconds { get; set; } = 120;

    /// <summary>Voltar antes disso indica que a saída foi falsa.</summary>
    public double FlapWindowSeconds { get; set; } = 30;

    /// <summary>Por quanto tempo lembrar da zona anterior de uma tag que saiu.</summary>
    public double TransitWindowSeconds { get; set; } = 300;

    /// <summary>Vantagem de sinal exigida para trocar de zona, contra o "pingue-pongue".</summary>
    public double ZoneHysteresisDb { get; set; } = 4;

    public int ZoneConfirmReads { get; set; } = 3;

    /// <summary>Sem leituras por esse tempo, a zona deixa de disputar a tag.</summary>
    public double ZoneStaleSeconds { get; set; } = 3;

    /// <summary>Teto de tags rastreadas em memória.</summary>
    public int MaxTrackedTags { get; set; } = 50_000;
}

public enum ZoneKind
{
    /// <summary>Passagem (portal, doca): tag parada aqui é anormal.</summary>
    Transit,

    /// <summary>Armazenagem: tag parada aqui é o esperado.</summary>
    Storage
}

public sealed class ZoneOptions
{
    public ZoneKind Kind { get; set; } = ZoneKind.Transit;

    /// <summary>Origens no formato "leitor:antena" ou "leitor:*".</summary>
    public string[] Sources { get; set; } = [];
}

public sealed class FlowOptions
{
    public string Name { get; set; } = string.Empty;
    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
}
