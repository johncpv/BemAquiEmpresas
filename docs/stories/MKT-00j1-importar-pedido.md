# MKT-00j1 — Importar pedido

| Campo | Valor |
|---|---|
| ID | MKT-00j1 |
| Título | Com "Importar pedidos" ligada, o aviso do canal dispara a reconsulta e o pedido relido vira **Pedido do canal**: um espelho no módulo de canais e, com todas as linhas vinculadas, um pedido de venda pago fora, com reserva na hora, chave externa `<canal>:<conta>:<id>` e retomada segura em caso de falha |
| Tamanho | M |
| Entrega | M2 — Pedidos e resultado previsto |
| Status | Done (08/12/2026; D-07, D-08 e D-10 aceitas; desvios de implementação no Change Log) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.1, §2.2, S-2, S-3, A-1, A-4, A-5, A-6, A-10, U-1 e §6 · [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípios 1, 3, 4 e 7), §2.3, §5 e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.4, §2.6, §4, §5.2, §5.3, §6 e §10 (pontos 4 e 5) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §1.2, §4 e §8 · [telas](../integracoes/marketplaces/04-telas.md) §2, §7 e §8 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §5 e §8 · [duvidas](../integracoes/marketplaces/duvidas.md) D-07, D-08, D-10 · ADR 0031 (webhooks de entrada, com o adendo da A-12) |
| Dependências | MKT-000, MKT-00a (módulo, contas e conector), MKT-00c2 (avisos: caixa de entrada e roteamento), MKT-00d1 (fila de chamadas), MKT-00e1 e MKT-00e2 (anúncios e vínculos), MKT-00i1 e MKT-00i2 (pedido pago fora no Vendas) |
| Bloqueia | MKT-00j2, MKT-00k1, MKT-00l, MKT-00n, MKT-00o, MKT-00g1, MKT-00g2, MKT-01e |
| Repositórios | ERP |
| Ordem | 3 do M2 |

> **Texto de tela.** **Pedido do canal**; a chave da conta é **"Importar pedidos"**. O pedido de canal **nunca é recusado**: ele já foi vendido. Situações da conta: "Pausada" (só por pessoa), "Acesso vencido", "Canal não liberado" (revisão §6).

> **Recorte.** Esta história leva o pedido **com todas as linhas vinculadas** do canal até o pedido de venda. O comprador com documento, a linha sem vínculo, as saídas do "Vendido sem saldo", o carrinho e o pedido despachado pelo centro do canal são da MKT-00j2; até ela entrar, esses casos ficam **visíveis no espelho**, nunca perdidos.

## User story
Como **dono ou auxiliar de uma loja que vende em marketplace**, quero **que cada pedido do canal entre sozinho no sistema, já segurando o estoque**, para **não redigitar pedido e não vender a mesma peça em outro lugar**.

## Contexto (conferido no código em 03/12/2026)
- O pedido de venda pago fora nasce pelo `IExternallyPaidOrders.ImportAsync` da MKT-00i1, com a reserva do disponível da MKT-00i2. Hoje o Sales só expõe leitura: `ISalesOrderLookup.FindByExternalAsync(origin, sourceAppId, externalId)` (`src/Modules/Sales/BemAqui.Sales.Contracts/SalesOrderContracts.cs:39-49`).
- O cliente do pedido de venda é obrigatório (`Sales.Domain/SalesOrder.cs:48`) e a linha exige produto e item (`:215-217`): **não existe pedido sem cliente nem linha sem produto**.
- A origem `Marketplace` do pedido existe no enum e **não é usada por código algum** (a busca em `src/Modules` só acha as definições dos enums); o índice único é `(origin, source_app_id, external_id)`, com `external_id` de até 80 caracteres (`Sales.Infrastructure/SalesOrderConfigurations.cs:25` e `:36-37`).
- A reserva de documento é do `ISalesReservations` (`Inventory.Contracts/Reservations.cs:99-118`); o contrato recusa item de kit (quem chama explode o kit, `SalesReservationsContract.cs:22-27`) e exige transação aberta do chamador (`:55-61`).
- O cadastro de terceiros só marca como dado pessoal o documento, o e-mail, o telefone e as notas (`src/Modules/Parties/BemAqui.Parties.Domain/Party.cs:20-22`, `:45-49`, `:59-60`); nome e endereço não são marcados, e a decisão sobre isso (S-7) é pré-condição da MKT-00j2. Não há coluna de origem do cadastro além de `ImportSource` (`:67-68`). Criar cliente por contrato só existe na importação por planilha (`Parties.Contracts/PartyImport.cs`).
- O módulo `Marketplaces` ainda não existe (`src/Modules/` não tem a pasta); nasce na MKT-00a. Os avisos chegam pela caixa de entrada no catálogo e um job os leva à empresa (S-3, MKT-00c2); a rota de avisos não abre o banco da empresa.

