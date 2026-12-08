# MKT-00i1 — Pedido pago fora, no Vendas: origem, canal, preço e pagamento

| Campo | Valor |
|---|---|
| ID | MKT-00i1 |
| Título | O módulo Vendas ganha um contrato neutro de escrita para o **pedido pago fora** (serve ao marketplace agora e à loja virtual depois, sem nome de canal): o pedido nasce confirmado ou pago, com o preço praticado lá, vira venda no canal de venda informado, com a forma de pagamento do tipo novo "pago fora", sem título do ERP e sem mudar o pedido do backoffice nem o da API de integração |
| Tamanho | M |
| Entrega | M2 — Pedidos e resultado previsto |
| Status | Done (08/12/2026; premissas conservadoras nas D-07, D-08 e D-10, autorizadas pelo PO) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.1, §2.2, A-4, A-5 e A-9 · [Plano](../integracoes/marketplaces/00-plano.md) §1.3 (lacunas 3, 4, 5 e 13), §2.2 (princípios 4 e 5), §5 e §8 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §1, §4, §5.2 e §10 (pontos 4, 6, 7, 8 e 12) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §1.2 e §8 · [telas](../integracoes/marketplaces/04-telas.md) §7.1 e §8 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §8 · [duvidas](../integracoes/marketplaces/duvidas.md) D-07, D-08, D-10 · [VND-02a](VND-02a-pedido-de-venda-nucleo.md) · VND-02b-1 (separação, envio e entrega, sem fiscal) · ADR 0023, ADR 0052 §1 |
| Dependências | MKT-000 (portão do épico); VND-02a (concluída); VND-02b-1 (o próximo passo "Separar" e os estados depois de `Paid`). Não depende do módulo `Marketplaces` existir: é testada com um chamador de teste |
| Bloqueia | MKT-00i2, MKT-00j1, MKT-00k1, MKT-00l |
| Repositórios | ERP |
| Ordem | 1 do M2 (pode andar em paralelo com o M1) |

> **Só acréscimo, e sem nome de canal.** Tudo aqui é aditivo no `Sales`. Nenhuma regra do pedido criado por pessoa ou por aplicativo conectado muda; o caminho novo não tem rota HTTP. Tipos, métodos, colunas e mensagens do Vendas dizem "pago fora" e "fonte externa"; quem sabe o que é Mercado Livre é o módulo de canais.

## User story
Como **dono de uma loja que vende em marketplace**, quero **que o pedido pago lá vire um pedido de venda de verdade, com o preço que o comprador pagou**, para **separar, faturar e ver a margem dele como de qualquer outra venda, sem redigitar e sem o sistema cobrar de novo**.

## Contexto (conferido no código em 03/12/2026)
- O enum de origem do pedido já tem `Marketplace` (`src/Modules/Sales/BemAqui.Sales.Contracts/SalesOrderContracts.cs:25-32`). O comentário da linha 21 cita "marketplace" entre as origens de aplicativo conectado, mas **nenhum código usa a origem `Marketplace`** (a busca por `Marketplace` em `src/Modules` só acha os três enums: `SalesOrderOrigin`, `PriceChannel` e `SalesChannel`). A origem está livre para o pedido pago fora (A-4).
- A venda **não tem** o canal `Marketplace`: `SaleChannel` é `Pos`, `Online`, `Delivery`, `Table`, `ServiceOrder` (`Sales.Contracts/SalesContracts.cs:10-18`). A venda do pedido nasce com `SaleChannel.Online` fixo (`SalesOrderService.Payments.cs:155` e `:462`). A receita já é quebrada por canal (`SalesRevenueLine`, `SalesContracts.cs:289`), pela **data da venda** (A-9), e há rótulo por canal escrito à mão (`Finance.Application/SaleReceivablesConsumer.cs:107-111`).
- O pedido **nasce `Draft`** com o preço do resolvedor (`SalesOrderService.cs:66-137`; contexto só `DirectSale` ou `ConnectedApp`, `:522-524`); o preço enviado por aplicativo é ignorado (`SalesOrderService.PriceFloor.cs:309`). Confirmar relê o preço e pode responder 409 `price_changed` (`SalesOrderService.cs:287-295`), passa pelo portão do mínimo (`:313-319`), exige cliente cobrável para aplicativo (`:276-280`) e reserva **tudo ou nada** (`:328`, `:588-612`, 409 `insufficient_stock`).
- A idempotência é o índice único `(origin, source_app_id, external_id)` com nulos iguais, filtrado por `external_id IS NOT NULL` (`Sales.Infrastructure/SalesOrderConfigurations.cs:36-37`); `external_id` tem até 80 caracteres (`:25`); o mesmo id com outro corpo é 409 `external_id_conflict` (`SalesOrderService.cs:126-135`).
- O cliente do pedido é obrigatório (`Sales.Domain/SalesOrder.cs:48`, `Guid CustomerId`). A linha exige produto e item (`:215-217`). `BelowMinimum` abre fluxo de aprovação (`:78-102`).
- O Sales só expõe leitura do pedido (`ISalesOrderLookup`, `SalesOrderContracts.cs:39-49`); os eventos do pedido não levam dado pessoal (`:51-66`).
- `SalesOrderStatus` para em `Paid` (`SalesOrderContracts.cs:10-18`); `Picked` em diante são da VND-02b-1.
- As rotas da API de integração são as de `Sales.Endpoints/IntegrationOrderEndpoints.cs:75-95`.

