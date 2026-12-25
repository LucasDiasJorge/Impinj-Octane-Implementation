# RFID Hub

Plataforma de leituras RFID em cima do Octane SDK. Fica entre os leitores Impinj e a sua API: recebe milhares de leituras cruas, descarta o que não interessa e entrega só o que aconteceu de fato (tag entrou, mudou de zona, saiu).

![Painel com as tags em cada zona, o tráfego e o que pede atenção](docs/painel.png)

Na demonstração simulada, 99% das leituras são eliminadas antes de chegar na API externa.

## Rodando sem leitor

Precisa do .NET 9 SDK (ou mais novo) e do Node.js 20+, usado só para compilar o painel.

```bash
cd platform/src/Rfid.Platform.Host
dotnet run --launch-profile Demo
```

Abra http://localhost:5080. O perfil Demo simula um portal de doca e um estoque, com tags paradas, leituras fantasma, um EPC repetido e uma antena que falha depois de dois minutos e meio. Os insights começam a aparecer em cerca de um minuto.

Sem Node.js o build segue só com a API, sem painel.

## Rodando com leitor

Suba com `dotnet run --launch-profile Leitor` e cadastre o leitor, as zonas e o endereço da sua API em **Configurações**. Vale na hora, sem reiniciar.

Se preferir deixar tudo em arquivo, crie `src/Rfid.Platform.Host/appsettings.Production.json`:

```json
{
  "Platform": {
    "Site": "cd-campinas",
    "Readers": {
      "portal-doca": {
        "Hostname": "192.168.1.50",
        "Antennas": [1, 2, 3, 4],
        "TxPowerDbm": 24
      }
    },
    "Zones": {
      "doca-interna": { "Kind": "Transit", "Sources": ["portal-doca:1", "portal-doca:2"] },
      "doca-externa": { "Kind": "Transit", "Sources": ["portal-doca:3", "portal-doca:4"] }
    },
    "Flows": [
      { "Name": "Expedição", "From": "doca-interna", "To": "doca-externa" },
      { "Name": "Recebimento", "From": "doca-externa", "To": "doca-interna" }
    ],
    "Delivery": { "Url": "https://sua-api.com/rfid" }
  }
}
```

Segredos vão por variável de ambiente, não no arquivo:

```bash
export Platform__Api__Key="..."                          # libera acesso pela rede
export Platform__Delivery__SigningSecret="..."           # assina as entregas
export Platform__Delivery__Headers__Authorization="..."  # credencial da sua API
```

Sem `Api:Key`, a API só atende chamadas da própria máquina. Para acessar de outra, configure a chave e mude `Urls` para `http://0.0.0.0:5080`. O painel pede a chave ao abrir. Use HTTPS (um proxy na frente resolve) se a rede não for confiável.

Um nome de configuração escrito errado impede a plataforma de subir e aparece no erro.

## O painel

| Tela | O que tem |
|------|-----------|
| Painel | As tags em cada zona agora, tráfego ao vivo, o que pede atenção, últimos eventos e situação de cada antena |
| Insights | O que a plataforma percebeu e o que fazer, com regra sugerida |
| Relatórios | Nove relatórios, com período livre, comparação com o período anterior, tabela e CSV |
| Tags presentes, Eventos | O que está no local agora e o histórico. Clicar em uma tag abre a ficha e o percurso dela, com atalho para criar uma regra |
| Filtro de ignore | Regras, com prévia do que cada uma pegaria |
| Configurações | Tudo o que a operação costuma mudar, e a aparência do painel |

`Ctrl+K` abre a busca de telas e ações, e `/` vai para a busca da tela.

### Relatórios

| Relatório | Responde |
|-----------|----------|
| Movimento | Quantas tags entraram, mudaram de zona e saíram, no total e por zona |
| Fluxos | Quantas expedições e recebimentos, ao longo do tempo |
| Permanência | Quanto tempo as tags ficam em cada zona, e quais ficaram mais |
| Produtos | O que passou, por GTIN e empresa GS1 |
| Horários | Em que dia da semana e hora o movimento se concentra |
| Leitores | Tempo no ar, quedas e rendimento de cada antena |
| Filtro | Quanto foi ignorado, e por qual regra |
| Entrega | O que chegou à sua API, com que atraso e o que falhou |
| Ocorrências | Tudo o que os insights avisaram |

![Relatório de movimento em 30 dias, com dados de exemplo](docs/relatorios.png)

Na demonstração eles começam vazios e vão enchendo enquanto ela roda.

O alcance é o do histórico guardado: 30 dias, a menos que você mude em Configurações, Geral. Leitores, Filtro e Entrega contam por hora cheia.

### Configurações

O que é salvo no painel fica no banco e vence o arquivo, uma parte por vez (geral, leitores, zonas, presença, filtro, insights, entrega). **Voltar ao arquivo** desfaz. Endereço, chave da API e caminho do banco continuam só no arquivo ou em variável de ambiente.

