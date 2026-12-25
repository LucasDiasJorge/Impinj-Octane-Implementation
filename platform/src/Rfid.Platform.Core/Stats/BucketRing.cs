namespace Rfid.Platform.Core.Stats;

public readonly record struct TrafficPoint(DateTimeOffset At, int Accepted, int Ignored, double? MeanRssi)
{
    public int Total => Accepted + Ignored;
}

/// <summary>
/// Janela deslizante de contadores com tamanho fixo de memória.
/// </summary>
internal sealed class BucketRing
{
    private readonly Bucket[] _buckets;
    private readonly long _widthTicks;

    public BucketRing(TimeSpan width, int size)
    {
        _widthTicks = width.Ticks;
        _buckets = new Bucket[size];
    }

    public void Add(DateTimeOffset at, bool ignored, double? rssi)
    {
        long index = at.UtcTicks / _widthTicks;
        ref Bucket bucket = ref _buckets[index % _buckets.Length];

        if (bucket.Index != index)
        {
            bucket = new Bucket { Index = index };
        }

        if (ignored)
        {
            bucket.Ignored++;
        }
        else
        {
            bucket.Accepted++;
        }

        if (rssi is not null)
        {
            bucket.RssiSum += rssi.Value;
            bucket.RssiCount++;
        }
    }

    /// <summary>Do mais antigo para o mais novo, incluindo os vazios. O último ainda está em andamento.</summary>
    public IReadOnlyList<TrafficPoint> Read(DateTimeOffset now)
    {
        long current = now.UtcTicks / _widthTicks;
        TrafficPoint[] points = new TrafficPoint[_buckets.Length];

        for (int offset = 0; offset < points.Length; offset++)
        {
            long index = current - (points.Length - 1 - offset);
            Bucket bucket = _buckets[index % _buckets.Length];
            DateTimeOffset at = new(index * _widthTicks, TimeSpan.Zero);

            points[offset] = bucket.Index == index
                ? new TrafficPoint(at, bucket.Accepted, bucket.Ignored,
                    bucket.RssiCount == 0 ? null : bucket.RssiSum / bucket.RssiCount)
                : new TrafficPoint(at, 0, 0, null);
        }

        return points;
    }

    private struct Bucket
    {
        public long Index;
        public int Accepted;
        public int Ignored;
        public double RssiSum;
        public int RssiCount;
    }
}
