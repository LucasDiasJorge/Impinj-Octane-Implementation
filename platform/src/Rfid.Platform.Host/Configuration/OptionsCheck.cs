using System.Numerics;
using Impinj.OctaneSdk;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Readers;

namespace Rfid.Platform.Host.Configuration;

/// <summary>Campo no formato da configuração, como <c>Readers:portal:Hostname</c>, e o que corrigir nele.</summary>
public sealed record OptionsError(string Field, string Message);

/// <summary>As mesmas regras valem para o arquivo, na partida, e para o que é salvo pelo painel.</summary>
internal static class OptionsCheck
{
    private const int MaxNameLength = 64;
    private const double MaxSeconds = 86_400;
    private const double MaxMinutes = 43_200;

    /// <summary>Cabeçalhos que a própria plataforma ou o HTTP controlam.</summary>
    private static readonly HashSet<string> ReservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Transfer-Encoding", "Content-Type", "Content-Length", "Idempotency-Key", "X-Rfid-Signature"
    };

    public static IReadOnlyList<OptionsError> Check(PlatformOptions options)
    {
        Report report = new();

        report.Require(IsName(options.Site), "Site", "Dê um nome à instalação, com até 64 caracteres.");
        report.Require(!string.IsNullOrWhiteSpace(options.Storage.Path), "Storage:Path", "É obrigatório.");
        report.Range(options.Storage.RetentionDays, 1, 3650, "Storage:RetentionDays");

        foreach ((string id, ReaderOptions reader) in options.Readers)
        {
            CheckReader(report, id, reader);
        }

        CheckZones(report, options);
        CheckPresence(report, options.Presence);
        CheckInsights(report, options.Insights);
        CheckDelivery(report, options.Delivery);
        return report.Errors;
    }

    private static void CheckReader(Report report, string id, ReaderOptions reader)
    {
        string field = $"Readers:{id}";

        report.Require(IsName(id) && !id.Contains(':'), field,
            "O nome do leitor vai de 1 a 64 caracteres, sem dois-pontos nem espaço nas pontas.");
        report.Require(reader.EnabledAntennas.All(antenna => antenna is >= 1 and <= ushort.MaxValue), $"{field}:Antennas",
            "A numeração começa em 1.");
        report.Require(reader.EnabledAntennas.Distinct().Count() == reader.EnabledAntennas.Count, $"{field}:Antennas",
            "Há uma antena repetida.");
        CheckEdge(report, field, reader);

        if (reader.Type == ReaderSourceType.Simulator)
        {
            SimulatorOptions simulator = reader.Simulator;
            report.Range(simulator.TransitsPerMinute, 0, 600, $"{field}:Simulator:TransitsPerMinute");
            report.Range(simulator.StaticTags, 0, 5_000, $"{field}:Simulator:StaticTags");
            report.Range(simulator.GhostsPerMinute, 0, 600, $"{field}:Simulator:GhostsPerMinute");
            return;
        }

        report.Require(reader.Connection == ReaderConnection.Edge || !string.IsNullOrWhiteSpace(reader.Hostname),
            $"{field}:Hostname", "É obrigatório.");
        report.Require(Enum.TryParse<SearchMode>(reader.SearchMode, ignoreCase: true, out _), $"{field}:SearchMode",
            $"Use um destes valores: {string.Join(", ", Enum.GetNames<SearchMode>())}.");
        report.Range(reader.Session, 0, 3, $"{field}:Session");
        report.Range(reader.TxPowerDbm, 0, 36, $"{field}:TxPowerDbm");
        report.Require(reader.RxSensitivityDbm is null or (>= -100 and < 0), $"{field}:RxSensitivityDbm",
            "Use um valor entre -100 e -1 dBm, ou deixe vazio para a sensibilidade máxima.");

        foreach ((string antenna, double power) in reader.AntennaPowerDbm)
        {
            report.Require(int.TryParse(antenna, out int port) && reader.EnabledAntennas.Contains(port),
                $"{field}:AntennaPowerDbm:{antenna}", "Não está entre as antenas ligadas.");
            report.Range(power, 0, 36, $"{field}:AntennaPowerDbm:{antenna}");
        }
    }

    private static void CheckEdge(Report report, string field, ReaderOptions reader)
    {
        // Uma janela maior que isto atrapalharia a confirmação e a troca de zona, que olham poucos segundos.
        report.Range(reader.Edge.WindowSeconds, 0.2, 2, $"{field}:Edge:WindowSeconds");
        report.Range(reader.Edge.IgnoredWindowSeconds, 1, 300, $"{field}:Edge:IgnoredWindowSeconds");
        report.Range(reader.Edge.BufferMegabytes, 1, 4_096, $"{field}:Edge:BufferMegabytes");
    }

    private static void CheckZones(Report report, PlatformOptions options)
    {
        foreach (string zone in options.Zones.Keys)
        {
            report.Require(IsName(zone), $"Zones:{zone}", "O nome da zona vai de 1 a 64 caracteres, sem espaço nas pontas.");
        }

        try
        {
            _ = new ZoneMap(options.Zones, options.Flows);
        }
        catch (ArgumentException exception)
        {
            report.Add("Zones", exception.Message);
        }

        for (int index = 0; index < options.Flows.Count; index++)
        {
            FlowOptions flow = options.Flows[index];
            string field = $"Flows:{index}";

            report.Require(IsName(flow.Name), $"{field}:Name", "Dê um nome ao fluxo.");
            report.Require(flow.From.Length > 0, $"{field}:From", "Escolha a zona de origem.");
            report.Require(flow.To.Length > 0, $"{field}:To", "Escolha a zona de destino.");
            report.Require(flow.From.Length == 0 || !flow.From.Equals(flow.To, StringComparison.OrdinalIgnoreCase),
                $"{field}:To", "Origem e destino precisam ser zonas diferentes.");
        }
    }

    private static void CheckPresence(Report report, PresenceOptions presence)
    {
        const string field = "Presence";

        report.Range(presence.MinReads, 1, 100, $"{field}:MinReads");
        report.Range(presence.ConfirmWindowSeconds, 0.1, 3_600, $"{field}:ConfirmWindowSeconds");
        report.Range(presence.InstantConfirmRssiDbm, -100, 0, $"{field}:InstantConfirmRssiDbm");
        report.Range(presence.MinTimeoutSeconds, 0.1, MaxSeconds, $"{field}:MinTimeoutSeconds");
        report.Range(presence.DefaultTimeoutSeconds, 0.1, MaxSeconds, $"{field}:DefaultTimeoutSeconds");
        report.Range(presence.MaxTimeoutSeconds, 0.1, MaxSeconds, $"{field}:MaxTimeoutSeconds");
        report.Require(presence.MinTimeoutSeconds <= presence.MaxTimeoutSeconds, $"{field}:MaxTimeoutSeconds",
            "Não pode ser menor que o tempo mínimo de saída (MinTimeoutSeconds).");
        report.Range(presence.FlapWindowSeconds, 0, MaxSeconds, $"{field}:FlapWindowSeconds");
        report.Range(presence.TransitWindowSeconds, 0, MaxSeconds, $"{field}:TransitWindowSeconds");
        report.Range(presence.ZoneHysteresisDb, 0, 40, $"{field}:ZoneHysteresisDb");
        report.Range(presence.ZoneConfirmReads, 1, 100, $"{field}:ZoneConfirmReads");
        report.Range(presence.ZoneStaleSeconds, 0.1, 3_600, $"{field}:ZoneStaleSeconds");
        report.Range(presence.MaxTrackedTags, 100, 1_000_000, $"{field}:MaxTrackedTags");
    }

    private static void CheckInsights(Report report, InsightOptions insights)
    {
        const string field = "Insights";

        report.Range(insights.EvaluateEverySeconds, 1, 3_600, $"{field}:EvaluateEverySeconds");
        report.Range(insights.BucketSeconds, 1, 3_600, $"{field}:BucketSeconds");
        report.Range(insights.ResolveAfterSeconds, 1, MaxSeconds, $"{field}:ResolveAfterSeconds");
        report.Range(insights.DismissHours, 0.1, 8_760, $"{field}:DismissHours");
        report.Range(insights.ParasiteAfterMinutes, 0.1, MaxMinutes, $"{field}:ParasiteAfterMinutes");
        report.Range(insights.DominantCompanyShare, 0.5, 1, $"{field}:DominantCompanyShare");
        report.Range(insights.MinTagsForCompanyProfile, 1, 100_000, $"{field}:MinTagsForCompanyProfile");
        report.Range(insights.MinUnprogrammedTags, 1, 100_000, $"{field}:MinUnprogrammedTags");
        report.Range(insights.GhostRatio, 0.01, 1, $"{field}:GhostRatio");
        report.Range(insights.MinTagsForGhostRatio, 1, 100_000, $"{field}:MinTagsForGhostRatio");
        report.Range(insights.UnstableFlaps, 1, 1_000, $"{field}:UnstableFlaps");
        report.Range(insights.WeakSignalDropDb, 1, 60, $"{field}:WeakSignalDropDb");
        report.Range(insights.ClockSkewSeconds, 0.1, MaxSeconds, $"{field}:ClockSkewSeconds");
        report.Range(insights.ReaderOfflineMinutes, 0.1, MaxMinutes, $"{field}:ReaderOfflineMinutes");
        report.Range(insights.DeliveryStalledMinutes, 0.1, MaxMinutes, $"{field}:DeliveryStalledMinutes");
        report.Range(insights.VolumeAnomalyScore, 1, 100, $"{field}:VolumeAnomalyScore");
    }

    private static void CheckDelivery(Report report, DeliveryOptions delivery)
    {
        const string field = "Delivery";

        report.Range(delivery.BatchSize, 1, 1_000, $"{field}:BatchSize");
        report.Range(delivery.TimeoutSeconds, 1, 300, $"{field}:TimeoutSeconds");
        report.Range(delivery.MaxBackoffSeconds, 1, (int)MaxSeconds, $"{field}:MaxBackoffSeconds");
        report.Range(delivery.MaxPending, 1, 10_000_000, $"{field}:MaxPending");
        report.Require(delivery.MaxPending >= delivery.BatchSize, $"{field}:MaxPending", "Não pode ser menor que o lote (BatchSize).");

        foreach (string type in delivery.EventTypes.Except(EventTypes.All))
        {
            report.Add($"{field}:EventTypes", $"'{type}' não existe. Use: {string.Join(", ", EventTypes.All)}.");
        }

        foreach ((string name, string value) in delivery.Headers)
        {
            report.Require(IsHeaderName(name), $"{field}:Headers:{name}", "Use só letras, números e hífen no nome do cabeçalho.");
            report.Require(!ReservedHeaders.Contains(name), $"{field}:Headers:{name}", "Este cabeçalho é preenchido pela plataforma.");
            report.Require(!value.Any(char.IsControl), $"{field}:Headers:{name}", "O valor não pode ter quebra de linha.");
        }

        if (!string.IsNullOrWhiteSpace(delivery.Url))
        {
            bool valid = Uri.TryCreate(delivery.Url, UriKind.Absolute, out Uri? uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
            report.Require(valid, $"{field}:Url", "Deve ser um endereço http ou https completo.");
        }
    }

    private static bool IsName(string name)
    {
        return name.Length is > 0 and <= MaxNameLength && name.Trim() == name && !name.Any(char.IsControl);
    }

    private static bool IsHeaderName(string name)
    {
        return name.Length > 0 && name.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
    }

    private sealed class Report
    {
        public List<OptionsError> Errors { get; } = [];

        public void Add(string field, string message)
        {
            Errors.Add(new OptionsError(field, message));
        }

        public void Require(bool condition, string field, string message)
        {
            if (!condition)
            {
                Add(field, message);
            }
        }

        public void Range<T>(T value, T minimum, T maximum, string field) where T : INumber<T>
        {
            Require(value >= minimum && value <= maximum, field, $"Use um valor de {Show(minimum)} a {Show(maximum)}.");
        }

        private static string Show<T>(T value) where T : INumber<T>
        {
            return string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0}", value).Replace('.', ',');
        }
    }
}
