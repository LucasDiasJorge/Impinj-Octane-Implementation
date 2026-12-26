namespace ReportServerRule;

/// <summary>
/// Representa os dados de uma tag para envio via API.
/// </summary>
public sealed class TagPayload
{
    public required string Epc { get; init; }
    public ushort Antenna { get; init; }

    /// <summary>Microssegundos desde 1970, em UTC, como o leitor informa.</summary>
    public ulong Timestamp { get; init; }

    public double Rssi { get; init; }
}
