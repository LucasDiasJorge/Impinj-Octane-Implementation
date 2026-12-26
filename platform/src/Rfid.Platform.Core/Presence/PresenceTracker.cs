using Rfid.Platform.Core.Model;

namespace Rfid.Platform.Core.Presence;

/// <summary>
/// Transforma leituras brutas em transições de presença: entrou, mudou de zona, saiu.
/// Não é thread-safe; quem usa deve serializar o acesso.
/// </summary>
public sealed class PresenceTracker
{
    /// <summary>Ganhos clássicos do estimador de RTO do TCP (RFC 6298).</summary>
    private const double IntervalMeanGain = 1.0 / 8;
    private const double IntervalDeviationGain = 1.0 / 4;
    private const double IntervalDeviationWeight = 4;
    private const int IntervalWarmupReads = 8;

    private const double MaxTimeoutFactor = 16;
    private const double SignalGain = 0.3;

    /// <summary>Usado quando o leitor não reporta RSSI, para a zona ainda poder ser disputada.</summary>
    private const double AssumedRssiDbm = -65;

    private PresenceOptions _options;
    private ZoneMap _zones;
    private readonly Dictionary<string, TagState> _tags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RecentDeparture> _departures = new(StringComparer.Ordinal);
    private readonly HashSet<string> _offlineReaders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _onlineSince = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Até quando se sabe o que cada leitor remoto leu. Os outros usam a hora atual.</summary>
    private readonly Dictionary<string, DateTimeOffset> _clocks = new(StringComparer.OrdinalIgnoreCase);

    public PresenceTracker(PresenceOptions options, ZoneMap zones)
    {
        _options = options;
        _zones = zones;
    }

    /// <summary>Tags descartadas porque o teto de memória foi atingido.</summary>
    public long OverflowReads { get; private set; }

    public int PresentCount => _tags.Values.Count(state => state.Confirmed);

    public IEnumerable<PresentTag> Present =>
        _tags.Values.Where(state => state.Confirmed).Select(ToSnapshot);

    public PresentTag? Find(string epc)
    {
        return _tags.TryGetValue(epc, out TagState? state) && state.Confirmed ? ToSnapshot(state) : null;
    }

    /// <summary>
    /// Informa se um leitor está respondendo. Com ele fora do ar, o silêncio não quer
    /// dizer que as tags saíram, então suas saídas ficam congeladas.
    /// </summary>
    public void SetReaderOnline(string readerId, bool online, DateTimeOffset now)
    {
        if (online)
        {
            _offlineReaders.Remove(readerId);
            _onlineSince[readerId] = now;
        }
        else
        {
            _offlineReaders.Add(readerId);
        }
    }

    /// <summary>
    /// Leva o relógio de um leitor remoto até <paramref name="until"/> e declara as saídas dele até ali.
    /// Entre uma chamada e outra o silêncio das tags dele não conta: as leituras podem estar a caminho.
    /// </summary>
    public IReadOnlyList<TagTransition> AdvanceReader(string readerId, DateTimeOffset until)
    {
        if (!_clocks.TryGetValue(readerId, out DateTimeOffset clock) || until > clock)
        {
            _clocks[readerId] = until;
        }

        return Sweep(until, readerId);
    }

    public DateTimeOffset? ClockOf(string readerId)
    {
        return _clocks.TryGetValue(readerId, out DateTimeOffset clock) ? clock : null;
    }

    /// <summary>O leitor volta a usar a hora atual, por ter mudado de conexão.</summary>
    public void ResetClock(string readerId)
    {
        _clocks.Remove(readerId);
    }

    /// <summary>
    /// Troca parâmetros e zonas sem perder as tags presentes nem o que foi aprendido delas.
    /// Quem estava numa zona que mudou de nome passa para a nova, com motivo <c>reconfigured</c>.
    /// </summary>
    public IReadOnlyList<TagTransition> Reconfigure(PresenceOptions options, ZoneMap zones)
    {
        _options = options;
        _zones = zones;
        List<TagTransition> transitions = [];

        foreach (TagState state in _tags.Values)
        {
            string previousZone = state.Zone;
            (string reader, int antenna) = state.Signals.TryGetValue(previousZone, out ZoneSignal? signal)
                ? signal.Source
                : (state.ReaderId, state.Antenna);

            state.Zone = zones.Resolve(reader, antenna);
            state.PendingZone = null;
            state.PendingReads = 0;
            RemapSignals(state);

            if (state.Confirmed && state.Zone != previousZone)
            {
                // A tag não se mexeu: sem permanência, para não virar movimento nos relatórios.
                transitions.Add(new TagTransition(
                    TransitionKind.Moved, ToSnapshot(state), state.LastSeen, previousZone, Reason: "reconfigured"));
            }
        }

        return transitions;
    }