## Glossário
- **Espelho:** a linha de `marketplaces.channel_orders`, com o que é do canal (situação, pendências, comprador mínimo).
- **Reconsulta:** reler o pedido no canal com a credencial da conta dona. O aviso só diz o que reler.
- **Chave externa:** `<canal>:<conta>:<id>`, o texto que identifica o pedido no Vendas (A-4).
- **Comprador provisório:** o terceiro que o módulo cria para o pedido existir no Vendas, sem dado pessoal, até a MKT-00j2 tratar o comprador.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** a varredura única "módulo desligado, nada muda" da MKT-00a (A-13), **quando** esta história entra, **então** a varredura ganha o caso "aviso de pedido sem módulo": aviso de canal para empresa sem `marketplaces` liberado é gravado como `Ignored` ("Módulo não liberado"), nenhum job roda, e pedido do backoffice, pedido da API de integração, venda do PDV e cadastro de terceiros se comportam como hoje; a migration só cria tabelas no schema `marketplaces` e colunas anuláveis em `parties.parties` (teste: caso novo na varredura da MKT-00a, sem retrato próprio; migration sobre cópia).

### Chave "Importar pedidos" e situação da conta (U-1)
2. **Dado** uma conta nova, **quando** é conectada, **então** "Importar pedidos" nasce **desligada** e o roteiro de conexão oferece "Ligar a importação de pedidos" como próximo passo, com a frase "A partir de agora, cada pedido pago no canal entra aqui e segura o estoque"; ligar e desligar exige `marketplaces.edit` e é auditado (teste: integração; Vitest).
3. **Dado** "Importar pedidos" desligada, **quando** chega aviso de pedido ou a varredura roda, **então** nada é relido nem gravado (aviso `Ignored`, "Importação desligada"); **quando** a chave é ligada, **então** só viram pedido de venda os pedidos **criados no canal a partir daquele momento**; os que já estavam abertos entram só no espelho, somente leitura, com o selo "Anterior à importação", para o estoque não ser baixado duas vezes (teste: integração com pedido de antes e de depois).
4. **Dado** conta "Pausada", com "Acesso vencido" ou com "Canal não liberado", **quando** chega aviso, **então** é `Ignored` com o motivo e a varredura recupera os pedidos do intervalo quando a conta volta a "Conectada" (teste: integração por situação).

### Reconsulta
5. **Dado** um aviso, a varredura ou "Buscar pedido" pela tela, **quando** o `FetchOrder` executa, **então** o pedido é **relido no canal** com a credencial da conta dona e nada é gravado a partir do corpo do aviso; dez avisos do mesmo pedido viram uma reconsulta (`coalesce_key = order:<id>`), e duas reconsultas do mesmo pedido nunca rodam ao mesmo tempo (fila serializada por conta, tipo e chave, A-1) (teste: integração com o conector de teste).
6. **Dado** um recurso que o canal nega ou que é de outro vendedor, **quando** relido, **então** nada é gravado e o pedido de reconsulta termina sem nova tentativa, contando para o alerta de avisos recusados (a memória curta do recurso negado é da MKT-00c2, S-2) (teste: conector devolvendo `NotFound` e vendedor trocado).

