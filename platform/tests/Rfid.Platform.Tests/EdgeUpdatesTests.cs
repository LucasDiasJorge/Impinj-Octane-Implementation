using Microsoft.Extensions.Logging.Abstractions;
using Rfid.Platform.Host.Edges;
using Rfid.Platform.Readers.Edge;

namespace Rfid.Platform.Tests;

/// <summary>Uma versão nova chega a um leitor de cada vez.</summary>
public sealed class EdgeUpdatesTests : IDisposable
{
    private const string Runtime = "linux-arm64";

    private readonly TemporaryStore _store = new();
    private readonly ManualTime _time = new();
    private readonly EdgeReleases _releases;
    private readonly string _sha256;
    private EdgeUpdates _updates;

    public EdgeUpdatesTests()
    {
        _releases = new EdgeReleases(_store.Database, _time);
        _sha256 = AddAsync("2.0.0").Result.Sha256;
        _updates = Open();
    }

    public void Dispose()
    {
        _store.Dispose();
    }

    [Fact]
    public void TheNextReaderWaitsForThePreviousToConfirm()
    {
        _updates.Request("2.0.0", ["a", "b"]);

        Assert.NotNull(Follow("a"));
        Assert.Null(Follow("b"));
        Assert.Equal((EdgeUpdateState.Queued, "a"), (_updates.Find("b")!.State, _updates.Find("b")!.WaitingFor));

        Follow("a", running: _sha256, onTrial: true);
        Assert.Equal(EdgeUpdateState.Testing, _updates.Find("a")!.State);
        Assert.Null(Follow("b"));

        Follow("a", running: _sha256);
        Assert.Equal(EdgeUpdateState.Done, _updates.Find("a")!.State);
        Assert.NotNull(Follow("b"));
    }

    [Fact]
    public void AFailureHoldsTheOthersUntilSomeoneDecides()
    {
        _updates.Request("2.0.0", ["a", "b"]);
        EdgeUpdateOffer offer = Follow("a")!;

        Assert.Null(Follow("a", rejected: new RejectedPackage(_sha256, offer.Attempt, "não leu")));
        Assert.Equal((EdgeUpdateState.Failed, "não leu"), (_updates.Find("a")!.State, _updates.Find("a")!.Error));
        Assert.Null(Follow("b"));

        // A central reinicia e continua sabendo.
        _updates = Open();
        Assert.Null(Follow("b"));
        Assert.Equal("a", _updates.Find("b")!.WaitingFor);

        // Quem pede de novo já sabe da falha: a fila anda sem mexer no leitor em que não serviu.
        _time.Advance(1);
        _updates.Request("2.0.0", ["b"]);
        Assert.NotNull(Follow("b"));
        Assert.Equal(EdgeUpdateState.Failed, _updates.Find("a")!.State);
        Follow("b", running: _sha256);

        // Insistir gera outra tentativa, que o edge não confunde com a recusada, nem depois de cancelar.
        _updates.Cancel("a");
        _time.Advance(1);
        _updates.Request("2.0.0", ["a"]);
        EdgeUpdateOffer again = Follow("a", rejected: new RejectedPackage(_sha256, offer.Attempt, "não leu"))!;
        Assert.True(again.Attempt > offer.Attempt);
    }

    [Fact]
    public void WhatSomeoneInstalledByHandIsNotUndone()
    {
        _updates.Request("2.0.0", ["a"]);
        Follow("a");
        Follow("a", running: _sha256);

        Assert.Null(Follow("a", running: null));
        Assert.Null(_updates.Find("a"));
    }

    [Fact]
    public void AnOldEdgeOrAnotherProcessorIsExplained()
    {
        _updates.Request("2.0.0", ["a", "b"]);

        Assert.Null(_updates.Follow("a", null));
        Assert.Contains("à mão", _updates.Find("a")!.Error);
        _updates.Cancel("a");
        Assert.Null(_updates.Follow("b", new EdgePackageReport { Runtime = "linux-arm" }));
        Assert.Contains("linux-arm", _updates.Find("b")!.Error);
    }

    [Fact]
    public async Task AVersionNumberNeverChangesItsContent()
    {
        Assert.Equal(_sha256, (await AddAsync("2.0.0")).Sha256);
        await Assert.ThrowsAsync<InvalidDataException>(() => AddAsync("2.0.0", "exit 1"));
        await Assert.ThrowsAsync<InvalidDataException>(() => AddAsync("../fora"));
        Assert.Single(_releases.List());

        Assert.True(_releases.Remove("2.0.0", Runtime));
        Assert.Null(_releases.FindFile(_sha256));
    }

    private EdgeUpdateOffer? Follow(string readerId, string? running = null, bool onTrial = false, RejectedPackage? rejected = null)
    {
        return _updates.Follow(readerId, new EdgePackageReport { Runtime = Runtime, Sha256 = running, OnTrial = onTrial, Rejected = rejected });
    }

    /// <summary>O zip grava a hora de cada arquivo, então o mesmo conteúdo precisa ser o mesmo objeto.</summary>
    private readonly Dictionary<(string, string), byte[]> _packages = [];

    private Task<EdgeRelease> AddAsync(string version, string script = "exit 0")
    {
        if (!_packages.TryGetValue((version, script), out byte[]? package))
        {
            _packages[(version, script)] = package = TestPackage.Create(version, script, Runtime);
        }

        return _releases.AddAsync(new MemoryStream(package), CancellationToken.None);
    }

    private EdgeUpdates Open()
    {
        return new EdgeUpdates(_store.Database, _releases, _time, NullLogger<EdgeUpdates>.Instance);
    }
}
