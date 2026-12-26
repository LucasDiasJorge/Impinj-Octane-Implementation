using Service.Services.HttpService.Interfaces;

namespace Service.Services.TagReporterService;

public class TagReporterService : ITagReporterService
{
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    private readonly IHttpClientQueueService _queue;

    public TagReporterService(IHttpClientQueueService queue)
    {
        _queue = queue;
    }

    public async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (true)
            {
                // Com a fila andando, envia sem pausa. Se a API falhar, dá um tempo a ela.
                if (!await _queue.SendNextAsync(stoppingToken))
                {
                    await Task.Delay(_queue.Count == 0 ? IdleDelay : RetryDelay, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            Console.WriteLine($"Encerrando com {_queue.Count} leitura(s) na fila.");
        }
    }
}
