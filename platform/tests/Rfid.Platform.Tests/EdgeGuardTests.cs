using System.IO.Compression;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Rfid.Platform.Core;
using Rfid.Platform.Core.Filtering;
using Rfid.Platform.Edge;
using Rfid.Platform.Edge.Guard;
using Rfid.Platform.Edge.Versions;
using Rfid.Platform.Readers;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Tests;

/// <summary>Guardião que só anota o que o programa pediu.</summary>
internal sealed class FakeGuard(Briefing? briefing = null) : IGuardLink
{
    public Briefing Briefing { get; } = briefing ?? new Briefing { Home = "/" };
    public InstallRequest? Installed { get; private set; }
    public bool Confirmed { get; private set; }
    public string? RestartReason { get; private set; }

    public void Pulse()
    {
    }

    public void Confirm()
    {
        Confirmed = true;
    }

    public void Install(InstalledPackage package, bool wasReading)
    {
        Installed = new InstallRequest(package, wasReading);
    }

    public void Restart(string reason)
    {
        RestartReason = reason;
    }

    public void Fail(string reason)
    {
    }
}

internal static class TestPackage
{
    /// <summary>Pacote cujo programa é um script de shell.</summary>
    public static byte[] Create(string version, string script, string? runtime = null)
    {
        runtime ??= EdgePackage.CurrentRuntime;
        using MemoryStream buffer = new();

        using (ZipArchive zip = new(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, EdgePackage.ManifestName, PlatformJson.Serialize(new EdgeManifest(version, runtime)));
            Add(zip, EdgePackage.ProgramName(runtime), $"#!/bin/sh\n{script}\n");
        }

        return buffer.ToArray();
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        using Stream entry = zip.CreateEntry(name).Open();
        entry.Write(Encoding.UTF8.GetBytes(content));
    }
}

public sealed class RecoveryPlanTests : IDisposable
{
    private static readonly InstalledPackage First = new(new string('a', 64), "1.1.0", 1);
    private static readonly InstalledPackage Second = new(new string('b', 64), "1.2.0", 2);

    private readonly string _directory = Directory.CreateTempSubdirectory("rfid-edge-").FullName;
    private readonly RecoveryPlan _plan;
    private VersionStore _versions;

