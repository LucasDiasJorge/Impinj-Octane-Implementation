using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Core.Stats;

/// <summary>O que uma antena leu em uma hora.</summary>
public sealed record AntennaHour
{
    public required DateTimeOffset Hour { get; init; }
    public required string ReaderId { get; init; }
    public required int Antenna { get; init; }
    public int Reads { get; set; }
    public int Ignored { get; set; }

    /// <summary>Tags que esta antena viu de relance e nunca se confirmaram.</summary>
    public int Ghosts { get; set; }

    /// <summary>Tags confirmadas que esta antena viu.</summary>
    public int Sightings { get; set; }

    public double RssiSum { get; set; }
    public int RssiCount { get; set; }
}

/// <summary>Quantas leituras uma regra do filtro pegou em uma hora.</summary>
public sealed record RuleHour(DateTimeOffset Hour, string RuleId, int Reads);

public sealed record MeterReading(IReadOnlyList<AntennaHour> Antennas, IReadOnlyList<RuleHour> Rules)
{
    public bool IsEmpty => Antennas.Count == 0 && Rules.Count == 0;
}

/// <summary>
/// Acumula contadores por hora para os relatórios. As leituras brutas não são guardadas,
/// então este resumo é o único histórico delas. Quem persiste esvazia de tempos em tempos.
/// </summary>
internal sealed class ReadMeter
{
    private readonly Dictionary<(DateTimeOffset Hour, string Reader, int Antenna), AntennaHour> _antennas = [];
    private readonly Dictionary<(DateTimeOffset Hour, string Rule), int> _rules = [];

    public void RecordRead(TagRead read, bool ignored)
    {
        AntennaHour hour = HourOf(read.ReceivedAt, read.ReaderId, read.Antenna);
        hour.Reads += read.Count;
        hour.Ignored += ignored ? read.Count : 0;

        if (read.RssiDbm is { } rssi)
        {
            hour.RssiSum += rssi * read.Count;
            hour.RssiCount += read.Count;
        }
    }

    public void RecordOutcome(DateTimeOffset at, string readerId, int antenna, bool ghost)
    {
        AntennaHour hour = HourOf(at, readerId, antenna);

        if (ghost)
        {
            hour.Ghosts++;
        }
        else
        {
            hour.Sightings++;
        }
    }

    public void RecordRuleHit(string ruleId, TagRead read)
    {
        (DateTimeOffset, string) key = (Truncate(read.ReceivedAt), ruleId);
        _rules[key] = _rules.GetValueOrDefault(key) + read.Count;
    }

    public MeterReading Drain()
    {
        MeterReading reading = new(
            _antennas.Values.ToList(),
            _rules.Select(rule => new RuleHour(rule.Key.Hour, rule.Key.Rule, rule.Value)).ToList());

        _antennas.Clear();
        _rules.Clear();
        return reading;
    }

    private AntennaHour HourOf(DateTimeOffset at, string readerId, int antenna)
    {
        DateTimeOffset hour = Truncate(at);

        if (!_antennas.TryGetValue((hour, readerId, antenna), out AntennaHour? entry))
        {
            entry = new AntennaHour { Hour = hour, ReaderId = readerId, Antenna = antenna };
            _antennas[(hour, readerId, antenna)] = entry;
        }

        return entry;
    }

    private static DateTimeOffset Truncate(DateTimeOffset at)
    {
        return new DateTimeOffset(at.UtcTicks - (at.UtcTicks % TimeSpan.TicksPerHour), TimeSpan.Zero);
    }
}