## Glossário
- **Pedido pago fora:** pedido de venda cujo pagamento aconteceu num sistema de fora (um canal de venda, depois a loja virtual). Tem `external_source` preenchido e é criado só pelo contrato `IExternallyPaidOrders`.
- **Fonte externa:** texto curto que diz de onde veio (`external_source`), escolhido pelo chamador; o Vendas não interpreta.
- **Preço praticado:** o preço unitário que o comprador pagou lá. **Preço de tabela:** o que o resolvedor daria.
- **Chave externa:** o texto que identifica o pedido na fonte, opaco para o Vendas; no módulo de canais é `<canal>:<conta>:<id>` (A-4).

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** a varredura única "módulo desligado, nada muda" da MKT-00a (A-13), **quando** esta história entra, **então** a varredura ganha o caso "pedido pago fora ausente": criar, editar, confirmar, cobrar, pagar e cancelar pedido pelo backoffice, usar as rotas da API de integração e vender no caixa dão as mesmas respostas, estados, reservas, vendas, títulos e eventos; o JSON só ganha campos novos nulos ou com o padrão (teste: caso novo na varredura da MKT-00a, sem retrato próprio; `SalesOrderTests`, testes da INT-03 e do PDV sem alteração).
2. **Dado** todos os tenants, **quando** a migration roda, **então** só entram colunas anuláveis ou com padrão em `sales.orders`, em `sales.order_lines` e na tabela da venda; `sale_channel` nulo continua significando `Online`; nenhum índice de hoje muda (teste: migration sobre cópia).
3. **Dado** o valor novo `SaleChannel.Marketplace` e o **tipo de forma de pagamento novo `PaidExternally`**, declarado nesta história (e não na MKT-00l), **quando** os relatórios e consumidores de hoje rodam, **então** os números dos canais existentes não mudam, todo ponto que escolhe texto ou regra por canal ou por tipo de forma tem ramo para os novos, a tela de formas de pagamento do caixa **não** oferece a forma "Pago fora" e o consumidor de recebíveis de venda a **ignora** (teste: unidade que percorre todos os valores dos dois enums nos pontos de escolha; DRE e recebíveis de venda sem diferença).

### Contrato neutro (A-5)
4. **Dado** o contrato `Sales.Contracts.IExternallyPaidOrders`, **quando** os testes de arquitetura rodam, **então** nenhum tipo, método, campo, coluna, código de erro ou mensagem do `Sales` leva nome de canal ("marketplace" só aparece nos dois valores de enum que já existiam e no `SaleChannel` novo); a fonte, a conta e o número de fora entram como texto e id opacos (`external_source`, `external_account_ref`, `external_number`); e um segundo chamador de teste, com outra fonte ("storefront-test"), usa o mesmo contrato sem mudança no Vendas (teste: varredura de nomes; integração com dois chamadores).
5. **Dado** `ImportAsync` com um pedido **pago**, **quando** é chamado, **então**, numa transação do Sales, o pedido nasce com número `PV`, a origem informada pelo chamador entre as permitidas ao contrato (hoje `Marketplace`), `source_app_id` nulo, a chave externa, a fonte, a conta e o número de fora, o `sale_channel` informado e `paid_externally = true`, e vai direto a `Paid` **sem passar por `Draft` nem por `AwaitingPayment`**, com as transições gravadas na linha do tempo e o autor que o chamador informou (rótulo sem dado pessoal, como "Integração {canal} (conta {apelido})") (teste: integração).
6. **Dado** um pedido **ainda não pago** na fonte, **quando** importo, **então** nasce `Open` com o prazo informado; `MarkPaidAsync` depois o leva a `Paid` e vira venda **uma vez só**, mesmo chamado duas vezes ou em paralelo (teste: integração e reentrega).

