using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Rfid.Platform.Edge;

/// <summary>
/// Fornecedor de leituras: roda no leitor, ou em uma máquina ao lado dele, e só conhece a central.
/// Não tem painel, banco nem porta aberta. O que ler e o que ignorar vem da central.
/// </summary>
internal static class EdgeApp
{
    public static async Task Main(string[] args)
    {
        // Como serviço, a pasta atual costuma ser a raiz do sistema.
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(
            new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });

        JsonConfigurationSource file = new() { Path = "rfid-edge.json", Optional = true };
        file.ResolveFileProvider();

        // Em primeiro lugar na lista, para variáveis de ambiente e argumentos vencerem o arquivo.
        builder.Configuration.Sources.Insert(0, file);
        builder.Logging.AddFilter("Microsoft", LogLevel.Warning);

        builder.Services
            .AddOptions<EdgeOptions>()
            .BindConfiguration(EdgeOptions.SectionName, binder => binder.ErrorOnUnknownConfiguration = true)
            .ValidateOnStart();
        builder.Services.AddSingleton<IValidateOptions<EdgeOptions>, EdgeOptionsValidator>();
        builder.Services.AddSingleton(new SessionClock(TimeProvider.System));
        builder.Services.AddSingleton<ICentral, CentralClient>();
        builder.Services.AddHostedService<EdgeWorker>();

        await builder.Build().RunAsync();
    }
}
