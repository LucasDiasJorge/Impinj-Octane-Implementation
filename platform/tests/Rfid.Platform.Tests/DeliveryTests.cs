using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Delivery;

namespace Rfid.Platform.Tests;

public sealed class DeliveryTests
{
    private const string PoisonEpc = "BAD0";

    [Fact]
    public async Task DeliversInOrderAndEmptiesTheQueue()
    {
        FakeExternalApi externalApi = new(_ => HttpStatusCode.OK);
        using TemporaryStore temporary = Queue(["AA01", "AA02", "AA03"], options => options.Delivery.BatchSize = 2);

        await RunUntilAsync(temporary, externalApi, () => temporary.Store.GetOutboxStatus().Pending == 0);

        Assert.Equal(["AA01", "AA02", "AA03"], DeliveredEpcs(externalApi));
        Assert.Equal(2, externalApi.Calls.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Redirect)]
    public async Task TemporaryOrConfigurationFailureKeepsEventsAndRepeatsTheSameKey(HttpStatusCode failure)
    {
        int calls = 0;
        FakeExternalApi externalApi = new(_ => Interlocked.Increment(ref calls) == 1 ? failure : HttpStatusCode.OK);
        using TemporaryStore temporary = Queue(["AA01"]);

        await RunUntilAsync(temporary, externalApi, () => temporary.Store.GetOutboxStatus().Pending == 0);

        Assert.Equal(2, externalApi.Calls.Count);
        Assert.Single(externalApi.Calls.Select(call => call.Request.Headers.GetValues("Idempotency-Key").Single()).Distinct());
        Assert.Equal(0, temporary.Store.GetOutboxStatus().Rejected);
    }

    [Fact]
    public async Task OneInvalidEventDoesNotBlockTheOthers()
    {
        FakeExternalApi externalApi = new(body => body.Contains(PoisonEpc) ? HttpStatusCode.UnprocessableEntity : HttpStatusCode.OK);
        using TemporaryStore temporary = Queue(["AA01", "AA02", PoisonEpc, "AA03", "AA04"]);

        await RunUntilAsync(temporary, externalApi, () => temporary.Store.GetOutboxStatus().Pending == 0);

        Assert.Equal(PoisonEpc, Assert.Single(temporary.Store.GetRejected(10)).Event.Tag!.Epc);
        Assert.Equal(["AA01", "AA02", "AA03", "AA04"], DeliveredEpcs(externalApi, body => !body.Contains(PoisonEpc)));

        Assert.Equal(1, temporary.Store.RetryRejected());
        Assert.Equal(PoisonEpc, temporary.Store.PeekOutbox(10).Single().Tag!.Epc);
    }