### Preço e pagamento
7. **Dado** as linhas do pedido, **quando** importo, **então** `unit_price` é o **preço praticado**, `list_price` guarda o que o resolvedor daria (nulo sem preço) e `minimum_price` o mínimo do momento; o resolvedor **não** sobrescreve o preço, não há 409 `price_changed` e o desconto concedido lá entra como desconto do pedido (teste: integração com preço praticado diferente da tabela).
8. **Dado** preço praticado abaixo do mínimo, **quando** importo, **então** o pedido é gravado com `below_minimum_external = true`; `BelowMinimum` e os campos de aprovação do mínimo (PRC-04) **não** são tocados e nada é bloqueado (D-08) (teste: integração).
9. **Dado** pedido pago fora, **quando** vira venda, **então** não nasce título `SalesOrder` nem boleto, não há conferência de cliente cobrável, a venda tem o canal informado e um pagamento capturado na forma do tipo `PaidExternally` (rótulo "Pago no canal" quando a fonte é canal de venda), a receita entra pela **data da venda** como em qualquer venda (A-9), e nenhum recebível nasce no Financeiro por esta história (o título contra o canal é da MKT-00l) (teste: integração conferindo que nenhum título nasce e a data da receita).
10. **Dado** um pedido pago fora, **quando** alguém aciona "Gerar cobrança", "Registrar pagamento", edição de linhas, de cliente ou de preço, **então** responde 409 `external_order_readonly` com "Este pedido foi pago fora do sistema e não pode ser alterado aqui."; observação e termos continuam editáveis (teste: integração por ação).
11. **Dado** a reserva do pedido, **quando** importo nesta história, **então** vale a reserva de hoje (`ReserveAsync`, tudo ou nada, kit explodido nos componentes) e a falta de saldo volta ao chamador como **resultado** (`StockShortage`, com as faltas por item), sem gravar o pedido e sem exceção; a troca pela reserva do disponível, que grava sempre, é da MKT-00i2 (teste: integração com saldo suficiente e com falta).

### Idempotência e chave externa (A-4)
12. **Dado** o mesmo pedido importado de novo (mesma origem e chave externa), **quando** chega, **então** devolve o pedido existente com `Replayed = true`, sem pedido, reserva ou venda novos; dois envios ao mesmo tempo gravam um só (teste: integração em paralelo).
13. **Dado** a chave externa no formato `<canal>:<conta>:<id>` montada pelo chamador, **quando** importo o mesmo id de pedido vindo de **duas contas do mesmo canal** ou de **dois canais**, **então** são pedidos diferentes; a chave cabe nos 80 caracteres (recusa com erro de validação se passar, nunca corta), é tratada como texto opaco e o índice único de hoje não é alterado (teste: integração com dois chamadores e duas contas; chave de 81 caracteres).
14. **Dado** um pedido já importado e uma reimportação com linhas ou valores diferentes, **quando** chega, **então** o pedido **não é editado**: a resposta devolve o existente com a marca de divergência para o chamador tratar (teste: integração).

### Segurança
15. **[Segurança]** **Dado** o contrato `IExternallyPaidOrders`, **quando** os testes de arquitetura rodam, **então** só os módulos da lista permitida o referenciam (hoje, `Marketplaces`), não existe rota HTTP que o exponha, e origem, canal, fonte, "pago fora" e conta **nunca** vêm de corpo de requisição; pela API de pessoas e de aplicativos, pedido de outra empresa ou inexistente responde 404 igual, e filtrar a lista por conta de fora de outra empresa devolve vazio (teste: arquitetura; integração de IDOR).
16. **[Segurança]** **Dado** o que o chamador passa (que veio de fora), **quando** importo, **então** é validado como não confiável: quantidade maior que zero e dentro do teto, preço não negativo e com 2 casas, até 200 linhas, textos cortados no tamanho da coluna e sem HTML, cliente, produto e local existentes e ativos na empresa (senão a importação é recusada com erro de validação, sem gravar nada) (teste: integração com entradas malformadas).
17. **[Segurança]** **Dado** os eventos do pedido (`OrderCreated`, `OrderConfirmed`, `OrderPaid`, `OrderCancelled`), **quando** saem para um pedido pago fora, **então** têm os mesmos campos de hoje, sem dado pessoal, sem a chave externa e sem a conta de fora; e a importação **não emite nota, não cria título e não baixa recebível**: o único efeito além do pedido e da reserva é a venda de algo que já foi vendido e pago lá (teste: retrato do contrato dos eventos; integração conferindo o que não nasceu).

