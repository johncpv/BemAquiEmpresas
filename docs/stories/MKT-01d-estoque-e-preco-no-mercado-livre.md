# MKT-01d — Estoque e preço no Mercado Livre: anúncio comum e anúncio com estoque por origem; preço recusado pelo canal como estado

| Campo | Valor |
|---|---|
| ID | MKT-01d |
| Título | O conector do Mercado Livre envia o estoque publicado e o preço publicado pelos dois caminhos do canal (anúncio comum e anúncio com estoque por origem) e trata o preço que o canal recusa como um **estado visível**, e não como falha a repetir |
| Tamanho | P |
| Marco | M2 — Estoque e preço |
| Status | Em revisão (implementada em 12/12/2026 contra respostas montadas, PR aberto; caminhos e códigos do canal a confirmar na documentação logada, D-01, e na MKT-01z) |
| Requisitos | [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípios 6 e 10), §6 e §8.2 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §3 (itens 4 e 5) e §4 (linhas Estoque, Preço e Limite de taxa) · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §1, §2.2, §2.3, §5.1 e §8 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §6 e §7 · [telas](../integracoes/marketplaces/04-telas.md) §5, §6 e §12 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §2 e §6 · [duvidas](../integracoes/marketplaces/duvidas.md) D-01, D-15 |
| Dependências | MKT-00g, MKT-00h, MKT-01c (anúncios do Mercado Livre) |
| Bloqueia | MKT-01z |
| Repositórios | ERP |
| Ordem | 4 do M2 |

> **Números do canal são configuração.** Caminhos, nomes de campo, limites e códigos de erro do Mercado Livre citados aqui vieram de trecho de busca (benchmark §4) e estão **a confirmar na documentação oficial**, logado, antes de codar. Entram em `Limits` e em `connector_settings`, nunca como constante do núcleo.

## User story
Como **lojista que vende no Mercado Livre**, quero **que o estoque e o preço dos meus anúncios sigam o sistema, qualquer que seja o tipo do anúncio, e que eu saiba quando o Mercado Livre não aceitou um preço**, para **não vender o que não tenho e não achar que o preço mudou quando não mudou**.

## Contexto (conferido no código em 03/12/2026)
- **Não há código do Mercado Livre nem do contrato do conector no repositório:** a busca por `mercadolivre`, `IMarketplaceConnector` e `MarketplaceToken` em `src/` não acha nada, e `src/Modules/` não tem a pasta `Marketplaces`. O contrato (`SetStockAsync`, `SetPriceAsync`, erros neutros, `Capabilities`, `Limits`) nasce na MKT-00a (02 §5.1); a pasta do conector, na MKT-01a.
- O precedente de cliente HTTP externo sem redirecionamento está em `src/BuildingBlocks/BemAqui.BuildingBlocks/Lookups/LookupsServiceCollectionExtensions.cs:22` e em `Webhooks/OutboundUrlGuard.cs:160` (`AllowAutoRedirect = false`), com lista de hosts permitidos em `OutboundUrlGuard.cs:47-51`.
- O que o núcleo já decide antes de chamar o conector é das MKT-00g e 00h: alvo, mínimo, coalescência, "só chama quando difere". O conector só traduz.
- O modelo guarda, por vínculo, `price_status` com os valores `InSync`, `Pending`, `Failed`, `BelowMinimum` e `Skipped` (02 §2.3): **não há valor para "recusado pelo canal"**.
- Pelo benchmark (§4, a confirmar): a quantidade fica no anúncio ou na variação; no anúncio com **estoque por origem** o campo de quantidade do anúncio é ignorado e há recurso próprio; anúncio com **automatização de preço** recusa a edição por API, e os campos de preço do anúncio estão sendo trocados por uma API de preços; o limite de taxa responde 429 e é principalmente por aplicativo.

