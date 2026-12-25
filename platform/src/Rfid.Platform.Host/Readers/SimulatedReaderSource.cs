using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;

namespace Rfid.Platform.Host.Readers;

/// <summary>
/// Leitor simulado para demonstração e desenvolvimento sem hardware. Reproduz as situações
/// que a plataforma precisa distinguir: passagem, tag parada, leitura fantasma, tag de outra
/// empresa, tag não gravada, EPC repetido e antena com defeito.
/// </summary>
internal sealed class SimulatedReaderSource : IReaderSource
{
    private const string OwnCompany = "7891234";
    private const int DuplicatedItemReference = 77;

    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(200);
    private static readonly string[] ForeignCompanies = ["0614141", "4012345"];

    private readonly string _id;
    private readonly SimulatorOptions _options;
    private readonly IReadOnlyList<int> _antennas;
    private readonly TimeProvider _time;
    private readonly Random _random;
    private readonly List<Transit> _transits = [];
    private readonly List<StaticTag> _static = [];
    private int _nextSerial;

    public SimulatedReaderSource(string id, ReaderOptions options, TimeProvider time)
    {
        _id = id;
        _options = options.Simulator;
        _antennas = options.EnabledAntennas;
        _time = time;
        _random = new Random(_options.Seed);
        _nextSerial = _options.Seed * 100_000;

        for (int index = 0; index < _options.StaticTags; index++)
        {
            _static.Add(new StaticTag(NewItem(OwnCompany), _antennas[index % _antennas.Count], -58 + (_random.NextDouble() * 6)));
        }
    }

    public async Task RunAsync(Action onConnected, Action<TagRead> onRead, CancellationToken cancellationToken)
    {
        DateTimeOffset startedAt = _time.GetUtcNow();
        using PeriodicTimer timer = new(Step, _time);
        onConnected();

        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            DateTimeOffset now = _time.GetUtcNow();
            bool failing = _options.FailingAntenna > 0
                && (now - startedAt).TotalSeconds > _options.FailAfterSeconds;

            foreach (TagRead read in Generate(now))
            {
                if (!failing || read.Antenna != _options.FailingAntenna)
                {
                    onRead(read);
                }
            }
        }
    }

    private IEnumerable<TagRead> Generate(DateTimeOffset now)
    {
        foreach (StaticTag tag in _static.Where(_ => _random.NextDouble() < 0.6))
        {
            yield return Read(tag.Item, tag.Antenna, tag.Rssi + Noise(1.5), now);
        }

        if (Happens(_options.GhostsPerMinute))
        {
            yield return Read(NewItem(ForeignCompanies[0]), _antennas[^1], -73 + Noise(2), now);
        }

        if (Happens(_options.TransitsPerMinute))
        {
            _transits.Add(new Transit(NextTransitItem(), now, TimeSpan.FromSeconds(10 + (_random.NextDouble() * 8)),
                Reversed: _random.NextDouble() < 0.3));
        }

        _transits.RemoveAll(transit => now - transit.StartedAt > transit.Duration);

        foreach (Transit transit in _transits)
        {
            double progress = (now - transit.StartedAt) / transit.Duration;
            double position = (transit.Reversed ? 1 - progress : progress) * (_antennas.Count - 1);

            for (int index = 0; index < _antennas.Count; index++)
            {
                double distance = Math.Abs(position - index);
                double rssi = -46 - (distance * 14) + Noise(2);

                if (distance < 1.4 && _random.NextDouble() < 0.75)
                {
                    yield return Read(transit.Item, _antennas[index], rssi, now);
                }
            }
        }
    }

    private Item NextTransitItem()
    {
        double draw = _random.NextDouble();

        if (draw < 0.05)
        {
            // Fábrica copia o TID no EPC quando o chip nunca foi gravado.
            string tid = NewTid();
            return new Item(tid, tid);
        }

        if (draw < 0.09)
        {
            return new Item(EncodeSgtin(OwnCompany, DuplicatedItemReference, _options.Seed), NewTid());
        }

        return NewItem(draw < 0.17 ? ForeignCompanies[_random.Next(ForeignCompanies.Length)] : OwnCompany);
    }

    private Item NewItem(string company)
    {
        return new Item(EncodeSgtin(company, 100 + _random.Next(20), ++_nextSerial), NewTid());
    }

    private string NewTid()
    {
        return $"E28011602000{_random.Next(0x10000):X4}{_random.Next(0x10000):X4}{_random.Next(0x10000):X4}";
    }

    /// <summary>SGTIN-96 com prefixo de empresa de 7 dígitos (partição 5).</summary>
    private static string EncodeSgtin(string company, int item, long serial)
    {
        UInt128 value = 0x30;
        value = (value << 3) | 1;
        value = (value << 3) | 5;
        value = (value << 24) | uint.Parse(company);
        value = (value << 20) | (uint)item;
        value = (value << 38) | (ulong)serial;
        return value.ToString("X24");
    }

    private TagRead Read(Item item, int antenna, double rssi, DateTimeOffset now)
    {
        return new TagRead
        {
            ReaderId = _id,
            Epc = item.Epc,
            Tid = item.Tid,
            Antenna = antenna,
            RssiDbm = Math.Round(rssi, 1),
            ReceivedAt = now,
            ReaderTimestamp = now
        };
    }

    private bool Happens(double perMinute)
    {
        return _random.NextDouble() < perMinute * Step.TotalMinutes;
    }

    private double Noise(double amplitude)
    {
        return ((_random.NextDouble() * 2) - 1) * amplitude;
    }

    private sealed record Item(string Epc, string Tid);

    private sealed record StaticTag(Item Item, int Antenna, double Rssi);

    private sealed record Transit(Item Item, DateTimeOffset StartedAt, TimeSpan Duration, bool Reversed);
}
