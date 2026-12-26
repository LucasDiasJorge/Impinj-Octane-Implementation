using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using Rfid.Platform.Edge.Guard;
using Rfid.Platform.Edge.Versions;

namespace Rfid.Platform.Edge;

/// <summary>
/// Fornecedor de leituras: roda no leitor, ou em uma máquina ao lado dele, e só conhece a central.
/// Não tem painel, banco nem porta aberta. O que ler e o que ignorar vem da central.
/// <para>
/// O executável faz dois papéis. Quem liga é o guardião, que liga o programa de verdade como processo
/// filho e o mantém de pé.
/// </para>
/// </summary>
internal static class EdgeApp
{
    private const int ConfigurationError = 78;

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (SelfCheck.DataPath is { } data)
            {
                return SelfCheck.Run(data);
            }

            using IHost host = GuardLink.TryOpen() is { } link ? BuildWorker(link, args) : BuildGuardian(args);
            await host.RunAsync();
            return 0;
        }
        catch (OptionsValidationException exception)
        {
            await Console.Error.WriteLineAsync(string.Join(Environment.NewLine, exception.Failures));
            return ConfigurationError;
        }
        catch (Exception exception)
        {
            // Sem isto o .NET aborta o processo e pode deixar um despejo de memória no disco do leitor.
            await Console.Error.WriteLineAsync(exception is InvalidOperationException ? exception.Message : exception.ToString());
            return 1;
        }
    }

    private static IHost BuildGuardian(string[] args)
    {
        HostApplicationBuilder builder = CreateBuilder(args, AppContext.BaseDirectory);
        GuardianLimits limits = GuardianLimits.Default;

        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = limits.Stop * 2);
        builder.Services.AddSingleton(limits);
        builder.Services.AddSingleton(services => new VersionStore(
            Path.Combine(DataPathOf(services), EdgeOptions.VersionsFolder), services.GetRequiredService<ILogger<VersionStore>>()));
        builder.Services.AddSingleton<RecoveryPlan>();
        builder.Services.AddSingleton<IWorkerLauncher>(services => new WorkerLauncher(services.GetRequiredService<VersionStore>(), args));
        builder.Services.AddHostedService<Guardian>();

        IHost host = builder.Build();

        // Endereço ou chave faltando é erro de instalação: melhor dizer na hora do que ficar tentando.
        EdgeOptions options = host.Services.GetRequiredService<IOptions<EdgeOptions>>().Value;

        if (OpenSsl.IsMissing && new Uri(options.CentralUrl).Scheme == Uri.UriSchemeHttps)
        {
            throw new InvalidOperationException($"Sem como falar com {options.CentralUrl}: {OpenSsl.Problem}. Instale o pacote dele no sistema.");
        }

        IDisposable? dataLock = DataLock.Take(
            DataPathOf(host.Services), "em-uso", TimeSpan.Zero, host.Services.GetRequiredService<ILogger<Guardian>>());
        host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopped.Register(() => dataLock?.Dispose());
        return host;
    }

    private static IHost BuildWorker(GuardLink link, string[] args)
    {
        HostApplicationBuilder builder = CreateBuilder(args, link.Briefing.Home);

        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = GuardianLimits.Default.Stop / 2);
        builder.Services.AddSingleton<IGuardLink>(link);
        builder.Services.AddSingleton(new SessionClock(TimeProvider.System));
        builder.Services.AddSingleton<ICentral, CentralClient>();
        builder.Services.AddHostedService<EdgeWorker>();

        IHost host = builder.Build();
        link.ListenForStop(host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication);
        return host;
    }

    /// <summary>Os dois papéis leem a mesma configuração, do mesmo lugar.</summary>
    /// <param name="home">Pasta do programa instalado. Como serviço, a pasta atual costuma ser a raiz do sistema.</param>
    private static HostApplicationBuilder CreateBuilder(string[] args, string home)
    {
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { Args = args, ContentRootPath = home });

        JsonConfigurationSource file = new() { Path = Path.Combine(home, "rfid-edge.json"), Optional = true };
        file.ResolveFileProvider();

        // Em primeiro lugar na lista, para variáveis de ambiente e argumentos vencerem o arquivo.
        builder.Configuration.Sources.Insert(0, file);
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);

        // A saída padrão do programa é a conversa com o guardião.
        builder.Services.Configure<ConsoleLoggerOptions>(console => console.LogToStandardErrorThreshold = LogLevel.Trace);

        builder.Services
            .AddOptions<EdgeOptions>()
            .BindConfiguration(EdgeOptions.SectionName, binder => binder.ErrorOnUnknownConfiguration = true)
            .ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<EdgeOptions>, EdgeOptionsValidator>();
        return builder;
    }

    private static string DataPathOf(IServiceProvider services)
    {
        return services.GetRequiredService<IOptions<EdgeOptions>>().Value.ResolveDataPath(services.GetRequiredService<IHostEnvironment>());
    }
}
