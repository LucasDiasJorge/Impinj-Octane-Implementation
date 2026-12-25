using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Core.Stats;

/// <summary>
/// Acompanha a saúde de rádio de uma antena: volume, sinal e proporção de fantasmas.
/// </summary>
internal sealed class AntennaMonitor
{
    /// <summary>Últimas tags avaliadas nesta antena, para calcular a taxa de fantasmas.</summary>
    private const int OutcomeCapacity = 200;

    private readonly BucketRing _traffic;
    private readonly Queue<TagOutcome> _outcomes = new();

    public AntennaMonitor(string readerId, int antenna, TimeSpan bucketWidth, int bucketCount)
    {
        ReaderId = readerId;
        Antenna = antenna;
        _traffic = new BucketRing(bucketWidth, bucketCount);
    }

    public string ReaderId { get; }
    public int Antenna { get; }
    public DateTimeOffset LastReadAt { get; private set; }
    public IReadOnlyCollection<TagOutcome> Outcomes => _outcomes;

    public void Record(TagRead read, bool ignored)
    {
        _traffic.Add(read, ignored);

        if (read.ReceivedAt > LastReadAt)
        {
            LastReadAt = read.ReceivedAt;
        }
    }

    public void RecordOutcome(bool ghost, double? rssi)
    {
        if (_outcomes.Count == OutcomeCapacity)
        {
            _outcomes.Dequeue();
        }

        _outcomes.Enqueue(new TagOutcome(ghost, rssi));
    }

    public void ClearOutcomes()
    {
        _outcomes.Clear();
    }

    public IReadOnlyList<TrafficPoint> Traffic(DateTimeOffset now)
    {
        return _traffic.Read(now);
    }
}

internal readonly record struct TagOutcome(bool Ghost, double? Rssi);