    /// <summary>Fecha as presenças de um leitor que deixou de existir na configuração.</summary>
    public IReadOnlyList<TagTransition> RemoveReader(string readerId)
    {
        List<TagTransition> transitions = [];

        foreach (TagState state in _tags.Values
            .Where(state => string.Equals(state.ReaderId, readerId, StringComparison.OrdinalIgnoreCase))
            .ToList())
        {
            if (state.Confirmed)
            {
                transitions.Add(Depart(state, "reader-removed"));
            }

            _tags.Remove(state.Epc);
        }

        _offlineReaders.Remove(readerId);
        _onlineSince.Remove(readerId);
        _clocks.Remove(readerId);
        return transitions;
    }

    public void Restore(IEnumerable<RestoredPresence> presences)
    {
        foreach (RestoredPresence presence in presences)
        {
            _tags[presence.Epc] = new TagState
            {
                Epc = presence.Epc,
                Tid = presence.Tid,
                Confirmed = true,
                FirstSeen = presence.EnteredAt,
                EnteredAt = presence.EnteredAt,
                ZoneSince = presence.ZoneSince,
                LastSeen = presence.LastSeen,
                Zone = presence.Zone,
                ReaderId = presence.ReaderId,
                Antenna = presence.Antenna
            };
        }
    }

    public IReadOnlyList<TagTransition> Observe(TagRead read)
    {
        List<TagTransition> transitions = [];

        if (!_tags.TryGetValue(read.Epc, out TagState? state))
        {
            if (_tags.Count >= _options.MaxTrackedTags)
            {
                OverflowReads++;
                return transitions;
            }

            state = NewCandidate(read);
            _tags[read.Epc] = state;
        }
        else if (Seconds(state.LastSeen - read.ReceivedAt) > _options.ZoneStaleSeconds)
        {
            // Esperou a rede voltar enquanto outro leitor via a tag: não diz onde ela está agora.
            state.ReadCount += read.Count;
            return transitions;
        }
        else if (!state.Confirmed && Seconds(read.ReceivedAt - state.FirstSeen) > _options.ConfirmWindowSeconds)
        {
            // Não confirmou a tempo: a tentativa anterior foi um fantasma e esta recomeça do zero.
            transitions.Add(Ghost(state));
            state = NewCandidate(read);
            _tags[read.Epc] = state;
        }

        ApplyRead(state, read);

        if (!state.Confirmed)
        {
            if (IsConvincing(state, read))
            {
                transitions.Add(Confirm(state));
            }
        }
        else if (TryChangeZone(state, read) is { } moved)
        {
            transitions.Add(moved);
        }

        return transitions;
    }

    /// <summary>
    /// Verdadeiro na primeira vez que esta antena vê uma tag já confirmada na presença atual.
    /// </summary>
    public bool IsFirstSighting(TagRead read)
    {
        return _tags.TryGetValue(read.Epc, out TagState? state)
            && state.Confirmed
            && state.SightedBy.Add((read.ReaderId, read.Antenna));
    }

    /// <summary>Declara saídas e descarta fantasmas. Deve ser chamado periodicamente.</summary>
    public IReadOnlyList<TagTransition> Sweep(DateTimeOffset now)
    {
        foreach (string epc in _departures
            .Where(entry => Seconds(Elapsed(entry.Value.ReaderId, now) - entry.Value.At) > _options.TransitWindowSeconds)
            .Select(entry => entry.Key)
            .ToList())
        {
            _departures.Remove(epc);
        }

        return Sweep(now, onlyReader: null);
    }