### Espelho e idempotência
7. **Dado** o pedido relido, **quando** gravo, **então** o espelho é criado ou atualizado pelo único `(conta, id do pedido no canal)`; com o `raw_hash` igual ao gravado, a execução para sem efeito; duas execuções ao mesmo tempo deixam um espelho e um pedido de venda (teste: reimportar não cria linha nem evento; integração em paralelo).
8. **Dado** o pedido de venda a criar, **quando** monto a chave externa, **então** ela é `<canal>:<conta>:<id>` (A-4), em que `<conta>` é o identificador estável da conta no canal; **duas contas do mesmo canal** (ou dois canais) com o mesmo id de pedido geram dois espelhos e dois pedidos de venda; a chave que passaria de 80 caracteres é erro do conector, com alerta, e nunca é cortada (teste: integração com dois conectores de teste e duas contas).
9. **Dado** o modelo de dados desta história (A-10), **quando** a migration roda, **então** as pendências do pedido e os membros de carrinho ficam em **tabelas** (`channel_order_pendings`, `channel_order_members`), não em jsonb; o tipo da linha do pedido e o tipo da pendência são texto conferido no domínio, sem `CHECK` fechado; e o cursor da varredura de pedidos fica em tabela própria, fora da linha auditada da conta (teste: migration; teste de domínio recusando tipo desconhecido; auditoria da conta sem ruído do cursor).

### Linhas, pedido de venda e reserva
10. **Dado** linha de anúncio ou variação com vínculo confirmado, **quando** resolvo, **então** uso o produto do vínculo, a quantidade × quantidade por unidade vendida, o preço do canal dividido pela mesma quantidade (com a sobra de centavo no desconto), o preço de tabela da conta e o mínimo, e guardo no espelho a cópia de `units_per_sale` do momento (teste: unidade com caixa de 6).
11. **Dado** todas as linhas vinculadas e um pedido **pago**, **quando** importo, **então** o `IExternallyPaidOrders.ImportAsync` cria o pedido de venda `Paid`, com a origem `Marketplace`, o canal de venda `Marketplace`, a fonte, a conta e o número do canal, a reserva feita **na mesma transação** e o comprador provisório; o espelho recebe `sales_order_id` e `sale_id` (teste: integração).
12. **Dado** um pedido **ainda não pago** no canal, **quando** importo, **então** nasce `Open` com a reserva, e a reconsulta seguinte que o vê pago chama `MarkPaidAsync`; o job de expiração de reservas não o cancela (A-6, MKT-00i2); pedido relido com situação nova só aplica a transição que falta, e o pedido de venda **nunca é editado** (teste: integração com as duas reconsultas e com `HoldUntil` vencido).
13. **Dado** falta de saldo ou preço abaixo do mínimo, **quando** importo, **então** o pedido **entra mesmo assim** (D-07, D-08) e as marcas devolvidas pelo Vendas viram pendências do espelho (`SoldWithoutStock`, com as faltas por produto, e `SoldBelowMinimum`, com a diferença); as saídas de cada pendência são da MKT-00j2 (teste: integração).
14. **Dado** um pedido que esta história ainda não leva ao Vendas (linha sem vínculo, carrinho, despachado pelo centro do canal), **quando** importo, **então** o espelho é gravado com a pendência correspondente e **aparece na lista de pedidos do canal** com o motivo; nenhum pedido relido fica sem linha visível (A-6: nenhum pedido some) (teste: integração por caso, conferindo a listagem).
15. **Dado** a importação concluída, **quando** termina, **então** publica `ChannelOrderImported(ChannelOrderId, AccountId, Channel, SalesOrderId?, Pending[])`, só com ids e códigos (teste: integração do evento).

### Falha
16. **Dado** erro em qualquer passo, **quando** acontece, **então** a transação daquele passo é desfeita e a reconsulta volta à fila com espera crescente; com o espelho gravado e o pedido de venda não, a execução seguinte retoma do ponto certo; esgotadas as tentativas, fica `DeadLettered` com alerta **crítico** "Não foi possível importar o pedido {número do canal}" e "Tentar de novo"; o teto de pendentes da fila vira uma varredura, nunca descarte (S-2) (teste: integração com falha injetada em cada passo).