## Glossário
- **Anúncio comum:** a quantidade é do anúncio ou da variação.
- **Anúncio com estoque por origem:** a quantidade é de um depósito (origem) do vendedor no canal; a do anúncio é ignorada.
- **Recusado pelo canal:** o canal não aceita a mudança por uma regra dele (preço automatizado, promoção ativa, faixa da categoria).
- **Resposta montada:** resposta de API escrita para o teste, sem dado real.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** uma empresa sem `marketplace_mercadolivre` liberado (com ou sem `marketplaces`), **quando** o estoque ou o preço muda, **então** nenhuma chamada ao Mercado Livre é feita, as contas do canal ficam somente leitura, e pedido do backoffice, pedido da API de integração e venda do PDV ficam idênticos aos de hoje; a história não tem migration fora do schema `marketplaces` (teste: conector sem chamadas; retrato das respostas).

### Estoque
2. **Dado** um anúncio comum sem variação, **quando** o núcleo chama `SetStockAsync`, **então** o conector envia a quantidade **absoluta** do anúncio e devolve sucesso só depois da confirmação do canal (teste: resposta montada).
3. **Dado** um anúncio com variações, **quando** envio o estoque de uma variação, **então** só aquela variação muda; as outras ficam como estão (teste: resposta montada conferindo o corpo enviado).
4. **Dado** um anúncio com **estoque por origem**, **quando** envio, **então** o conector usa o recurso de estoque por origem, na origem configurada na conta (`connector_settings`), e **nunca** escreve o campo de quantidade do anúncio; o tipo do anúncio é lido na importação (MKT-01c) e relido quando o canal responde que o caminho mudou (teste: resposta montada dos dois caminhos e da troca de tipo).
5. **Dado** um anúncio com estoque por origem e **mais de uma origem do vendedor**, sem origem escolhida na conta, **quando** envio, **então** não há chamada: `Skipped` com o motivo "Escolha a origem do estoque no Mercado Livre" e a ação que leva ao parâmetro da conta (teste: integração).
6. **Dado** anúncio atendido pelo centro do canal (Full, D-15), encerrado, pausado pelo canal ou em revisão, **quando** envio, **então** o conector devolve `Rejected` com o código neutro e a mensagem segura; o núcleo grava `Skipped` e não repete até o anúncio mudar (teste: resposta montada por situação).

### Preço
7. **Dado** um anúncio comum, **quando** o núcleo chama `SetPriceAsync`, **então** o conector envia o preço em reais com 2 casas pelo caminho de preço vigente do canal (campo do anúncio ou API de preços, escolhido por configuração do conector), por anúncio ou por variação (teste: resposta montada dos dois caminhos).
8. **Dado** anúncio com automatização de preço, promoção do canal ativa ou preço fora da faixa que o canal aceita, **quando** o canal recusa, **então** o conector devolve `Rejected(code, safeMessage)` e o vínculo fica **"Recusado pelo canal"** (`price_status = RejectedByChannel`, com o código do motivo): **não** é falha, não gera nova tentativa nem alerta crítico, e só volta a tentar quando o alvo muda, o anúncio muda no canal ou a pessoa aciona "Reenviar preço" (teste: integração contando chamadas depois da recusa).
9. **Dado** um vínculo "Recusado pelo canal", **quando** abro o anúncio, **então** vejo o chip com texto, a frase do motivo em português ("O Mercado Livre controla o preço deste anúncio. Desligue a automatização de preço lá para o sistema voltar a atualizar.") e os três valores (Publicado, Tabela da conta, Mínimo); a lista ganha o filtro na aba "Com erro" sem contar como erro de integração na Saúde (teste: Vitest; integração da contagem).

### Erros e limites
10. **Dado** as respostas do canal, **quando** o conector as traduz, **então** "muitas chamadas" vira `RateLimited` com o tempo pedido e o escopo (conta ou aplicativo), autorização negada vira `Unauthorized`, anúncio inexistente vira `NotFound`, erro de servidor e tempo esgotado viram `Transient`; os limites e tempos são lidos de `Limits` e de `connector_limits` (teste: tabela de respostas montadas → erro neutro).

