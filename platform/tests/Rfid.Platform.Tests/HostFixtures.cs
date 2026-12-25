using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Storage;

namespace Rfid.Platform.Tests;

/// <summary>Banco em arquivo temporário, apagado ao final.</summary>
internal sealed class TemporaryStore : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("rfid-platform-").FullName;

    public TemporaryStore(Action<PlatformOptions>? configure = null)
    {
        Options = new PlatformOptions { Storage = { Path = Path.Combine(_directory, "teste.db") } };
        configure?.Invoke(Options);
        Store = Reopen();
    }

    public PlatformOptions Options { get; }
    public PlatformStore Store { get; }

    public PlatformStore Reopen()
    {
        return new PlatformStore(Microsoft.Extensions.Options.Options.Create(Options), new TestEnvironment(_directory));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    private sealed class TestEnvironment(string root) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = root;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}

internal static class SampleEvents
{
    public static readonly DateTimeOffset Start = new(2026, 3, 11, 12, 0, 0, TimeSpan.Zero);

    public static PlatformEvent Tag(string type, string epc = Scenario.SampleEpc, int second = 0, string zone = "doca")
    {
        DateTimeOffset at = Start.AddSeconds(second);

        return new PlatformEvent
        {
            Type = type,
            OccurredAt = at,
            RecordedAt = at,
            EnteredAt = Start,
            Tag = EpcDecoder.Decode(epc),
            ReaderId = Scenario.Reader,
            Antenna = 1,
            Zone = zone
        };
    }
}

/// <summary>API externa de mentira, que responde o que o teste mandar.</summary>
internal sealed class FakeExternalApi : HttpMessageHandler, IHttpClientFactory
{
    private readonly Func<string, HttpStatusCode> _respond;
    private readonly List<(HttpRequestMessage Request, string Body)> _calls = [];

    public FakeExternalApi(Func<string, HttpStatusCode> respond)
    {
        _respond = respond;
    }

    public IReadOnlyList<(HttpRequestMessage Request, string Body)> Calls
    {
        get
        {
            lock (_calls)
            {
                return _calls.ToList();
            }
        }
    }

    public HttpClient CreateClient(string name)
    {
        return new HttpClient(this, disposeHandler: false);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string body = await request.Content!.ReadAsStringAsync(cancellationToken);

        lock (_calls)
        {
            _calls.Add((request, body));
        }

        return new HttpResponseMessage(_respond(body)) { Content = new StringContent("resposta") };
    }
}

/// <summary>Host completo, com leitor simulado e chave de API.</summary>
public sealed class PlatformFactory : WebApplicationFactory<Program>
{
    public const string ApiKey = "chave-de-teste";

    private readonly string _directory = Directory.CreateTempSubdirectory("rfid-platform-").FullName;

    public HttpClient CreateAuthorizedClient()
    {
        HttpClient client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiKey);
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Test");
        builder.ConfigureAppConfiguration(configuration => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Platform:Api:Key"] = ApiKey,
            ["Platform:Storage:Path"] = Path.Combine(_directory, "api.db"),
            ["Platform:Readers:simulado:Type"] = "Simulator",
            ["Platform:Readers:simulado:Simulator:StaticTags"] = "5"
        }));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing && Directory.Exists(_directory))
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(_directory, recursive: true);
        }
    }
}

internal static class Eventually
{
    /// <summary>Espera uma condição assíncrona sem depender de um tempo fixo.</summary>
    public static async Task AssertAsync(Func<Task<bool>> condition, string expectation)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));

        while (!await condition())
        {
            Assert.False(timeout.IsCancellationRequested, $"Não aconteceu a tempo: {expectation}");
            await Task.Delay(50);
        }
    }

    public static Task AssertAsync(Func<bool> condition, string expectation)
    {
        return AssertAsync(() => Task.FromResult(condition()), expectation);
    }
}