    public RecoveryPlanTests()
    {
        _versions = OpenStore();
        _plan = OpenPlan();
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void EachCrashWaitsLongerAndThenTheReaderIsLeftAlone()
    {
        List<double> delays = [];

        for (int crash = 0; crash < RecoveryPlan.FailuresBeforeSafeMode; crash++)
        {
            Launch launch = _plan.Next();
            Assert.False(launch.SafeMode);
            delays.Add(launch.Delay.TotalSeconds);
            Crash(launch);
        }

        Assert.Equal([0, 1, 2, 4, 8], delays);
        Launch safe = _plan.Next();
        Assert.True(safe.SafeMode);
        Assert.Equal((5, "caiu"), (_plan.Restarts, _plan.RestartReason));

        // O modo seguro acaba sozinho, e o programa tenta de novo com o leitor.
        _plan.Record(safe, new Ending(EndingKind.Asked, "fim do modo seguro"), TimeSpan.FromMinutes(10));
        Assert.Equal((false, TimeSpan.Zero), (_plan.Next().SafeMode, _plan.Next().Delay));
    }

    [Fact]
    public void ACrashNowAndThenIsNotASequence()
    {
        for (int day = 0; day < 20; day++)
        {
            Launch launch = _plan.Next();
            Assert.False(launch.SafeMode);
            _plan.Record(launch, new Ending(EndingKind.Failed, "caiu"), TimeSpan.FromHours(24));
        }

        Assert.Equal(TimeSpan.FromSeconds(1), _plan.Next().Delay);
    }

    [Fact]
    public void WaitingNeverGrowsPastAMinuteNorGivesUp()
    {
        for (int crash = 0; crash < 200; crash++)
        {
            Launch launch = _plan.Next();
            Assert.InRange(launch.Delay, TimeSpan.Zero, RecoveryPlan.MaxDelay);
            Assert.Null(launch.Package);
            Crash(launch);
        }
    }

    [Fact]
    public void AVersionThatCrashesIsThrownAway()
    {
        Install(First);

        for (int launchNumber = 0; launchNumber < RecoveryPlan.MaxTrialLaunches; launchNumber++)
        {
            Launch launch = _plan.Next();
            Assert.Equal((First, true, true), (launch.Package, launch.OnTrial, launch.WasReading));
            Crash(launch);
        }

        Launch after = _plan.Next();
        Assert.Equal((null, false), (after.Package, after.OnTrial));
        Assert.Equal(new RejectedPackage(First.Sha256, First.Attempt, "caiu"), _versions.State.Rejected);
    }

    [Fact]
    public void AVersionThatDoesNotProveItselfInTimeIsThrownAwayAtOnce()
    {
        Install(First);
        _plan.Record(_plan.Next(), new Ending(EndingKind.TrialExpired, "prazo"), TimeSpan.FromMinutes(5));

        Assert.Null(_plan.Next().Package);
        Assert.Equal("prazo", _versions.State.Rejected?.Reason);
    }

    [Fact]
    public void AnApplianceThatKeepsRebootingAlsoReturnsToTheOldVersion()
    {
        Install(First);

        for (int reboot = 0; reboot < RecoveryPlan.MaxTrialLaunches; reboot++)
        {
            _versions = OpenStore();
            Assert.Equal(First, OpenPlan().Next().Package);
        }

        _versions = OpenStore();
        Assert.Null(OpenPlan().Next().Package);
        Assert.NotNull(_versions.State.Rejected);
    }

    [Fact]
    public void AConfirmedVersionThatBreaksLaterFallsBackStepByStep()
    {
        Install(First);
        _plan.Next();
        _plan.Confirm();
        Install(Second);
        _plan.Next();
        _plan.Confirm();
        Assert.Equal((Second, First), (_versions.State.Active, _versions.State.Previous));

        Assert.Equal(First, CrashUntilThePackageChanges(Second));
        Assert.Equal(Second.Sha256, _versions.State.Rejected?.Sha256);
        Assert.Null(CrashUntilThePackageChanges(First));
        Assert.Equal((null, First.Sha256), (_versions.State.Active, _versions.State.Rejected?.Sha256));
    }

    [Fact]
    public void OnlyUsefulVersionsStayOnTheDisk()
    {
        Install(First);
        Directory.CreateDirectory(VersionStore.FolderOf(_directory, First.Sha256));
        Directory.CreateDirectory(VersionStore.FolderOf(_directory, Second.Sha256));
        File.WriteAllText(Path.Combine(_directory, "resto.zip"), "");

        _plan.Next();

        Assert.Equal([VersionStore.FolderOf(_directory, First.Sha256)], Directory.GetDirectories(_directory));
        Assert.Equal(["estado.json"], Directory.GetFiles(_directory).Select(Path.GetFileName));
    }

    [Fact]
    public void AnUnreadableStateMeansTheInstalledProgram()
    {
        Install(First);
        _plan.Next();
        _plan.Confirm();
        File.WriteAllText(Path.Combine(_directory, "estado.json"), "{ lixo");

        _versions = OpenStore();
        Assert.Null(OpenPlan().Next().Package);
    }

    private InstalledPackage? CrashUntilThePackageChanges(InstalledPackage current)
    {
        for (int crash = 0; crash < 50; crash++)
        {
            Launch launch = _plan.Next();

            if (launch.Package != current)
            {
                return launch.Package;
            }

            Crash(launch);
        }

        Assert.Fail("Não voltou de versão.");
        return null;
    }

    private void Install(InstalledPackage package)
    {
        Launch launch = _plan.Next();
        _plan.Install(new InstallRequest(package, WasReading: true));
        _plan.Record(launch, new Ending(EndingKind.Replaced, ""), TimeSpan.FromHours(1));
    }

    private void Crash(Launch launch)
    {
        _plan.Record(launch, new Ending(EndingKind.Failed, "caiu"), TimeSpan.FromSeconds(3));
    }

    private VersionStore OpenStore()
    {
        return new VersionStore(_directory, NullLogger<VersionStore>.Instance);
    }

    private RecoveryPlan OpenPlan()
    {
        return new RecoveryPlan(_versions, NullLogger<RecoveryPlan>.Instance);
    }
}

/// <summary>O guardião com programas de mentira e prazos curtos.</summary>
public sealed class GuardianTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("rfid-edge-").FullName;
    private readonly FakeLauncher _launcher = new();
    private readonly VersionStore _versions;
    private readonly Guardian _guardian;