### Segurança
11. **[Segurança]** **Dado** uma chamada do conector, **quando** é montada, **então** usa só o token da conta dona, entregue pela fila em memória; o anúncio precisa pertencer àquela conta (anúncio de outra conta ou de outra empresa nunca é tocado, e o canal negaria); o cliente HTTP só fala com os hosts fixos do canal, sem seguir redirecionamento, e o cabeçalho de autorização não vai a log (teste: dois tenants e duas contas; tentativa de host fora da lista; canário do token no log).
12. **[Segurança]** **Dado** o que o canal devolve, **quando** é lido, **então** é não confiável: corpo acima do tamanho máximo, JSON inválido, número negativo ou sem sentido, campo ausente e texto com HTML são tratados sem derrubar a fila; a mensagem guardada e mostrada é só a `safeMessage`, de uma lista fixa por código, **nunca** o corpo bruto; nada do comprador passa por este caminho, e enviar estoque ou preço **não cria efeito fiscal nem financeiro** (teste: respostas montadas malformadas; varredura do que é gravado).
13. **[Segurança]** **Dado** o código, os testes e o seed, **quando** os testes de varredura rodam, **então** não há id de vendedor, de anúncio, token, credencial do aplicativo nem resposta real do Mercado Livre em lugar algum: só respostas montadas com dados fictícios; e o nome do canal só aparece na pasta do conector e no `ModuleCatalog` (teste: varredura do repositório; teste de arquitetura).

### Telas e ajuda
14. **Dado** as telas de anúncio (da MKT-00g e 00h), **então** esta história só acrescenta o chip "Recusado pelo canal", os motivos do Mercado Livre em português e o campo "Origem do estoque no Mercado Livre" nos parâmetros da conta (visível só quando a conta tem anúncio com estoque por origem), com `<Dica>`; os estados de carregando, vazio e erro são os daquelas telas; a 400 px o chip e a frase cabem no cartão; `Ajuda/canais-estoque-preco.md` e `Ajuda/canais-contas.md` atualizadas no mesmo commit; na recusa, o próximo passo oferecido é "Abrir o anúncio no Mercado Livre" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O conector traduz e não decide.** Alvo, mínimo, quando chamar e quando repetir são do núcleo. O conector não lê token, não grava em tabela e não conhece regra de negócio.
- **Valor absoluto, sempre.** Nunca diferença.
- **Recusa do canal por regra dele é estado, não falha.** Falha é o que pode dar certo na próxima tentativa.
- **Capacidades declaradas:** o conector informa que suporta variação, estoque por origem e o caminho de preço vigente, para o núcleo não ter condição por canal.
- **Tudo o que é do Mercado Livre mora em `Marketplaces.Infrastructure/Connectors/MercadoLivre/`.**
- **Chamadas só pela fila** (MKT-00d), em jobs com `tenantId`. Esta história não cria job.
- **Migration só aditiva:** um valor novo no `CHECK` de `price_status`.

## O que muda
- **Conector:** `SetStockAsync` e `SetPriceAsync` do Mercado Livre, tradução de erros, `Capabilities` e `Limits`.
- **Modelo:** valor `RejectedByChannel` em `published_states.price_status` e o código do motivo; chave `stock_origin_id` em `channel_accounts.connector_settings`, validada pelo conector.
- **Contratos, eventos, permissões, jobs:** nada novo (`marketplaces.edit` para escolher a origem e reenviar).
- **Front:** chip, motivos e o campo da origem; OpenAPI e cliente gerado.

## Telas e estados
- **Anúncio** (`/app/canais/anuncios/$id`) e **lista** (`/app/canais/anuncios`): chip "Recusado pelo canal" com o motivo e "Abrir o anúncio no Mercado Livre".
- **Conta do canal → Parâmetros** (`/app/canais/contas/$id`): "Origem do estoque no Mercado Livre".

## Plano de testes
- **Contrato do conector, `MercadoLivreStockPriceConnectorTests`:** respostas montadas para anúncio comum, com variação, com estoque por origem, troca de tipo, Full, encerrado, preço aceito, preço recusado (cada motivo), 429 por conta e por aplicativo, 401, 404, 5xx, corpo malformado e corpo grande.
- **Integração (Testcontainers):** recusa de preço sem nova tentativa; "Reenviar preço"; mais de uma origem sem escolha; dois tenants e duas contas; canário do token.
- **Varredura:** nenhum dado real; nome do canal só no conector.
- **Vitest:** chip, motivos e campo da origem.
- **Homologação com usuário de teste:** fica para a MKT-01z.

