using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Core.Insights;
using Rfid.Platform.Core.Model;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Pipeline;
using Rfid.Platform.Readers;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Host.Edges;

/// <summary>
/// Ponto de encontro com os edges. Recebe os trechos de leitura, repassa ao motor na hora em que
/// aconteceram e devolve a configuração que cada um deve usar.
/// </summary>
public sealed class EdgeGateway
{
    /// <summary>Um edge fala a cada dois segundos; com a rede ruim, até quinze.</summary>
    public static readonly TimeSpan ContactLimit = TimeSpan.FromSeconds(30);

    private const int InboxCapacity = 256;
    private const int RememberedBatches = 2_000;
    private const int ClockSamples = 10;
    private const int RevisionLength = 12;

    /// <summary>Trechos seguidos emendam um no outro. Um buraco maior que isto é tempo sem leitura.</summary>
    private static readonly TimeSpan GapTolerance = TimeSpan.FromSeconds(2);

    /// <summary>Diferença de relógio que não vale a pena corrigir.</summary>
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(1);

    private readonly PlatformEngine _engine;
    private readonly EventLog _events;
    private readonly EdgeKeys _keys;
    private readonly EdgeUpdates _updates;
    private readonly LiveOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<EdgeGateway> _logger;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Delivery> _processed = [];
    private readonly Channel<Delivery> _inbox = Channel.CreateBounded<Delivery>(
        new BoundedChannelOptions(InboxCapacity) { SingleReader = true });
    private DateTimeOffset _startedFrom;

