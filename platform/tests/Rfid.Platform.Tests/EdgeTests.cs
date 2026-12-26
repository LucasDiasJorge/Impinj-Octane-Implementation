using Microsoft.Extensions.Logging.Abstractions;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Edge;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Tests;

/// <summary>Relógio que só anda quando o teste manda, e que pode ser acertado como o de um sistema.</summary>
internal sealed class ManualTime : TimeProvider
{
    private long _elapsed;
    private DateTimeOffset _now = SampleEvents.Start;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow()
    {
        return _now;
    }

    public override long GetTimestamp()
    {
        return _elapsed;
    }

    public void Advance(double seconds)
    {
        _elapsed += TimeSpan.FromSeconds(seconds).Ticks;
        _now += TimeSpan.FromSeconds(seconds);
    }

    public void SetSystemClock(DateTimeOffset now)
    {
        _now = now;
    }
}

public sealed class ReadTimelineTests
{
    private const string Tag = Scenario.SampleEpc;

    private readonly ManualTime _time = new();
    private readonly List<EdgeBatch> _batches = [];
    private readonly SessionClock _clock;
    private readonly ReadTimeline _timeline;

    public ReadTimelineTests()
    {
        _clock = new SessionClock(_time);
        _timeline = new ReadTimeline(_clock, _batches.Add) { IgnoredWindow = TimeSpan.FromSeconds(10) };
        _timeline.SetState(online: true);
    }

    [Fact]
    public void RepeatedReadsBecomeOneRecord()
    {
        foreach (double rssi in new[] { -60.0, -50, -55 })
        {
            _time.Advance(0.2);
            Add(Tag, rssi: rssi);
        }

        Add(Tag, antenna: 2);
        _time.Advance(0.4);
        _timeline.Cut();

        EdgeBatch batch = Assert.Single(_batches);
        EdgeRead read = batch.Reads.Single(candidate => candidate.Antenna == 1);
        Assert.Equal((3, -55.0, 600L), (read.Count, read.Rssi, read.At));
        Assert.Equal((SampleEvents.Start, SampleEvents.Start.AddSeconds(1), true), (batch.From, batch.Until, batch.Online));
        Assert.Equal((4L, 2L), (_timeline.RawReads, _timeline.Records));
    }

    [Fact]
    public void IgnoredReadsWaitLongerAndKeepTheirTime()
    {
        Add(Tag, ignored: true);
        _time.Advance(5);
        _timeline.Cut();
        Assert.Empty(Assert.Single(_batches).Reads);

        Add(Tag, ignored: true);
        _time.Advance(5);
        _timeline.Cut();
        _time.Advance(5);
        _timeline.Cut();

        EdgeRead read = Assert.Single(_batches.SelectMany(batch => batch.Reads));
        Assert.Equal((2, 0L), (read.Count, read.At));
    }

    [Fact]
    public void SilenceIsReportedButNotEveryInstant()
    {
        _time.Advance(1);
        _timeline.Cut();
        Assert.Empty(_batches);

        _time.Advance(1);
        _timeline.Cut();
        Assert.Equal(TimeSpan.FromSeconds(2), _batches[0].Until - _batches[0].From);
    }

    [Fact]
    public void ADisconnectionSplitsTheTimeWithoutHoles()
    {
        Add(Tag);
        _time.Advance(1);
        _timeline.SetState(online: false, "cabo");
        _timeline.SetState(online: false, "cabo");
        _time.Advance(3);
        _timeline.SetState(online: true);
        _timeline.Cut(everything: true);

        Assert.Equal([true, false, true], _batches.Select(batch => batch.Online));
        Assert.Equal("cabo", _batches[1].Error);
        Assert.Equal(_batches.Skip(1).Select(batch => batch.From), _batches.SkipLast(1).Select(batch => batch.Until));
    }

    [Fact]
    public void AdjustingTheSystemClockDoesNotMoveTheReads()
    {
        _time.Advance(1);
        _time.SetSystemClock(SampleEvents.Start.AddYears(5));
        Add(Tag);
        _timeline.Cut(everything: true);

        Assert.Equal(SampleEvents.Start.AddSeconds(1), _batches[0].Until);
        Assert.Equal(SampleEvents.Start.AddYears(5), _clock.SystemNow);
    }

    [Fact]
    public void ACrowdIsSplitToFitTheProtocol()
    {
        for (int number = 0; number < EdgeProtocol.MaxReads + 1; number++)
        {
            Add(Scenario.Epc(number));
        }

        _timeline.Cut();

        Assert.Equal([EdgeProtocol.MaxReads, 1], _batches.Select(batch => batch.Reads.Count));
    }

    private void Add(string epc, int antenna = 1, double rssi = -60, bool ignored = false)
    {
        _timeline.Add(new TagRead
        {
            ReaderId = "portal", Epc = epc, Antenna = antenna, RssiDbm = rssi, ReceivedAt = _clock.GetUtcNow()
        }, ignored);
    }
}

