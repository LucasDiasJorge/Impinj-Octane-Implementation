namespace Impinj.Samples;

/// <summary>
/// Configurações do leitor RFID.
/// </summary>
public sealed class ReaderConfig
{
    public required string Hostname { get; init; }
    public double TransmitPower { get; init; } = 20.0;
    public double ReceiveSensitivity { get; init; } = -70.0;
    public ushort[] EnabledAntennas { get; init; } = [1];
    public ushort Session { get; init; } = 1;
}
