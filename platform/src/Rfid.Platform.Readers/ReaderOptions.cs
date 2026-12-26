using System.Text.Json.Serialization;

namespace Rfid.Platform.Readers;

public enum ReaderSourceType
{
    Octane,
    Simulator
}

/// <summary>Quem conversa com o leitor.</summary>
public enum ReaderConnection
{
    /// <summary>A própria plataforma.</summary>
    Direct,

    /// <summary>
    /// Um <c>rfid-edge</c>, dentro do leitor ou ao lado dele. A plataforma não procura o leitor:
    /// recebe as leituras do edge e devolve a ele esta configuração.
    /// </summary>
    Edge
}

public sealed class ReaderOptions
{
    /// <summary>Endereço usado pelo edge quando <see cref="Hostname"/> está vazio: o próprio aparelho.</summary>
    public const string SameDevice = "127.0.0.1";

    public ReaderSourceType Type { get; set; } = ReaderSourceType.Octane;
    public ReaderConnection Connection { get; set; } = ReaderConnection.Direct;

    /// <summary>Endereço do leitor, visto de quem se conecta a ele.</summary>
    public string Hostname { get; set; } = string.Empty;

    /// <summary>Antenas ligadas. Vazio liga só a 1.</summary>
    public int[] Antennas { get; set; } = [];

    public double TxPowerDbm { get; set; } = 24;

    /// <summary>Potência específica por antena, quando difere de <see cref="TxPowerDbm"/>.</summary>
    public Dictionary<string, double> AntennaPowerDbm { get; set; } = [];

    /// <summary>Vazio usa a sensibilidade máxima do leitor.</summary>
    public double? RxSensitivityDbm { get; set; }

    /// <summary>
    /// DualTarget mantém a tag respondendo enquanto está no campo, que é do que a detecção
    /// de presença precisa. Com SingleTarget a tag cala após a primeira leitura.
    /// </summary>
    public string SearchMode { get; set; } = "DualTarget";

    public ushort Session { get; set; } = 1;

    /// <summary>Lê o TID junto com o EPC. Necessário para detectar EPC repetido em chips diferentes.</summary>
    public bool FastId { get; set; } = true;

    public SimulatorOptions Simulator { get; set; } = new();
    public EdgeTuning Edge { get; set; } = new();

    [JsonIgnore]
    public IReadOnlyList<int> EnabledAntennas => Antennas.Length == 0 ? [1] : Antennas;
}

/// <summary>O que o edge faz com as leituras antes de enviar. Só vale com <see cref="ReaderConnection.Edge"/>.</summary>
public sealed class EdgeTuning
{
    /// <summary>
    /// Leituras da mesma tag na mesma antena dentro desta janela viram um registro só. É também a
    /// frequência de envio e a precisão da hora de entrada.
    /// </summary>
    public double WindowSeconds { get; set; } = 1;

    /// <summary>O mesmo, para o que o filtro ignora: só serve para contar, então pode esperar mais.</summary>
    public double IgnoredWindowSeconds { get; set; } = 30;

    /// <summary>Espaço em disco para guardar leituras enquanto a rede está fora. Acima disso, saem as mais antigas.</summary>
    public int BufferMegabytes { get; set; } = 64;
}

public sealed class SimulatorOptions
{
    public int Seed { get; set; } = 42;

    /// <summary>Tags que atravessam as antenas, da primeira para a última ou no sentido contrário.</summary>
    public double TransitsPerMinute { get; set; }

    /// <summary>Tags paradas, distribuídas entre as antenas.</summary>
    public int StaticTags { get; set; }

    /// <summary>Tags distantes, vistas de relance pela última antena.</summary>
    public double GhostsPerMinute { get; set; }

    /// <summary>Antena que para de ler depois de <see cref="FailAfterSeconds"/>. Zero desliga.</summary>
    public int FailingAntenna { get; set; }

    public double FailAfterSeconds { get; set; }
}