### Segurança
17. **[Segurança]** **Dado** as rotas do módulo (lista de pedidos do canal, detalhe do espelho, "Buscar pedido", "Tentar de novo", a chave "Importar pedidos"), **quando** recebem o id de pedido, conta ou anúncio de **outra conta** ou de **outra empresa**, **então** respondem 404 igual ao de id inexistente; "Buscar pedido" só relê com a credencial da conta da rota; um aviso com o vendedor de outra empresa nunca faz o pedido de uma aparecer na outra (teste: integração com dois tenants e duas contas).
18. **[Segurança]** **Dado** o dado do comprador, **quando** trafega, **então** **não** aparece em `sync_requests.payload`, `health_events.data`, evento de domínio, webhook de saída, notificação, título de página, mensagem de erro nem log; nesta história o que se guarda do comprador é o id no canal e o apelido (`buyer_nickname`, `[PersonalData]`, só no espelho), e o comprador provisório é um terceiro **sem dado pessoal** (nome de rótulo "Comprador do canal", origem e id no canal); a API devolve o comprador **mascarado** para todos até a MKT-00o (teste: canário de nome, documento e endereço no log e no outbox; conferência das colunas do terceiro criado).
19. **[Segurança]** **Dado** o que o canal devolve, **quando** é lido, **então** é não confiável: moeda diferente de BRL, quantidade ou valor negativo, mais de 200 linhas, texto maior que a coluna ou com HTML, e soma das linhas que não fecha com o total são recusados ou saneados com registro, sem gravar pela metade; e a importação **não emite nota, não cria título, não baixa recebível e não cancela nada no canal**: além do pedido e da reserva, só a venda do que o canal já vendeu (teste: respostas montadas malformadas).

### Telas, ajuda e acessibilidade
20. **Dado** a lista de pedidos do canal e o detalhe do pedido, **quando** abro, **então** vejo o que veio do canal (número, situação lá, valor, "Pago no canal"), a situação da importação com texto e ícone ("Importado", "Só no espelho: {motivo}", "Anterior à importação", "Não foi possível importar") e "Buscar pedido" pelo número do canal; estados de carregando (esqueleto), vazio ("Nenhum pedido do canal ainda. Ligue 'Importar pedidos' para começar.", com "Ligar a importação") e erro ("Não foi possível carregar os pedidos do canal", com "Tentar de novo"); a 400 px as linhas viram cartões com a situação no topo; `Ajuda/canais-pedido.md` e `Ajuda/canais-contas.md` escritas ou atualizadas no mesmo commit, com `<Dica>` em "Importar pedidos" e "Só no espelho"; ligada a chave, o próximo passo oferecido é "Ver os pedidos do canal" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O canal é a verdade do que aconteceu lá.** Aviso só dispara reconsulta; a reconsulta é idempotente pelo único de cada tabela.
- **Nenhum pedido some (A-6).** Todo pedido relido tem espelho, e todo espelho aparece na lista, com o motivo quando não virou pedido de venda.
- **Chave externa com a conta (A-4):** `<canal>:<conta>:<id>`. A origem `Marketplace` é do pedido pago fora; não há aplicativo conectado com essa origem.
- **A prevenção de vender o que não tem** começa aqui: reserva na importação. O envio de estoque (M3) vem depois e depende desta chave ligada.
- **Pedido relido com situação nova** só aplica a transição que falta; o pedido de venda nunca é editado.
- **Sem dado pessoal do comprador no cadastro** nesta história. O que vem do canal além do apelido fica em memória e é descartado.
- **Jobs com `tenantId`**, fila `channels`, pedido com a maior prioridade.
- **Migration só aditiva.**

## O que muda
- **Tabelas (schema `marketplaces`, 02 §2.4):** `channel_orders`, `channel_order_lines`, `channel_order_pendings`, `channel_order_members`, `channel_shipments` (só o que a importação lê: modo, prazo, situação), `account_order_cursors`. `IAuditable` em `channel_orders`. Em `channel_accounts`: `orders_enabled` (bool, padrão `false`) e `orders_enabled_at`.
- **Colunas em `parties.parties`:** `origin`, `origin_channel`, `origin_external_id` (todas null) e índice único parcial `(origin_channel, origin_external_id)`.
- **Contratos:** `Parties.Contracts.IChannelBuyers.EnsureProvisionalAsync` (novo). Consumidos: `IExternallyPaidOrders`, `ISalesOrderLookup`, `IPriceResolver`, `IMinimumPrices`, `IKits`, `ISellableProducts`.
- **Eventos (`Marketplaces.Contracts`):** `ChannelOrderImported`. Só ids e códigos.
- **Saúde:** `OrderImportFailed`, `WebhookGap`.
- **Endpoints (`/api/v1/marketplaces`):** lista de pedidos do canal, detalhe do espelho, "Buscar pedido", "Tentar de novo", chave "Importar pedidos".
- **Permissões (do módulo):** `marketplaces.view` (ver), `marketplaces.edit` ("Buscar pedido", "Tentar de novo", a chave).
- **Front:** lista de pedidos do canal, aba do canal no detalhe do pedido (Resumo), a chave na conta e no roteiro; OpenAPI e cliente gerado.

