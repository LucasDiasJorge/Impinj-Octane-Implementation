using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rfid.Platform.Host.Reports;

namespace Rfid.Platform.Tests;

/// <summary>Configurações alteradas pela API, com o serviço em funcionamento.</summary>
public sealed class SettingsTests : IDisposable
{
    private const string Token = "Bearer segredo-do-arquivo";

    private readonly string _directory = Directory.CreateTempSubdirectory("rfid-platform-").FullName;
    private PlatformFactory _factory;
    private HttpClient _client;

    public SettingsTests()
    {
        (_factory, _client) = Start();
    }

    public void Dispose()
    {
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task SavedSectionAppliesNowSurvivesARestartAndCanBeUndone()
    {
        JsonElement saved = await PutAsync("general", """{ "site": "Galpão 2", "retentionDays": 90 }""");
        Assert.True(saved.GetProperty("origins").GetProperty("general").GetProperty("fromPanel").GetBoolean());
        Assert.Equal("Galpão 2", await SiteAsync());

        Restart();
        Assert.Equal("Galpão 2", await SiteAsync());
        Assert.Equal(90, (await GetAsync("/settings")).GetProperty("general").GetProperty("retentionDays").GetInt32());

        Assert.Equal(HttpStatusCode.OK, (await _client.DeleteAsync("/api/v1/settings/general")).StatusCode);
        Assert.Equal("default", await SiteAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync("/api/v1/settings/nada")).StatusCode);
    }

    [Fact]
    public async Task ReadersStartAndStopWithoutARestart()
    {
        await WaitForAsync("/tags", tags => tags.GetArrayLength() == 5, "tags do leitor do arquivo");

        await PutAsync("readers",
            """{ "novo": { "type": "simulator", "antennas": [1, 2], "simulator": { "staticTags": 3 } } }""");

        await WaitForAsync("/readers", readers => Ids(readers) is ["novo"] && readers[0].GetProperty("state").GetString() == "online",
            "leitor novo conectado e antigo removido");
        await WaitForAsync("/tags", tags => tags.GetArrayLength() == 3
            && tags.EnumerateArray().All(tag => tag.GetProperty("presence").GetProperty("readerId").GetString() == "novo"),
            "só as tags do leitor novo");
        await WaitForAsync("/events?type=tag.departed&latest=true",
            page => page.GetProperty("events").EnumerateArray().Count(item => item.GetProperty("reason").GetString() == "reader-removed") == 5,
            "saída das tags do leitor removido");
    }

    [Fact]
    public async Task NewZoneMapReachesTheTagsAlreadyPresent()
    {
        await WaitForAsync("/tags", tags => tags.GetArrayLength() == 5, "tags presentes");

        await PutAsync("zones", """{ "zones": { "vitrine": { "kind": "storage", "sources": ["simulado:*"] } }, "flows": [] }""");

        JsonElement tags = await GetAsync("/tags");
        Assert.All(tags.EnumerateArray(), tag => Assert.Equal("vitrine", tag.GetProperty("presence").GetProperty("zone").GetString()));
    }