    /// <summary>Remove tags que passaram a ser ignoradas, fechando a presença de quem já tinha entrado.</summary>
    public IReadOnlyList<TagTransition> Purge(Func<TagRead, bool> isIgnored)
    {
        List<TagTransition> transitions = [];

        foreach (TagState state in _tags.Values.ToList())
        {
            if (!isIgnored(ToRead(state)))
            {
                continue;
            }

            if (state.Confirmed)
            {
                transitions.Add(Depart(state, "ignored"));
            }

            _tags.Remove(state.Epc);
            _departures.Remove(state.Epc);
        }

        return transitions;
    }

    private List<TagTransition> Sweep(DateTimeOffset now, string? onlyReader)
    {
        List<TagTransition> transitions = [];

        foreach (TagState state in _tags.Values
            .Where(state => onlyReader is null || string.Equals(state.ReaderId, onlyReader, StringComparison.OrdinalIgnoreCase))
            .ToList())
        {
            DateTimeOffset until = Elapsed(state.ReaderId, now);

            if (!state.Confirmed)
            {
                if (Seconds(until - state.LastSeen) > _options.ConfirmWindowSeconds)
                {
                    _tags.Remove(state.Epc);
                    transitions.Add(Ghost(state));
                }
            }
            else if (HasTimedOut(state, until))
            {
                transitions.Add(Depart(state, "timeout"));
            }
        }

        return transitions;
    }

    /// <summary>A hora atual, ou até onde se conhece um leitor remoto.</summary>
    private DateTimeOffset Elapsed(string readerId, DateTimeOffset now)
    {
        return _clocks.TryGetValue(readerId, out DateTimeOffset clock) && clock < now ? clock : now;
    }

    private TagState NewCandidate(TagRead read)
    {
        return new TagState
        {
            Epc = read.Epc,
            FirstSeen = read.ReceivedAt,
            EnteredAt = read.ReceivedAt,
            ZoneSince = read.ReceivedAt,
            LastSeen = read.ReceivedAt,
            Zone = _zones.Resolve(read.ReaderId, read.Antenna),
            ReaderId = read.ReaderId,
            Antenna = read.Antenna
        };
    }

    private void ApplyRead(TagState state, TagRead read)
    {
        // Com vários leitores as leituras podem chegar levemente fora de ordem.
        DateTimeOffset now = read.ReceivedAt > state.LastSeen ? read.ReceivedAt : state.LastSeen;

        double interval = Seconds(now - state.LastSeen);

        // Um silêncio maior que o timeout só sobrevive se o leitor esteve fora do ar;
        // não diz nada sobre o ritmo da tag.
        if (state.ReadCount > 0 && interval <= TimeoutFor(state))
        {
            LearnInterval(state, interval);
        }

        state.ReadCount += read.Count;
        state.LastSeen = now;
        state.ReaderId = read.ReaderId;
        state.Antenna = read.Antenna;
        state.Tid = read.Tid ?? state.Tid;
        state.LastRssi = read.RssiDbm ?? state.LastRssi;

        UpdateSignal(state, read, now);
    }

    private static void LearnInterval(TagState state, double interval)
    {
        if (state.IntervalSamples == 0)
        {
            state.IntervalMean = interval;
            state.IntervalDeviation = interval / 2;
        }
        else
        {
            double error = Math.Abs(interval - state.IntervalMean);
            state.IntervalDeviation += IntervalDeviationGain * (error - state.IntervalDeviation);
            state.IntervalMean += IntervalMeanGain * (interval - state.IntervalMean);
        }

        state.IntervalSamples++;
    }

    private void UpdateSignal(TagState state, TagRead read, DateTimeOffset now)
    {
        string zone = _zones.Resolve(read.ReaderId, read.Antenna);
        double rssi = read.RssiDbm ?? AssumedRssiDbm;

        if (!state.Signals.TryGetValue(zone, out ZoneSignal? signal))
        {
            signal = new ZoneSignal { Rssi = rssi };
            state.Signals[zone] = signal;
        }
        else if (IsStale(signal, now))
        {
            signal.Rssi = rssi;
        }
        else
        {
            signal.Rssi += SignalGain * (rssi - signal.Rssi);
        }

        signal.LastSeen = now;
        signal.Source = (read.ReaderId, read.Antenna);
    }