## Telas e estados
- **Pedidos do canal** (`/app/canais/pedidos`): pedido, conta, valor, situação no canal e situação da importação, com "Buscar pedido".
- **Pedido** (`/app/loja/pedidos/$id`): aba do canal com o Resumo do que veio de lá.
- **Conta do canal → Parâmetros** (`/app/canais/contas/$id`): a chave "Importar pedidos", a primeira das três.

## Plano de testes
- **Unidade:** resolução de linha (quantidade por unidade, rateio do centavo), montagem da chave externa, saneamento das entradas.
- **Integração (Testcontainers, conector de teste), `ChannelOrderImportTests`:** aviso → reconsulta; coalescência e serialização; hash igual; paralelo; duas contas e dois canais com o mesmo id; chave ligada e desligada; pedido anterior à importação; conta em cada situação; pago e não pago; sem saldo; abaixo do mínimo; casos que ficam só no espelho; falha em cada passo; IDOR entre contas e entre empresas; canário de dado pessoal; entradas malformadas.
- **Regressão:** caso "aviso de pedido sem módulo" na varredura única da MKT-00a; classes do pedido de venda, da API de integração, do PDV e de terceiros.
- **Arquitetura:** `Marketplaces` só por `*.Contracts`; nome de canal só na pasta do conector.
- **Vitest:** lista de pedidos do canal, a chave, situações, estados e 400 px.

## Fora do escopo
- O que o Vendas grava (**MKT-00i1**, **MKT-00i2**). O conector do Mercado Livre (**MKT-01e**).
- Comprador com documento, linha sem vínculo, saídas do "Vendido sem saldo" e do "Vendido abaixo do mínimo", carrinho e pedido do centro do canal: **MKT-00j2**.
- Cancelamento (**MKT-00k1**). Tarifas e título contra o canal (**MKT-00l**).
- Ver o dado completo do comprador, retenção e eliminação (**MKT-00o**).
- Nota, etiqueta, envio e entrega (**MKT-00p**, **MKT-01f**, **MKT-01g**, VND-02b).
- E2E (MKT-01z).