    public GuardianTests()
    {
        _versions = new VersionStore(_directory, NullLogger<VersionStore>.Instance);
        _guardian = new Guardian(_launcher, new RecoveryPlan(_versions, NullLogger<RecoveryPlan>.Instance), _versions,
            new GuardianLimits(Silence: TimeSpan.FromMilliseconds(400), Trial: TimeSpan.FromMilliseconds(900), Stop: TimeSpan.FromSeconds(1)),
            new TestEnvironment(), NullLogger<Guardian>.Instance);
    }

    public void Dispose()
    {
        _guardian.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task RestartsWhatCrashesAndWhatHangs()
    {
        await _guardian.StartAsync(CancellationToken.None);

        (await _launcher.NextAsync()).Exit(139);
        FakeWorker second = await _launcher.NextAsync();
        Assert.Equal((1, "o programa caiu (sinal 11)"), (second.Briefing.Restarts, second.Briefing.RestartReason));

        // Mudo, mas ainda aberto: é preciso encerrá-lo antes de ligar outro.
        FakeWorker third = await _launcher.NextAsync();
        Assert.True(second.Stopped);
        Assert.Equal((2, "o programa travou"), (third.Briefing.Restarts, third.Briefing.RestartReason));

        third.Say("recomecar o leitor ficou 10 min fora do ar");
        Assert.Equal("o leitor ficou 10 min fora do ar", (await _launcher.NextAsync()).Briefing.RestartReason);
        await _guardian.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task WhoGivesNewsIsLeftAlone()
    {
        await _guardian.StartAsync(CancellationToken.None);
        FakeWorker worker = await _launcher.NextAsync();

        for (int beat = 0; beat < 12; beat++)
        {
            worker.Say("pulso");
            worker.SayRaw("algo que uma biblioteca imprimiu");
            await Task.Delay(100);
        }

        Assert.False(worker.Stopped);
        await _guardian.StopAsync(CancellationToken.None);
        Assert.True(worker.Stopped);
        Assert.Equal(1, _launcher.Count);
    }

    [Fact]
    public async Task ANewVersionIsKeptOnlyIfItConfirms()
    {
        await _guardian.StartAsync(CancellationToken.None);
        InstalledPackage good = new(new string('a', 64), "2.0.0", 1);
        InstalledPackage bad = new(new string('b', 64), "3.0.0", 2);

        (await _launcher.NextAsync()).Say($"instalar {PlatformJson.Serialize(new InstallRequest(good, true))}");
        FakeWorker trial = await _launcher.NextAsync();
        Assert.Equal((good.Sha256, true, true), (trial.Briefing.Package, trial.Briefing.OnTrial, trial.Briefing.WasReading));
        trial.Say("confirmo");
        await Eventually.AssertAsync(() => _versions.State.Active == good, "versão confirmada");

        trial.Say($"instalar {PlatformJson.Serialize(new InstallRequest(bad, true))}");
        FakeWorker silentAboutItself = await _launcher.NextAsync();

        while (!silentAboutItself.Stopped)
        {
            silentAboutItself.Say("pulso");
            await Task.Delay(50);
        }

        FakeWorker back = await _launcher.NextAsync();
        Assert.Equal((good.Sha256, false, bad.Sha256), (back.Briefing.Package, back.Briefing.OnTrial, back.Briefing.Rejected?.Sha256));
        await _guardian.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task ATrialThatEndsAnInstantEarlyIsNotMistakenForAHang()
    {
        InstalledPackage bad = new(new string('b', 64), "3.0.0", 1);
        _versions.BeginTrial(bad, wasReading: true);
        _launcher.TimerFiresEarly = true;

        using Guardian guardian = new(_launcher, new RecoveryPlan(_versions, NullLogger<RecoveryPlan>.Instance), _versions,
            new GuardianLimits(Silence: TimeSpan.FromMinutes(2), Trial: TimeSpan.FromMinutes(1), Stop: TimeSpan.FromSeconds(1)),
            new TestEnvironment(), NullLogger<Guardian>.Instance);
        await guardian.StartAsync(CancellationToken.None);

        Assert.True((await _launcher.NextAsync()).Briefing.OnTrial);
        FakeWorker back = await _launcher.NextAsync();
        Assert.Equal((false, bad.Sha256), (back.Briefing.OnTrial, back.Briefing.Rejected?.Sha256));
        await guardian.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task AProgramThatDoesNotOpenIsTriedAgain()
    {
        _launcher.Refuse = true;
        await _guardian.StartAsync(CancellationToken.None);
        await Eventually.AssertAsync(() => _launcher.Refusals > 0, "primeira tentativa");
        _launcher.Refuse = false;

        Assert.StartsWith("o programa não abriu", (await _launcher.NextAsync()).Briefing.RestartReason);
        await _guardian.StopAsync(CancellationToken.None);
    }

    private sealed class FakeLauncher : IWorkerLauncher
    {
        private readonly Channel<FakeWorker> _started = Channel.CreateUnbounded<FakeWorker>();

        public volatile bool Refuse;
        public volatile bool TimerFiresEarly;
        public int Refusals;
        public int Count;

        public IWorker Start(Launch launch, Briefing briefing)
        {
            if (Refuse)
            {
                Interlocked.Increment(ref Refusals);
                throw new IOException("arquivo faltando");
            }

            Interlocked.Increment(ref Count);
            FakeWorker worker = new(briefing, TimerFiresEarly && briefing.OnTrial);
            _started.Writer.TryWrite(worker);
            return worker;
        }

        public Task<FakeWorker> NextAsync()
        {
            return _started.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15));
        }
    }

    private sealed class FakeWorker(Briefing briefing, bool timerFiresEarly) : IWorker
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
        private int _code;

        public Briefing Briefing => briefing;
        public bool Stopped { get; private set; }

        public void Say(string message)
        {
            SayRaw($"@edge {message}");
        }

        public void SayRaw(string line)
        {
            _lines.Writer.TryWrite(line);
        }

        public void Exit(int code)
        {
            _code = code;
            _lines.Writer.TryComplete();
        }

        public async ValueTask<string?> ReadAsync(CancellationToken cancellationToken)
        {
            if (timerFiresEarly)
            {
                throw new OperationCanceledException();
            }

            return await _lines.Reader.WaitToReadAsync(cancellationToken) && _lines.Reader.TryRead(out string? line) ? line : null;
        }

        public Task<int> StopAsync(TimeSpan limit)
        {
            Stopped = true;
            _lines.Writer.TryComplete();
            return Task.FromResult(_code);
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>Configuração à distância que não pode deixar o leitor mudo.</summary>
public sealed class ConfigManagerTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("rfid-edge-").FullName;
    private readonly ManualTime _time = new();
    private readonly SessionClock _clock;
    private readonly ReaderRunner _reader;
    private readonly LocalFilter _filter = new();
    private readonly ReadTimeline _timeline;
    private readonly Outbox _outbox;

    public ConfigManagerTests()
    {
        _clock = new SessionClock(_time);
        _outbox = new Outbox(Path.Combine(_directory, "leituras"), NullLogger<Outbox>.Instance);
        _timeline = new ReadTimeline(_clock, _outbox.Add);
        _reader = new ReaderRunner(_timeline, _filter, _clock, NullLoggerFactory.Instance);
    }

    public void Dispose()
    {
        _reader.StopAsync("fim").Wait();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task WhenTheReaderDoesNotComeBackThePreviousConfigurationDoes()
    {
        ConfigManager manager = await StartReadingAsync();

        Assert.True(manager.Receive(Unreachable("b"), retry: false));
        Assert.Equal(("b", true), (manager.Status.Revision, manager.Status.OnTrial));
        _time.Advance(ConfigManager.TrialLimit.TotalSeconds - 1);
        Assert.False(manager.Check());
        _time.Advance(1);
        Assert.True(manager.Check());

        ConfigStatus status = manager.Status;
        Assert.Equal(("a", false, "b"), (status.Revision, status.OnTrial, status.Rejected));
        Assert.StartsWith("o leitor não", status.Error);
        await Eventually.AssertAsync(() => _reader.IsOnline, "lendo de novo com a anterior");

        // Não insiste sozinho, nem depois de reiniciar; só quando alguém pede.
        Assert.False(manager.Receive(Unreachable("b"), retry: false));
        ConfigManager restarted = Open();
        restarted.Start();
        Assert.Equal(("a", "b", status.Error), (restarted.Status.Revision, restarted.Status.Rejected, restarted.Status.Error));
        Assert.True(manager.Receive(Unreachable("b"), retry: true));
        Assert.True(manager.Status.OnTrial);
    }

    [Fact]
    public async Task WhenTheReaderComesBackTheNewOneStays()
    {
        ConfigManager manager = await StartReadingAsync();
        manager.Receive(Simulated("b", tags: 9), retry: false);
        await Eventually.AssertAsync(() => _reader.IsOnline, "lendo com a nova");

        Assert.False(manager.Check());
        Assert.Equal("a", LoadSaved()!.Revision);
        _time.Advance(ConfigManager.StableAfter.TotalSeconds);
        Assert.True(manager.Check());

        Assert.Equal(new ConfigStatus("b", false, null, null), manager.Status);
        Assert.Equal("b", LoadSaved()!.Revision);
    }

    [Fact]
    public async Task WhatDoesNotTouchTheReaderNeedsNoTrial()
    {
        ConfigManager manager = await StartReadingAsync();
        EdgeConfig rules = Simulated("b") with { DefaultAction = RuleAction.Ignore };
        manager.Receive(rules, retry: false);
        Assert.False(manager.Status.OnTrial);

        // Mas se já havia uma em teste, mexer só no filtro não encerra o teste dela.
        manager.Receive(Unreachable("c"), retry: false);
        manager.Receive(Unreachable("d") with { DefaultAction = RuleAction.Ignore }, retry: false);
        Assert.True(manager.Status.OnTrial);
        _time.Advance(ConfigManager.TrialLimit.TotalSeconds);
        manager.Check();
        Assert.Equal(("b", "d"), (manager.Status.Revision, manager.Status.Rejected));
    }

    [Fact]
    public async Task ACrashDuringTheTrialAlsoRejects()
    {
        ConfigManager manager = await StartReadingAsync();
        manager.Receive(Unreachable("b"), retry: false);

        ConfigManager restarted = Open();
        restarted.Start();

        Assert.Equal(("a", false, "b", "o edge parou enquanto a testava"),
            (restarted.Status.Revision, restarted.Status.OnTrial, restarted.Status.Rejected, restarted.Status.Error));
    }

    [Fact]
    public void WithoutAReaderAnsweringThereIsNothingToLose()
    {
        ConfigManager manager = Open();
        manager.Receive(Unreachable("a"), retry: false);
        manager.Receive(Unreachable("b"), retry: false);

        Assert.Equal(new ConfigStatus("b", false, null, null), manager.Status);
    }

    [Fact]
    public void AConfigurationThatDoesNotFitOnTheDiskIsUsedReportedAndSavedLater()
    {
        // Uma pasta com o nome do arquivo impede a gravação, como um disco cheio.
        string blocked = Path.Combine(_directory, "config.json");
        Directory.CreateDirectory(blocked);
        ConfigManager manager = Open();

        manager.Receive(Simulated("a"), retry: false);
        Assert.Equal("a", manager.Status.Revision);
        Assert.True(_reader.IsRunning);
        Assert.NotNull(manager.StorageError);

        Directory.Delete(blocked);
        manager.Check();
        Assert.NotNull(manager.StorageError);
        _time.Advance(ConfigManager.SaveRetry.TotalSeconds);
        manager.Check();
        Assert.Null(manager.StorageError);
        Assert.Equal("a", LoadSaved()!.Revision);
    }

    [Fact]
    public void InSafeModeTheReaderIsNotTouched()
    {
        ConfigManager manager = Open(safeMode: true);
        Assert.True(manager.Receive(Simulated("a"), retry: false));

        Assert.False(_reader.IsRunning);
        Assert.Equal("a", LoadSaved()!.Revision);
    }

    private async Task<ConfigManager> StartReadingAsync()
    {
        ConfigManager manager = Open();
        Assert.False(manager.Start());
        manager.Receive(Simulated("a"), retry: false);
        await Eventually.AssertAsync(() => _reader.IsOnline, "lendo");
        return manager;
    }

    private ConfigManager Open(bool safeMode = false)
    {
        return new ConfigManager(OpenFile(), _filter, _timeline, _outbox, _reader, _clock, NullLogger<ConfigManager>.Instance, safeMode);
    }

    private ConfigFile OpenFile()
    {
        return new ConfigFile(_directory, NullLogger<ConfigFile>.Instance);
    }

    private EdgeConfig? LoadSaved()
    {
        return OpenFile().Load();
    }

    private static EdgeConfig Simulated(string revision, int tags = 1)
    {
        return Config(revision, new ReaderOptions { Type = ReaderSourceType.Simulator, Simulator = { StaticTags = tags } });
    }

    /// <summary>Porta fechada na própria máquina: falha rápido, como um leitor que não aceita.</summary>
    private static EdgeConfig Unreachable(string revision)
    {
        return Config(revision, new ReaderOptions { Hostname = "127.0.0.1" });
    }

    private static EdgeConfig Config(string revision, ReaderOptions reader)
    {
        return new EdgeConfig
        {
            Revision = revision, ReaderId = "portal", Reader = reader, DefaultAction = RuleAction.Allow, Rules = []
        };
    }
}

public sealed class UpdaterTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("rfid-edge-").FullName;
    private readonly FakeCentral _central = new();
    private readonly FakeGuard _guard = new();

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("echo 'GLIBC_2.34 not found' >&2; exit 1", null, "GLIBC_2.34 not found")]
    [InlineData("exit 0", "linux-outro", "linux-outro")]
    public async Task AVersionThatDoesNotFitNeverReachesTheReader(string script, string? runtime, string reason)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Updater updater = Open();
        updater.Follow(_central.Offer(TestPackage.Create("2.0.0", script, runtime)));
        await Eventually.AssertAsync(() => updater.Rejected is not null, "versão recusada");

        Assert.Contains(reason, updater.Rejected!.Reason);
        Assert.Null(_guard.Installed);
        Assert.Empty(Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ADamagedDownloadIsRepeatedAndNotOpened()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        EdgeUpdateOffer offer = _central.Offer(TestPackage.Create("2.0.0", "exit 0"));
        _central.DamageNext = 2;
        Open().Follow(offer);

        await Eventually.AssertAsync(() => _guard.Installed is not null, "terceiro download inteiro");
        Assert.Equal(3, _central.Downloads);
    }

    [Fact]
    public async Task TheSameAttemptIsNotRepeatedButANewOneIs()
    {
        EdgeUpdateOffer offer = _central.Offer(TestPackage.Create("2.0.0", "exit 0"));
        FakeGuard guard = new(new Briefing { Home = "/", Rejected = new RejectedPackage(offer.Sha256, offer.Attempt, "não leu") });
        Updater updater = Open(guard);

        updater.Follow(offer);
        await Task.Delay(100);
        Assert.Equal(0, _central.Downloads);

        updater.Follow(offer with { Attempt = offer.Attempt + 1 });
        await Eventually.AssertAsync(() => _central.Downloads == 1, "nova tentativa");
    }

    [Fact]
    public async Task ARequestThatBringsTheProgramDownIsNotRepeatedForever()
    {
        EdgeUpdateOffer offer = _central.Offer(TestPackage.Create("2.0.0", "exit 0"));
        _central.Hang = true;

        // O programa morre no meio, sem tempo de arrumar nada, e o guardião liga outro.
        foreach (int start in Enumerable.Range(1, 2))
        {
            Updater dying = Open();
            Assert.Null(dying.Rejected);
            dying.Follow(offer);
            await Eventually.AssertAsync(() => _central.Downloads == start, "download em curso");
        }

        Updater third = Open();
        Assert.Equal((offer.Sha256, offer.Attempt), (third.Rejected!.Sha256, third.Rejected.Attempt));
        third.Follow(offer);
        await Task.Delay(100);
        Assert.Equal(2, _central.Downloads);

        // Só um pedido novo recomeça a conta.
        third.Follow(offer with { Attempt = offer.Attempt + 1 });
        await Eventually.AssertAsync(() => _central.Downloads == 3, "pedido novo");
        third.Stop();
        Assert.Null(Open().Rejected);
    }

    [Theory]
    [InlineData("https://central.exemplo", true, false, true)]
    [InlineData("http://localhost:5080", true, false, true)]
    [InlineData("http://10.0.0.5:5080", true, false, false)]
    [InlineData("http://10.0.0.5:5080", true, true, true)]
    [InlineData("https://central.exemplo", false, true, false)]
    public void OverPlainHttpAProgramIsOnlyAcceptedOnPurpose(string central, bool allowed, bool overHttp, bool accepts)
    {
        EdgeOptions options = new() { CentralUrl = central, AllowUpdates = allowed, AllowUpdatesOverHttp = overHttp };
        Assert.Equal(accepts, options.FindUpdateBarrier() is null);
    }

    [Fact]
    public void ABarrierIsToldToTheCentral()
    {
        Updater updater = Open(barrier: "sem HTTPS");
        updater.Follow(_central.Offer(TestPackage.Create("2.0.0", "exit 0")));

        Assert.Equal("sem HTTPS", updater.Rejected?.Reason);
        Assert.Equal(0, _central.Downloads);
    }

    private Updater Open(FakeGuard? guard = null, string? barrier = null)
    {
        return new Updater(_central, guard ?? _guard, _directory, barrier, () => true, () => true, NullLogger<Updater>.Instance)
        {
            RetryDelay = TimeSpan.FromMilliseconds(20)
        };
    }

    private sealed class FakeCentral : ICentral
    {
        private byte[] _package = [];

        public int Downloads { get; private set; }
        public int DamageNext { get; set; }
        public bool Hang { get; set; }

        public EdgeUpdateOffer Offer(byte[] package)
        {
            _package = package;
            return new EdgeUpdateOffer
            {
                Version = "2.0.0",
                Sha256 = EdgePackage.HashAsync(new MemoryStream(package), CancellationToken.None).Result,
                Bytes = package.Length,
                UnpackedBytes = package.Length,
                Attempt = 7
            };
        }

        public async Task DownloadAsync(string sha256, Stream destination, CancellationToken cancellationToken)
        {
            Downloads++;

            if (Hang)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            await destination.WriteAsync(DamageNext-- > 0 ? _package[..^1] : _package, cancellationToken);
        }

        public Task<SyncResult> SendAsync(EdgeSync sync, CancellationToken cancellationToken)
        {
            throw new NotSupportedException();
        }
    }
}

/// <summary>
/// Versões diferentes conversam: central com edge, guardião com programa, programa novo com arquivos do
/// antigo. Estes textos são os da primeira versão. Se um teste daqui falhar, a mudança quebraria leitores
/// que já estão em campo.
/// </summary>
public sealed class DataLockTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"rfid-edge-{Guid.NewGuid():N}");