    [Theory]
    [InlineData("general", """{ "site": "", "retentionDays": 30 }""", "Site")]
    [InlineData("general", """{ "site": "x", "retentionDays": 0 }""", "Storage:RetentionDays")]
    [InlineData("general", """{ "site": "x", "retencao": 3 }""", "retencao")]
    [InlineData("readers", """{ "portal": { "type": "octane" } }""", "Readers:portal:Hostname")]
    [InlineData("readers", """{ "a:b": { "type": "simulator" } }""", "Readers:a:b")]
    [InlineData("readers", """{ "portal": null }""", "readers")]
    [InlineData("readers", """{ "x": { "type": "simulator" }, "X": { "type": "simulator" } }""", "readers")]
    [InlineData("readers", """{ "portal": { "type": "simulator", "antennas": null } }""", "")]
    [InlineData("zones", """{ "zones": { "a": { "sources": ["p:1"] }, "b": { "sources": ["p:1"] } } }""", "Zones")]
    [InlineData("zones", """{ "zones": {}, "flows": [{ "name": "", "from": "a", "to": "a" }] }""", "Flows:0:Name")]
    [InlineData("presence", """{ "minTimeoutSeconds": 50, "maxTimeoutSeconds": 10 }""", "Presence:MaxTimeoutSeconds")]
    [InlineData("insights", """{ "ghostRatio": 7 }""", "Insights:GhostRatio")]
    [InlineData("delivery", """{ "url": "ftp://x" }""", "Delivery:Url")]
    [InlineData("delivery", """{ "url": "http://x", "headers": [{ "name": "X-Novo" }] }""", "Delivery:Headers:X-Novo")]
    [InlineData("delivery", """{ "url": "http://x", "headers": [{ "name": "Host", "value": "y" }] }""", "Delivery:Headers:Host")]
    [InlineData("delivery", """{ "url": "http://x", "headers": [{ "name": "A", "value": "1\r\nB: 2" }] }""", "Delivery:Headers:A")]
    public async Task InvalidSectionsAreRefusedNamingTheField(string section, string json, string field)
    {
        HttpResponseMessage response = await SendAsync(section, json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        JsonElement errors = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.Contains(errors.EnumerateObject(), error => error.Name.Contains(field, StringComparison.OrdinalIgnoreCase));
        Assert.False((await GetAsync("/settings")).GetProperty("origins").GetProperty(section).GetProperty("fromPanel").GetBoolean());
    }

    [Fact]
    public async Task SecretsNeverLeaveAndNeverFollowToAnotherServer()
    {
        string settings = await _client.GetStringAsync("/api/v1/settings");
        Assert.DoesNotContain("segredo", settings);
        Assert.Contains("Authorization", settings);

        // Mesmo servidor: o valor guardado continua valendo.
        const string kept = """{ "enabled": false, "url": "http://api.exemplo/outro", "headers": [{ "name": "Authorization" }] }""";
        Assert.DoesNotContain("segredo", (await PutAsync("delivery", kept)).GetRawText());

        // Outro servidor, porta ou protocolo: precisa ser informado de novo, ao salvar e ao testar.
        foreach (string url in new[] { "http://ataque.exemplo/", "http://api.exemplo:8080/", "https://api.exemplo/outro" })
        {
            string moved = kept.Replace("http://api.exemplo/outro", url);
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync("delivery", moved)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await _client.PostAsync("/api/v1/settings/delivery/test", Json(moved))).StatusCode);
        }