## Pontos em aberto
- **Fechado (revisão §2.2): tamanho.** A MKT-00j foi dividida em 00j1 (esta) e 00j2.
- **Fechado (A-4): colisão de id entre canais e entre contas.** A chave externa leva o canal e a conta.
- **Fechado (U-1): "sincronização desligada".** A chave é "Importar pedidos", a primeira das três.
- **Fechado (A-10): pendências e membros do carrinho** em tabela; cursor fora da linha auditada.
- **Fechado (A-6): pedido que não vira venda** nunca some: fica no espelho, visível na lista.
- **O que é `<conta>` na chave externa.** Premissa: o identificador do vendedor no canal, estável mesmo se a conta for desconectada e conectada de novo (o id interno da conta mudaria e o mesmo pedido entraria duas vezes). Cabe nos 80 caracteres com o prefixo de tipo da MKT-01e. A confirmar com a MKT-00b1.
- **Padrão de "Importar pedidos".** Premissa (a mais segura): nasce desligada e o roteiro propõe ligar.
- **Pedidos anteriores a ligar a importação.** Premissa: só viram pedido de venda os criados no canal depois de a chave ser ligada; os anteriores ficam no espelho, somente leitura. Não está em duvidas.md.
- **Comprador provisório.** O Vendas exige cliente. Premissa: terceiro criado pelo módulo, por canal e id do comprador, sem dado pessoal, até a MKT-00j2 (que depende da decisão S-7). Alternativa: segurar todo pedido no espelho até a 00j2, o que deixaria esta história sem efeito visível.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M3), como parte da MKT-00j, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): MKT-00j dividida em 00j1 (esta) e 00j2; entrega passa a M2; chave externa `<canal>:<conta>:<id>` (A-4); contrato neutro do Vendas (A-5); nenhum pedido some e o job de expiração ignora pedido de canal (A-6); pendências e membros do carrinho em tabela e cursor em tabela própria (A-10); chave "Importar pedidos" (U-1); vocabulário da revisão §6; retrato trocado por um caso na varredura única da MKT-00a (A-13); dependências com os ids novos. | Claude |
| 08/12/2026 | 1.0 | Implementada. Espelho `channel_orders` (linhas, pendências, membros do carrinho e envio em tabelas próprias), importação em passos com retomada segura (espelho → comprador provisório → pedido de venda pelo `IExternallyPaidOrders` → fechamento com pendências e `ChannelOrderImported`), varredura `orders.sweep` com janela sobreposta, "Buscar pedido" e "Tentar de novo", chave "Importar pedidos" na conta e no roteiro, telas Pedidos do canal e aba Canal do pedido, ajuda `canais-pedido.md` e `loja-pedido-canal.md`. Desvios: (1) o cursor da varredura usa `sync_cursors` (fora da linha auditada da conta) e não uma tabela própria; (2) o teto de avisos pendentes vira a varredura de pedidos por um membro `Overflow` no executor da fila; (3) retomar e reautorizar disparam a varredura pelo consumidor de `ChannelAccountStatusChanged`; (4) kit não é tratado (fica para a MKT-00j2); (5) falha do Vendas é tratada como transitória e, esgotadas as tentativas, o pedido vai a "Não foi possível importar" com alerta crítico na Saúde; (6) anonimizar o `OriginExternalId` do terceiro provisório fica para a MKT-00o; (7) não dá para desligar "Importar pedidos" com "Atualizar estoque" ligada. | Claude |
| 08/12/2026 | 1.1 | Correções da revisão de segurança do PR #431. **A1:** o comprador provisório só é reaproveitado se estiver ativo, não excluído, não anonimizado e com o papel de cliente; senão o vínculo de origem é solto (`ReleaseOrigin`, sem mudar o índice) e nasce outro (vale também para o "sem-id"); anonimizar o terceiro solta a origem. Recusa de validação do Vendas vira estado final "Só no espelho: Recusado pelo pedido de venda: {motivo}", sem nova tentativa, com alerta crítico na Saúde; "Tentar de novo" reabre depois de resolver. **M1:** antes de rotear um espelho Pendente ou Com falha, procura o pedido de venda pela chave (`ISalesOrderLookup.FindByExternalAsync`) e o adota. **M2:** importado e cancelado/devolvido no canal abre a pendência "Cancelado no canal" com alerta e a ação "Cancelar o pedido de venda"; não cancela sozinho (efeito de estoque e financeiro exige confirmação). Limitação conhecida: a pendência não se resolve sozinha quando o pedido de venda é cancelado depois. **M3:** "Anterior à importação" só na criação do espelho. **M4:** tetos iguais aos do Vendas (preço e frete até 9.999.999,99; quantidade × unidades por venda até 999.999, recusada pelo Vendas). Decisão: **total zero é recusado** no saneamento (o Vendas recusa total líquido ≤ 0), e fica no espelho mínimo com o motivo. **M5:** recusa do saneamento deixa espelho mínimo (número, situação, total; sem linhas nem comprador) com "Recusado: {motivo}"; cupom aceito quando 0 < itens + frete − total ≤ itens, enviado como desconto do pedido (coluna `order_discount`, migration aditiva). **M6:** job recorrente `marketplaces-orders-sweep` (a cada 30 min, por tenant) enfileira `orders.sweep` nas contas conectadas com a chave ligada; o aviso recusado pela fila também enfileira a varredura (sem teste dedicado: o caminho é o mesmo enfileiramento já coberto). **M7:** sem id do comprador o apelido não é gravado; `BuyerExternalId` é `[PersonalData]` e é anonimizado com o apelido. **B1:** página maior que o máximo não avança o cursor. **B2:** teto de 50 páginas por rodada, com a contagem na posição guardada; a próxima varredura continua dali. **B3:** reenvio de pedido que já existia com diferença abre "Diferente do pedido de venda" e as faltas de saldo. **B4:** "Tentar de novo" também para importado e pago no canal sem o pedido de venda pago, com alerta próprio. **B5:** `ToString` do retrato e da resposta do canal sem o comprador. **B6:** `ChannelOrderImported` só quando as pendências mudam. **B7:** a aba Canal do pedido usa o espelho da conta ativa. Contrato: `ChannelOrderListItem` ganha `pendingKinds`, `salesOrderPaid` e `canRetry`. | Claude |
