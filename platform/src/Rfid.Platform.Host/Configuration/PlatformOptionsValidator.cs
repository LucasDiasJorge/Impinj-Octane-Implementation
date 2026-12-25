using Impinj.OctaneSdk;
using Microsoft.Extensions.Options;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;

namespace Rfid.Platform.Host.Configuration;

/// <summary>
/// Recusa configuração inválida na partida, com mensagem que diz o que corrigir.
/// </summary>
internal sealed class PlatformOptionsValidator : IValidateOptions<PlatformOptions>
{
    public ValidateOptionsResult Validate(string? name, PlatformOptions options)
    {
        List<string> errors = [];

        foreach ((string id, ReaderOptions reader) in options.Readers)
        {
            ValidateReader(errors, id, reader);
        }

        ValidateDelivery(errors, options.Delivery);
        ValidateZones(errors, options);

        PresenceOptions presence = options.Presence;
        Require(errors, presence.MinReads >= 1, "Presence:MinReads deve ser ao menos 1.");
        Require(errors, presence.MinTimeoutSeconds > 0 && presence.MinTimeoutSeconds <= presence.MaxTimeoutSeconds,
            "Presence: MinTimeoutSeconds deve ser positivo e não maior que MaxTimeoutSeconds.");
        Require(errors, options.Insights.BucketSeconds > 0, "Insights:BucketSeconds deve ser positivo.");
        Require(errors, options.Insights.EvaluateEverySeconds > 0, "Insights:EvaluateEverySeconds deve ser positivo.");
        Require(errors, options.Storage.RetentionDays >= 1, "Storage:RetentionDays deve ser ao menos 1.");
        Require(errors, !string.IsNullOrWhiteSpace(options.Storage.Path), "Storage:Path é obrigatório.");

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    private static void ValidateReader(List<string> errors, string id, ReaderOptions reader)
    {
        Require(errors, reader.EnabledAntennas.All(antenna => antenna is >= 1 and <= ushort.MaxValue),
            $"Readers:{id}:Antennas: a numeração começa em 1.");

        if (reader.Type != ReaderSourceType.Octane)
        {
            return;
        }

        Require(errors, !string.IsNullOrWhiteSpace(reader.Hostname), $"Readers:{id}:Hostname é obrigatório.");
        Require(errors, Enum.TryParse<SearchMode>(reader.SearchMode, ignoreCase: true, out _),
            $"Readers:{id}:SearchMode: use um destes valores: {string.Join(", ", Enum.GetNames<SearchMode>())}.");
        Require(errors, reader.Session <= 3, $"Readers:{id}:Session vai de 0 a 3.");

        foreach (string antenna in reader.AntennaPowerDbm.Keys)
        {
            Require(errors, int.TryParse(antenna, out int port) && reader.EnabledAntennas.Contains(port),
                $"Readers:{id}:AntennaPowerDbm:{antenna} não está entre as antenas ligadas.");
        }
    }

    private static void ValidateDelivery(List<string> errors, DeliveryOptions delivery)
    {
        if (!delivery.IsEnabled)
        {
            return;
        }

        bool validUrl = Uri.TryCreate(delivery.Url, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        Require(errors, validUrl, "Delivery:Url deve ser um endereço http ou https completo.");
        Require(errors, delivery.BatchSize is >= 1 and <= 1000, "Delivery:BatchSize vai de 1 a 1000.");
        Require(errors, delivery.TimeoutSeconds >= 1, "Delivery:TimeoutSeconds deve ser ao menos 1.");
        Require(errors, delivery.MaxBackoffSeconds >= 1, "Delivery:MaxBackoffSeconds deve ser ao menos 1.");
        Require(errors, delivery.MaxPending >= delivery.BatchSize, "Delivery:MaxPending não pode ser menor que BatchSize.");

        foreach (string type in delivery.EventTypes.Except(EventTypes.All))
        {
            errors.Add($"Delivery:EventTypes: '{type}' não existe. Use: {string.Join(", ", EventTypes.All)}.");
        }
    }

    private static void ValidateZones(List<string> errors, PlatformOptions options)
    {
        try
        {
            _ = new ZoneMap(options.Zones, options.Flows);
        }
        catch (ArgumentException exception)
        {
            errors.Add($"Zones: {exception.Message}");
        }

        foreach (FlowOptions flow in options.Flows)
        {
            Require(errors, flow.Name.Length > 0 && flow.From.Length > 0 && flow.To.Length > 0,
                "Flows: Name, From e To são obrigatórios.");
        }
    }

    private static void Require(List<string> errors, bool condition, string message)
    {
        if (!condition)
        {
            errors.Add(message);
        }
    }
}
