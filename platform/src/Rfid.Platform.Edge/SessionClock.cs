namespace Rfid.Platform.Edge;

/// <summary>
/// Relógio que não salta. Um leitor pode ligar com a hora errada e acertá-la minutos depois; se as
/// leituras usassem a hora do sistema, parte ficaria antes e parte depois do acerto. Aqui a hora
/// parte da que o sistema tinha e só anda, e a central mede e corrige a diferença de uma vez.
/// </summary>
internal sealed class SessionClock : TimeProvider
{
    private readonly TimeProvider _system;
    private readonly long _started;

    public SessionClock(TimeProvider system)
    {
        _system = system;
        _started = system.GetTimestamp();
        StartedAt = system.GetUtcNow();
    }

    public string Session { get; } = Guid.CreateVersion7().ToString("N");
    public DateTimeOffset StartedAt { get; }

    /// <summary>A hora do sistema operacional, com os acertos dela.</summary>
    public DateTimeOffset SystemNow => _system.GetUtcNow();

    public override long TimestampFrequency => _system.TimestampFrequency;

    public override DateTimeOffset GetUtcNow()
    {
        return StartedAt + _system.GetElapsedTime(_started);
    }

    public override long GetTimestamp()
    {
        return _system.GetTimestamp();
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        return _system.CreateTimer(callback, state, dueTime, period);
    }
}