- **Testar**, em Leitores, confere se o endereço responde na porta do leitor. Não abre sessão nem derruba quem estiver conectado.
- **Testar entrega** envia um evento de exemplo de verdade para a sua API, com `reason: "test"`.
- Credenciais digitadas no painel ficam em texto puro no banco, que só o usuário do serviço consegue ler. Elas nunca voltam para a tela nem para a API.

O tema, a fonte e a cor valem só no navegador de quem mudou.

## Como funciona

```
leitor ─► fila ─► filtro de ignore ─► presença ─► eventos ─► SQLite ─► entrega ─► sua API
                                          │
                                          └─► insights ─► regra sugerida ─► filtro
```

| Pasta | O que tem |
|-------|-----------|
| `src/Rfid.Platform.Core` | O motor: filtro, presença, decodificação de EPC, insights. Não depende do SDK |
| `src/Rfid.Platform.Host` | Leitores (via `Impinj.Helpers`), SQLite, entrega e API HTTP |
| `web` | Painel em HTML, CSS e TypeScript, sem framework. A base é o [Sinapse UI](web/sinapse/README.md), copiado em `web/sinapse`; as cores e o visual próprio ficam em `web/public` |
| `tests` | Testes do motor, da entrega e da API |

### Filtro de ignore

Cada regra combina uma ou mais condições: EPC exato, prefixo, regex, prefixo do TID, prefixo GS1 da empresa, tipo de EPC, leitor, antena e sinal abaixo de um valor. Todas as condições preenchidas precisam casar.

- **Ignora** descarta a leitura. **Permite** é exceção e sempre vence.
- **Monitor** só conta o que seria descartado, para testar uma regra em produção.
- A regra pode ter data para expirar.
- A **prévia** mostra quantas leituras e tags recentes a regra pegaria, antes de salvar.

Se uma regra nova pegar uma tag que já está presente, ela sai com `reason: "ignored"`. Assim a sua API não fica com tag presa.

### Presença

- **Entrada:** precisa de 3 leituras em 3 segundos, ou de sinal muito forte. Isso elimina a tag vista de relance.
- **Saída:** o tempo de espera é aprendido por tag, pelo ritmo em que ela costuma responder. Se a saída foi falsa, o tempo dobra para aquela tag.
- **Troca de zona:** exige vantagem de sinal, para a tag no meio do caminho não ficar pulando entre antenas.
- **Leitor fora do ar:** as saídas ficam congeladas. Perder a conexão não significa que as tags foram embora.
- **Reinício:** o estado é recuperado, sem gerar entradas repetidas.

Isso supõe `SearchMode` em `DualTarget`, que é o padrão. Em `SingleTarget` a tag se cala depois da primeira leitura e pareceria ter saído.

### Insights

| Insight | O que indica | Sugere regra |
|---------|--------------|:---:|
| `parasite-tags` | Tag parada em zona de passagem | sim |
| `ghost-reads` | Antena enxergando longe demais | sim |
| `foreign-tags` | Tags de outras empresas (prefixo GS1) | sim |
| `unprogrammed-tags` | Tags ainda com EPC de fábrica | sim |
| `duplicate-epc` | Mesmo EPC em chips diferentes: erro de gravação ou clonagem | |
| `unstable-tags` | Tags que entram e saem sem parar | |
| `antenna-silent` | Antena parou de ler enquanto as outras seguem | |
| `antenna-weak` | Sinal da antena caiu em relação ao normal dela | |
| `reader-offline` | Leitor sem conexão | |
| `clock-skew` | Relógio do leitor fora de hora | |
| `volume-anomaly` | Movimento fora do padrão para o horário | |
| `delivery-failing` | A API externa não está recebendo | |
| `delivery-rejected` | A API externa recusou eventos | |

Os insights se encerram sozinhos quando a condição some. `volume-anomaly` precisa de alguns dias de histórico para começar a opinar.

## O que a sua API recebe

Um `POST` com um lote de eventos:

```json
{
  "deliveryId": "cd-campinas-637-637",
  "site": "cd-campinas",
  "events": [
    {
      "sequence": 637,
      "id": "01a2ab72720c7c3e8b16332143a233d2",
      "type": "tag.moved",
      "occurredAt": "2026-12-25T04:25:33.7800805+00:00",
      "recordedAt": "2026-12-25T04:25:33.7800805+00:00",
      "tag": {
        "epc": "3035E1A488001A40000AAED8",
        "scheme": "sgtin-96",
        "uri": "urn:epc:id:sgtin:7891234.000105.700120",
        "companyPrefix": "7891234",
        "gtin": "07891234001054",
        "serial": "700120"
      },
      "tid": "E28011602000C164264F07CB",
      "readerId": "portal-doca",
      "antenna": 3,
      "zone": "doca-externa",
      "previousZone": "doca-interna",
      "flow": "Expedição",
      "rssiDbm": -54.9,
      "readCount": 46,
      "dwellSeconds": 7.4,
      "enteredAt": "2026-12-25T04:25:26.377595+00:00",
      "confidence": 0.8
    }
  ]
}
```

