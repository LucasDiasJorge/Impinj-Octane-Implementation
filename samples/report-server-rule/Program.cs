using System.Net.Http.Headers;
using System.Net.Http.Json;
using Impinj.Helpers;
using Impinj.OctaneSdk;
using Impinj.Samples;

namespace ReportServerRule;

/// <summary>
/// Envia as leituras para uma API REST, sem repetir a mesma tag antes do intervalo.
/// Se a API estiver fora, a leitura se perde: para guardar e tentar de novo, veja o sample structured.
/// </summary>
internal static class Program
{
    /// <summary>Por variável de ambiente, para o segredo não ficar no histórico do terminal.</summary>
    private const string TokenVariable = "API_TOKEN";

    public static int Main(string[] args)
    {
        return Sample.Run(args, "<leitor> --url http://localhost:8892/api/v2/reader/read/serial [--intervalo 5] [--antenas 1] [--potencia 24]", Report);
    }

    private static void Report(SampleArgs args)
    {
        ReaderConfig config = args.Reader(transmitPower: 24);
        ApiConfig api = new()
        {
            Url = args.Required("--url"),
            BearerToken = Environment.GetEnvironmentVariable(TokenVariable),
            DebounceSeconds = (int)args.Number("--intervalo", 5)
        };

        using HttpClient client = CreateClient(api);
        TagDebouncer debouncer = new(api.DebounceSeconds);

        using ReaderSession session = new();
        session.Connect(config.Hostname)
            .Configure(CommonSettings.BasicRead(config))
            .OnTagsReported((_, report) => SendNew(client, api, debouncer, report))
            .Start()
            .WaitForEnter($"Enviando leituras para {api.Url}... Pressione ENTER para parar.");
    }

    private static HttpClient CreateClient(ApiConfig api)
    {
        if (!Uri.TryCreate(api.Url, UriKind.Absolute, out Uri? url) || !url.Scheme.StartsWith("http", StringComparison.Ordinal))
        {
            throw new SampleUsageException($"\"{api.Url}\" não é um endereço http ou https.");
        }

        HttpClient client = new() { Timeout = TimeSpan.FromSeconds(api.TimeoutSeconds) };

        if (!string.IsNullOrEmpty(api.BearerToken))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", api.BearerToken);
        }

        return client;
    }

    private static void SendNew(HttpClient client, ApiConfig api, TagDebouncer debouncer, TagReport report)
    {
        foreach (Tag tag in report)
        {
            TagPayload payload = new()
            {
                Epc = tag.Epc.ToString(),
                Antenna = tag.AntennaPortNumber,
                Timestamp = tag.FirstSeenTime.Utc,
                Rssi = tag.PeakRssiInDbm
            };

            if (debouncer.ShouldReport(payload.Epc))
            {
                // Sem esperar: uma API lenta não pode segurar as leituras seguintes.
                _ = SendAsync(client, api.Url, payload);
            }
        }
    }

    private static async Task SendAsync(HttpClient client, string url, TagPayload payload)
    {
        try
        {
            using HttpResponseMessage response = await client.PostAsJsonAsync(url, payload);
            Console.WriteLine(response.IsSuccessStatusCode
                ? $"[OK] {payload.Epc}"
                : $"[ERRO] {payload.Epc} - a API respondeu {(int)response.StatusCode}");
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            Console.WriteLine($"[ERRO] {payload.Epc} - {exception.Message}");
        }
    }
}
