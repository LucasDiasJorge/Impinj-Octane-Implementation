using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;
using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Delivery;
using Rfid.Platform.Host.Readers;
using Rfid.Platform.Host.Settings;
using Rfid.Platform.Readers;

namespace Rfid.Platform.Host.Api;

public sealed record ReaderTestInput(string? Hostname);

public sealed record DeliveryTestResult(bool Ok, string Message, long Milliseconds);

public static class SettingsEndpoints
{
    private const string SampleEpc = "30340DFA81C0000000000001";

    public static void MapSettings(this RouteGroupBuilder settings)
    {
        settings.MapGet("/", (SettingsService service) => service.Get())
            .WithSummary("Configuração em vigor, sem os segredos");

        MapSection<GeneralSettings>(settings, SettingsSections.General, "Nome da instalação e retenção");
        MapSection<Dictionary<string, ReaderOptions>>(settings, SettingsSections.Readers, "Leitores e antenas");
        MapSection<ZoneSettings>(settings, SettingsSections.Zones, "Zonas e fluxos");
        MapSection<PresenceOptions>(settings, SettingsSections.Presence, "Detecção de presença");
        MapSection<FilterOptions>(settings, SettingsSections.Filter, "Ação padrão do filtro");
        MapSection<InsightOptions>(settings, SettingsSections.Insights, "Sensibilidade dos insights");
        MapSection<DeliveryInput>(settings, SettingsSections.Delivery, "Entrega à API externa");

        settings.MapDelete("/{section}", Results<Ok<SettingsView>, NotFound, ValidationProblem> (string section, SettingsService service) =>
            {
                if (!SettingsSections.All.Contains(section))
                {
                    return TypedResults.NotFound();
                }

                return service.Reset(section) is { Count: > 0 } errors ? Problem(errors) : TypedResults.Ok(service.Get());
            })
            .WithSummary("Descarta o que o painel salvou na seção e volta ao arquivo de configuração");

        settings.MapPost("/readers/test", async Task<Results<Ok<ProbeResult>, ValidationProblem>> (
                ReaderTestInput input, TimeProvider time, CancellationToken cancellationToken) =>
            string.IsNullOrWhiteSpace(input.Hostname)
                ? Problem([new OptionsError("Hostname", "Informe o endereço do leitor.")])
                : TypedResults.Ok(await ReaderProbe.TestAsync(input.Hostname.Trim(), time, cancellationToken)))
            .WithSummary("Confere se há um leitor escutando no endereço");

        settings.MapPost("/delivery/test", TestDeliveryAsync)
            .WithSummary("Envia um evento de exemplo (reason = test) com a configuração informada, sem salvar");
    }

    /// <summary>A seção é substituída por inteiro e passa a valer na hora.</summary>
    private static void MapSection<T>(RouteGroupBuilder settings, string section, string summary) where T : class
    {
        settings.MapPut($"/{section}", Results<Ok<SettingsView>, ValidationProblem> (JsonElement body, SettingsService service) =>
                service.Save<T>(section, body) is { Count: > 0 } errors ? Problem(errors) : TypedResults.Ok(service.Get()))
            .Accepts<T>("application/json")
            .WithSummary(summary);
    }

    private static async Task<Results<Ok<DeliveryTestResult>, ValidationProblem>> TestDeliveryAsync(
        DeliveryInput input,
        SettingsService service,
        LiveOptions live,
        DeliveryClient client,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        (DeliveryOptions? options, IReadOnlyList<OptionsError> errors) = service.Preview(input);

        if (options is null || errors.Count > 0)
        {
            return Problem(errors);
        }

        DateTimeOffset now = time.GetUtcNow();
        PlatformEvent sample = new()
        {
            Type = EventTypes.TagEntered,
            OccurredAt = now,
            RecordedAt = now,
            EnteredAt = now,
            Tag = EpcDecoder.Decode(SampleEpc),
            ReaderId = "teste",
            Antenna = 1,
            Zone = "teste",
            Reason = "test"
        };

        long started = time.GetTimestamp();
        DeliveryAttempt attempt = await client.PostAsync(
            options, live.Current.Site, $"test-{sample.Id}", [sample], cancellationToken);
        bool ok = attempt.Outcome == DeliveryOutcome.Delivered;

        return TypedResults.Ok(new DeliveryTestResult(
            ok,
            ok ? "A API externa aceitou o evento de exemplo." : attempt.Error!,
            (long)time.GetElapsedTime(started).TotalMilliseconds));
    }

    internal static ValidationProblem Problem(IEnumerable<OptionsError> errors)
    {
        return TypedResults.ValidationProblem(errors
            .GroupBy(error => error.Field)
            .ToDictionary(group => group.Key, group => group.Select(error => error.Message).ToArray()));
    }
}
