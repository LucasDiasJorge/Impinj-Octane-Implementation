using Microsoft.Extensions.Logging;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Edge;

/// <summary>
/// Aplica o que a central manda sem arriscar o que já funciona. Se o leitor lia e a mudança mexe com
/// ele, a configuração nova fica em teste: ou o leitor volta a ler com ela, ou o edge volta à anterior.
/// </summary>
internal sealed class ConfigManager
{
    /// <summary>Lendo por este tempo sem cair, a configuração serve.</summary>
    public static readonly TimeSpan StableAfter = TimeSpan.FromSeconds(10);

    /// <summary>Dá para umas cinco tentativas de conexão. O leitor demora a soltar a conexão anterior.</summary>
    public static readonly TimeSpan TrialLimit = TimeSpan.FromSeconds(60);

    /// <summary>Com o disco sem gravar, de quanto em quanto tempo tentar de novo.</summary>
    public static readonly TimeSpan SaveRetry = TimeSpan.FromMinutes(1);

    private readonly ConfigFile _file;
    private readonly LocalFilter _filter;
    private readonly ReadTimeline _timeline;
    private readonly Outbox _outbox;
    private readonly ReaderRunner _reader;
    private readonly SessionClock _clock;
    private readonly ILogger<ConfigManager> _logger;
    private readonly bool _safeMode;
    private readonly Lock _gate = new();
    private EdgeConfig? _good;
    private EdgeConfig? _trial;
    private long _trialSince;
    private long _savedAt;
    private ConfigNote? _rejected;
    private bool _released;

    public ConfigManager(
        ConfigFile file, LocalFilter filter, ReadTimeline timeline, Outbox outbox, ReaderRunner reader, SessionClock clock,
        ILogger<ConfigManager> logger, bool safeMode)
    {
        _file = file;
        _filter = filter;
        _timeline = timeline;
        _outbox = outbox;
        _reader = reader;
        _clock = clock;
        _logger = logger;
        _safeMode = safeMode;
    }

    public ConfigStatus Status
    {
        get
        {
            lock (_gate)
            {
                return new ConfigStatus(
                    _released ? null : (_trial ?? _good)?.Revision, _trial is not null, _rejected?.Revision, _rejected?.Rejection);
            }
        }
    }

    /// <summary>Por que a configuração em uso se perderia em uma queda de energia; nulo se está guardada.</summary>
    public string? StorageError => _file.Error;

    public TimeSpan Window { get; private set; } = TimeSpan.FromSeconds(1);

    /// <summary>Retoma o que estava no disco.</summary>
    /// <returns>Se havia uma configuração guardada.</returns>
    public bool Start()
    {
        lock (_gate)
        {
            _good = _file.Load();

            // Igual à boa: faltou só apagar a anotação antes de desligar.
            if (_file.LoadNote() is { } note && note.Revision != _good?.Revision)
            {
                _rejected = note.Rejection is null ? note with { Rejection = "o edge parou enquanto a testava" } : note;
                _file.SaveNote(_rejected);
            }

            if (_good is null)
            {
                return false;
            }

            if (!_safeMode && Activate(_good, out _) is { } problem)
            {
                _logger.LogError("A configuração guardada não pôde ser aplicada: {Problem}. Esperando outra da central.", problem);
                _rejected = new ConfigNote(_good.Revision, problem);
                _good = null;
            }

            return true;
        }
    }

