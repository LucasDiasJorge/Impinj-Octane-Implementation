using Microsoft.Extensions.Options;
using Rfid.Platform.Core;
using Rfid.Platform.Host.Api;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Delivery;
using Rfid.Platform.Host.Edges;
using Rfid.Platform.Host.Pipeline;
using Rfid.Platform.Host.Readers;
using Rfid.Platform.Host.Reports;
using Rfid.Platform.Host.Settings;
using Rfid.Platform.Host.Storage;
using Rfid.Platform.Readers.Edge;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Como serviço, a pasta atual costuma ser a raiz do sistema: o painel, a configuração e os dados ficam com o programa.
if (!File.Exists(Path.Combine(builder.Environment.ContentRootPath, "appsettings.json")))
{
    builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
}

builder.Services
    .AddOptions<PlatformOptions>()
    .BindConfiguration(PlatformOptions.SectionName, binder => binder.ErrorOnUnknownConfiguration = true)
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<PlatformOptions>, PlatformOptionsValidator>();
builder.Services.ConfigureHttpJsonOptions(json => PlatformJson.Configure(json.SerializerOptions));
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddRequestDecompression();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SqliteDatabase>();
builder.Services.AddSingleton<PlatformStore>();
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton(services =>
{
    PlatformOptions file = services.GetRequiredService<IOptions<PlatformOptions>>().Value;
    PlatformOptions current = SettingsComposer.ComposeSafely(
        file, services.GetRequiredService<SettingsStore>().Load().Values, services.GetRequiredService<ILogger<LiveOptions>>());
    return new LiveOptions(file, current);
});
builder.Services.AddSingleton(services => new PlatformEngine(
    services.GetRequiredService<LiveOptions>().Current,
    services.GetRequiredService<TimeProvider>().GetUtcNow()));
builder.Services.AddSingleton<ReadQueue>();
builder.Services.AddSingleton<EdgeKeys>();
builder.Services.AddSingleton<EdgeReleases>();
builder.Services.AddSingleton<EdgeUpdates>();
builder.Services.AddSingleton<EdgeGateway>();
builder.Services.AddSingleton<ReaderEndpoints.Lookup>();
builder.Services.AddSingleton<EventLog>();
builder.Services.AddSingleton<RuleService>();
builder.Services.AddSingleton<AnalyticsService>();
builder.Services.AddSingleton<UsageRecorder>();
builder.Services.AddSingleton<ReportStore>();
builder.Services.AddSingleton<ReportService>();
builder.Services.AddSingleton<ReaderSupervisor>();
builder.Services.AddSingleton<SettingsService>();
builder.Services.AddSingleton<DeliverySignal>();
builder.Services.AddSingleton<DeliveryMonitor>();
builder.Services.AddSingleton<DeliveryClient>();
builder.Services
    .AddHttpClient(DeliveryClient.HttpClientName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        // Seguir um redirecionamento transformaria o POST em GET, e um 200 da página
        // de login pareceria uma entrega bem-sucedida.
        AllowAutoRedirect = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    });

// A ordem importa: o pipeline recupera o estado antes de os leitores conectarem,
// e no encerramento (ordem inversa) os leitores param antes da gravação final.
builder.Services.AddHostedService<DeliveryWorker>();
builder.Services.AddHostedService<PlatformPipeline>();
builder.Services.AddHostedService(services => services.GetRequiredService<ReaderSupervisor>());

WebApplication app = builder.Build();

app.UseExceptionHandler();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWhen(context => context.Request.Path.StartsWithSegments("/api"), api => api.UseMiddleware<ApiAccessMiddleware>());
app.UseWhen(context => context.Request.Path.StartsWithSegments(EdgeProtocol.SyncPath), edge => edge.UseRequestDecompression());

app.MapOpenApi();
app.MapGet("/health", () => new { status = "ok" }).ExcludeFromDescription();
app.MapPlatformApi();
app.MapEdgeSync();
app.MapEdgeDownloads();

if (string.IsNullOrWhiteSpace(app.Services.GetRequiredService<IOptions<PlatformOptions>>().Value.Api.Key))
{
    app.Logger.LogWarning("Platform:Api:Key não configurada: a API só atende chamadas desta máquina.");
}

app.Run();

/// <summary>Exposto para os testes de integração.</summary>
public partial class Program;