### Telas, estados e ajuda
18. **Dado** a lista e o detalhe do pedido, **quando** abro, **então** vejo o selo da fonte com o número de fora, "Pago no canal" com a data, o preço praticado com a diferença para a tabela e para o mínimo ("R$ 4,10 abaixo da tabela"), e as ações de cobrança e de edição ocultas; o filtro "Canal" da lista aceita `?canal=` e, sem pedido pago fora na empresa, filtro e coluna não aparecem; estados de carregando (esqueleto), vazio ("Nenhum pedido deste canal ainda", com "Ver contas do canal") e erro por bloco com "Tentar de novo"; a 400 px a lista segue em cartões com o selo no topo; `Ajuda/loja-pedidos.md`, `Ajuda/loja-pedido.md` e `Ajuda/loja-pedido-itens.md` atualizadas no mesmo commit; no pedido pago fora, o próximo passo oferecido é "Separar" (VND-02b-1) (teste: Vitest; integração da listagem; cobertura de ajuda).

## Regras de negócio e técnicas
- **Pedido pago fora é o que tem `external_source`**, criado pelo contrato. A origem `Marketplace` é dele; aplicativo conectado não a usa (A-4).
- **Contrato neutro (A-5).** O Vendas não conhece canal: recebe fonte, conta e número como dado opaco. A loja virtual reaproveita o mesmo contrato.
- **Máquina de estados:** entram duas transições de sistema, só pelo contrato: criação direta em `Open` ou em `Paid`, e `Open → Paid` por `MarkPaidAsync`. As demais seguem a VND-02a e a VND-02b-1; o cancelamento vindo de fora é da MKT-00k1.
- **A fonte é a verdade do preço e do pagamento.** O ERP guarda a diferença para a tabela e para o mínimo, e não bloqueia.
- **Sem cobrança do ERP.** Pago fora não gera título `SalesOrder`; o título contra o canal é de outra história.
- **A forma de pagamento do tipo novo nasce aqui**, porque a venda do pedido pago precisa dela; a MKT-00l fica só com o título.
- **Receita pela data da venda (A-9).** **Numeração:** a mesma do pedido (`PV`).
- **Migration só aditiva.** Enum novo gravado como texto.

## O que muda
- **Colunas (aditivas) em `sales.orders`:** `sale_channel` (texto null), `external_source` (até 40 null), `external_account_ref` (uuid null), `external_number` (até 40 null), `paid_externally` (bool, padrão `false`), `below_minimum_external` (bool, padrão `false`). Índice por `external_account_ref`.
- **Em `sales.order_lines`:** `list_price` (`numeric(18,2)` null).
- **Enums:** `SaleChannel.Marketplace`; `PaymentMethodType.PaidExternally`, com a forma de sistema "Pago fora" (não editável, fora do caixa) e o consumidor de recebíveis de venda ignorando-a.
- **Contratos:** `Sales.Contracts.IExternallyPaidOrders` (`ImportAsync`, `MarkPaidAsync`), `ExternallyPaidOrderImport`, `ExternallyPaidOrderImported`. `SalesOrderSummary` ganha `ExternalSource`, `ExternalAccountRef` e `ExternalNumber` (aditivo).
- **Eventos:** os mesmos de hoje, com os mesmos campos.
- **Permissões:** nenhuma nova (`sales.view` para ver).
- **Jobs:** nenhum (a expiração de reserva é da MKT-00i2).
- **Front:** selo, filtro e bloco de preço na lista e no detalhe do pedido; OpenAPI e cliente gerado.

## Telas e estados
- **Pedidos** (`/app/loja/pedidos?canal=`): filtro "Canal", coluna Canal com o selo e o número de fora.
- **Pedido** (`/app/loja/pedidos/$id`): cabeçalho com o selo e "Pago no canal"; no Resumo, o preço praticado com a diferença para a tabela e para o mínimo; ações de cobrança e de edição ocultas.

## Plano de testes
- **Unidade:** marcas de mínimo; máquina de estados com as transições novas; percurso dos valores de `SaleChannel` e de `PaymentMethodType`.
- **Integração (Testcontainers), `ExternallyPaidOrderTests`:** importar pago e não pago; `MarkPaidAsync` idempotente; preço praticado; abaixo do mínimo; falta de saldo como resultado; kit; reimportação; duas contas e dois canais com o mesmo id; chave longa; nenhum título; ações recusadas; entradas malformadas; IDOR; segundo chamador com outra fonte.
- **Regressão:** caso "pedido pago fora ausente" na varredura única da MKT-00a; `SalesOrderTests`, testes da INT-03 e da PDV-05; DRE e recebíveis de venda.
- **Arquitetura:** quem pode referenciar `IExternallyPaidOrders`; ausência de rota; nenhum nome de canal no `Sales`.
- **Vitest:** selo, filtro, bloco de preço, estados e 400 px.