    /// <summary>Os sinais são guardados por zona; com zonas novas, cada um vai para a sua.</summary>
    private void RemapSignals(TagState state)
    {
        List<ZoneSignal> signals = state.Signals.Values.OrderBy(signal => signal.Rssi).ToList();
        state.Signals.Clear();

        foreach (ZoneSignal signal in signals)
        {
            // Do mais fraco para o mais forte: se duas zonas se uniram, fica o sinal mais forte.
            state.Signals[_zones.Resolve(signal.Source.Reader, signal.Source.Antenna)] = signal;
        }
    }

    private bool IsConvincing(TagState state, TagRead read)
    {
        return state.ReadCount >= _options.MinReads || read.RssiDbm >= _options.InstantConfirmRssiDbm;
    }

    private TagTransition Confirm(TagState state)
    {
        state.Confirmed = true;
        state.Zone = StrongestZone(state, state.LastSeen).Zone;
        string? previousZone = null;
        bool flapped = false;

        // Uma leitura atrasada pode ser anterior à saída conhecida; aí não é um retorno.
        if (_departures.TryGetValue(state.Epc, out RecentDeparture? departure) && departure.At <= state.EnteredAt)
        {
            _departures.Remove(state.Epc);
            previousZone = departure.Zone;
            state.TimeoutFactor = departure.TimeoutFactor;

            flapped = departure.Zone == state.Zone
                && Seconds(state.EnteredAt - departure.At) <= _options.FlapWindowSeconds;

            if (flapped)
            {
                // Voltou logo e no mesmo lugar: a saída foi falsa, então tolera mais silêncio.
                state.TimeoutFactor = Math.Min(MaxTimeoutFactor, state.TimeoutFactor * 2);
            }
        }

        return new TagTransition(TransitionKind.Entered, ToSnapshot(state), state.EnteredAt, previousZone, Flapped: flapped);
    }

    private TagTransition? TryChangeZone(TagState state, TagRead read)
    {
        DateTimeOffset now = state.LastSeen;
        (string strongest, ZoneSignal signal) = StrongestZone(state, now);

        if (strongest == state.Zone)
        {
            state.PendingZone = null;
            state.PendingReads = 0;
            return null;
        }

        bool currentIsAlive = state.Signals.TryGetValue(state.Zone, out ZoneSignal? current) && !IsStale(current, now);

        if (currentIsAlive && signal.Rssi < current!.Rssi + _options.ZoneHysteresisDb)
        {
            state.PendingZone = null;
            state.PendingReads = 0;
            return null;
        }

        // Só leituras da própria zona candidata contam como evidência a favor dela.
        if (_zones.Resolve(read.ReaderId, read.Antenna) != strongest)
        {
            return null;
        }

        state.PendingReads = read.Count + (state.PendingZone == strongest ? state.PendingReads : 0);
        state.PendingZone = strongest;

        if (state.PendingReads < _options.ZoneConfirmReads)
        {
            return null;
        }

        string previousZone = state.Zone;
        double dwell = Seconds(now - state.ZoneSince);

        state.Zone = strongest;
        state.ZoneSince = now;
        state.PendingZone = null;
        state.PendingReads = 0;

        return new TagTransition(TransitionKind.Moved, ToSnapshot(state), now, previousZone, dwell);
    }

    private (string Zone, ZoneSignal Signal) StrongestZone(TagState state, DateTimeOffset now)
    {
        (string Zone, ZoneSignal? Signal) best = (state.Zone, null);

        foreach ((string zone, ZoneSignal signal) in state.Signals)
        {
            if (!IsStale(signal, now) && (best.Signal is null || signal.Rssi > best.Signal.Rssi))
            {
                best = (zone, signal);
            }
        }

        // A leitura que acabou de chegar sempre deixa ao menos uma zona viva.
        return (best.Zone, best.Signal!);
    }

    private bool IsStale(ZoneSignal signal, DateTimeOffset now)
    {
        return Seconds(now - signal.LastSeen) > _options.ZoneStaleSeconds;
    }

    private bool HasTimedOut(TagState state, DateTimeOffset now)
    {
        if (_offlineReaders.Contains(state.ReaderId))
        {
            return false;
        }

        DateTimeOffset silentSince = state.LastSeen;

        if (_onlineSince.TryGetValue(state.ReaderId, out DateTimeOffset onlineSince) && onlineSince > silentSince)
        {
            silentSince = onlineSince;
        }

        return Seconds(now - silentSince) > TimeoutFor(state);
    }

