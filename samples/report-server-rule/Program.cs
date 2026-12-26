using Impinj.Helpers.Models;
using Impinj.OctaneSdk;
using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace ReportServerRule;

/// <summary>
/// Envia leituras de tags para API REST com debounce.
/// Mesma tag só é reportada novamente após intervalo configurado.
/// </summary>
internal static class Program
{
    private const string ReaderIp = "10.0.1.122";
    private const string ApiUrl = "http://localhost:8892/api/v2/reader/read/serial";
    private const string BearerToken = "<TOKEN>";
    private const int DebounceSeconds = 5;
    private const double TransmitPower = 24.0;

    private static readonly ConcurrentDictionary<string, DateTime> LastReportTimes = new();

    public static void Main()
    {
        ImpinjReader reader = new ImpinjReader();

        try
        {
            ConnectToReader(reader);
            ConfigureReader(reader);
            RegisterTagHandler(reader);
            StartReading(reader);

            WaitForUserInput();

            StopAndDisconnect(reader);
        }
        catch (OctaneSdkException exception)
        {
            Console.WriteLine($"Erro SDK: {exception.Message}");
        }
        catch (Exception exception)
        {
            Console.WriteLine($"Erro: {exception.Message}");
        }
    }

    private static void ConnectToReader(ImpinjReader reader)
    {
        Console.WriteLine("Conectando ao leitor...");
        reader.Connect(ReaderIp);
    }

    private static void ConfigureReader(ImpinjReader reader)
    {
        Settings settings = reader.QueryDefaultSettings();

        settings.Report.Mode = ReportMode.Individual;
        settings.Report.IncludeFirstSeenTime = true;

        settings.Antennas.GetAntenna(1).IsEnabled = true;
        settings.Antennas.GetAntenna(1).TxPowerInDbm = TransmitPower;

        reader.ApplySettings(settings);
    }

    private static void RegisterTagHandler(ImpinjReader reader)
    {
        reader.TagsReported += OnTagsReported;
    }

    private static async void OnTagsReported(ImpinjReader sender, TagReport report)
    {
        foreach (Tag tag in report)
        {
            string epc = tag.Epc.ToString();

            if (ShouldReportTag(epc))
            {
                await SendTagToApiAsync(tag);
            }
        }
    }

    private static bool ShouldReportTag(string epc)
    {
        DateTime now = DateTime.UtcNow;

        if (LastReportTimes.TryGetValue(epc, out DateTime lastReportTime))
        {
            TimeSpan timeSinceLastReport = now - lastReportTime;

            if (timeSinceLastReport.TotalSeconds < DebounceSeconds)
            {
                return false;
            }
        }

        LastReportTimes[epc] = now;
        return true;
    }

    private static async Task SendTagToApiAsync(Tag tag)
    {
        string epc = tag.Epc.ToString();

        try
        {
            TagPayload payload = CreatePayload(tag);
            HttpResponseMessage response = await PostToApiAsync(payload);

            LogApiResponse(epc, response);
        }
        catch (Exception exception)
        {
            Console.WriteLine($"[ERRO] {epc} - {exception.Message}");
        }
    }

    private static TagPayload CreatePayload(Tag tag)
    {
        return new TagPayload
        {
            Epc = tag.Epc.ToString(),
            Antenna = tag.AntennaPortNumber,
            Timestamp = tag.FirstSeenTime.Utc,
            Rssi = tag.PeakRssiInDbm
        };
    }

    private static async Task<HttpResponseMessage> PostToApiAsync(TagPayload payload)
    {
        using HttpClient httpClient = new HttpClient();
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", BearerToken);

        HttpResponseMessage response = await httpClient.PostAsJsonAsync(ApiUrl, payload);
        return response;
    }

    private static void LogApiResponse(string epc, HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            Console.WriteLine($"[OK] {epc}");
        }
        else
        {
            int statusCode = (int)response.StatusCode;
            Console.WriteLine($"[ERRO] {epc} - Status: {statusCode}");
        }
    }

    private static void StartReading(ImpinjReader reader)
    {
        reader.Start();
        Console.WriteLine("Enviando leituras pra API... Pressione ENTER pra parar.");
    }

    private static void WaitForUserInput()
    {
        Console.ReadLine();
    }

    private static void StopAndDisconnect(ImpinjReader reader)
    {
        reader.Stop();
        reader.Disconnect();
    }
}