        // Apagar o endereço e depois apontar para outro servidor não contorna a regra.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync("delivery", kept.Replace("http://api.exemplo/outro", ""))).StatusCode);
    }

    [Fact]
    public async Task InheritedSecretFollowsTheFile()
    {
        await PutAsync("delivery", """{ "url": "http://api.exemplo/x", "headers": [{ "name": "Authorization" }] }""");
        Assert.Equal(Token, EffectiveHeader());

        Restart(new Dictionary<string, string?> { ["Platform:Delivery:Headers:Authorization"] = "Bearer trocado" });
        Assert.Equal("Bearer trocado", EffectiveHeader());

        // O arquivo passou a apontar para outro servidor: a credencial nova não é do endereço salvo.
        Restart(new Dictionary<string, string?> { ["Platform:Delivery:Url"] = "http://novo.exemplo/" });
        Assert.Null(EffectiveHeader());
    }

    [Fact]
    public async Task ServiceStartsEvenWhenASavedSectionNoLongerFits()
    {
        await PutAsync("general", """{ "site": "Galpão", "retentionDays": 10 }""");
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        using (SqliteConnection connection = new($"Data Source={Path.Combine(_directory, "api.db")}"))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO settings VALUES ('presence', '{ "minReads": -1 }', 0), ('insights', 'lixo', 0)
                """;
            command.ExecuteNonQuery();
        }

        (_factory, _client) = Start();

        JsonElement settings = await GetAsync("/settings");
        Assert.Equal("Galpão", settings.GetProperty("general").GetProperty("site").GetString());
        Assert.Equal(3, settings.GetProperty("presence").GetProperty("minReads").GetInt32());
    }

    [Fact]
    public async Task TestsAnswerWithAReadableResult()
    {
        JsonElement reader = await PostAsync("readers/test", """{ "hostname": "127.0.0.1" }""");
        Assert.False(reader.GetProperty("ok").GetBoolean());
        Assert.NotEmpty(reader.GetProperty("message").GetString()!);

        JsonElement delivery = await PostAsync("delivery/test", """{ "url": "http://127.0.0.1:9/", "timeoutSeconds": 2 }""");
        Assert.False(delivery.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public async Task EveryReportAnswers()
    {
        await WaitForAsync("/tags", tags => tags.GetArrayLength() == 5, "tags presentes");

        foreach (string report in new[] { "movement", "flows", "dwell", "products", "peaks", "readers", "filter", "delivery", "insights" })
        {
            JsonElement body = await GetAsync($"/reports/{report}?utcOffsetMinutes=-180");
            Assert.Equal("hour", body.GetProperty("period").GetProperty("bucket").GetString());
        }

        JsonElement readers = await GetAsync("/reports/readers");
        Assert.True(readers.GetProperty("antennas")[0].GetProperty("reads").GetInt64() > 0);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await _client.GetAsync("/api/v1/reports/movement?from=2026-01-02T00:00:00Z&to=2026-01-01T00:00:00Z")).StatusCode);
    }

    private string? EffectiveHeader()
    {
        return ((Host.Configuration.LiveOptions)_factory.Services.GetService(typeof(Host.Configuration.LiveOptions))!)
            .Current.Delivery.Headers.GetValueOrDefault("Authorization");
    }

    private (PlatformFactory, HttpClient) Start(Dictionary<string, string?>? configuration = null)
    {
        Dictionary<string, string?> values = new()
        {
            ["Platform:Delivery:Enabled"] = "false",
            ["Platform:Delivery:Url"] = "http://api.exemplo/leituras",
            ["Platform:Delivery:Headers:Authorization"] = Token
        };

        foreach ((string key, string? value) in configuration ?? [])
        {
            values[key] = value;
        }

        PlatformFactory factory = new(_directory, values);
        return (factory, factory.CreateAuthorizedClient());
    }

    private void Restart(Dictionary<string, string?>? configuration = null)
    {
        _factory.Dispose();
        (_factory, _client) = Start(configuration);
    }

    private async Task<string?> SiteAsync()
    {
        return (await GetAsync("/overview")).GetProperty("site").GetString();
    }

    private static List<string?> Ids(JsonElement readers)
    {
        return readers.EnumerateArray().Select(reader => reader.GetProperty("id").GetString()).ToList();
    }

    private Task WaitForAsync(string path, Func<JsonElement, bool> condition, string expectation)
    {
        return Eventually.AssertAsync(async () => condition(await GetAsync(path)), expectation);
    }

    private async Task<JsonElement> GetAsync(string path)
    {
        return await _client.GetFromJsonAsync<JsonElement>($"/api/v1{path}");
    }

    private Task<HttpResponseMessage> SendAsync(string section, string json)
    {
        return _client.PutAsync($"/api/v1/settings/{section}", Json(json));
    }

    private async Task<JsonElement> PutAsync(string section, string json)
    {
        HttpResponseMessage response = await SendAsync(section, json);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<JsonElement> PostAsync(string path, string json)
    {
        HttpResponseMessage response = await _client.PostAsync($"/api/v1/settings/{path}", Json(json));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static StringContent Json(string json)
    {
        return new StringContent(json, Encoding.UTF8, "application/json");
    }
}
