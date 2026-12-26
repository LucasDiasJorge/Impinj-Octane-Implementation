using Impinj.OctaneSdk;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Service.Reader.Config;
using Service.Reader.Config.Interfaces;
using Service.Services.FilterService;
using Service.Services.FilterService.Interfaces;
using Service.Services.HttpService;
using Service.Services.HttpService.Interfaces;
using Service.Services.TagCallbackService;
using Service.Services.TagCallbackService.Interfaces;
using Service.Services.TagReporterService;

internal static class Program
{
    private const int MaxQueueSize = 500;
    private const string DefaultFilterSeconds = "5";

    private static async Task<int> Main()
    {
        // As variáveis de ambiente valem mais que o arquivo: HttpClient__apiKey, Reader__hostname...
        IConfiguration configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false)
            .AddEnvironmentVariables()
            .Build();

        ImpinjReader reader = new();

        await using ServiceProvider services = new ServiceCollection()
            .AddSingleton(reader)
            .AddSingleton<IReaderConfiguration, ReaderConfiguration>()
            .AddSingleton<IFilterDictionary>(_ => new FilterDictionary(
                int.Parse(configuration["Filter:seconds"] ?? DefaultFilterSeconds)))
            .AddSingleton<IHttpClientService>(_ => new HttpClientService(
                configuration["HttpClient:url"] ?? throw new InvalidOperationException("Falta HttpClient:url no appsettings.json."),
                configuration["HttpClient:apiKey"]))
            .AddSingleton<IHttpClientQueueService>(provider => new HttpClientQueueService(
                MaxQueueSize, provider.GetRequiredService<IHttpClientService>()))
            .AddSingleton<ITagCallbackService, TagCallbackService>()
            .AddSingleton<ITagReporterService, TagReporterService>()
            .BuildServiceProvider();

        using CancellationTokenSource stopping = new();
        Task reporting = services.GetRequiredService<ITagReporterService>().ExecuteAsync(stopping.Token);

        try
        {
            Console.WriteLine("Conectando ao leitor...");
            reader.Connect(configuration["Reader:hostname"] ?? "127.0.0.1");
            reader.TagsReported += services.GetRequiredService<ITagCallbackService>().OnTagsReported;
            reader.ApplySettings(services.GetRequiredService<IReaderConfiguration>().SetConfig());
            reader.Start();

            Console.WriteLine("Lendo. Pressione ENTER para parar...");
            Console.ReadLine();

            reader.Stop();
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Erro: {exception.Message}");
            return 1;
        }
        finally
        {
            if (reader.IsConnected)
            {
                reader.Disconnect();
            }

            await stopping.CancelAsync();
            await reporting;
        }
    }
}
