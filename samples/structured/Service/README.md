# structured

Envia as leituras para uma API, com cada responsabilidade em uma classe: configuração do leitor, filtro, fila, cliente HTTP e envio em segundo plano, ligados por injeção de dependência.

```
leitor ─► TagCallbackService ─► FilterDictionary ─► HttpClientQueueService ─► TagReporterService ─► sua API
              (recebe)        (tira repetidas)           (guarda)               (envia e insiste)
```

Se a API falhar, a leitura continua na fila e o envio tenta de novo em 5 segundos. A fila fica na memória e guarda até 500 leituras: o que estiver nela se perde ao encerrar.

## Configurar e rodar

Ajuste o `appsettings.json`:

| Chave | O que é |
|-------|---------|
| `Reader:hostname` | IP ou nome do leitor |
| `Filter:seconds` | Tempo mínimo, em segundos, para enviar a mesma tag de novo |
| `HttpClient:url` | Endereço que recebe as leituras |
| `HttpClient:apiKey` | Vai no cabeçalho `X-API-KEY`. Vazio, o cabeçalho não é enviado |

Qualquer uma também pode vir do ambiente, o que é melhor para a chave:

```bash
HttpClient__apiKey=... dotnet run
```

A sua API recebe um POST por leitura, com a hora em segundos desde 1970:

```json
{ "data": [{ "epc": "E280 1160 6000 0204 0000 1234", "antenna": 1, "timestamp": 1766750000 }] }
```

## Rodar dentro do leitor

O `build.sh` gera o programa para ARM de 32 bits. A Microsoft explica o passo geral em [Implantar aplicativos .NET em dispositivos ARM](https://learn.microsoft.com/pt-br/dotnet/iot/deployment).

Para copiar os arquivos, use SFTP: os leitores não aceitam mais FTP. O usuário é `sftp` e a senha de fábrica é `impinj`, que deve ser trocada na instalação pelo RShell:

```
config network sftp server password [senha_atual] [senha_nova]
```

No firmware 8.0.1.240 há um defeito conhecido: esse usuário só grava em `/tmp` e `/scratch`. Para liberar a pasta `/customer`, rode no OSShell do leitor:

```bash
chmod a+rwx /customer
```
