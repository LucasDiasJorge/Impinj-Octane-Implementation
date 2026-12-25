using Rfid.Platform.Core.Epc;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Insights.Detectors;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Core.Stats;

namespace Rfid.Platform.Core;

public sealed record InsightEvaluation(IReadOnlyList<PlatformEvent> Events, IReadOnlyList<Insight> ToPersist);

/// <summary>
/// Motor da plataforma: leitura bruta → filtro de ignore → presença → eventos e insights.
/// Thread-safe. Não faz E/S: quem chama persiste e entrega o que ele devolve.
/// </summary>
public sealed class PlatformEngine
{
    private const int BucketCount = 60;
    private const int RecentReadCapacity = 5_000;
    private const int LedgerCapacity = 20_000;
    private const int IdentityCacheCapacity = 20_000;
    private const int MinSkewSamples = 20;
    private const int PreviewSamples = 10;
    private const double SkewGain = 0.05;
    private const double SuspiciousPreviewShare = 0.8;

    private static readonly TimeSpan LedgerMemory = TimeSpan.FromHours(24);
    private static readonly TimeSpan FlapMemory = TimeSpan.FromHours(1);

    /// <summary>De quanto em quanto tempo procurar saídas ao repassar leituras guardadas.</summary>
    private static readonly TimeSpan ReplayStep = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly TimeSpan _bucketWidth;
    private readonly DateTimeOffset _startedAt;
    private readonly IgnoreFilter _filter;
    private readonly PresenceTracker _presence;
    private readonly InsightBook _insights;
    private readonly BucketRing _traffic;
    private readonly ReadMeter _meter = new();
    private readonly RecentReads _recentReads = new(RecentReadCapacity);
    private readonly TagLedger _ledger = new(LedgerCapacity, LedgerMemory);
    private readonly Dictionary<string, TagIdentity> _identities = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Reader, int Antenna), AntennaMonitor> _antennas = [];
    private readonly Dictionary<string, ReaderEntry> _readers = new(StringComparer.OrdinalIgnoreCase);

    private readonly IInsightDetector[] _detectors =
    [
        new ReaderDetector(),
        new DeliveryDetector(),
        new AntennaHealthDetector(),
        new DuplicateEpcDetector(),
        new ParasiteTagDetector(),
        new GhostReadDetector(),
        new UnstableTagDetector(),
        new VolumeAnomalyDetector(),
        new ForeignTagDetector(),
        new UnprogrammedTagDetector()
    ];

    /// <summary>Leitores retirados da configuração, para descartar leituras que ainda estavam a caminho.</summary>
    private readonly HashSet<string> _removedReaders = new(StringComparer.OrdinalIgnoreCase);

    private EngineOptions _options;
    private ZoneMap _zones;
    private long _reads;
    private long _ignoredReads;
    private long _tagEvents;
    private long _ghostTags;

    public PlatformEngine(EngineOptions options, DateTimeOffset startedAt)
    {
        _options = options;
        _startedAt = startedAt;
        _bucketWidth = TimeSpan.FromSeconds(options.Insights.BucketSeconds);
        _zones = new ZoneMap(options.Zones, options.Flows);
        _filter = new IgnoreFilter(options.Filter, _meter.RecordRuleHit);
        _presence = new PresenceTracker(options.Presence, _zones);
        _insights = new InsightBook(options.Insights);
        _traffic = new BucketRing(_bucketWidth, BucketCount);
    }

    /// <summary>Recupera o estado anterior a um reinício. Chame antes de <see cref="LoadRules"/>.</summary>
    public void Restore(IEnumerable<RestoredPresence> presences, IEnumerable<Insight> insights, DateTimeOffset now)
    {
        lock (_gate)
        {
            _presence.Restore(presences);
            _insights.Restore(insights, now);
        }
    }

    /// <summary>
    /// Aplica configuração nova com o motor em funcionamento: presenças, regras e o que foi
    /// aprendido continuam. A largura das séries (Insights:BucketSeconds) só vale na partida.
    /// </summary>
    public IReadOnlyList<PlatformEvent> Reconfigure(EngineOptions options, DateTimeOffset now)
    {
        lock (_gate)
        {
            bool stricter = options.Filter.DefaultAction == RuleAction.Ignore && _filter.DefaultAction != RuleAction.Ignore;

            _options = options;
            _zones = new ZoneMap(options.Zones, options.Flows);
            _filter.DefaultAction = options.Filter.DefaultAction;
            _insights.Reconfigure(options.Insights);

            List<PlatformEvent> events = Publish(_presence.Reconfigure(options.Presence, _zones), now);

            if (stricter)
            {
                events.AddRange(PurgeIgnored(now));
            }

            return events;
        }
    }

    /// <summary>
    /// Inclui um leitor ou o reinicia com outra configuração. Informando as antenas ligadas,
    /// as estatísticas das desligadas são esquecidas, para não parecerem antenas mudas.
    /// </summary>
    /// <param name="remote">Quem conta o que o leitor vê é <see cref="Replay"/>, com o relógio dele.</param>
    public void RegisterReader(
        string readerId, string source, DateTimeOffset now, IReadOnlyCollection<int>? antennas = null, bool remote = false)
    {
        lock (_gate)
        {
            if (antennas is not null)
            {
                ForgetAntennas(readerId, antenna => !antennas.Contains(antenna));
            }

            _removedReaders.Remove(readerId);
            _readers[readerId] = new ReaderEntry
            {
                Antennas = antennas,
                Status = new ReaderStatus { Id = readerId, Source = source, Remote = remote, Since = now }
            };
            _presence.ResetClock(readerId);
            _presence.SetReaderOnline(readerId, online: false, now);
        }
    }

    /// <summary>Atualiza um leitor remoto. Quem o reinicia é o edge, então a sessão continua.</summary>
    public void UpdateReader(string readerId, string source, IReadOnlyCollection<int> antennas)
    {
        lock (_gate)
        {
            if (_readers.TryGetValue(readerId, out ReaderEntry? entry))
            {
                ForgetAntennas(readerId, antenna => !antennas.Contains(antenna));
                entry.Antennas = antennas;
                entry.Status = entry.Status with { Source = source };
            }
        }
    }

    /// <summary>Tira um leitor da configuração, fechando as presenças que dependiam dele.</summary>
    public IReadOnlyList<PlatformEvent> RemoveReader(string readerId, DateTimeOffset now)
    {
        lock (_gate)
        {
            List<PlatformEvent> events =
            [
                ReaderEvent(readerId, ReaderState.Offline, now, EventTypes.ReaderRemovedReason),
                .. Publish(_presence.RemoveReader(readerId), now)
            ];
            ForgetAntennas(readerId, _ => true);
            _readers.Remove(readerId);
            _removedReaders.Add(readerId);
            return events;
        }
    }

    /// <param name="at">Quando aconteceu.</param>
    /// <param name="recordedAt">Quando se soube, se foi depois.</param>
    public IReadOnlyList<PlatformEvent> SetReaderState(
        string readerId, ReaderState state, DateTimeOffset at, string? error = null, DateTimeOffset? recordedAt = null)
    {
        lock (_gate)
        {
            if (!_readers.TryGetValue(readerId, out ReaderEntry? entry))
            {
                return [];
            }

            ReaderState previous = entry.Status.State;

            entry.Status = entry.Status with
            {
                State = state,
                Since = previous == state ? entry.Status.Since : at,
                LastError = state == ReaderState.Online ? null : error ?? entry.Status.LastError
            };

            if (previous == state)
            {
                return [];
            }

            _presence.SetReaderOnline(readerId, state == ReaderState.Online, at);

            return [ReaderEvent(readerId, state, at, entry.Status.LastError) with { RecordedAt = recordedAt ?? at }];
        }
    }

    /// <summary>Desvio do relógio de um leitor remoto, medido por quem recebe os lotes dele.</summary>
    public void SetClockSkew(string readerId, double seconds)
    {
        lock (_gate)
        {
            if (_readers.TryGetValue(readerId, out ReaderEntry? entry))
            {
                entry.Status = entry.Status with { ClockSkewSeconds = seconds };
            }
        }
    }

    private static PlatformEvent ReaderEvent(string readerId, ReaderState state, DateTimeOffset now, string? reason)
    {
        return new PlatformEvent
        {
            Type = state == ReaderState.Online ? EventTypes.ReaderOnline : EventTypes.ReaderOffline,
            OccurredAt = now,
            RecordedAt = now,
            ReaderId = readerId,
            Reason = reason
        };
    }

    public IReadOnlyList<PlatformEvent> Ingest(TagRead read)
    {
        lock (_gate)
        {
            return Accept(read, read.ReceivedAt);
        }
    }

    /// <summary>
    /// Leituras de um leitor remoto, que chegam em lote e podem ter esperado horas pela rede.
    /// O relógio do leitor anda junto com elas, e assim entradas, trocas e saídas recebem a hora
    /// em que aconteceram, não a hora em que chegaram.
    /// </summary>
    /// <param name="until">Até quando o lote conta o que o leitor viu, inclusive o silêncio.</param>
    public IReadOnlyList<PlatformEvent> Replay(
        string readerId, IEnumerable<TagRead> reads, DateTimeOffset until, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_readers.ContainsKey(readerId))
            {
                return [];
            }

            List<PlatformEvent> events = [];

            foreach (TagRead read in reads.OrderBy(read => read.ReceivedAt))
            {
                if (_presence.ClockOf(readerId) is not { } clock || read.ReceivedAt - clock >= ReplayStep)
                {
                    events.AddRange(Publish(_presence.AdvanceReader(readerId, read.ReceivedAt), now));
                }

                events.AddRange(Accept(read, now));
            }

            events.AddRange(Publish(_presence.AdvanceReader(readerId, until), now));
            return events;
        }
    }

    /// <summary>Declara saídas e faz a limpeza periódica. Chame cerca de uma vez por segundo.</summary>
    public IReadOnlyList<PlatformEvent> Tick(DateTimeOffset now)
    {
        lock (_gate)
        {
            return Publish(_presence.Sweep(now), now);
        }
    }

    public InsightEvaluation EvaluateInsights(ExternalSignals external, DateTimeOffset now)
    {
        lock (_gate)
        {
            _ledger.Prune(now, FlapMemory);

            InsightContext context = new()
            {
                Now = now,
                Options = _options.Insights,
                Zones = _zones,
                Present = _presence.Present.ToList(),
                Ledger = _ledger.Entries,
                Antennas = _antennas.Values,
                Readers = _readers.Values.Select(entry => entry.Status).ToList(),
                External = external
            };

            List<Finding> findings = _detectors.SelectMany(detector => detector.Detect(context)).ToList();
            InsightChanges changes = _insights.Reconcile(findings, now);

            List<PlatformEvent> events = changes.Raised.Select(insight => ToEvent(insight, now)).ToList();
            return new InsightEvaluation(events, [.. changes.Raised, .. changes.Changed]);
        }
    }

    /// <summary>
    /// Troca o conjunto de regras. Tags presentes que passam a ser ignoradas geram
    /// <c>tag.departed</c> com motivo <c>ignored</c>, para o consumidor não ficar com
    /// uma presença aberta para sempre.
    /// </summary>
    public IReadOnlyList<PlatformEvent> LoadRules(IEnumerable<IgnoreRule> rules, DateTimeOffset now)
    {
        lock (_gate)
        {
            _filter.Load(rules);
            return PurgeIgnored(now);
        }
    }

    /// <summary>Entrega os contadores por hora acumulados desde a última chamada.</summary>
    public MeterReading DrainMeter()
    {
        lock (_gate)
        {
            return _meter.Drain();
        }
    }

    /// <summary>Simula uma regra contra as últimas leituras, sem aplicá-la.</summary>
    public RulePreview PreviewRule(IgnoreRule rule)
    {
        lock (_gate)
        {
            CompiledRule compiled = new(rule);
            int reads = 0;
            int matchedReads = 0;
            HashSet<string> tags = new(StringComparer.Ordinal);
            HashSet<string> matchedTags = new(StringComparer.Ordinal);

            foreach (TagRead read in _recentReads.Items)
            {
                reads += read.Count;
                tags.Add(read.Epc);

                if (compiled.Matches(read, Identify(read.Epc)))
                {
                    matchedReads += read.Count;
                    matchedTags.Add(read.Epc);
                }
            }

            bool suspicious = rule.Action == RuleAction.Ignore
                && tags.Count > 0
                && (double)matchedTags.Count / tags.Count >= SuspiciousPreviewShare;

            return new RulePreview
            {
                ReadsAnalyzed = reads,
                ReadsMatched = matchedReads,
                TagsAnalyzed = tags.Count,
                TagsMatched = matchedTags.Count,
                PresentTagsAffected = _presence.Present.Count(tag => matchedTags.Contains(tag.Epc)),
                SampleEpcs = matchedTags.Take(PreviewSamples).ToList(),
                Warning = suspicious ? "Esta regra ignoraria quase todas as tags vistas recentemente." : null
            };
        }
    }

    /// <summary>Regras em vigor. A lista é sempre a mesma enquanto nenhuma mudar.</summary>
    public IReadOnlyList<IgnoreRule> GetRules()
    {
        lock (_gate)
        {
            return _filter.Rules;
        }
    }

    public ReaderStatus? FindReader(string readerId)
    {
        lock (_gate)
        {
            return _readers.GetValueOrDefault(readerId)?.Status;
        }
    }

    public RuleHits GetRuleHits(string ruleId)
    {
        lock (_gate)
        {
            return _filter.GetHits(ruleId);
        }
    }

    public IReadOnlyList<Insight> GetInsights()
    {
        lock (_gate)
        {
            return _insights.All
                .OrderByDescending(insight => insight.Status == InsightStatus.Active)
                .ThenByDescending(insight => insight.Finding.Severity)
                .ThenByDescending(insight => insight.RaisedAt)
                .ToList();
        }
    }

    public Insight? FindInsight(string id)
    {
        lock (_gate)
        {
            return _insights.Find(id);
        }
    }

    public Insight? DismissInsight(string id, DateTimeOffset now)
    {
        lock (_gate)
        {
            return _insights.Dismiss(id, now);
        }
    }

    public Insight? MarkInsightApplied(string id, DateTimeOffset now)
    {
        lock (_gate)
        {
            return _insights.MarkApplied(id, now);
        }
    }

    public IReadOnlyList<ReaderStatus> GetReaders()
    {
        lock (_gate)
        {
            return _readers.Values.Select(entry => entry.Status).OrderBy(status => status.Id).ToList();
        }
    }

    public IReadOnlyList<TagView> GetPresentTags()
    {
        lock (_gate)
        {
            return _presence.Present
                .OrderByDescending(tag => tag.EnteredAt)
                .Select(ToView)
                .ToList();
        }
    }

    public TagView? FindPresentTag(string epc)
    {
        lock (_gate)
        {
            return _presence.Find(epc) is { } tag ? ToView(tag) : null;
        }
    }

    public EngineTotals GetTotals()
    {
        lock (_gate)
        {
            return new EngineTotals
            {
                StartedAt = _startedAt,
                Reads = _reads,
                IgnoredReads = _ignoredReads,
                TagEvents = _tagEvents,
                GhostTags = _ghostTags,
                PresentTags = _presence.PresentCount,
                OverflowReads = _presence.OverflowReads
            };
        }
    }

    public TrafficSeries GetTraffic(DateTimeOffset now)
    {
        lock (_gate)
        {
            return new TrafficSeries(_bucketWidth.TotalSeconds, _traffic.Read(now));
        }
    }

    public IReadOnlyList<AntennaHealth> GetAntennas(DateTimeOffset now)
    {
        lock (_gate)
        {
            return _antennas.Values
                .OrderBy(antenna => antenna.ReaderId, StringComparer.Ordinal)
                .ThenBy(antenna => antenna.Antenna)
                .Select(antenna => ToHealth(antenna, now))
                .ToList();
        }
    }

    private List<PlatformEvent> Accept(TagRead read, DateTimeOffset now)
    {
        if (read.Epc.Length == 0 || IsStray(read))
        {
            return [];
        }

        FilterDecision decision = _filter.Evaluate(read, Identify(read.Epc));
        RecordTraffic(read, decision.Ignored);

        if (decision.Ignored)
        {
            return [];
        }

        List<PlatformEvent> events = Publish(_presence.Observe(read), now);
        _ledger.RecordRead(read);

        if (_presence.IsFirstSighting(read))
        {
            // Toda antena que viu a tag leva o crédito, não só a que a confirmou.
            MonitorFor(read.ReaderId, read.Antenna).RecordOutcome(ghost: false, read.RssiDbm);
            _meter.RecordOutcome(read.ReceivedAt, read.ReaderId, read.Antenna, ghost: false);
        }

        return events;
    }

    /// <summary>Leitura que ainda estava na fila quando o leitor ou a antena saiu da configuração.</summary>
    private bool IsStray(TagRead read)
    {
        return _removedReaders.Contains(read.ReaderId)
            || (read.Antenna > 0
                && _readers.TryGetValue(read.ReaderId, out ReaderEntry? reader)
                && reader.Antennas?.Contains(read.Antenna) == false);
    }

    private void RecordTraffic(TagRead read, bool ignored)
    {
        _reads += read.Count;
        _ignoredReads += ignored ? read.Count : 0;
        _recentReads.Add(read);
        _traffic.Add(read, ignored);
        MonitorFor(read.ReaderId, read.Antenna).Record(read, ignored);
        _meter.RecordRead(read, ignored);

        if (_readers.TryGetValue(read.ReaderId, out ReaderEntry? reader))
        {
            reader.Record(read);
        }
    }

    private List<PlatformEvent> PurgeIgnored(DateTimeOffset now)
    {
        bool IsIgnored(TagRead read)
        {
            return _filter.Peek(read with { ReceivedAt = now }, Identify(read.Epc)).Ignored;
        }

        List<PlatformEvent> events = Publish(_presence.Purge(IsIgnored), now);
        _ledger.Purge(IsIgnored);

        foreach (AntennaMonitor antenna in _antennas.Values)
        {
            // As estatísticas de fantasma foram medidas com o filtro antigo.
            antenna.ClearOutcomes();
        }

        return events;
    }

    private void ForgetAntennas(string readerId, Func<int, bool> shouldForget)
    {
        foreach ((string Reader, int Antenna) key in _antennas.Keys
            .Where(key => string.Equals(key.Reader, readerId, StringComparison.OrdinalIgnoreCase) && shouldForget(key.Antenna))
            .ToList())
        {
            _antennas.Remove(key);
        }
    }

    private List<PlatformEvent> Publish(IReadOnlyList<TagTransition> transitions, DateTimeOffset now)
    {
        List<PlatformEvent> events = [];

        foreach (TagTransition transition in transitions)
        {
            PresentTag tag = transition.Tag;

            if (transition.Kind == TransitionKind.GhostDiscarded)
            {
                _ghostTags++;
                MonitorFor(tag.ReaderId, tag.Antenna).RecordOutcome(ghost: true, tag.RssiDbm);
                _meter.RecordOutcome(tag.LastSeen, tag.ReaderId, tag.Antenna, ghost: true);
                continue;
            }

            if (transition.Kind == TransitionKind.Entered)
            {
                _ledger.RecordEntry(tag.Epc, Identify(tag.Epc), tag.Zone, transition.Flapped, tag.LastSeen);
            }

            events.Add(ToEvent(transition, now));
        }

        _tagEvents += events.Count;
        return events;
    }

    private PlatformEvent ToEvent(TagTransition transition, DateTimeOffset now)
    {
        PresentTag tag = transition.Tag;

        return new PlatformEvent
        {
            Type = transition.Kind switch
            {
                TransitionKind.Entered => EventTypes.TagEntered,
                TransitionKind.Moved => EventTypes.TagMoved,
                _ => EventTypes.TagDeparted
            },
            OccurredAt = transition.OccurredAt,
            RecordedAt = now,
            Tag = Identify(tag.Epc),
            Tid = tag.Tid,
            ReaderId = tag.ReaderId,
            Antenna = tag.Antenna,
            Zone = tag.Zone,
            PreviousZone = transition.PreviousZone,
            Flow = transition.Reason is null ? _zones.FindFlow(transition.PreviousZone, tag.Zone) : null,
            RssiDbm = tag.RssiDbm,
            ReadCount = tag.ReadCount,
            DwellSeconds = transition.DwellSeconds is { } dwell ? Math.Round(dwell, 1) : null,
            EnteredAt = tag.EnteredAt,
            Confidence = tag.Confidence,
            Reason = transition.Reason
        };
    }

    private static PlatformEvent ToEvent(Insight insight, DateTimeOffset now)
    {
        Finding finding = insight.Finding;

        return new PlatformEvent
        {
            Type = EventTypes.InsightRaised,
            OccurredAt = now,
            RecordedAt = now,
            Insight = new InsightSummary(
                insight.Id, finding.Kind, finding.Severity.ToString().ToLowerInvariant(), finding.Title, finding.Message)
        };
    }

    private TagView ToView(PresentTag tag)
    {
        return new TagView(tag, Identify(tag.Epc), TidDecoder.DescribeChip(tag.Tid));
    }

    private AntennaHealth ToHealth(AntennaMonitor antenna, DateTimeOffset now)
    {
        IReadOnlyList<TrafficPoint> traffic = antenna.Traffic(now);
        int reads = traffic.Sum(point => point.Total);
        int outcomes = antenna.Outcomes.Count;

        return new AntennaHealth
        {
            ReaderId = antenna.ReaderId,
            Antenna = antenna.Antenna,
            Zone = _zones.Resolve(antenna.ReaderId, antenna.Antenna),
            Reads = reads,
            IgnoredShare = reads == 0 ? 0 : (double)traffic.Sum(point => point.Ignored) / reads,
            MeanRssiDbm = traffic.Average(point => point.MeanRssi),
            GhostRatio = outcomes == 0 ? null : (double)antenna.Outcomes.Count(outcome => outcome.Ghost) / outcomes,
            LastReadAt = antenna.LastReadAt,
            Trend = traffic.Select(point => point.Total).ToList()
        };
    }

    private AntennaMonitor MonitorFor(string readerId, int antenna)
    {
        if (!_antennas.TryGetValue((readerId, antenna), out AntennaMonitor? monitor))
        {
            monitor = new AntennaMonitor(readerId, antenna, _bucketWidth, BucketCount);
            _antennas[(readerId, antenna)] = monitor;
        }

        return monitor;
    }

    private TagIdentity Identify(string epc)
    {
        if (_identities.TryGetValue(epc, out TagIdentity? identity))
        {
            return identity;
        }

        if (_identities.Count >= IdentityCacheCapacity)
        {
            _identities.Clear();
        }

        identity = EpcDecoder.Decode(epc);
        _identities[epc] = identity;
        return identity;
    }

    private sealed class ReaderEntry
    {
        private double _skew;
        private int _skewSamples;

        public required ReaderStatus Status { get; set; }

        /// <summary>Antenas ligadas; nulo quando não informadas.</summary>
        public IReadOnlyCollection<int>? Antennas { get; set; }

        public void Record(TagRead read)
        {
            if (read.ReaderTimestamp is { } readerTime)
            {
                double skew = (read.ReceivedAt - readerTime).TotalSeconds;
                _skew = _skewSamples == 0 ? skew : _skew + (SkewGain * (skew - _skew));
                _skewSamples++;
            }

            Status = Status with
            {
                LastReadAt = Status.LastReadAt > read.ReceivedAt ? Status.LastReadAt : read.ReceivedAt,
                ClockSkewSeconds = _skewSamples >= MinSkewSamples ? _skew : Status.ClockSkewSeconds
            };
        }
    }
}
