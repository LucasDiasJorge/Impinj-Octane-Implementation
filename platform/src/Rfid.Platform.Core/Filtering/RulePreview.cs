namespace Rfid.Platform.Core.Filtering;

/// <summary>
/// Resultado de simular uma regra contra as leituras recentes, antes de salvá-la.
/// </summary>
public sealed record RulePreview
{
    public required int ReadsAnalyzed { get; init; }
    public required int ReadsMatched { get; init; }
    public required int TagsAnalyzed { get; init; }
    public required int TagsMatched { get; init; }

    /// <summary>Tags hoje presentes que casam com a regra.</summary>
    public required int PresentTagsAffected { get; init; }

    public required IReadOnlyList<string> SampleEpcs { get; init; }
    public string? Warning { get; init; }
}