    /// <param name="retry">Alguém pediu para insistir em uma configuração que não tinha servido.</param>
    /// <returns>Se a situação mudou e vale contar à central.</returns>
    public bool Receive(EdgeConfig config, bool retry)
    {
        lock (_gate)
        {
            if (config.Revision == _rejected?.Revision && !retry || config.Revision == _trial?.Revision)
            {
                return false;
            }

            _released = false;

            if (_safeMode)
            {
                Accept(config);
                return true;
            }

            bool wasReading = _trial is not null || _reader.IsOnline;

            if (Activate(config, out bool restarted) is { } problem)
            {
                Reject(config, problem);
                return true;
            }

            if (_good is null || !wasReading || (!restarted && _trial is null))
            {
                Accept(config);
                return true;
            }

            _trialSince = restarted ? _clock.GetTimestamp() : _trialSince;
            _trial = config;
            _rejected = null;
            _file.SaveNote(new ConfigNote(config.Revision));
            _logger.LogInformation("Configuração {Revision} em teste: vale se o leitor voltar a ler.", config.Revision);
            return true;
        }
    }

    /// <summary>A central não conhece mais este leitor como remoto: na volta, a configuração vem de novo.</summary>
    public void Release()
    {
        lock (_gate)
        {
            if (_trial is not null)
            {
                _trial = null;
                _file.ClearNote();
            }

            _released = true;
        }
    }

    /// <summary>Chamado a cada janela: decide a configuração em teste.</summary>
    /// <returns>Se ela foi decidida agora.</returns>
    public bool Check()
    {
        lock (_gate)
        {
            if (_trial is not { } trial)
            {
                if (_file.Error is not null && _good is not null && _clock.GetElapsedTime(_savedAt) >= SaveRetry)
                {
                    Save(_good);
                }

                return false;
            }

            if (_reader.IsOnline && _reader.InThisCondition >= StableAfter)
            {
                Accept(trial);
                return true;
            }

            if (_clock.GetElapsedTime(_trialSince) < TrialLimit)
            {
                return false;
            }

            Reject(trial, _reader.LastError is { } error ? $"o leitor não voltou a ler: {error}" : "o leitor não ficou conectado");
            return true;
        }
    }

    private void Accept(EdgeConfig config)
    {
        _good = config;
        _trial = null;
        _rejected = null;
        Save(config);
        _file.ClearNote();
        _logger.LogInformation("Configuração {Revision} em uso: leitor {Reader}, antenas {Antennas}, {Rules} regras.",
            config.Revision, config.ReaderId, string.Join(", ", config.Reader.EnabledAntennas), config.Rules.Count);
    }

    private void Save(EdgeConfig config)
    {
        _savedAt = _clock.GetTimestamp();
        _file.Save(config);
    }

    private void Reject(EdgeConfig config, string reason)
    {
        _trial = null;
        _rejected = new ConfigNote(config.Revision, reason);
        _file.SaveNote(_rejected);
        _logger.LogError("Configuração {Revision} descartada: {Reason}. Voltando à anterior.", config.Revision, reason);

        if (_good is not null && Activate(_good, out _) is { } problem)
        {
            _logger.LogError("Nem a anterior pôde ser aplicada: {Problem}.", problem);
        }
    }

    /// <returns>O que impediu; nulo se deu certo.</returns>
    private string? Activate(EdgeConfig config, out bool restarted)
    {
        restarted = false;

        try
        {
            _filter.Load(config.DefaultAction, config.Rules);
            Window = TimeSpan.FromSeconds(Math.Clamp(config.Reader.Edge.WindowSeconds, 0.1, 10));
            _timeline.IgnoredWindow = TimeSpan.FromSeconds(config.Reader.Edge.IgnoredWindowSeconds);
            _outbox.MaxBytes = (long)config.Reader.Edge.BufferMegabytes << 20;
            restarted = _reader.Apply(config.ReaderId, config.Reader);
            return null;
        }
        catch (Exception exception)
        {
            // Pode vir de uma central mais nova, com algo que este edge não conhece.
            _logger.LogError(exception, "Configuração {Revision} não pôde ser aplicada.", config.Revision);
            return exception.Message;
        }
    }
}

/// <param name="Revision">Em uso, mesmo que em teste.</param>
internal sealed record ConfigStatus(string? Revision, bool OnTrial, string? Rejected, string? Error);