    public void Dispose()
    {
        TemporaryFolder.Delete(_directory);
    }

    [Fact]
    public void TwoEdgesCannotShareAFolder()
    {
        using (Take(TimeSpan.Zero))
        {
            InvalidOperationException refusal = Assert.Throws<InvalidOperationException>(() => Take(TimeSpan.Zero));
            Assert.Contains("já usa a pasta", refusal.Message);
        }

        // Quem saiu libera a pasta.
        using IDisposable? next = Take(TimeSpan.Zero);
        Assert.NotNull(next);
    }

    [Fact]
    public async Task WhoIsStillLeavingIsWaitedFor()
    {
        IDisposable? leaving = Take(TimeSpan.Zero);
        Task<IDisposable?> next = Task.Run(() => Take(TimeSpan.FromSeconds(20)));

        await Task.Delay(100);
        Assert.False(next.IsCompleted);

        leaving?.Dispose();
        using IDisposable? taken = await next.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.NotNull(taken);
    }

    [Fact]
    public void ABrokenDiskDoesNotStopTheReader()
    {
        // Um arquivo no lugar da pasta: não há como criar nada ali dentro.
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "dados"), string.Empty);

        Assert.Null(DataLock.Take(Path.Combine(_directory, "dados"), "edge.lock", TimeSpan.Zero, NullLogger.Instance));
    }

    private IDisposable? Take(TimeSpan patience)
    {
        return DataLock.Take(_directory, "edge.lock", patience, NullLogger.Instance);
    }
}

