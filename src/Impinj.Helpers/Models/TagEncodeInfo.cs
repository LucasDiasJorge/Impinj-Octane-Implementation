namespace Impinj.Helpers.Models;

/// <summary>
/// Informações para codificação/gravação de uma tag.
/// </summary>
public sealed class TagEncodeInfo
{
    public required string CurrentEpc { get; init; }
    public required string Tid { get; init; }
    public required string NewEpc { get; init; }
    public bool Encoded { get; set; }
}
