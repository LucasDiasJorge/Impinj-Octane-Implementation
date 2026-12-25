# RFID Hub

Plataforma de leituras RFID em cima do Octane SDK. Fica entre os leitores Impinj e a sua API: recebe milhares de leituras cruas, descarta o que não interessa e entrega só o que aconteceu de fato (tag entrou, mudou de zona, saiu).

São dois programas. A **central** (`rfid-platform`) tem o painel, os relatórios, as configurações e a entrega. O **edge** (`rfid-edge`) é opcional: roda no leitor, ou ao lado dele, e só fornece leituras. Sem o edge, a central se conecta direto ao leitor pela rede.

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

## Leitor remoto, com o edge

O `rfid-edge` não tem painel, banco nem porta aberta. Ele lê, aplica o filtro, junta as leituras repetidas e envia para a central, que decide todo o resto. Como é sempre ele que procura a central, funciona atrás de roteador ou firewall sem liberar nada na entrada.

```
leitor ─► filtro ─► junta repetidas ─► guarda se a rede cair ══► central ─► eventos, relatórios, sua API
   ▲                                                                │
   └──────────── antenas, potência, regras de ignore ◄──────────────┘
```

1. Deixe a central acessível para o leitor: `Urls` em `http://0.0.0.0:5080` e `Platform__Api__Key` definida.
2. Em **Configurações, Leitores**, adicione o leitor, escolha **Remoto (edge)** e salve.
3. Clique em **Gerar chave**. Ela aparece uma vez só, com o comando pronto.
4. Ligue o edge com ela:

```bash
Edge__CentralUrl=https://rfid.suaempresa.com Edge__Key=rfe_... ./rfid-edge
```

As mesmas duas opções podem ir em um `rfid-edge.json` ao lado do programa, como em [rfid-edge.exemplo.json](src/Rfid.Platform.Edge/rfid-edge.exemplo.json). Para experimentar sem leitor, adicione um simulador, marque-o como remoto e rode `Edge__Key=rfe_... dotnet run --launch-profile Demo` em `src/Rfid.Platform.Edge`.

### Configurar à distância

O que você salva para o leitor (antenas, potência, sensibilidade, filtro de ignore) chega a ele em cerca de 2 segundos, pelo painel ou pela API:

```bash
curl -X PATCH https://rfid.suaempresa.com/api/v1/readers/portal-doca \
  -H "X-Api-Key: $CHAVE" -H 'Content-Type: application/json' \
  -d '{ "antennas": [1, 2], "txPowerDbm": 27 }'
```

`GET /readers/{id}` mostra `edge.configApplied`, que fica `true` quando o edge já está usando a configuração. Se o leitor não aceitar um valor, como uma potência acima do limite dele, ele aparece fora do ar com o motivo em `status.lastError`; envie outro valor e ele volta. O edge guarda a última configuração em disco: se ligar sem rede, lê com ela.

### Quando algo cai

| O que cai | O que acontece |
|-----------|----------------|
| Rede ou central | O edge segue lendo e guarda até 64 MB. Quando volta, tudo é enviado na ordem e os eventos ganham a hora em que aconteceram. As saídas ficam congeladas até lá |
| Leitor | O edge avisa a central, com o motivo, e segue tentando reconectar |
| Edge | O período conta como queda no relatório Leitores. As tags presentes não ganham saída falsa |

Se o espaço acabar, as leituras mais antigas se perdem, e o painel mostra quantas.

### Onde o edge roda

| Onde | Publicar com | Situação |
|------|--------------|----------|
| R700 de segunda geração (ARM de 64 bits, Linux 6.6) | `-r linux-arm64` | Executado em emulador, não no leitor |
| R700 de primeira geração (ARM de 32 bits) | `-r linux-arm` | Executado em emulador. Exige glibc 2.34 ou mais nova: confira a do firmware |
| Speedway (R420 e família) | | Não cabe: há 32 MB para aplicativos, e o edge tem cerca de 80. Rode ao lado |
| Mini PC, Raspberry Pi ou servidor ao lado do leitor | `-r linux-x64`, `linux-arm64` ou `win-x64` | O mesmo programa, com o endereço do leitor no cadastro |

