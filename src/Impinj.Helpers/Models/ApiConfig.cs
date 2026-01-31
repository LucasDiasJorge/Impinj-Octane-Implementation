namespace Impinj.Helpers.Models;

/// <summary>
/// Configurações para integração com API REST.
/// </summary>
public sealed class ApiConfig
{
    public required string Url { get; init; }
    public string? BearerToken { get; init; }
    public int DebounceSeconds { get; init; } = 5;
    public int TimeoutSeconds { get; init; } = 30;
}
