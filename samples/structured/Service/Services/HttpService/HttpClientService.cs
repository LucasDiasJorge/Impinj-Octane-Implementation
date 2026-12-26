using System.Net.Http.Json;
using Impinj.OctaneSdk;
using Service.Services.HttpService.Interfaces;

namespace Service.Services.HttpService;

public sealed class HttpClientService : IHttpClientService, IDisposable
{
    private const ulong MicrosecondsPerSecond = 1_000_000;

    private readonly HttpClient _client = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly string _url;

    public HttpClientService(string url, string? apiKey)
    {
        _url = url;

        if (!string.IsNullOrEmpty(apiKey))
        {
            _client.DefaultRequestHeaders.Add("X-API-KEY", apiKey);
        }
    }

    public async Task<bool> SendTagToApiAsync(Tag tag, CancellationToken cancellationToken)
    {
        var body = new
        {
            data = new[]
            {
                new
                {
                    epc = tag.Epc.ToString(),
                    antenna = tag.AntennaPortNumber,
                    timestamp = tag.FirstSeenTime.Utc / MicrosecondsPerSecond
                }
            }
        };

        try
        {
            using HttpResponseMessage response = await _client.PostAsJsonAsync(_url, body, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"A API respondeu {(int)response.StatusCode} para {tag.Epc}");
            }

            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException
            && !cancellationToken.IsCancellationRequested)
        {
            Console.WriteLine($"Não deu para enviar {tag.Epc}: {exception.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        _client.Dispose();
    }
}
