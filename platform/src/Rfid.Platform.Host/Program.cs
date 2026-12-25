using Microsoft.Extensions.Options;
using Rfid.Platform.Core;
using Rfid.Platform.Host.Api;
using Rfid.Platform.Host.Configuration;
using Rfid.Platform.Host.Delivery;
using Rfid.Platform.Host.Pipeline;
using Rfid.Platform.Host.Readers;
using Rfid.Platform.Host.Storage;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddOptions<PlatformOptions>()
    .BindConfiguration(PlatformOptions.SectionName, binder => binder.ErrorOnUnknownConfiguration = true)
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<PlatformOptions>, PlatformOptionsValidator>();
builder.Services.ConfigureHttpJsonOptions(json => PlatformJson.Configure(json.SerializerOptions));
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PlatformStore>();
builder.Services.AddSingleton(services => new PlatformEngine(
    services.GetRequiredService<IOptions<PlatformOptions>>().Value,
    services.GetRequiredService<TimeProvider>().GetUtcNow()));
builder.Services.AddSingleton<ReadQueue>();
builder.Services.AddSingleton<EventLog>();
builder.Services.AddSingleton<RuleService>();
builder.Services.AddSingleton<AnalyticsService>();
builder.Services.AddSingleton<DeliverySignal>();
builder.Services.AddSingleton<DeliveryMonitor>();
builder.Services
    .AddHttpClient(DeliveryWorker.HttpClientName, (services, client) =>
    {
        DeliveryOptions delivery = services.GetRequiredService<IOptions<PlatformOptions>>().Value.Delivery;
        client.Timeout = TimeSpan.FromSeconds(delivery.TimeoutSeconds);
    })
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
builder.Services.AddHostedService<ReaderSupervisor>();

WebApplication app = builder.Build();

app.UseExceptionHandler();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWhen(context => context.Request.Path.StartsWithSegments("/api"), api => api.UseMiddleware<ApiAccessMiddleware>());

app.MapOpenApi();
app.MapGet("/health", () => new { status = "ok" }).ExcludeFromDescription();
app.MapPlatformApi();

if (string.IsNullOrWhiteSpace(app.Services.GetRequiredService<IOptions<PlatformOptions>>().Value.Api.Key))
{
    app.Logger.LogWarning("Platform:Api:Key não configurada: a API só atende chamadas desta máquina.");
}

app.Run();

/// <summary>Exposto para os testes de integração.</summary>
public partial class Program;