- **Tipos enviados:** `tag.entered`, `tag.moved` e `tag.departed`. Para receber também `reader.online`, `reader.offline` e `insight.raised`, liste os que quiser em `Delivery:EventTypes`.
- **Duplicatas:** a entrega é "pelo menos uma vez". Deduplique por `id`, ou pelo cabeçalho `Idempotency-Key`.
- **Buracos na `sequence`** são normais: ela conta também os eventos que não são enviados.
- **Resposta:** qualquer 2xx confirma o lote. 400, 413 e 422 fazem o lote ser dividido até isolar o evento com problema, que fica em `/api/v1/delivery/rejected`. Qualquer outra falha é repetida com intervalo crescente, respeitando `Retry-After`.
- **Fila em disco:** se a sua API cair, os eventos esperam e saem na ordem quando ela voltar. O teto é de 200 mil eventos (`Delivery:MaxPending`); acima disso, os mais antigos são descartados.

Com `SigningSecret`, cada entrega leva `X-Rfid-Signature: t=<unix>,v1=<hex>`, em que `v1` é o HMAC-SHA256 de `<t>.<corpo>`. Recuse instantes antigos para evitar reenvio por terceiros.

Já tem uma API recebendo o formato do projeto [structured](../structured/Service/)? Use `"Format": "Legacy"` e ela recebe o mesmo corpo, `{ "data": [{ "epc", "antenna", "timestamp" }] }`.

## API

A especificação OpenAPI fica em `/openapi/v1.json`. Com chave configurada, envie `X-Api-Key` ou `Authorization: Bearer`.

| Rota em `/api/v1` | Para quê |
|------|----------|
| `GET /overview` | Totais, tráfego, leitores, antenas e entrega |
| `GET /readers` | Situação de cada leitor |
| `GET /analytics?hours=24` | Movimento por hora, permanência por zona, fluxos |
| `GET /tags`, `GET /tags/{epc}` | Tags presentes; tudo sobre uma tag |
| `GET /events?after={cursor}` | Eventos em ordem, para quem prefere consultar a receber |
| `GET`, `POST /rules`, `PUT`, `DELETE /rules/{id}` | Filtro de ignore |
| `POST /rules/preview` | Prévia de uma regra |
| `GET /insights`, `POST /insights/{id}/apply`, `POST /insights/{id}/dismiss` | Insights |
| `GET /reports/{nome}?from=&to=&utcOffsetMinutes=` | Relatórios: `movement`, `flows`, `dwell`, `products`, `peaks`, `readers`, `filter`, `delivery`, `insights` |
| `GET /settings`, `PUT`, `DELETE /settings/{parte}` | Configurações; `DELETE` volta ao arquivo |
| `POST /settings/readers/test`, `POST /settings/delivery/test` | Testes de leitor e de entrega |
| `GET /delivery`, `GET`, `DELETE /delivery/rejected`, `POST /delivery/rejected/retry` | Entrega |

```bash
curl -X POST localhost:5080/api/v1/rules/preview -H 'Content-Type: application/json' -d '{
  "name": "Sinal fraco na doca",
  "match": { "readerIds": ["portal-doca"], "antennas": [4], "rssiBelowDbm": -70 }
}'
```

## Desenvolvimento

```bash
dotnet test tests/Rfid.Platform.Tests -p:SkipWeb=true   # testes, sem compilar o painel
cd web && npm run watch                                  # recompila o painel ao salvar
```

Todas as opções, com os padrões, estão em [PlatformOptions.cs](src/Rfid.Platform.Host/Configuration/PlatformOptions.cs), [PresenceOptions.cs](src/Rfid.Platform.Core/Presence/PresenceOptions.cs) e [InsightOptions.cs](src/Rfid.Platform.Core/Insights/InsightOptions.cs).

Para publicar:

```bash
dotnet publish src/Rfid.Platform.Host -c Release -o publicado
# ARM de 32 bits, com o runtime junto
dotnet publish src/Rfid.Platform.Host -c Release -r linux-arm --self-contained true -o publicado-arm
```

## Limites conhecidos

- A conexão com leitor físico ainda não foi testada em hardware. O simulador passa pelo mesmo caminho a partir da fila de leituras.
- O executável ARM compila, mas não foi executado em um leitor.
- O Octane SDK 5.0.0 traz o SSH.NET 2024.1.0, que tem alertas de segurança (GHSA-mggc-4xg6-vcxf e GHSA-q939-rpr3-3284). A plataforma não usa a parte do SDK que depende dele (RShell).
- Uma instância por banco: o SQLite guarda o estado e a fila de entrega de um processo só.