## Fora do escopo
- O cálculo do estoque e do preço publicados (**MKT-00g** e **MKT-00h**) e a importação dos anúncios e do tipo deles (**MKT-01c**).
- Mapear vários depósitos do ERP para várias origens do canal.
- Criar, pausar ou encerrar anúncio; campanhas e promoções do canal.
- Desligar a automatização de preço pelo ERP.
- E2E e homologação (MKT-01z).

## Pontos em aberto
- **Documentação oficial não lida (D-01 e benchmark §6).** Premissa: desenvolvimento contra respostas montadas; caminhos e códigos conferidos na documentação logada antes de codar e de novo na homologação.
- **Estado "Recusado pelo canal".** O modelo (02 §2.3) e os fluxos (§7) usam `Failed` "sem repetir até o alvo mudar"; o benchmark (§3, item 4) pede estado próprio. Premissa: valor novo `RejectedByChannel`, para a Saúde não contar recusa como falha.
- **Origem do estoque quando o vendedor tem mais de uma.** Não está no modelo nem em duvidas.md. Premissa (a mais segura): não envia até a pessoa escolher a origem da conta; uma origem por conta.
- **Qual caminho de preço vale.** Premissa: configuração do conector, trocável sem código quando o canal desligar os campos antigos.
- **Estoque no centro do canal (D-15).** Premissa: nunca recebe estoque.
- **Limite de taxa por aplicativo (02 §10, ponto 3).** Decisão (revisão M3): o 429 do canal é por aplicativo (F3) e pausa o aplicativo, **exceto** o da leitura e da escrita do estoque por origem (`/user-products/*/stock`), que tem limite próprio (F12, 100 por minuto): ele adia só o pedido (escopo `Resource`), sem pausar conta nem aplicativo. Para não chegar ao 429, a fila reserva cada leitura numa cota própria do aplicativo no catálogo (90 por minuto, somadas todas as empresas).
- **User Product no hash do anúncio (revisão B4).** Fica como está: guardar o User Product muda a impressão do anúncio uma vez, e as recusas guardadas podem ser tentadas de novo uma vez.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M2) e do benchmark. | Claude |
| 12/12/2026 | 1.0 | Implementada: escrita do conector (anúncio, variação e estoque por origem com x-version; preço pelo campo do anúncio ou pela API de preços, por configuração), recusa por motivo, parâmetro "Origem do estoque" (connector_settings), reenvio dos recusados ao escolher a origem, "Abrir o anúncio no {canal}". `RejectedByChannel` do preço e do estoque já vieram da MKT-00h/00g2: esta história não mexe no CHECK. Recusa de estoque fica "Recusado pelo canal" (como na 00g2), não `Skipped`. | Claude |
| 12/12/2026 | 1.1 | Revisão do PR #450. A1: escrita aceita com resposta acima do teto vale pelo status, sem eco (e o teto das escritas é o do anúncio). M1: no estoque por origem, a base lê antes a quantidade da origem escolhida (`ReadStockAsync`) e compara com ela; sem ela, nada de "Em dia" e a comparação é com o último aceito (ou zero), passando pelo disjuntor; anúncio que passou a estoque por origem depois da importação é recusado até a próxima importação. M2: com variação, só o User Product da variação. M3: cota própria da leitura do estoque por origem e 429 desse recurso só adia o pedido. M4 e B1/B2: escolher a origem só grava a conta e pede a conferência (pela fila); a recusa guarda o código (`stock_reject_code`), e a por falta da origem vale só enquanto a origem não muda. B3: chamadas não feitas voltam ao orçamento também na falha. B5: `price.invalid` é recusa genérica. B6: a faixa "Escolher a origem do estoque" só aparece com a recusa `stock_origin_required`. | Claude |