public sealed class CompatibilityTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("rfid-edge-").FullName;

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void TheStoredFilesOfTheFirstVersionStillOpen()
    {
        File.WriteAllText(Path.Combine(_directory, "config.json"),
            """
            {"revision":"abc","readerId":"portal","reader":{"type":"octane","connection":"edge","hostname":"","antennas":[1,2],
            "txPowerDbm":27.5,"antennaPowerDbm":{"2":20},"searchMode":"DualTarget","session":1,"fastId":true,
            "edge":{"windowSeconds":1,"ignoredWindowSeconds":30,"bufferMegabytes":64}},"defaultAction":"allow","rules":[]}
            """);
        File.WriteAllText(Path.Combine(_directory, "config-em-teste.json"), """{"revision":"def"}""");
        File.WriteAllText(Path.Combine(_directory, "estado.json"),
            $$$"""
            {"active":{"sha256":"{{{new string('a', 64)}}}","version":"1.1.0","attempt":5},
            "trial":{"package":{"sha256":"{{{new string('b', 64)}}}","version":"1.2.0","attempt":6},"wasReading":true,"launches":1},
            "rejected":{"sha256":"{{{new string('c', 64)}}}","attempt":4,"reason":"caiu"} }
            """);

        ConfigFile file = new(_directory, NullLogger<ConfigFile>.Instance);
        EdgeConfig config = file.Load()!;
        Assert.Equal(("abc", 27.5, 20.0), (config.Revision, config.Reader.TxPowerDbm, config.Reader.AntennaPowerDbm["2"]));
        Assert.Equal(new ConfigNote("def"), file.LoadNote());

        VersionState state = new VersionStore(_directory, NullLogger<VersionStore>.Instance).State;
        Assert.Equal(("1.1.0", "1.2.0", 1, "caiu"),
            (state.Active!.Version, state.Trial!.Package.Version, state.Trial.Launches, state.Rejected!.Reason));
    }

    [Fact]
    public void ReadsStoredByTheFirstVersionStillOpen()
    {
        const string batches =
            """
            [{"id":"x","session":"s","from":"2026-03-11T12:00:00+00:00","until":"2026-03-11T12:00:01+00:00","online":true,
            "reads":[{"epc":"AA01","antenna":1,"rssi":-55.5,"at":600,"count":12}]}]
            """;

        using (FileStream file = File.Create(Path.Combine(_directory, "0000000001_1773230400000_12.json.gz")))
        using (GZipStream gzip = new(file, CompressionLevel.Fastest))
        {
            gzip.Write(Encoding.UTF8.GetBytes(batches));
        }

        EdgeRead read = Assert.Single(Assert.Single(new Outbox(_directory, NullLogger<Outbox>.Instance).Peek()!.Batches).Reads);
        Assert.Equal(("AA01", -55.5, 600L, 12), (read.Epc, read.Rssi, read.At, read.Count));
    }

    [Fact]
    public void AGuardianAndAProgramOfOtherVersionsUnderstandEachOther()
    {
        Briefing briefing = PlatformJson.Deserialize<Briefing>("""{"home":"/opt/rfid-edge","campoNovo":1}""");
        Assert.Equal(("/opt/rfid-edge", null, false, false), (briefing.Home, briefing.Package, briefing.OnTrial, briefing.SafeMode));
        Assert.Equal(("RFID_EDGE_BRIEFING", "RFID_EDGE_CHECK"), (Briefing.Variable, SelfCheck.Variable));
        Assert.Equal(["@edge ", "pulso", "confirmo", "instalar", "recomecar", "falhei"],
            [GuardMessages.Prefix, GuardMessages.Pulse, GuardMessages.Confirm, GuardMessages.Install, GuardMessages.Restart, GuardMessages.Fail]);
        InstallRequest request = PlatformJson.Deserialize<InstallRequest>(
            """{"package":{"sha256":"aa","version":"1.1.0","attempt":5},"wasReading":true}""");
        Assert.Equal((new InstalledPackage("aa", "1.1.0", 5), true), (request.Package, request.WasReading));
    }

    [Fact]
    public async Task ANewerCentralCannotBlockTheEdge()
    {
        using CentralClient client = new(
            Microsoft.Extensions.Options.Options.Create(new EdgeOptions { CentralUrl = "http://localhost", Key = "rfe_x" }),
            new FixedAnswer(
                """
                {"now":"2026-03-11T12:00:00+00:00","config":{"revision":"z","readerId":"p","reader":{"type":"tecnologiaNova"},
                "defaultAction":"allow","rules":[]},"update":{"version":"9.0.0","sha256":"aa","bytes":1,"unpackedBytes":1,"attempt":3}}
                """));

        SyncResult result = await client.SendAsync(new EdgeSync { Edge = SampleReport() }, CancellationToken.None);

        // As leituras contam como entregues, e a atualização que resolveria o problema chega.
        Assert.Equal((SyncOutcome.Accepted, null, "9.0.0"), (result.Outcome, result.Reply!.Config, result.Reply.Update!.Version));
        Assert.Contains("atualize o edge", result.Reply.ConfigError);
    }

    private static EdgeReport SampleReport()
    {
        return new EdgeReport
        {
            Session = "s", SentAt = SampleEvents.Start, Clock = SampleEvents.Start, StartedAt = SampleEvents.Start, Version = "1", Runtime = "x"
        };
    }

    private sealed class FixedAnswer(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