```bash
dotnet publish src/Rfid.Platform.Edge -c Release -r linux-arm64 --self-contained -p:PublishSingleFile=true -o publicado-edge
```

Para instalar dentro do R700, o executável precisa ser empacotado com o Embedded Toolkit da Impinj, que não faz parte deste repositório.

### Segurança

- Cada leitor tem a própria chave. Ela só serve para enviar as leituras dele: não abre o painel nem a API. A central guarda apenas o hash.
- Gerar outra chave, trocar para conexão direta ou remover o leitor cancela a anterior na hora.
- Use HTTPS entre o edge e a central, com um proxy na frente dela. Em HTTP a chave passa aberta pela rede, e o edge avisa isso no log.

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
| `src/Rfid.Platform.Readers` | Conexão com o leitor (via `Impinj.Helpers`), simulador e o contrato entre edge e central |
| `src/Rfid.Platform.Edge` | O `rfid-edge` |
| `src/Rfid.Platform.Host` | A central: SQLite, relatórios, entrega, API HTTP e o lado dela da conversa com os edges |
| `web` | Painel em HTML, CSS e TypeScript, sem framework. A base é o [Sinapse UI](web/sinapse/README.md), copiado em `web/sinapse`; as cores e o visual próprio ficam em `web/public` |
| `tests` | Testes do motor, da entrega, da API e do edge |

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
| `GET /overview` | Totais, tráfego, leitores, edges, antenas e entrega |
| `GET /readers` | Situação de cada leitor |
| `GET`, `PUT`, `PATCH`, `DELETE /readers/{id}` | Um leitor: configuração, situação e edge. `PATCH` muda só os campos enviados |
| `POST`, `DELETE /readers/{id}/key` | Gera ou cancela a chave do edge |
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

Todas as opções, com os padrões, estão em [ReaderOptions.cs](src/Rfid.Platform.Readers/ReaderOptions.cs), [PlatformOptions.cs](src/Rfid.Platform.Host/Configuration/PlatformOptions.cs), [PresenceOptions.cs](src/Rfid.Platform.Core/Presence/PresenceOptions.cs) e [InsightOptions.cs](src/Rfid.Platform.Core/Insights/InsightOptions.cs).

Para publicar:

```bash
dotnet publish src/Rfid.Platform.Host -c Release -o publicado
# ARM de 32 bits, com o runtime junto
dotnet publish src/Rfid.Platform.Host -c Release -r linux-arm --self-contained true -o publicado-arm
```

## Limites conhecidos

- A conexão com leitor físico ainda não foi testada em hardware. O simulador passa pelo mesmo caminho a partir da fila de leituras.
- Os executáveis ARM do edge rodaram em emulador, com o simulador de leituras. Dentro de um leitor, ainda não. O da central só foi compilado.
- Se faltar energia no edge enquanto a central está fora do ar, perde-se até cerca de 1 minuto de leituras, que ainda não tinha ido para o disco.
- Se o edge ligar sem rede e com o relógio do aparelho errado, as leituras guardadas nesse período ficam com a hora errada. Configure NTP no leitor.
- O SDK da Impinj precisa de IPv6 ligado na máquina que se conecta ao leitor, mesmo com endereço IPv4.
- O Octane SDK 5.0.0 traz o SSH.NET 2024.1.0, que tem alertas de segurança (GHSA-mggc-4xg6-vcxf e GHSA-q939-rpr3-3284). A plataforma não usa a parte do SDK que depende dele (RShell).
- Uma instância por banco: o SQLite guarda o estado e a fila de entrega de um processo só.
