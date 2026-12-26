# RFID Hub para leitores Impinj

Transforma as leituras cruas de leitores RFID da Impinj em eventos que a sua API entende: **a tag entrou, mudou de zona, saiu**. Vem com painel, relatórios, filtro de ignore e avisos quando algo está estranho.

Backend em C#, painel em HTML, CSS e TypeScript, em cima do Octane SDK. Além da plataforma, o repositório tem [nove samples](samples/) pequenos, para aprender o SDK ou pegar só o pedaço que você precisa.

![Painel com as tags em cada zona, o tráfego e o que pede atenção](platform/docs/painel.png)

## Ver funcionando, sem leitor

Precisa do [.NET 9 SDK](https://dotnet.microsoft.com/download) (ou mais novo) e do [Node.js 20+](https://nodejs.org), usado só para compilar o painel.

```bash
git clone https://github.com/LucasDiasJorge/Impinj-Octane-Implementation.git
cd Impinj-Octane-Implementation/platform/src/Rfid.Platform.Host
dotnet run --launch-profile Demo
```

Abra http://localhost:5080. A demonstração simula uma doca e um estoque, com problemas de propósito: tags paradas, um EPC repetido, uma antena que falha. Os avisos começam a aparecer em cerca de um minuto.

## O que ele resolve

| O problema | O que o hub faz |
|------------|-----------------|
| O leitor repete a mesma tag dezenas de vezes por segundo | Envia só o que mudou. Na demonstração, 99% das leituras param aqui |
| Crachás, paletes e tags de outra empresa entram no meio | [Filtro de ignore](platform/README.md#filtro-de-ignore) por EPC, empresa, antena, sinal e mais, com prévia do que a regra pegaria |
| Tag que só passou perto vira entrada falsa | Exige confirmação, e [aprende o ritmo de cada tag](platform/README.md#presença) antes de dizer que ela saiu |
| A sua API caiu | Os eventos esperam em disco e saem em ordem quando ela volta |
| Ninguém percebe que uma antena parou | [13 tipos de aviso](platform/README.md#insights), alguns com uma regra pronta para aplicar |
| O gerente quer números | [Nove relatórios](platform/README.md#relatórios), com período livre e CSV |
| O leitor fica longe | Antenas, potência e filtro mudam [à distância](platform/README.md#configurar-à-distância), pelo painel ou pela API |

## Como funciona

```mermaid
flowchart LR
    leitor["Leitor Impinj"] -.-> edge["<b>rfid-edge</b><br/>opcional, no leitor<br/>ou ao lado dele"]
    leitor -->|leituras| central["<b>rfid-platform</b><br/>a central"]
    edge <-.->|leituras filtradas<br/>e configuração| central
    central -->|entrou, mudou, saiu| api["Sua API"]
    central --> painel["Painel e relatórios<br/>no navegador"]
```

- **A central** decide tudo: presença, filtro, avisos, relatórios e entrega. Roda em uma máquina da sua rede e se conecta direto ao leitor.
- **O edge** é opcional. É um programa enxuto que só fornece leituras, guarda o que leu se a rede cair e se recupera sozinho se algo quebrar.

Para usar com o seu leitor, siga [Rodando com leitor](platform/README.md#rodando-com-leitor). O [README da plataforma](platform/README.md) tem todo o resto: instalação como serviço, formato dos eventos, API e segurança.

## Samples

Cada um mostra uma coisa só e roda com `dotnet run -- <ip-do-leitor>`:

| Sample | O que mostra |
|--------|--------------|
| [read-process-data](samples/read-process-data/) | O básico do SDK, passo a passo. **Comece por aqui** |
| [near-at-hand](samples/near-at-hand/) | Ler o TID junto com o EPC, com FastID |
| [gpo-find-tag](samples/gpo-find-tag/) | Acionar uma saída (cancela, alarme) quando uma tag específica aparece |
| [gpo-find-prefix](samples/gpo-find-prefix/) | Contar as leituras de cada tag de um prefixo |
| [tag-counter-prefix](samples/tag-counter-prefix/) | Contar tags únicas ao vivo |
| [inventory-to-csv](samples/inventory-to-csv/) | Fazer um inventário e exportar para CSV |
| [report-server-rule](samples/report-server-rule/) | Enviar leituras para uma API, sem repetir a mesma tag |
| [write-tag-data](samples/write-tag-data/) | Gravar um EPC novo. **Sobrescreve a tag** |
| [structured](samples/structured/Service/) | O mesmo envio, com injeção de dependência e fila |

As opções de cada um, dicas de potência e sessão e os erros mais comuns estão no [README dos samples](samples/README.md).

## O que tem em cada pasta

| Pasta | Conteúdo |
|-------|----------|
| [`platform/`](platform/) | A plataforma: central, edge, painel e testes |
| [`samples/`](samples/) | Os exemplos do SDK. A plataforma não depende deles |
| [`src/Impinj.Helpers`](src/Impinj.Helpers/) | O `ReaderSession`, que abre e fecha a conexão com o leitor. Usado pelos dois |

## Situação atual

A plataforma tem 219 testes automatizados e foi exercitada com leituras simuladas, inclusive derrubando a rede, a API e o próprio edge. **Ainda não foi validada com um leitor físico.** Se você testar com um, conte como foi em uma [issue](https://github.com/LucasDiasJorge/Impinj-Octane-Implementation/issues).

## Contribuindo

Tem um caso de uso que não está aqui? Manda um PR, sem muito formalismo. Um sample novo é uma pasta em `samples/` com um `Program.cs` curto que mostre uma coisa só.

## Licença

MIT. Faz o que quiser com isso; se ajudou, deixa uma star. O Octane SDK, baixado pelo NuGet, é da Impinj e tem [licença própria](https://support.impinj.com/hc/en-us/articles/115000472090-Software-End-User-License-Agreement).
