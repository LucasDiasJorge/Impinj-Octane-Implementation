# Samples

Exemplos pequenos do Octane SDK, um assunto por pasta. São independentes da [plataforma](../platform/): servem para aprender o SDK, testar um leitor ou copiar um pedaço.

## Como rodar

Precisa do .NET 9 SDK (ou mais novo) e de um leitor Impinj na rede.

```bash
cd samples/read-process-data
dotnet run -- 192.168.1.50 --antenas 1,2 --potencia 20
```

O primeiro argumento é o IP ou o nome do leitor. Quase todos aceitam:

| Opção | Padrão | O que faz |
|-------|--------|-----------|
| `--antenas` | `1` | Portas ligadas, separadas por vírgula. As outras ficam desligadas |
| `--potencia` | muda por sample | Potência de transmissão, em dBm |

Rodar sem argumentos mostra as opções daquele sample.

## O que cada um faz

### read-process-data
O básico, sem atalhos: conecta, configura, lê e mostra no terminal. Bom para saber se o leitor está funcionando.

### near-at-hand
Lê o TID junto com o EPC, usando FastID. O TID é gravado pelo fabricante do chip e não muda, então serve para identificar a tag mesmo que o EPC seja regravado. Nem todo chip tem FastID.

### gpo-find-tag
Liga a saída 1 (GPO) por 2 segundos quando uma das tags pedidas aparece. Nasceu para abrir uma cancela quando um veículo autorizado chegava.

```bash
dotnet run -- 192.168.1.50 --tags E28011606000020400001234,303500000000000001010100
```

### gpo-find-prefix
Conta quantas vezes cada tag de um prefixo foi lida e mostra o total no fim. Apesar do nome, não mexe em GPO.

```bash
dotnet run -- 192.168.1.50 --prefixo E2801160
```

### tag-counter-prefix
Mostra a cada 5 segundos quantas tags únicas já apareceram. O `--prefixo` é opcional.

### inventory-to-csv
Faz um inventário e exporta para CSV, com primeira e última leitura, antena e total de leituras de cada tag. O arquivo é o `inventario.csv` da pasta atual, ou o de `--saida`.

### report-server-rule
Envia as leituras para uma API REST. A mesma tag só vai de novo depois de `--intervalo` segundos (5 por padrão). O token, se houver, vem de uma variável de ambiente:

```bash
API_TOKEN=... dotnet run -- 192.168.1.50 --url http://localhost:8892/api/v2/reader/read/serial --intervalo 10
```

```json
{ "epc": "E280 1160 6000 0204 0000 1234", "antenna": 1, "timestamp": 1766750000123456, "rssi": -51.5 }
```

### write-tag-data
**Sobrescreve o EPC das tags.** Preencha o [epcs.txt](write-tag-data/epcs.txt) com uma tag por linha, `TID,EPC_ATUAL,NOVO_EPC`, e rode. O programa lista o que vai gravar e só continua se você digitar `GRAVAR`.

Uma tag só é gravada se o TID e o EPC atual baterem com o arquivo. O EPC novo precisa ter o tamanho do atual. Teste primeiro com uma tag que possa ser perdida.

### structured
O envio para a API com injeção de dependência, `appsettings.json` e uma fila que espera a API voltar. Tem um [README próprio](structured/Service/README.md). A fila fica na memória: para produção, use a [plataforma](../platform/), que guarda em disco.

## O esqueleto de todos

Quase todos usam o `ReaderSession`, de [`src/Impinj.Helpers`](../src/Impinj.Helpers/), que para a leitura e desconecta sozinho no fim:

```csharp
using ReaderSession session = new();
session.Connect("192.168.1.50")
    .Configure(CommonSettings.BasicRead(config))
    .OnTagsReported((_, report) =>
    {
        foreach (Tag tag in report)
        {
            Console.WriteLine(tag.Epc);
        }
    })
    .Start()
    .WaitForEnter();
```

O que eles dividem está em [`shared/`](shared/): configurações prontas do leitor, contagem de tags únicas, intervalo entre avisos e exportação para CSV.

## Bom saber

- **O SDK só preenche o que você pede.** Sem `IncludeAntennaPortNumber` ou `IncludePeakRssi`, a antena e o sinal vêm zerados, sem erro.
- **O EPC vem com espaços.** `tag.Epc.ToString()` devolve `E280 1160 ...`. Para comparar com um texto seu, use `ToHexString()`, que vem sem eles.
- **As antenas vêm todas ligadas, na potência máxima.** Chame `DisableAll()` e ligue só as que vai usar.
- **Potência:** em bancada, 15 a 20 dBm costuma bastar. Mais que isso, a antena lê a tag da mesa ao lado.
- **Sessão:** a 1 é boa para leitura contínua. A 2 é boa para inventário, porque a tag demora mais para responder de novo e sobra tempo para as outras.

## Problemas comuns

**Não conecta:** confira o IP com um `ping` e se o leitor está na mesma rede. O SDK também precisa do IPv6 ligado na sua máquina, mesmo que o leitor use IPv4.

**Não lê nenhuma tag:** confira se `--antenas` tem a porta certa e aumente a potência aos poucos.

**A mesma tag aparece sem parar:** é o normal do modo `Individual`. Use o `TagDebouncer` para espaçar os avisos ou o `TagAccumulator` para contar tags únicas, os dois em `shared/`.

## Gerar um executável

Para Windows, mesmo a partir do Linux:

```bash
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o ./publish
```
