using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Rfid.Platform.Edge;
using Rfid.Platform.Edge.Guard;
using Rfid.Platform.Edge.Versions;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Tests;

/// <summary>Central de verdade e edge de verdade, ligados por uma rede que o teste derruba.</summary>
public sealed class RemoteApiTests : IDisposable
{
    private const string Simulated =
        """{ "type": "simulator", "connection": "edge", "antennas": [1, 2], "simulator": { "staticTags": 4 } }""";

    private readonly string _directory = Directory.CreateTempSubdirectory("rfid-platform-").FullName;
    private readonly PlatformFactory _factory;
    private readonly HttpClient _client;

    public RemoteApiTests()
    {
        _factory = new PlatformFactory(Path.Combine(_directory, "central"), null);
        _client = _factory.CreateAuthorizedClient();
    }

    public void Dispose()
    {
        _factory.Dispose();
        TemporaryFolder.Delete(_directory);
    }

    [Fact]
    public async Task ReadersAreConfiguredOneByOne()
    {
        JsonElement created = await SendAsync(HttpMethod.Put, "/readers/portal", """{ "hostname": "10.0.0.9", "connection": "edge" }""");
        Assert.Equal("noKey", created.GetProperty("edge").GetProperty("state").GetString());

        JsonElement patched = await SendAsync(HttpMethod.Patch, "/readers/PORTAL", """{ "txPowerDbm": 27.5, "antennaPowerDbm": { "1": 20 } }""");
        JsonElement options = patched.GetProperty("options");
        Assert.Equal(("10.0.0.9", 27.5), (options.GetProperty("hostname").GetString(), options.GetProperty("txPowerDbm").GetDouble()));

        patched = await SendAsync(HttpMethod.Patch, "/readers/portal", """{ "antennaPowerDbm": { "1": null } }""");
        Assert.Empty(patched.GetProperty("options").GetProperty("antennaPowerDbm").EnumerateObject());
        Assert.True((await GetAsync("/settings")).GetProperty("readers").TryGetProperty("simulado", out _));

        await SendAsync(HttpMethod.Patch, "/readers/portal", """{ "txPowerDbm": 99 }""", HttpStatusCode.BadRequest);
        await SendAsync(HttpMethod.Patch, "/readers/portal", """{ "potencia": 20 }""", HttpStatusCode.BadRequest);
        await SendAsync(HttpMethod.Patch, "/readers/outro", """{ "txPowerDbm": 20 }""", HttpStatusCode.NotFound);
        await SendAsync(HttpMethod.Post, "/readers/simulado/key", null, HttpStatusCode.Conflict);

        await SendAsync(HttpMethod.Delete, "/readers/portal", null, HttpStatusCode.NoContent);
        await SendAsync(HttpMethod.Get, "/readers/portal", null, HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task OnlyTheCurrentKeyOfARemoteReaderOpensTheDoor()
    {
        await SendAsync(HttpMethod.Put, "/readers/portal", Simulated);
        string old = await IssueKeyAsync();
        string key = await IssueKeyAsync();

        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(null, "{}"));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(PlatformFactory.ApiKey, "{}"));
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(old, "{}"));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(key, "{}"));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(key, "lixo"));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(key, Sync("""{ "epc": "zz" }""")));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(key, Sync("null")));
        await Eventually.AssertAsync(async () => await PostAsync(key, Sync("""{ "epc": "AA01", "antenna": 1 }""")) == HttpStatusCode.OK, "envio aceito");

        // A chave do leitor não abre a API.
        using HttpClient reader = _factory.CreateClient();
        reader.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
        Assert.Equal(HttpStatusCode.Unauthorized, (await reader.GetAsync("/api/v1/tags")).StatusCode);

        await SendAsync(HttpMethod.Patch, "/readers/portal", """{ "connection": "direct" }""");
        Assert.Equal(HttpStatusCode.Conflict, await PostAsync(key, Sync("""{ "epc": "AA01" }""")));

        await SendAsync(HttpMethod.Delete, "/readers/portal", null, HttpStatusCode.NoContent);
        Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(key, Sync("""{ "epc": "AA01" }""")));
    }

    [Fact]
    public async Task TheEdgeReadsObeysAndSurvivesTheNetwork()
    {
        await SendAsync(HttpMethod.Put, "/readers/portal", Simulated);
        Network network = new(_factory.Server.CreateHandler());
        string key = await IssueKeyAsync();

        using (EdgeWorker edge = await StartEdgeAsync(key, network))
        {
            await PresentAsync(4, "tags lidas pelo edge");
            await WaitForEdgeAsync(view => view.GetProperty("configApplied").GetBoolean(), "configuração aplicada");

            // Comando à distância: outra quantidade de tags, uma antena só.
            await SendAsync(HttpMethod.Patch, "/readers/portal", """{ "antennas": [2], "simulator": { "staticTags": 6 } }""");
            await PresentAsync(6, "leitor reconfigurado à distância", tag => tag.GetProperty("antenna").GetInt32() == 2);

            // Sem rede, continua lendo; desligado sem rede, guarda em disco.
            network.Down = true;
            await Task.Delay(TimeSpan.FromSeconds(2));
            await edge.StopAsync(CancellationToken.None);
        }

        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_directory, "edge", "leituras")));
        long before = (await GetAsync("/overview")).GetProperty("totals").GetProperty("reads").GetInt64();
        network.Down = false;

        using (EdgeWorker edge = await StartEdgeAsync(key, network))
        {
            await Eventually.AssertAsync(
                () => Directory.GetFiles(Path.Combine(_directory, "edge", "leituras")).Length == 0, "leituras guardadas entregues");
            Assert.True((await GetAsync("/overview")).GetProperty("totals").GetProperty("reads").GetInt64() > before);
            await PresentAsync(6, "as mesmas tags, sem saída falsa");
            await edge.StopAsync(CancellationToken.None);
        }

        JsonElement departures = await GetAsync("/events?type=tag.departed&limit=1000");
        Assert.DoesNotContain(departures.GetProperty("events").EnumerateArray(), item =>
            item.GetProperty("readerId").GetString() == "portal" && item.GetProperty("antenna").GetInt32() == 2);
    }

    [Fact]
    public async Task AVersionGoesFromTheUploadToTheReaderAndBack()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // O pacote de mentira é um script de shell.
        }

        await SendAsync(HttpMethod.Put, "/readers/portal", Simulated);
        string key = await IssueKeyAsync();
        byte[] package = TestPackage.Create("9.9.0", "exit 0");

        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync([1, 2, 3])).Status);
        (HttpStatusCode status, JsonElement release) = await UploadAsync(package);
        string sha256 = release.GetProperty("sha256").GetString()!;
        Assert.Equal((HttpStatusCode.OK, "9.9.0"), (status, release.GetProperty("version").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadAsync(TestPackage.Create("9.9.0", "exit 1"))).Status);

        // Baixar exige a chave do leitor; a da API não serve, e a do leitor não envia pacotes.
        using HttpClient stranger = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync($"{EdgeProtocol.ReleasesPath}/{sha256}")).StatusCode);

        await SendAsync(HttpMethod.Post, "/edge-releases/9.9.0/install", """{ "readers": ["simulado"] }""", HttpStatusCode.BadRequest);
        await SendAsync(HttpMethod.Post, "/edge-releases/1.0.0/install", null, HttpStatusCode.NotFound);
        await SendAsync(HttpMethod.Post, "/edge-releases/9.9.0/install", null);

        FakeGuard guard = new();

        using (EdgeWorker edge = await StartEdgeAsync(key, _factory.Server.CreateHandler(), guard))
        {
            await Eventually.AssertAsync(() => guard.Installed is not null, "versão baixada, conferida e pronta para trocar");
            Assert.Equal((sha256, true), (guard.Installed!.Package.Sha256, guard.Installed.WasReading));
            Assert.True(File.Exists(Path.Combine(VersionStore.FolderOf(Path.Combine(_directory, "edge", "versoes"), sha256), "rfid-edge")));
            await SendAsync(HttpMethod.Delete, $"/edge-releases/9.9.0/{EdgePackage.CurrentRuntime}", null, HttpStatusCode.Conflict);
            await edge.StopAsync(CancellationToken.None);
        }

        // O guardião liga a versão nova, que só confirma depois de ler e falar com a central.
        guard = new FakeGuard(new Briefing { Home = "/", Package = sha256, OnTrial = true, WasReading = true });

        using (EdgeWorker edge = await StartEdgeAsync(key, _factory.Server.CreateHandler(), guard))
        {
            await WaitForEdgeAsync(view => UpdateStateOf(view) == "testing", "versão em teste");
            Assert.False(guard.Confirmed);
            await Eventually.AssertAsync(() => guard.Confirmed, "versão confirmada");
            await WaitForEdgeAsync(view => UpdateStateOf(view) == "done", "a central sabe que deu certo");
            await edge.StopAsync(CancellationToken.None);
        }

        // Dias depois ela para de funcionar, e o guardião volta para a anterior.
        long attempt = guard.Installed?.Package.Attempt ?? long.MaxValue;
        guard = new FakeGuard(new Briefing { Home = "/", Rejected = new RejectedPackage(sha256, attempt, "o programa caiu (sinal 11)") });

        using (EdgeWorker edge = await StartEdgeAsync(key, _factory.Server.CreateHandler(), guard))
        {
            await WaitForEdgeAsync(view => UpdateStateOf(view) == "failed", "a central sabe que voltou");
            JsonElement update = (await GetAsync("/readers/portal")).GetProperty("edge").GetProperty("update");
            Assert.Equal("o programa caiu (sinal 11)", update.GetProperty("error").GetString());
            await SendAsync(HttpMethod.Delete, "/readers/portal/update", null, HttpStatusCode.NoContent);
            await SendAsync(HttpMethod.Delete, $"/edge-releases/9.9.0/{EdgePackage.CurrentRuntime}", null, HttpStatusCode.NoContent);
            await edge.StopAsync(CancellationToken.None);
        }
    }

    private static string UpdateStateOf(JsonElement edge)
    {
        return edge.TryGetProperty("update", out JsonElement update) ? update.GetProperty("state").GetString()! : "";
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> UploadAsync(byte[] package)
    {
        using ByteArrayContent content = new(package);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        using HttpResponseMessage response = await _client.PostAsync("/api/v1/edge-releases", content);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>());
    }

    private async Task<EdgeWorker> StartEdgeAsync(string key, HttpMessageHandler network, IGuardLink? guard = null)
    {
        IOptions<EdgeOptions> options = Options.Create(new EdgeOptions
        {
            CentralUrl = "http://localhost", Key = key, DataPath = Path.Combine(_directory, "edge")
        });
        EdgeWorker worker = new(new SessionClock(TimeProvider.System), new CentralClient(options, network), guard ?? new FakeGuard(), options,
            new TestEnvironment(), NullLoggerFactory.Instance);
        await worker.StartAsync(CancellationToken.None);
        return worker;
    }

    private Task PresentAsync(int count, string expectation, Func<JsonElement, bool>? also = null)
    {
        return Eventually.AssertAsync(async () =>
        {
            List<JsonElement> tags = (await GetAsync("/tags")).EnumerateArray()
                .Select(tag => tag.GetProperty("presence"))
                .Where(tag => tag.GetProperty("readerId").GetString() == "portal")
                .Where(also ?? (_ => true))
                .ToList();
            return tags.Count >= count;
        }, expectation);
    }

    private Task WaitForEdgeAsync(Func<JsonElement, bool> condition, string expectation)
    {
        return Eventually.AssertAsync(async () => condition((await GetAsync("/readers/portal")).GetProperty("edge")), expectation);
    }

    private async Task<string> IssueKeyAsync()
    {
        return (await SendAsync(HttpMethod.Post, "/readers/portal/key", null)).GetProperty("key").GetString()!;
    }

    private static string Sync(string read)
    {
        string now = DateTimeOffset.UtcNow.ToString("O");
        string batch = $$"""{ "id": "a", "session": "s", "from": "{{now}}", "until": "{{now}}", "online": true, "reads": [{{read}}] }""";
        string edge = $$"""{ "session": "s", "sentAt": "{{now}}", "clock": "{{now}}", "startedAt": "{{now}}", "version": "1", "runtime": "x" }""";
        return $$"""{ "edge": {{edge}}, "batches": [{{batch}}] }""";
    }

    private async Task<HttpStatusCode> PostAsync(string? key, string json)
    {
        using HttpClient client = _factory.CreateClient();
        using HttpRequestMessage request = new(HttpMethod.Post, EdgeProtocol.SyncPath)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        return (await client.SendAsync(request)).StatusCode;
    }

    private async Task<JsonElement> GetAsync(string path)
    {
        return await _client.GetFromJsonAsync<JsonElement>($"/api/v1{path}");
    }

    private async Task<JsonElement> SendAsync(
        HttpMethod method, string path, string? json, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using HttpRequestMessage request = new(method, $"/api/v1{path}")
        {
            Content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json")
        };
        using HttpResponseMessage response = await _client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        Assert.True(expected == response.StatusCode, $"{method} {path}: {(int)response.StatusCode} {body}");
        return body.Length == 0 ? default : JsonSerializer.Deserialize<JsonElement>(body);
    }

    private sealed class Network(HttpMessageHandler central) : DelegatingHandler(central)
    {
        public bool Down { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Down ? throw new HttpRequestException("rede fora") : base.SendAsync(request, cancellationToken);
        }
    }
}