    public EdgeGateway(
        PlatformEngine engine, EventLog events, EdgeKeys keys, EdgeUpdates updates, LiveOptions options, TimeProvider time,
        ILogger<EdgeGateway> logger)
    {
        _engine = engine;
        _events = events;
        _keys = keys;
        _updates = updates;
        _options = options;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Entrega um envio ao pipeline e espera a gravação: a confirmação autoriza o edge a apagar a
    /// cópia dele. Nulo quer dizer "guarde e tente de novo".
    /// </summary>
    public async Task<EdgeSyncReply?> SyncAsync(string readerId, EdgeSync sync, CancellationToken cancellationToken)
    {
        Delivery delivery = new(readerId, sync, _time.GetUtcNow());

        try
        {
            await _inbox.Writer.WriteAsync(delivery, cancellationToken);
        }
        catch (ChannelClosedException)
        {
            return null;
        }

        if (!await delivery.Saved.Task.WaitAsync(cancellationToken))
        {
            return null;
        }

        EdgeConfig? wanted = GetConfig(readerId);
        bool rejected = wanted is not null && wanted.Revision == sync.Edge.RejectedRevision;
        bool retry = rejected && WantsRetry(readerId, wanted!.Revision);

        return new EdgeSyncReply
        {
            Now = _time.GetUtcNow(),
            Config = wanted?.Revision == sync.Edge.Revision || (rejected && !retry) ? null : wanted,
            RetryConfig = retry,
            Update = _updates.Follow(readerId, sync.Edge.Package)
        };
    }

    /// <summary>Insiste na configuração que o edge largou, no próximo contato dele.</summary>
    /// <returns>Se havia uma configuração largada.</returns>
    public bool RetryConfig(string readerId)
    {
        if (Find(readerId) is not { ConfigRejected: true } edge)
        {
            return false;
        }

        lock (_gate)
        {
            SessionOf(edge.ReaderId).RetryRevision = edge.Revision;
        }

        return true;
    }

    public IReadOnlyList<EdgeView> List()
    {
        return _options.Current.Readers
            .Where(reader => reader.Value.Connection == ReaderConnection.Edge)
            .Select(reader => Describe(reader.Key))
            .OrderBy(view => view.ReaderId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public EdgeView? Find(string readerId)
    {
        return List().FirstOrDefault(view => view.ReaderId.Equals(readerId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Esquece os edges de leitores que saíram do cadastro ou passaram a conexão direta.</summary>
    public void Reconcile(IReadOnlyDictionary<string, ReaderOptions> readers)
    {
        lock (_gate)
        {
            foreach (string id in _sessions.Keys
                .Where(id => !readers.TryGetValue(id, out ReaderOptions? reader) || reader.Connection != ReaderConnection.Edge)
                .ToList())
            {
                _sessions.Remove(id);
            }
        }

        _keys.KeepOnly(readers.Keys.ToList());
        _updates.KeepOnly(readers.Where(reader => reader.Value.Connection == ReaderConnection.Edge).Select(reader => reader.Key).ToList());
    }

    /// <summary>A execução anterior já contou até aqui o que os leitores faziam.</summary>
    internal void StartFrom(DateTimeOffset until)
    {
        _startedFrom = until;
    }

    /// <summary>Repassa ao motor o que chegou. Só o pipeline chama, para a ordem dos eventos ser uma só.</summary>
    internal void Process()
    {
        while (_inbox.Reader.TryRead(out Delivery? delivery))
        {
            // Pode ter acabado de mudar de conexão; o edge tenta de novo em um segundo.
            if (_engine.FindReader(delivery.ReaderId)?.Remote != true)
            {
                delivery.Saved.TrySetResult(false);
                continue;
            }

            try
            {
                lock (_gate)
                {
                    Accept(delivery);
                }

                _processed.Add(delivery);
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "Falha ao processar um envio do edge de {Reader}.", delivery.ReaderId);
                delivery.Saved.TrySetResult(false);
            }
        }
    }

    /// <summary>Chamado depois da gravação dos eventos que <see cref="Process"/> gerou.</summary>
    internal void Confirm(bool saved)
    {
        foreach (Delivery delivery in _processed)
        {
            delivery.Saved.TrySetResult(saved);
        }

        _processed.Clear();
    }

    /// <summary>Marca como fora do ar quem parou de falar.</summary>
    internal void CheckContact(DateTimeOffset now)
    {
        lock (_gate)
        {
            foreach ((string readerId, Session session) in _sessions)
            {
                if (!session.Lost && now - session.LastContactAt > ContactLimit)
                {
                    session.Lost = true;
                    _logger.LogWarning("Sem contato com o edge de {Reader}.", readerId);
                    ChangeState(readerId, session, ReaderState.Offline, session.CoveredUntil ?? session.LastContactAt,
                        now, "sem contato com o edge");
                }
            }
        }
    }

    internal void Close()
    {
        _inbox.Writer.TryComplete();
        Process();
    }

    private void Accept(Delivery delivery)
    {
        (string readerId, EdgeSync sync, DateTimeOffset now) = delivery;
        Session session = SessionOf(readerId);

        if (session.Lost)
        {
            _logger.LogInformation("Em contato com o edge de {Reader}.", readerId);
        }

        session.Lost = false;
        session.LastContactAt = now;
        session.Report = sync.Edge;

        // O edge já aceitou tentar de novo; se recusar outra vez, só com outro pedido.
        if (session.RetryRevision != sync.Edge.RejectedRevision)
        {
            session.RetryRevision = null;
        }

        MeasureClock(session, sync.Edge, now);
        _engine.SetClockSkew(readerId, Math.Round((now - sync.Edge.Clock).TotalSeconds, 1));

        DateTimeOffset oldest = now.AddDays(-_options.Current.Storage.RetentionDays);

        foreach (EdgeBatch batch in sync.Batches.Where(batch => !session.Knows(batch.Id)))
        {
            // Trechos de antes de o edge reiniciar foram carimbados por outro relógio, que não há como medir.
            TimeSpan offset = batch.Session == sync.Edge.Session ? session.ClockOffset : TimeSpan.Zero;
            DateTimeOffset until = Earlier(batch.Until + offset, now);

            if (until > oldest)
            {
                Accept(readerId, session, batch, batch.From + offset, until, now);
            }
            else
            {
                _logger.LogWarning("Trecho de {Until} do edge de {Reader} ignorado: é anterior ao histórico guardado.", until, readerId);
            }

            session.Remember(batch.Id);
        }
    }

    private void Accept(
        string readerId, Session session, EdgeBatch batch, DateTimeOffset from, DateTimeOffset until, DateTimeOffset now)
    {
        if (batch.Online)
        {
            bool skipped = session.CoveredUntil is { } covered && from - covered > GapTolerance;

            if (skipped && _engine.FindReader(readerId)?.State == ReaderState.Online)
            {
                ChangeState(readerId, session, ReaderState.Offline, session.CoveredUntil!.Value, now, "o edge ficou um tempo sem ler");
            }

            ChangeState(readerId, session, ReaderState.Online, from, now);
        }

        _events.Publish(_engine.Replay(readerId, batch.Reads.Select(read => new TagRead
        {
            ReaderId = readerId,
            Epc = read.Epc,
            Tid = read.Tid,
            Antenna = read.Antenna,
            RssiDbm = read.Rssi,
            ReceivedAt = Earlier(from.AddMilliseconds(read.At), until),
            Count = read.Count
        }), until, now));

        if (!batch.Online)
        {
            ChangeState(readerId, session, ReaderState.Offline, from, now, batch.Error);
        }

        session.CoveredUntil = session.CoveredUntil > until ? session.CoveredUntil : until;
    }

    /// <summary>
    /// A rede só atrasa, nunca adianta: das últimas medidas, a menor é a mais próxima da diferença
    /// real. Só muda quando a diferença é grande, para a hora das leituras não ficar tremendo.
    /// </summary>
    private static void MeasureClock(Session session, EdgeReport report, DateTimeOffset now)
    {
        if (session.Id != report.Session)
        {
            session.Id = report.Session;
            session.ClockOffset = TimeSpan.Zero;
            session.ClockSamples.Clear();
        }

        session.ClockSamples.Enqueue(now - report.SentAt);

        if (session.ClockSamples.Count > ClockSamples)
        {
            session.ClockSamples.Dequeue();
        }

        TimeSpan measured = session.ClockSamples.Min();

        if ((measured - session.ClockOffset).Duration() > ClockTolerance)
        {
            session.ClockOffset = measured;
        }
    }

    /// <summary>Os períodos no ar saem dos eventos em ordem de hora, então um nunca é anterior ao último.</summary>
    private void ChangeState(
        string readerId, Session session, ReaderState state, DateTimeOffset at, DateTimeOffset now, string? error = null)
    {
        DateTimeOffset when = at > session.LastChangeAt ? at : session.LastChangeAt;
        IReadOnlyList<PlatformEvent> events = _engine.SetReaderState(readerId, state, when, error, now);

        if (events.Count > 0)
        {
            session.LastChangeAt = when;
            _events.Publish(events);
        }
    }

    private EdgeView Describe(string readerId)
    {
        EdgeKeyInfo? key = _keys.Find(readerId);
        EdgeConfig? wanted = GetConfig(readerId);

        lock (_gate)
        {
            Session? session = _sessions.GetValueOrDefault(readerId);
            EdgeReport? report = session?.Report;

            return new EdgeView
            {
                ReaderId = readerId,
                State = session switch
                {
                    { Report: not null, Lost: false } => EdgeState.Connected,
                    { Report: not null } => EdgeState.Lost,
                    _ => key is null ? EdgeState.NoKey : EdgeState.Waiting
                },
                KeyHint = key?.Hint,
                KeyCreatedAt = key?.CreatedAt,
                LastContactAt = report is null ? null : session!.LastContactAt,
                CoveredUntil = session?.CoveredUntil,
                Version = report?.Version,
                Runtime = report?.Runtime,
                StartedAt = report is null ? null : report.StartedAt + session!.ClockOffset,
                Revision = wanted?.Revision ?? string.Empty,
                AppliedRevision = report?.Revision,
                ConfigTesting = report?.ConfigOnTrial == true && report.Revision == wanted?.Revision,
                ConfigRejected = report?.RejectedRevision is { } rejected && rejected == wanted?.Revision,
                ConfigError = report?.ConfigError,
                Health = report?.Health,
                Package = report?.Package,
                Update = _updates.Find(readerId),
                StoredBytes = report?.StoredBytes ?? 0,
                StoredSince = report?.StoredSince,
                RawReads = report?.RawReads ?? 0,
                Records = report?.Records ?? 0,
                LostReads = report?.LostReads ?? 0
            };
        }
    }

    /// <summary>A configuração que o edge deveria estar usando; só monta de novo quando algo muda.</summary>
    private EdgeConfig? GetConfig(string readerId)
    {
        PlatformOptions options = _options.Current;
        IReadOnlyList<IgnoreRule> rules = _engine.GetRules();

        if (!options.Readers.TryGetValue(readerId, out ReaderOptions? reader))
        {
            return null;
        }

        lock (_gate)
        {
            Session session = SessionOf(readerId);

            if (session.Config is null || session.ConfigSource != (options, rules))
            {
                session.Config = BuildConfig(readerId, reader, options.Filter.DefaultAction, rules);
                session.ConfigSource = (options, rules);
            }

            return session.Config;
        }
    }

    private bool WantsRetry(string readerId, string revision)
    {
        lock (_gate)
        {
            return SessionOf(readerId).RetryRevision == revision;
        }
    }

    private static EdgeConfig BuildConfig(
        string readerId, ReaderOptions reader, RuleAction defaultAction, IReadOnlyList<IgnoreRule> rules)
    {
        EdgeConfig config = new()
        {
            Revision = string.Empty,
            ReaderId = readerId,
            Reader = reader,
            DefaultAction = defaultAction,

            // Regra só observada, desligada ou de outro leitor não decide nada lá.
            Rules = rules
                .Where(rule => rule is { Enabled: true, Mode: RuleMode.Enforce }
                    && (rule.Match.ReaderIds is not { Count: > 0 } readers
                        || readers.Contains(readerId, StringComparer.OrdinalIgnoreCase)))
                .Select(rule => rule with { Note = null })
                .ToList()
        };

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(PlatformJson.Serialize(config)));
        return config with { Revision = Convert.ToHexStringLower(hash)[..RevisionLength] };
    }

    private Session SessionOf(string readerId)
    {
        if (!_sessions.TryGetValue(readerId, out Session? session))
        {
            session = new Session { LastChangeAt = _startedFrom, LastContactAt = _time.GetUtcNow(), Lost = true };
            _sessions[readerId] = session;
        }

        return session;
    }

    private static DateTimeOffset Earlier(DateTimeOffset left, DateTimeOffset right)
    {
        return left < right ? left : right;
    }

    private sealed record Delivery(string ReaderId, EdgeSync Sync, DateTimeOffset ReceivedAt)
    {
        public TaskCompletionSource<bool> Saved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Session
    {
        private readonly HashSet<string> _known = new(StringComparer.Ordinal);
        private readonly Queue<string> _order = new();

        /// <summary>Sessão do edge, que muda quando ele reinicia.</summary>
        public string? Id { get; set; }

        public EdgeReport? Report { get; set; }
        public DateTimeOffset LastContactAt { get; set; }
        public bool Lost { get; set; }
        public DateTimeOffset? CoveredUntil { get; set; }
        public DateTimeOffset LastChangeAt { get; set; }

        public TimeSpan ClockOffset { get; set; }
        public Queue<TimeSpan> ClockSamples { get; } = new();

        public EdgeConfig? Config { get; set; }

        /// <summary>Configuração em que alguém pediu para insistir.</summary>
        public string? RetryRevision { get; set; }

        public (PlatformOptions Options, IReadOnlyList<IgnoreRule> Rules) ConfigSource { get; set; }

        /// <summary>O edge reenvia quando a confirmação se perde no caminho.</summary>
        public bool Knows(string batchId)
        {
            return _known.Contains(batchId);
        }

        public void Remember(string batchId)
        {
            if (_known.Add(batchId))
            {
                _order.Enqueue(batchId);
            }

            if (_order.Count > RememberedBatches)
            {
                _known.Remove(_order.Dequeue());
            }
        }
    }
}
