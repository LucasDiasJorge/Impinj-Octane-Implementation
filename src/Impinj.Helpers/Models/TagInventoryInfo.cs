namespace Impinj.Helpers.Models;

/// <summary>
/// Informações de uma tag durante inventário.
/// </summary>
public sealed class TagInventoryInfo
{
    public required string Epc { get; init; }
    public ushort Antenna { get; init; }
    public DateTime FirstSeen { get; init; }
    public DateTime LastSeen { get; set; }
    public int SeenCount { get; set; }
}