    private double TimeoutFor(TagState state)
    {
        double learned = state.IntervalSamples < IntervalWarmupReads
            ? _options.DefaultTimeoutSeconds
            : state.IntervalMean + (IntervalDeviationWeight * state.IntervalDeviation);

        double floor = Math.Max(learned, _options.MinTimeoutSeconds);
        return Math.Min(floor * state.TimeoutFactor, _options.MaxTimeoutSeconds);
    }

    private TagTransition Depart(TagState state, string reason)
    {
        _tags.Remove(state.Epc);
        _departures[state.Epc] = new RecentDeparture(state.LastSeen, state.Zone, state.TimeoutFactor, state.ReaderId);

        double dwell = Seconds(state.LastSeen - state.ZoneSince);
        return new TagTransition(
            TransitionKind.Departed, ToSnapshot(state), state.LastSeen, DwellSeconds: dwell, Reason: reason);
    }

    private TagTransition Ghost(TagState state)
    {
        return new TagTransition(TransitionKind.GhostDiscarded, ToSnapshot(state), state.LastSeen);
    }

    private PresentTag ToSnapshot(TagState state)
    {
        return new PresentTag
        {
            Epc = state.Epc,
            Tid = state.Tid,
            Zone = state.Zone,
            ReaderId = state.ReaderId,
            Antenna = state.Antenna,
            EnteredAt = state.EnteredAt,
            ZoneSince = state.ZoneSince,
            LastSeen = state.LastSeen,
            ReadCount = state.ReadCount,
            RssiDbm = state.LastRssi,
            TimeoutSeconds = Math.Round(TimeoutFor(state), 1),
            Confidence = ConfidenceOf(state)
        };
    }

    /// <summary>
    /// Combina repetição (40%), força do sinal (40%) e folga sobre a segunda melhor zona (20%).
    /// </summary>
    private double ConfidenceOf(TagState state)
    {
        double repetition = Math.Min(1, state.ReadCount / 10.0);
        double strength = Math.Clamp(((state.LastRssi ?? AssumedRssiDbm) + 80) / 35, 0, 1);

        List<double> rivals = state.Signals.Values
            .Where(signal => !IsStale(signal, state.LastSeen))
            .Select(signal => signal.Rssi)
            .OrderDescending()
            .Take(2)
            .ToList();
        double margin = rivals.Count < 2 ? 1 : Math.Clamp((rivals[0] - rivals[1]) / 12, 0, 1);

        return Math.Round((0.4 * repetition) + (0.4 * strength) + (0.2 * margin), 2);
    }

    private static TagRead ToRead(TagState state)
    {
        return new TagRead
        {
            Epc = state.Epc,
            Tid = state.Tid,
            ReaderId = state.ReaderId,
            Antenna = state.Antenna,
            RssiDbm = state.LastRssi,
            ReceivedAt = state.LastSeen
        };
    }

    private static double Seconds(TimeSpan span)
    {
        return span.TotalSeconds;
    }

    private sealed record RecentDeparture(DateTimeOffset At, string Zone, double TimeoutFactor, string ReaderId);

    private sealed class ZoneSignal
    {
        public double Rssi { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public (string Reader, int Antenna) Source { get; set; }
    }

    private sealed class TagState
    {
        public required string Epc { get; init; }
        public string? Tid { get; set; }
        public bool Confirmed { get; set; }
        public DateTimeOffset FirstSeen { get; init; }
        public DateTimeOffset EnteredAt { get; init; }
        public DateTimeOffset ZoneSince { get; set; }
        public DateTimeOffset LastSeen { get; set; }
        public int ReadCount { get; set; }
        public required string Zone { get; set; }
        public required string ReaderId { get; set; }
        public int Antenna { get; set; }
        public double? LastRssi { get; set; }

        public double IntervalMean { get; set; }
        public double IntervalDeviation { get; set; }
        public int IntervalSamples { get; set; }
        public double TimeoutFactor { get; set; } = 1;

        public Dictionary<string, ZoneSignal> Signals { get; } = new(StringComparer.Ordinal);
        public HashSet<(string Reader, int Antenna)> SightedBy { get; } = [];
        public string? PendingZone { get; set; }
        public int PendingReads { get; set; }
    }
}