    [Fact]
    public async Task SignsTheExactBodyAndSendsCustomHeaders()
    {
        FakeExternalApi externalApi = new(_ => HttpStatusCode.OK);
        using TemporaryStore temporary = Queue(["AA01"], options =>
        {
            options.Delivery.SigningSecret = "segredo";
            options.Delivery.Headers["Authorization"] = "Bearer token";
        });

        await RunUntilAsync(temporary, externalApi, () => externalApi.Calls.Count > 0);

        (HttpRequestMessage request, string body) = externalApi.Calls[0];
        string signature = request.Headers.GetValues("X-Rfid-Signature").Single();
        string timestamp = signature.Split(',')[0]["t=".Length..];
        string expected = Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes("segredo"), Encoding.UTF8.GetBytes($"{timestamp}.{body}")));

        Assert.Equal($"t={timestamp},v1={expected}", signature);
        Assert.Equal("Bearer token", request.Headers.GetValues("Authorization").Single());
    }

    [Fact]
    public void LegacyFormatMatchesTheStructuredProject()
    {
        PlatformEvent entered = SampleEvents.Tag(EventTypes.TagEntered, "E28011606000020400001234");

        string body = PayloadFormatter.Format(DeliveryFormat.Legacy, "site", "id", [entered]);

        Assert.Equal(
            $$"""{"data":[{"epc":"E280 1160 6000 0204 0000 1234","antenna":1,"timestamp":{{SampleEvents.Start.ToUnixTimeSeconds()}}}]}""",
            body);
    }

    [Fact]
    public void ChoosesWhichEventsAreDelivered()
    {
        PlatformEvent entered = SampleEvents.Tag(EventTypes.TagEntered);
        PlatformEvent departed = SampleEvents.Tag(EventTypes.TagDeparted);
        PlatformEvent offline = new() { Type = EventTypes.ReaderOffline, OccurredAt = default, RecordedAt = default };

        Assert.False(new DeliveryOptions().ShouldDeliver(entered));

        DeliveryOptions standard = new() { Url = "http://api" };
        Assert.True(standard.ShouldDeliver(departed));
        Assert.False(standard.ShouldDeliver(offline));

        DeliveryOptions chosen = new() { Url = "http://api", EventTypes = [EventTypes.ReaderOffline] };
        Assert.True(chosen.ShouldDeliver(offline));
        Assert.False(chosen.ShouldDeliver(entered));

        DeliveryOptions legacy = new() { Url = "http://api", Format = DeliveryFormat.Legacy };
        Assert.True(legacy.ShouldDeliver(entered));
        Assert.False(legacy.ShouldDeliver(departed));
    }

    [Fact]
    public async Task NewConfigurationEndsTheBackoffAndDropsUnwantedTypes()
    {
        FakeExternalApi externalApi = new(_ => HttpStatusCode.OK);
        externalApi.RespondByUri(uri => uri.Host == "errado" ? HttpStatusCode.NotFound : HttpStatusCode.OK);
        using TemporaryStore temporary = Queue(["AA01"], options => options.Delivery.Url = "http://errado/");
        temporary.Store.Append([SampleEvents.Tag(EventTypes.TagDeparted, "AA02")], _ => true);
        DeliverySignal signal = new();
        using DeliveryWorker worker = CreateWorker(temporary, externalApi, signal);

        // Três falhas levam a espera a segundos; a troca de endereço não pode ficar presa nela.
        await worker.StartAsync(CancellationToken.None);
        await Eventually.AssertAsync(() => externalApi.Calls.Count >= 3, "falhas no endereço errado");
        temporary.Live.Replace(new PlatformOptions
        {
            Delivery = new DeliveryOptions { Url = "http://certo/", EventTypes = [EventTypes.TagEntered] }
        });
        System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
        signal.Restart();
        await Eventually.AssertAsync(() => temporary.Store.GetOutboxStatus().Pending == 0, "fila vazia");
        await worker.StopAsync(CancellationToken.None);

        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(1.5), $"Levou {elapsed.Elapsed}.");
        (HttpRequestMessage last, string body) = externalApi.Calls[^1];
        Assert.Equal("certo", last.RequestUri!.Host);
        Assert.Contains("AA01", body);
        Assert.DoesNotContain("AA02", body);
    }

    private static TemporaryStore Queue(string[] epcs, Action<PlatformOptions>? configure = null)
    {
        TemporaryStore temporary = new(options =>
        {
            options.Delivery.Url = "http://api.exemplo/leituras";
            configure?.Invoke(options);
        });
        temporary.Store.Append(epcs.Select(epc => SampleEvents.Tag(EventTypes.TagEntered, epc)).ToList(), _ => true);
        return temporary;
    }

    private static async Task RunUntilAsync(TemporaryStore temporary, FakeExternalApi externalApi, Func<bool> condition)
    {
        using DeliveryWorker worker = CreateWorker(temporary, externalApi, new DeliverySignal());

        await worker.StartAsync(CancellationToken.None);
        await Eventually.AssertAsync(condition, "entrega concluída");
        await worker.StopAsync(CancellationToken.None);
    }

    private static DeliveryWorker CreateWorker(TemporaryStore temporary, FakeExternalApi externalApi, DeliverySignal signal)
    {
        return new DeliveryWorker(
            temporary.Store, new DeliveryMonitor(temporary.Store, temporary.Live), signal,
            new DeliveryClient(externalApi, TimeProvider.System), temporary.Live, TimeProvider.System,
            NullLogger<DeliveryWorker>.Instance);
    }

    private static List<string> DeliveredEpcs(FakeExternalApi externalApi, Func<string, bool>? accepted = null)
    {
        return externalApi.Calls
            .Where(call => accepted?.Invoke(call.Body) ?? true)
            .SelectMany(call => JsonDocument.Parse(call.Body).RootElement.GetProperty("events").EnumerateArray())
            .Select(item => item.GetProperty("tag").GetProperty("epc").GetString()!)
            .ToList();
    }
}
