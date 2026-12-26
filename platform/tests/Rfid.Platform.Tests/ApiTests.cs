using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Rfid.Platform.Host.Api;
using Rfid.Platform.Host.Configuration;

namespace Rfid.Platform.Tests;

public sealed class ApiTests : IClassFixture<PlatformFactory>
{
    private readonly PlatformFactory _factory;
    private readonly HttpClient _client;

    public ApiTests(PlatformFactory factory)
    {
        _factory = factory;
        _client = factory.CreateAuthorizedClient();
    }

    [Fact]
    public async Task RequiresTheKeyOnTheApiButNotOnHealth()
    {
        using HttpClient anonymous = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/tags")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/v1/tags")).StatusCode);

        anonymous.DefaultRequestHeaders.Add("Authorization", $"Bearer {PlatformFactory.ApiKey}");
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/api/v1/tags")).StatusCode);
    }

    [Fact]
    public async Task IgnoringAPresentTagRemovesItAndDeletingTheRuleBringsItBack()
    {
        string epc = string.Empty;
        await Eventually.AssertAsync(async () =>
        {
            JsonElement tags = await GetAsync("/api/v1/tags");
            epc = tags.GetArrayLength() > 0 ? tags[0].GetProperty("presence").GetProperty("epc").GetString()! : string.Empty;
            return epc.Length > 0;
        }, "tag simulada presente");

        HttpResponseMessage response = await _client.PostAsJsonAsync(
            "/api/v1/rules", new { name = "Teste", match = new { epcs = new[] { epc } } });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        await Eventually.AssertAsync(async () =>
        {
            JsonElement last = (await GetAsync($"/api/v1/tags/{epc}")).GetProperty("history")[0];
            return last.TryGetProperty("reason", out JsonElement reason) && reason.GetString() == "ignored";
        }, "saída com motivo ignored");

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync(response.Headers.Location)).StatusCode);
        await Eventually.AssertAsync(
            async () => (await GetAsync($"/api/v1/tags/{epc}")).TryGetProperty("presence", out _), "tag de volta");
    }

    [Theory]
    [InlineData("""{ "name": "Vazia", "match": {} }""")]
    [InlineData("""{ "name": "", "match": { "epcPrefix": "E2" } }""")]
    [InlineData("""{ "name": "Hex", "match": { "epcPrefix": "ZZ" } }""")]
    [InlineData("""{ "name": "Sem match" }""")]
    public async Task RejectsInvalidRules(string json)
    {
        using StringContent content = new(json, System.Text.Encoding.UTF8, "application/json");

        HttpResponseMessage response = await _client.PostAsync("/api/v1/rules", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("errors", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CursorWalksTheWholeLog()
    {
        await Eventually.AssertAsync(
            async () => (await GetAsync("/api/v1/events?limit=1000")).GetProperty("events").GetArrayLength() >= 5, "eventos gravados");

        List<long> sequences = [];
        long cursor = 0;

        for (bool more = true; more && sequences.Count < 5;)
        {
            JsonElement page = await GetAsync($"/api/v1/events?limit=2&after={cursor}");
            sequences.AddRange(page.GetProperty("events").EnumerateArray().Select(item => item.GetProperty("sequence").GetInt64()));
            cursor = page.GetProperty("nextCursor").GetInt64();
            more = page.GetProperty("hasMore").GetBoolean();
        }

        Assert.Equal(sequences.Distinct().Order(), sequences);
        Assert.True(sequences.Count >= 5);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/v1/events?type=inventado")).StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/overview")]
    [InlineData("/api/v1/analytics?hours=48")]
    [InlineData("/api/v1/readers")]
    [InlineData("/api/v1/insights?status=active")]
    [InlineData("/api/v1/delivery")]
    [InlineData("/api/v1/delivery/rejected")]
    [InlineData("/openapi/v1.json")]
    public async Task ReadEndpointsAnswer(string path)
    {
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync(path)).StatusCode);
    }

    [Fact]
    public async Task UnknownResourcesReturnNotFound()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync("/api/v1/insights/nada/apply", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.PostAsync("/api/v1/insights/nada/dismiss", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync("/api/v1/rules/nada")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/nada")).StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1", "localhost", null, true)]
    [InlineData("::1", "[::1]", "http://localhost:5080", true)]
    [InlineData("10.0.0.7", "localhost", null, false)]
    [InlineData("127.0.0.1", "ataque.exemplo", null, false)]
    [InlineData("127.0.0.1", "localhost", "https://ataque.exemplo", false)]
    [InlineData(null, "localhost", null, false)]
    public async Task WithoutKeyOnlyTheMachineItselfHasAccess(string? remote, string host, string? origin, bool allowed)
    {
        bool reached = false;
        ApiAccessMiddleware middleware = new(
            _ =>
            {
                reached = true;
                return Task.CompletedTask;
            },
            Options.Create(new PlatformOptions()));

        DefaultHttpContext context = new() { RequestServices = _factory.Services };
        context.Connection.RemoteIpAddress = remote is null ? null : IPAddress.Parse(remote);
        context.Request.Host = new HostString(host);
        context.Request.Headers.Origin = origin;
        await middleware.InvokeAsync(context);

        Assert.Equal(allowed, reached);
        Assert.Equal(allowed ? StatusCodes.Status200OK : StatusCodes.Status401Unauthorized, context.Response.StatusCode);
    }

    private async Task<JsonElement> GetAsync(string path)
    {
        return await _client.GetFromJsonAsync<JsonElement>(path);
    }
}
