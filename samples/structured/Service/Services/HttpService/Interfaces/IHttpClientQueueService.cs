using Impinj.OctaneSdk;

namespace Service.Services.HttpService.Interfaces;

public interface IHttpClientQueueService
{
    int Count { get; }

    void Enqueue(Tag tag);

    /// <returns>Verdadeiro se enviou uma leitura; falso se a fila está vazia ou o envio falhou.</returns>
    Task<bool> SendNextAsync(CancellationToken cancellationToken);
}
