using System.Collections.Concurrent;
using Impinj.OctaneSdk;
using Service.Services.HttpService.Interfaces;

namespace Service.Services.HttpService;

public class HttpClientQueueService : IHttpClientQueueService
{
    private readonly ConcurrentQueue<Tag> _tagsToSend = new();
    private readonly int _maxSize;
    private readonly IHttpClientService _httpClientService;

    public HttpClientQueueService(int maxSize, IHttpClientService httpClientService)
    {
        _maxSize = maxSize;
        _httpClientService = httpClientService;
    }

    public int Count => _tagsToSend.Count;

    public void Enqueue(Tag tag)
    {
        if (_tagsToSend.Count >= _maxSize)
        {
            Console.WriteLine($"Fila cheia, leitura descartada: {tag.Epc}");
            return;
        }

        _tagsToSend.Enqueue(tag);
        Console.WriteLine($"Na fila: {tag.Epc} | Tamanho: {_tagsToSend.Count}");
    }

    public async Task<bool> SendNextAsync(CancellationToken cancellationToken)
    {
        // Só sai da fila depois de entregue; se falhar, continua sendo a próxima.
        if (!_tagsToSend.TryPeek(out Tag? tag) || !await _httpClientService.SendTagToApiAsync(tag, cancellationToken))
        {
            return false;
        }

        _tagsToSend.TryDequeue(out _);
        return true;
    }
}