## Fora do escopo
- Frete, endereço de entrega, prazo de despacho, forma de envio, reserva do disponível, venda sem baixa de estoque e a regra do job de expiração: **MKT-00i2**.
- O espelho do pedido, o comprador, a linha sem vínculo e os alertas: **MKT-00j1** e **MKT-00j2**.
- Cancelamento vindo do canal: **MKT-00k1**. Devolução de venda fora do caixa: **MKT-00k2**.
- Título contra o canal e tarifas: **MKT-00l**. Nota: **MKT-00p**, VND-02b-2.
- Qualquer mudança na API de integração e no caixa.
- E2E (MKT-01z).

## Pontos em aberto
- **Fechado (revisão §2.2): tamanho.** A MKT-00i foi dividida em 00i1 (esta) e 00i2.
- **Fechado (A-4): origem `Marketplace` usada por aplicativo conectado.** Não é: o critério que testava o aplicativo com essa origem saiu. A chave externa leva o canal e a conta.
- **Fechado (A-4): colisão de id entre canais (02 §10, ponto 4).** `<canal>:<conta>:<id>`, sem mexer no índice.
- **Fechado (A-5): nome do contrato.** Neutro, `IExternallyPaidOrders`, no lugar de `IChannelOrders`.
- **Fechado (item 4 da consolidação): forma de pagamento do tipo novo.** Declarada aqui, e não na MKT-00l.
- **Fechado (A-9): data da receita (D-14).** Pela data da venda, como o código faz hoje.
- **Fechado: canal na venda (02 §10, ponto 7).** Valor novo no enum e `sales.orders.sale_channel`.
- **O que é `<conta>` na chave.** O Vendas trata a chave como opaca; quem a monta é a MKT-00j1 (ver Pontos em aberto de lá).
- **Colunas `sold_without_stock` e de entrega** (02 §4 as punha na MKT-00j): ficam na MKT-00i2, porque quem as grava é o Vendas.
- **Linha sem produto (02 §10, ponto 6).** O pedido de venda só nasce com todas as linhas ligadas a produto; a saída para a linha sem vínculo é da MKT-00j2 (A-6).
- **Preço praticado abaixo do mínimo (D-08).** Premissa: vale o de fora, com a marca.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M3), como parte da MKT-00i, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): MKT-00i dividida em 00i1 (esta) e 00i2; entrega passa a M2 e depende da VND-02b-1; contrato neutro "pedido pago fora", sem nome de canal (A-5); chave externa `<canal>:<conta>:<id>` e remoção do critério que supunha a origem `Marketplace` usada por aplicativo conectado (A-4); forma de pagamento do tipo novo declarada aqui, e não na MKT-00l; receita pela data da venda (A-9); retrato trocado por um caso na varredura única da MKT-00a (A-13). | Claude |
| 08/12/2026 | 1.0 | Implementada com chamador de teste (o portão MKT-000b ainda não foi feito). Premissas: D-08 vale o preço de fora com a marca `below_minimum_external`, sem aprovação; D-07 e D-10 não se aplicam aqui (falta de saldo volta como resultado; cliente vem pronto de quem chama). Origem aceita: só `Marketplace`; canais da venda aceitos: `Marketplace` e `Online`; pedido não pago exige o prazo da reserva (até 30 dias) e fica fora do job de expiração de hoje (a regra do prazo é da MKT-00i2). A forma "Pago fora" nasce na primeira venda, na conta bancária padrão (sem conta ativa, a importação é recusada). A mensagem com "marketplace" do cancelamento pelo canal (VND-02b-1) ficou como exceção nomeada no teste de arquitetura, para a MKT-00k1. | Claude |
| 08/12/2026 | 1.1 | Revisão de segurança: o pagamento só muda o pedido depois da venda feita, e o caminho de erro desfaz o savepoint e tira do contexto pedido, linhas, eventos e auditoria; o contrato grava na transação de quem chama (savepoint) e exige contexto sem alterações pendentes; a forma "Pago fora" nasce dentro dessa transação; a reentrega já paga de um pedido aberto segue pelo MarkPaid; o hash cobre também pago, prazo, loja, número e observação; teto de preço (9.999.999,99), total maior que zero, chave sem caractere de controle e loja ativa. Decisão conservadora: o pedido pago fora sai do job de expiração e a tela recusa o cancelamento com 409 `external_order_cancel_in_channel` ("Este pedido veio de um canal de venda: o cancelamento vem do canal."); o cancelamento vindo do canal é da MKT-00k1. | Claude |
