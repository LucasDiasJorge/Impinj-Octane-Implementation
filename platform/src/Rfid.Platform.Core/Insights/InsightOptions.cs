namespace Rfid.Platform.Core.Insights;

/// <summary>
/// Limiares dos detectores. Os padrões servem para operação contínua; o perfil Demo
/// usa valores menores só para os insights aparecerem em minutos.
/// </summary>
public sealed class InsightOptions
{
    public double EvaluateEverySeconds { get; set; } = 15;

    /// <summary>Largura de cada ponto das séries de tráfego (60 pontos são mantidos).</summary>
    public double BucketSeconds { get; set; } = 60;

    /// <summary>Tempo sem a condição até o insight se resolver sozinho.</summary>
    public double ResolveAfterSeconds { get; set; } = 120;

    public double DismissHours { get; set; } = 24;

    /// <summary>Tag parada em zona de passagem por mais que isso é parasita.</summary>
    public double ParasiteAfterMinutes { get; set; } = 30;

    /// <summary>Fração das tags que o prefixo dominante precisa ter para os demais serem "de fora".</summary>
    public double DominantCompanyShare { get; set; } = 0.8;

    public int MinTagsForCompanyProfile { get; set; } = 20;
    public int MinUnprogrammedTags { get; set; } = 3;

    public double GhostRatio { get; set; } = 0.3;
    public int MinTagsForGhostRatio { get; set; } = 30;

    /// <summary>Reentradas falsas na última hora para a tag ser considerada instável.</summary>
    public int UnstableFlaps { get; set; } = 3;

    public double WeakSignalDropDb { get; set; } = 6;
    public double ClockSkewSeconds { get; set; } = 5;
    public double ReaderOfflineMinutes { get; set; } = 2;
    public double DeliveryStalledMinutes { get; set; } = 5;

    /// <summary>Desvios robustos em relação à mediana do mesmo horário em outros dias.</summary>
    public double VolumeAnomalyScore { get; set; } = 4;
}
