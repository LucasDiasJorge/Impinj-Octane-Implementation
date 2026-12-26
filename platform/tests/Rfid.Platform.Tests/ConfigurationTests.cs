using Microsoft.Extensions.Options;
using Rfid.Platform.Core.Presence;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Readers;

namespace Rfid.Platform.Tests;

public sealed class ConfigurationTests
{
    [Fact]
    public void DefaultsAreValid()
    {
        Assert.True(Validate(_ => { }).Succeeded);
    }

    [Fact]
    public void ExplainsEachMistake()
    {
        AssertFails("Hostname", options => options.Readers["portal"] = new ReaderOptions());
        AssertFails("SearchMode", options => options.Readers["portal"] = new ReaderOptions { Hostname = "10.0.0.1", SearchMode = "Turbo" });
        AssertFails("AntennaPowerDbm:9", options => options.Readers["portal"] = new ReaderOptions
        {
            Hostname = "10.0.0.1",
            AntennaPowerDbm = { ["9"] = 20 }
        });
        AssertFails("Delivery:Url", options => options.Delivery.Url = "api.exemplo/leituras");
        AssertFails("tag.sumiu", options =>
        {
            options.Delivery.Url = "https://api.exemplo";
            options.Delivery.EventTypes = ["tag.sumiu"];
        });
        AssertFails("portal", options => options.Zones["doca"] = new ZoneOptions { Sources = ["portal"] });
    }

    private static void AssertFails(string expected, Action<PlatformOptions> configure)
    {
        ValidateOptionsResult result = Validate(configure);

        Assert.True(result.Failed);
        Assert.Contains(expected, result.FailureMessage);
    }

    private static ValidateOptionsResult Validate(Action<PlatformOptions> configure)
    {
        PlatformOptions options = new();
        configure(options);
        return new PlatformOptionsValidator().Validate(null, options);
    }
}