public sealed class OutboxTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("rfid-edge-").FullName;
    private int _next;

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void StaysInMemoryUntilItPilesUp()
    {
        Outbox outbox = Open();
        outbox.Add(Batch());
        outbox.Add(Batch());

        OutboxPage page = outbox.Peek()!;
        outbox.Add(Batch());
        outbox.Confirm(page);

        Assert.Equal(2, page.Batches.Count);
        Assert.Single(outbox.Peek()!.Batches);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public void SurvivesARestartInOrder()
    {
        Outbox outbox = Open();
        List<EdgeBatch> sent = Enumerable.Range(0, EdgeProtocol.MaxBatches * 2 + 5).Select(_ => Batch()).ToList();
        sent.ForEach(outbox.Add);
        outbox.Save();

        Outbox reopened = Open();
        Assert.Equal(sent[0].From, reopened.Stored.Since);
        List<string> received = [];

        while (reopened.Peek() is { } page)
        {
            received.AddRange(page.Batches.Select(batch => batch.Id));
            reopened.Confirm(page);
        }

        Assert.Equal(sent.Select(batch => batch.Id), received);
        Assert.Empty(Directory.GetFiles(_directory));
        Assert.Equal(0, reopened.Stored.Bytes);
    }

    [Fact]
    public void HoursOfSilenceFitInOneBatch()
    {
        Outbox outbox = Open();
        outbox.Add(Batch());

        for (int index = 0; index < 1_000; index++)
        {
            outbox.Add(Batch(reads: 0));
        }

        IReadOnlyList<EdgeBatch> batches = outbox.Peek()!.Batches;
        Assert.Equal(2, batches.Count);
        Assert.Equal(TimeSpan.FromSeconds(1_000), batches[1].Until - batches[1].From);
    }

    [Fact]
    public void WhenTheDiskBudgetEndsTheOldestGoesFirst()
    {
        Outbox outbox = Open();
        outbox.MaxBytes = 1;

        outbox.Add(Batch(reads: 3));
        outbox.Save();
        EdgeBatch newest = Batch();
        outbox.Add(newest);
        outbox.Save();

        Assert.Equal(3, outbox.LostReads);
        Assert.Equal(newest.Id, Assert.Single(outbox.Peek()!.Batches).Id);
    }

    [Fact]
    public void ACorruptedFileDoesNotBlockTheQueue()
    {
        Outbox outbox = Open();
        outbox.Add(Batch());
        outbox.Save();
        File.WriteAllText(Directory.GetFiles(_directory).Single(), "lixo");
        EdgeBatch good = Batch();
        outbox.Add(good);

        Assert.Equal(good.Id, Assert.Single(outbox.Peek()!.Batches).Id);
        Assert.Equal(1, outbox.LostReads);
    }

    [Fact]
    public void ABrokenDiskDoesNotStopTheReadsNorFloodTheCentral()
    {
        // Um arquivo no lugar da pasta: nada pode ser criado ali.
        string blocked = Path.Combine(_directory, "ocupado");
        File.WriteAllText(blocked, "");
        Outbox outbox = new(blocked, NullLogger<Outbox>.Instance);
        List<EdgeBatch> sent = Enumerable.Range(0, EdgeProtocol.MaxBatches * 3).Select(_ => Batch()).ToList();
        sent.ForEach(outbox.Add);

        Assert.NotNull(outbox.Error);
        List<string> received = [];

        while (outbox.Peek() is { } page)
        {
            Assert.InRange(page.Batches.Count, 1, EdgeProtocol.MaxBatches);
            received.AddRange(page.Batches.Select(batch => batch.Id));
            outbox.Confirm(page);
        }

        Assert.Equal(sent.Select(batch => batch.Id), received);
        Assert.Equal(0, outbox.LostReads);

        // O disco voltou: o próximo acúmulo já vai para ele, em arquivos que cabem em um envio.
        sent.ForEach(outbox.Add);
        File.Delete(blocked);
        outbox.Save();
        Assert.Null(outbox.Error);
        Assert.Equal(3, Directory.GetFiles(blocked).Length);
    }

    private Outbox Open()
    {
        return new Outbox(_directory, NullLogger<Outbox>.Instance);
    }

    private EdgeBatch Batch(int reads = 1)
    {
        DateTimeOffset from = SampleEvents.Start.AddSeconds(_next++);

        return new EdgeBatch
        {
            Id = Guid.NewGuid().ToString("N"),
            Session = "s",
            From = from,
            Until = from.AddSeconds(1),
            Online = true,
            Reads = Enumerable.Range(0, reads).Select(number => new EdgeRead { Epc = Scenario.Epc(number) }).ToList()
        };
    }
}

public sealed class LocalFilterTests
{
    [Fact]
    public void DecidesLikeTheCentral()
    {
        LocalFilter filter = new();
        filter.Load(RuleAction.Allow, [Scenario.Rule(new RuleMatch { EpcPrefix = "AA" })]);

        Assert.True(filter.IsIgnored(Read(Scenario.Epc(1))));
        Assert.False(filter.IsIgnored(Read(Scenario.SampleEpc)));

        filter.Load(RuleAction.Ignore, [Scenario.Rule(new RuleMatch { EpcPrefix = "AA" }, RuleAction.Allow)]);
        Assert.False(filter.IsIgnored(Read(Scenario.Epc(1))));
        Assert.True(filter.IsIgnored(Read(Scenario.SampleEpc)));
    }

    private static TagRead Read(string epc)
    {
        return new TagRead { ReaderId = "portal", Epc = epc, ReceivedAt = SampleEvents.Start };
    }
}
