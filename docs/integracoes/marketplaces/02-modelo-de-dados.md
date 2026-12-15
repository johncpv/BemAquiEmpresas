# Marketplaces: modelo de dados, contratos e eventos

Parte do [plano de marketplaces](00-plano.md). Proposta de 03/12/2026, **com a revisão independente aplicada** ([05-revisao.md](05-revisao.md); os ids S-x, A-x e U-x são as decisões dela, e onde este documento e a revisão divergirem, vale a revisão). Os nomes fecham nas histórias. Tudo é **aditivo** (tabelas novas, colunas anuláveis ou com padrão, valor novo em enum gravado como texto): nenhuma migration destrutiva. O que o plano afirmava e o código não sustentava está na seção 10, **Pontos da revisão, com a decisão**.

Os valores que vêm de um canal (validade de token, limite de taxa, prazo de resposta do aviso) são **configuração do conector**, nunca constante do núcleo. Os números do Mercado Livre citados aqui e nos fluxos vieram de trecho de busca; a **MKT-000** os confere na documentação oficial antes de qualquer código.

## 1. Dono e fronteiras

- **Dono: módulo novo `Marketplaces`** (`src/Modules/Marketplaces/`, as 5 camadas, schema `marketplaces`). Só ele grava nas tabelas da seção 2. Cada conector é uma pasta em `Marketplaces.Infrastructure/Connectors/<Canal>/` que implementa `IMarketplaceConnector` (seção 5.1). Nada de um canal aparece em `Domain`, `Application` ou `Contracts`: um teste de varredura reprova nome de canal fora da pasta do conector e do `ModuleCatalog`.
- **Dois níveis de liberação.** `marketplaces` é o módulo base, com as ações. `marketplace_<canal>` libera o conector e é o dono do provedor de avisos daquele canal; por isso **tem `view` e `edit`** (A-11), sem tela própria. Os dois ficam fora de todos os perfis e de `plan_modules`, ligados por exceção manual, como o `conecta` (`ModuleCatalog.cs:167-172`).
- **Tabelas de catálogo dentro do módulo de plataforma** (A-10): as da seção 3 são do `Platform`, gravadas só por ele; o Marketplaces fala com elas por `Platform.Contracts`.
- **Desligável, e fecha quando desligado.** Com `marketplaces` não liberado: endpoints respondem 403 `module_not_released`, os avisos entram na caixa de entrada e são descartados na entrega à empresa (a resposta ao canal é a mesma), nenhum job de sincronização roda e os contratos de leitura respondem vazio. **Única exceção: o job de eliminação de dado pessoal roda mesmo com o módulo desligado.** Com só `marketplace_<canal>` desligado, as contas daquele canal ficam somente leitura, com a marca "Canal não liberado" (não é a situação "Pausada"). Uma varredura única de teste, "módulo desligado, nada muda", cobre isso (A-13).
- **Mão única, sem ciclo.** `Marketplaces.Application` referencia `Sales.Contracts`, `Inventory.Contracts`, `Catalog.Contracts`, `Pricing.Contracts`, `Finance.Contracts`, `Fiscal.Contracts`, `Parties.Contracts` e `Platform.Contracts`. **Nenhum módulo referencia `Marketplaces.Contracts`**: o que os outros precisam saber chega por evento (seção 6) ou é composto no front. As listas fixas dos testes de arquitetura (`SolutionArchitectureTests`, `SalesRulesTests`, `CompositionRules`) são atualizadas na MKT-00a.

| Módulo | O que ganha | Por onde o Marketplaces fala com ele |
|---|---|---|
| **Sales** | Canal `Marketplace` na venda; **contrato neutro de escrita "pedido pago fora"** (A-5), que serve ao marketplace e, depois, à loja virtual; no pedido: canal, conta de origem, pago fora, frete, endereço de entrega, prazo de despacho, marcas "Vendido sem saldo" e "Abaixo do mínimo"; na linha: preço de tabela ao lado do preço praticado; margem por venda exposta por contrato (A-8); devolução de venda fora do caixa (MKT-00k2) | `IExternallyPaidOrders` (novo), `ISaleMargins` (novo) e `ISalesOrderLookup` (existe, `SalesOrderContracts.cs:40-49`) |
| **Inventory** | Evento `StockAvailabilityChanged` **com interesse por item** (A-2) e um modo de reserva "o que houver" | `IStockBalances` (`Stock.cs:135-138`), `ISalesReservations` (`Reservations.cs:105-118`), `IStockAvailabilityInterest` (novo) |
| **Catalog** | Tabela de preço do canal `Marketplace` passa a ser criável. A ligação com a conta tem **uma fonte só, na conta do canal** | `IPriceResolver` (`CatalogContracts.cs:251-254`), `IKits`/`KitStock` (`KitContracts.cs:19-64`), `ISellableProducts`, eventos `PriceChanged` e `PriceListRepriced` (`CatalogContracts.cs:133-140`) |
| **Pricing** | Nada | `IMinimumPrices` (`PricingContracts.cs:69-71`) |
| **Finance** | Origem de título `MarketplaceOrder`, com as características por origem numa tabela (MKT-00l0); forma de pagamento do tipo `Marketplace`; contrato de título contra o canal; **contrato para lançar despesa sem ordem de pagamento**. A conta do lojista no canal é uma conta de recebimento. **Sem lote de liquidação** (A-7) | `IChannelReceivables` e `IDirectExpenses` (novos); a conciliação de vários títulos para um lançamento, que já existe |
| **Fiscal** | Contrato para ler o XML autorizado, listar notas de vários pedidos e conferir o XML que o lojista envia (U-8) | `IOutgoingInvoices` (`OutgoingInvoiceContracts.cs:65-95`) com métodos novos |
| **Parties** | Marca de origem do comprador e contrato para criar ou reaproveitar o cliente, **sem preencher cadastro que já existia** (S-8) | `IChannelBuyers` (novo) |
| **Platform** | Registro do aplicativo por canal, índice canal + vendedor → tenant, **caixa de entrada de avisos** e **cotas do orçamento do aplicativo** | `IMarketplaceDirectory`, `IMarketplaceNoticeInbox`, `IMarketplaceAppBudget` (novos, em `Platform.Contracts`) |

## 2. Tabelas novas (schema `marketplaces`, banco do tenant)

Convenções: `id` é `uuid` v7; dinheiro `numeric(18,2)`; quantidade `numeric(18,4)`; datas `timestamptz` em UTC e `date` para data de negócio; enum de estado gravado como texto com `CHECK`; **tipo de linha (de tarifa, de liberação, de pendência) gravado como texto e conferido no domínio, sem `CHECK` fechado** (A-10), porque cada canal traz tipos novos; `xmin` como versão onde há disputa. Ids de outro módulo não têm FK (ADR 0006). **[PD]** marca coluna com `[PersonalData]`.

### 2.1 Configuração da empresa, conta do canal e autorização

| Tabela | Colunas | Regras |
|---|---|---|
| **module_settings** (uma linha por empresa) | buyer_data_retention_days (int, 30 a 365, padrão 90), estimated_tax_percent (`numeric(5,2)` null: o percentual do "Imposto estimado", U-5), publish_guard_price_drop_percent, publish_guard_stock_rise_percent, publish_guard_batch_size (os limites do disjuntor de publicação, S-4; os padrões fecham na 00g2), unlinked_order_deadline_hours (prazo do "Aguardando vínculo"), updated_at, updated_by | `IAuditable`. **A retenção é por empresa**, não por conta (revisão §7) |
| **channel_accounts** | channel (texto: `mercadolivre`…), seller_id (até 40: o id do vendedor no canal), nickname (até 80: apelido do vendedor no canal, **[PD]** quando a conta é de pessoa física), label (até 80: o apelido dado no ERP), status (`Connected`/`Reauthorize`/`Paused`/`Disconnected`; na tela, `Reauthorize` é **"Acesso vencido"**), status_reason (até 200), **origin_environment** (texto: o ambiente em que a conta nasceu, S-6), **import_orders_enabled**, **publish_stock_enabled**, **publish_price_enabled** (bool, padrão `false`; cada uma com `_at` e `_by`: as três chaves, U-1), other_system_answer (texto null: a resposta a "Outro sistema atualiza o estoque desta conta?"), store_id, stock_location_id, price_list_id (**a única ligação entre conta e tabela de preço**), receiving_account_id (a conta de recebimento do canal no Financeiro: "Onde o dinheiro cai"), channel_party_id (o terceiro "canal" contra quem nasce o título), cost_center_id, safety_stock_units (`numeric(18,4)`, padrão 0: **só unidades**, U-12), generic_product_id (uuid null: o produto de "Usar produto genérico", A-6), invoice_from (`Paid`/`Picked`, padrão `Paid`: de que estado a nota pode ser emitida), auto_invoice_consent_at, auto_invoice_consent_by (null = sem consentimento permanente, U-9), payout_tolerance_per_order (`numeric(18,2)`, padrão 0, U-6), connector_settings (jsonb: o que é só daquele canal, validado pelo conector), connected_at, connected_by, paused_at, paused_by, disconnected_at, disconnected_by, created_at, `xmin` | `IAuditable`. Único parcial `(channel, seller_id) WHERE status <> 'Disconnected'`. `CHECK safety_stock_units >= 0`. `CHECK`: `publish_stock_enabled` exige `import_orders_enabled`. Conta `Disconnected` nunca é apagada (tem pedido e título). `Paused` com `paused_by` é pausa de pessoa; **conta cujo `origin_environment` difere do ambiente em execução é tratada como pausada**, com o motivo "Cópia de outro ambiente", sem renovar nem chamar o canal, até alguém reautorizar ali. Ligar estoque exige local; ligar preço exige tabela |
| **channel_account_tokens** | account_id (único), access_cipher, refresh_cipher (os dois cifrados com `SecretKind.MarketplaceToken` e o `account_id` como item), access_expires_at, refresh_expires_at, scopes (texto), refresh_generation (int: sobe a cada renovação), refreshing_until (timestamptz null: a trava), **refresh_owner** (uuid null: quem tem a trava, S-6), last_refreshed_at, last_error_code (até 40), failed_refreshes (int), `xmin` | Fora da auditoria de valores: grava só "token renovado" com a geração. Nunca sai em resposta, log, evento ou exportação. Só o serviço de tokens lê esta tabela. Linha apagada ao desconectar e na saída da empresa (S-12) |
| **oauth_states** | state_hash (SHA-256 do `state`, único), channel, account_id (null na primeira conexão; preenchido em "Reautorizar"), user_id, **pkce_verifier_cipher** (o verificador do PKCE, cifrado), **browser_binding_hash** (hash do cookie de início, conferido na volta), expires_at (10 min), used_at, created_at | Uso único: consumir é `UPDATE … WHERE used_at IS NULL AND expires_at > now()` com uma linha afetada. Expurgado em 24 h (S-5) |
| **channel_fee_accounts** ("Onde lançar cada tarifa") | account_id, fee_kind (texto conferido no domínio: `Commission`, `FixedFee`, `SellerShipping`, `Advance`, `WithheldTax`, `Refund`, `Adjustment`, `Other`…), ledger_account_id, confirmed (bool: tira o selo "A confirmar com a contadora"), confirmed_by, confirmed_at | `IAuditable`. Único `(account_id, fee_kind)`. Sem linha para um tipo que aparece no repasse, o repasse não é confirmado (pendência visível) |
| **safety_stock_overrides** | account_id, product_id, units (`numeric(18,4)`) | `IAuditable`. Único `(account_id, product_id)`. Só unidades |
| **sweep_cursors** | account_id, kind (`Listings`/`Orders`/`Shipments`/`MissedNotices`/`Payouts`), cursor (texto), last_run_at | Único `(account_id, kind)`. **Fora da linha auditada da conta** (A-10): muda a cada varredura |

### 2.2 Anúncios e vínculos

| Tabela | Colunas | Regras |
|---|---|---|
| **listings** | account_id, external_id (até 40), title (até 200), seller_sku (até 80), barcode (até 20 null), status (`Active`/`Paused`/`Closed`/`UnderReview`), fulfillment (`Seller`/`Channel`: `Channel` é o estoque no centro do canal, D-15), is_catalog (bool), has_variations (bool), channel_price (`numeric(18,2)`), channel_quantity (`numeric(18,4)`), permalink (até 300: **só `https` e no endereço do canal**, senão é gravado nulo, S-11), **connector_data** (jsonb: o que só o conector daquele canal entende, sem dado pessoal), sold_units_30d, sold_amount_30d (para ordenar "Sem vínculo" pelo peso nas vendas, U-2), raw_hash (SHA-256 do recurso lido), first_seen_at, last_seen_at, imported_at, removed_at | Único `(account_id, external_id)`. O anúncio nunca é apagado: some do canal, ganha `removed_at`. `fulfillment = Channel` nunca recebe estoque. **Sem foto**: a política de conteúdo do site bloqueia imagem de fora |
| **listing_variations** | listing_id, external_id (até 40), seller_sku (até 80), barcode (até 20 null), attributes (jsonb: `[{ name, value }]`), channel_price, channel_quantity, connector_data (jsonb), removed_at | Único `(listing_id, external_id)` |
| **listing_links** | listing_id, variation_id (null = o anúncio inteiro), product_id (produto vendável do Catálogo; pode ser kit), **units_per_sale (int, padrão 1: caixa com 6 = 6)**, source (`SkuMatch`/`BarcodeMatch`/`SkuNearMatch`/`Manual`/`Spreadsheet`), status (`Suggested`/`Confirmed`), **pending_reason** (texto null: a pendência do vínculo, ex. `ProductInactive`, `ListingChanged`, `VariationRemoved`), pending_since, publish_stock (bool, padrão `true`), publish_price (bool, padrão `true`), confirmed_by, confirmed_at, `xmin` | `IAuditable`. Único `(listing_id, variation_id)` com nulos iguais. **`CHECK units_per_sale >= 1`, inteiro** (S-4). Só `Confirmed` e sem pendência publica. Um produto pode estar em vários anúncios. `SkuNearMatch` (igual sem maiúsculas e espaços) nunca vem marcado no lote: "Quase igual: confira" |

### 2.3 Fila de chamadas e o que está publicado

| Tabela | Colunas | Regras |
|---|---|---|
| **sync_requests** | account_id, kind (`PublishStock`/`PublishPrice`/`ImportListings`/`FetchOrder`/`FetchShipment`/`FetchListing`/`SendInvoice`/`FetchLabel`/`FetchFees`/`ImportPayouts`/`Sweep`), coalesce_key (até 120: ex. `stock:<link_id>`, `order:<id externo>`), payload (jsonb, só ids e chaves; **sem dado pessoal**), priority (smallint: pedido antes de estoque, estoque antes de preço, varredura por último), status (`Pending`/`Running`/`Done`/`Failed`/`DeadLettered`), attempts, not_before, lease_until, last_error_code (até 40), last_error (até 300, mensagem segura), origin (`Event`/`Notice`/`Sweep`/`User`), created_at, started_at, finished_at | **Serializada por (conta, tipo, chave)** (A-1): único parcial `(account_id, kind, coalesce_key) WHERE status = 'Pending'` (quem chega repetido faz `ON CONFLICT DO NOTHING`) e único parcial igual `WHERE status = 'Running'`; **um pendente não é retirado enquanto existe um em execução da mesma chave**. Assim a mudança que chega durante a execução não se perde nem roda em paralelo. Retirada com `FOR UPDATE SKIP LOCKED`, em lote e tempo máximos por execução, com rodízio entre contas (S-9). `Done` expurgado em 7 dias, `DeadLettered` em 90 |
| **channel_throttle** | account_id (único), window_start, calls_in_window, notice_calls_in_window (a fatia gasta com reconsulta de aviso, S-2), paused_until, pause_reason (até 80) | O ritmo da conta. O orçamento do aplicativo, que é o limite principal em alguns canais, é por **cotas reservadas no catálogo** (seção 3) |
| **denied_resources** | account_id, topic, resource_id, denied_at, expires_at | **Memória curta** de recurso que o canal negou àquela conta: aviso repetido do mesmo recurso não gasta outra chamada (S-2). Expira em minutos (parâmetro) |
| **published_states** | link_id (único), stock_target (`numeric(18,4)`: o que o ERP calculou), stock_published (o último aceito pelo canal), stock_published_at, stock_status (`InSync`/`Pending`/`Held`/`Failed`/`RejectedByChannel`/`Skipped`), stock_skip_reason (`KeyOff`/`Paused`/`ChannelFulfillment`/`Unlinked`/`Disabled`), price_target (`numeric(18,2)`), price_published, price_published_at, price_status (`InSync`/`Pending`/`Held`/`Failed`/`RejectedByChannel`/`BelowMinimum`/`NoMinimum`/`Skipped`), channel_reject_code (até 40), channel_reject_message (até 200, segura), held_reason (`PriceDrop`/`StockRise`/`BatchSize`), held_at, released_by, released_at, price_list_version (bigint), minimum_price (o mínimo no momento), last_divergence_at, last_divergence_delta | Uma linha por vínculo confirmado. A chamada ao canal só sai quando `target <> published`. **`Held`** é a publicação retida pelo disjuntor, até alguém com `marketplaces.approve` liberar (S-4). **`RejectedByChannel`** é estado, não falha: não repete até o alvo ou o anúncio mudar. **`NoMinimum`**: produto sem preço mínimo não tem preço publicado ([PO]) |

### 2.4 Pedido do canal

| Tabela | Colunas | Regras |
|---|---|---|
| **channel_orders** | account_id, external_id (até 40: o id do carrinho quando há, senão o do pedido), is_cart (bool), channel_number (até 40: o que o lojista vê no canal), channel_status (`PendingPayment`/`Paid`/`ReadyToShip`/`Shipped`/`Delivered`/`Cancelled`/`Returned`), channel_status_detail (até 80), sales_order_id (null até o pedido de venda nascer), sale_id, link_deadline_at (o prazo do "Aguardando vínculo"), generic_product_used (bool), buyer_external_id (até 40), buyer_nickname (até 80, **[PD]**), buyer_name, buyer_document, buyer_billing_address (**[PD]**: o dado do canal fica **no pedido**, não no cadastro que já existia, S-8), buyer_party_id, goods_amount, shipping_amount_buyer, discount_amount, total_amount, paid_amount, currency (`BRL`, `CHECK`), ordered_at, paid_at, ship_by (timestamptz: despachar até), cancelled_at, cancel_origin (`Buyer`/`Seller`/`Channel`), fulfillment (`Seller`/`Channel`), invoice_id, invoice_source (`System`/`SellerXml`/`KeyOnly`), invoice_xml_attachment_id (o XML que o lojista enviou, U-8), invoice_access_key (44), invoice_sent_at, invoice_send_status (`NotRequired`/`Pending`/`AwaitingChannel`/`Sent`/`Failed`/`External`), external_invoice_by, receivable_id, fees_expected (`numeric(18,2)`), fees_final (null até o repasse), tax_amount, tax_source (`Invoice`/`Estimated`/`None`), result_stage (`Expected`/`Realized`), raw_hash, last_fetched_at, buyer_data_purge_after (date null), buyer_data_purged_at, created_at, `xmin` | `IAuditable`. Único `(account_id, external_id)`: é a idempotência da importação. Nunca apagado. `CHECK` de valores `>= 0`. A chave no pedido de venda é **`<canal>:<conta>:<id>`** (A-4) |
| **channel_order_members** | channel_order_id, external_id (até 40) | Os pedidos de um carrinho. Único `(channel_order_id, external_id)`. **Tabela, não jsonb** (A-10) |
| **channel_order_pendings** | channel_order_id, kind (texto conferido no domínio; valores na seção de estados dos fluxos), opened_at, due_at (o prazo, quando a pendência tem: despacho, vínculo, cancelamento da nota), acknowledged_at, acknowledged_by ("Marcar como visto", "Já fiz"), resolved_at | Único parcial `(channel_order_id, kind) WHERE resolved_at IS NULL`. **Tabela, não jsonb** (A-10) |
| **channel_order_lines** | channel_order_id, external_line_id (até 40), listing_external_id, variation_external_id, link_id (null = **Sem vínculo**), product_id, is_generic (bool), title (até 200), quantity (`numeric(18,4)`), units_per_sale (int, cópia do vínculo no momento), unit_price (o preço do canal), list_price (o que a tabela da conta daria), minimum_price, sale_fee (`numeric(18,2)`: a tarifa de venda que o canal informa por item) | Único `(channel_order_id, external_line_id)` |
| **channel_order_fees** | channel_order_id, kind (os de `channel_fee_accounts`), amount (`numeric(18,2)`, sempre positivo), direction (`Charge`/`Credit`), stage (`Expected`/`Final`), source (`OrderResource`/`ShipmentResource`/`PayoutReport`/`Manual`), external_ref (até 80), noted_at | Único `(channel_order_id, kind, stage, external_ref)` com nulos iguais. `Expected` é regravado a cada reconsulta; `Final` só entra pelo repasse importado |
| **channel_shipments** | channel_order_id, external_id (até 40), mode (até 40: o modo como o canal o chama), logistic_kind (`ChannelLabel`/`SellerCarrier`/`ChannelFulfillment`/`Pickup`), status (`Pending`/`InvoicePending`/`ReadyToShip`/`Shipped`/`Delivered`/`NotDelivered`/`Cancelled`), substatus (até 60), carrier (até 80), tracking_code (até 60), ship_by, label_attachment_id (anexo no `Attachments`, **[PD]** porque a etiqueta traz nome e endereço), label_format (o do último arquivo buscado), label_fetched_at, label_printed_at, label_printed_by, shipped_at, delivered_at, seller_shipping_cost (`numeric(18,2)`) | Único `(channel_order_id, external_id)`. O endereço de entrega **não** fica aqui: fica no pedido de venda (seção 4). O formato preferido é do **usuário**, não da conta (U-11). A etiqueta pode ser buscada de novo |
| **channel_order_incidents** | channel_order_id, kind (`Claim`/`Return`/`Mediation`/`Chargeback`), external_id, status (`Open`/`Closed`), **reason_code** (até 40: o motivo, em código neutro), **respond_by** (timestamptz null: o prazo de resposta), outcome (até 80), amount, opened_at, closed_at, task (`None`/`CancelOrReturnInvoice`/`ReceiveReturn`), task_due_at (até quando dá para cancelar a nota), task_done_at, task_done_by | Único `(channel_order_id, kind, external_id)`. Sem o texto da reclamação: só situação, motivo em código, prazo e valor |

### 2.5 Repasse

Sem lote de liquidação (A-7). Um **repasse** é o conjunto das liberações de uma conta numa data.

| Tabela | Colunas | Regras |
|---|---|---|
| **payout_imports** | account_id, period_from, period_to (date), source (`Api`/`File`), file_attachment_id (o relatório como veio, quando é arquivo), file_sha256, uploaded_by (quando `File`: o selo "arquivo enviado por {pessoa}", S-10), status (`Imported`/`Rejected`), lines, total_in, total_out, total_net, attachment_purge_after (date: **contado da importação**, S-7), imported_at, imported_by, `xmin` | `IAuditable`. Único `(account_id, file_sha256)` e único `(account_id, period_from, period_to) WHERE status <> 'Rejected'`. O relatório bruto traz dado do comprador: o anexo é **[PD]** |
| **payouts** | account_id, released_on (date), source (`Api`/`File`, herdado da importação), gross_amount, fee_amount, net_amount, expected_net, difference, status (`ToCheck`/`NoDifference`/`WithDifference`/`Confirmed`/`Reverted`), reconciliation_ref (o casamento na conciliação do Financeiro, quando existe), difference_note (até 300), confirmed_at, confirmed_by, `xmin` | `IAuditable`. Único `(account_id, released_on)`. Número `REP`. `Confirmed` exige todo tipo de tarifa com conta. Repasse de `source = File` só confirma com a conciliação com o extrato fechada e **nunca por quem enviou o arquivo** |
| **payout_releases** | import_id, payout_id, account_id, external_ref (até 80: o id da movimentação no canal), kind (texto conferido no domínio: `OrderRelease`, `Fee`, `Refund`, `Chargeback`, `Withdrawal`, `Adjustment`…), fee_kind (quando `Fee`), channel_order_external_id, channel_order_id (null = sem pedido correspondente), receivable_id, gross_amount, fee_amount, net_amount (com sinal em `Adjustment`), released_on (date: quando o dinheiro fica disponível), match (`Matched`/`WithinTolerance`/`NoOrder`/`AmountDiffers`/`AlreadySettled`) | Único `(account_id, external_ref)`: reimportar o mesmo período não duplica. Sem dado pessoal |

### 2.6 Saúde

| Tabela | Colunas | Regras |
|---|---|---|
| **health_events** | account_id, kind (`TokenRefreshFailed`/`TokenExpiring`/`RateLimited`/`CallFailed`/`StockDivergenceFixed`/`PriceBelowMinimum`/`PublishHeld`/`SoldWithoutStock`/`SoldBelowMinimum`/`UnlinkedOrderLine`/`NewListing`/`InvoiceSendFailed`/`NoticeGap`/`NoticeBacklog`/`AccountPaused`/`AppPaused`), severity (`Info`/`Warning`/`Critical`), ref_type, ref_id, data (jsonb, só ids e números), occurrences (int), first_at, last_at, resolved_at, resolved_by | Único parcial `(account_id, kind, ref_type, ref_id) WHERE resolved_at IS NULL`: o mesmo problema soma em `occurrences`, não vira linha nova. Expurgo de resolvidos em 180 dias |

## 3. Catálogo de plataforma (banco de catálogo, módulo `Platform`)

O `CatalogDbContext` hoje não tem tabela de canal (`CatalogDbContext.cs:62-213`). Entram quatro, **sem dado pessoal e sem dado de negócio do tenant**:

| Tabela | Colunas | Regras |
|---|---|---|
| **marketplace_apps** | channel (único), client_id (até 80), credentials_cipher (o segredo do aplicativo, cifrado com `SecretKind.MarketplaceAppCredentials`, escopo `Platform`, item = `id`), **previous_credentials_cipher**, **previous_valid_until** (troca do segredo com o novo e o antigo valendo juntos, S-1), redirect_uri, webhook_path, **notice_source_ranges** (a lista de endereços de origem do canal, como configuração, S-2), status (`Draft`/`Testing`/`Active`/`Paused`/`Suspended`), paused_reason (`TooManyCalls`/`CredentialError`/`RefreshBreaker`), paused_until, connector_limits (jsonb: limite de taxa, validade de token, prazo de resposta, janela de avisos perdidos, fatia máxima do orçamento para reconsulta de aviso, teto de pendentes; os padrões vêm do conector e podem ser sobrescritos aqui), updated_at, updated_by_admin_id | Gravado só pelo super admin, com 2FA, no painel de plataforma. O segredo entra pela tela e nunca volta; **só o serviço de tokens o lê**, com teste de arquitetura (S-12). **Erro de credencial do aplicativo pausa o aplicativo e alerta a plataforma; nenhuma conta muda de situação.** `RefreshBreaker`: várias falhas definitivas de renovação em contas diferentes numa janela param as renovações (S-1). Auditado no catálogo |
| **marketplace_seller_index** | channel, seller_id (até 40), tenant_id, account_id (o `channel_accounts.id` do tenant), status (`Active`/`Inactive`), release_due_at (o prazo da saída da empresa, S-12), created_at, updated_at | Único `(channel, seller_id) WHERE status = 'Active'`. **Sem nome, apelido, e-mail nem documento.** Uma conta de vendedor fica ativa em **uma** empresa por vez; a segunda tentativa recebe "Esta conta já está conectada em outra empresa." sem dizer qual. Há procedimento da plataforma para liberar um vendedor preso no índice (S-5) |
| **marketplace_notice_inbox** | channel, seller_id, topic, resource_id (**os quatro campos lidos**), received_at, status (`Pending`/`Delivered`/`Discarded`), attempts, delivered_at | **Nada do corpo do aviso é gravado** (S-2, S-3). Único parcial `(channel, seller_id, topic, resource_id) WHERE status = 'Pending'`: aviso repetido não vira linha nova. Um job leva à empresa. Acima do teto de pendentes por vendedor, as linhas viram **um pedido de varredura** daquela conta, nunca descarte. Entregues e descartados expurgados em 7 dias |
| **marketplace_app_quotas** | channel, tenant_id, account_id, window_start, reserved, used | O orçamento do aplicativo **por cotas reservadas** (A-1): cada conta reserva um bloco de chamadas da janela e devolve o que não usou. Não é fração fixa por conta |

O `state` do OAuth e os tokens **não** ficam no catálogo: ficam no banco do tenant (seção 2.1).

## 4. Colunas novas em tabelas existentes

| Tabela | Coluna | Observação | História |
|---|---|---|---|
| `SaleChannel` (enum, `SalesContracts.cs:11-18`) | valor `Marketplace` | Hoje só existe no `PriceChannel` do Catálogo (`Catalog.cs:137-145`). A receita por canal já é quebrada por ele (`SalesRevenueLine`, `SalesContracts.cs:289`) | MKT-00i1 |
| `sales.orders` | sale_channel (texto null: nulo = `Online`, como hoje) | A venda do pedido nasce hoje com `SaleChannel.Online` fixo (`SalesOrderService.Payments.cs:155` e `:462`) | MKT-00i1 |
| `sales.orders` | external_source_id (uuid null: a conta de origem, sem nome de canal), channel_number (até 40) | Para o rótulo "Mercado Livre — Loja Exemplo · nº …" sem ler o módulo. Nomes neutros (A-5) | MKT-00i1 |
| `sales.orders` | paid_externally (bool, padrão `false`) | Pago fora do ERP: sem cobrança, sem `customer_not_billable` | MKT-00i1 |
| `sales.orders` | external_id passa a levar `<canal>:<conta>:<id>` | Sem mexer no índice único `(origin, source_app_id, external_id)`, que não leva a conta (A-4) | MKT-00i1 |
| `sales.order_lines` | list_price (`numeric(18,2)` null) | O preço que o resolvedor daria; `unit_price` leva o praticado fora | MKT-00i1 |
| `sales.orders` | shipping_amount (`numeric(18,2)`, padrão 0) | Frete pago pelo comprador; entra no total. O `ck_orders_totals` (`SalesOrderConfigurations.cs:18`) ganha `shipping_amount >= 0` | MKT-00i2 |
| `sales.orders` | ship_to_name (até 120), ship_to_zip, ship_to_street, ship_to_number, ship_to_complement, ship_to_district, ship_to_city, ship_to_ibge, ship_to_state, ship_to_notes (até 200), todas null e **[PD]** | Cópia do endereço de entrega no documento. Anuladas na eliminação. Corrigíveis com `marketplaces.ship` | MKT-00i2 |
| `sales.orders` | ship_by (timestamptz null) | Despachar até | MKT-00i2 |
| `sales.orders` | stock_handling (`Normal`/`None`, padrão `Normal`) | `None`: venda **sem reserva e sem baixa de estoque** (pedido atendido pelo centro do canal, D-15) | MKT-00i2 |
| `sales.orders` | sold_without_stock (bool, padrão `false`), below_minimum_external (bool, padrão `false`) | A segunda é separada do `BelowMinimum` de hoje (`SalesOrder.cs:79`), que abre fluxo de aprovação; aqui é só marca, porque a venda já aconteceu (D-08) | MKT-00i2, 00j2 |
| Job que expira reservas de pedido | ignora pedido pago fora (`external_source_id` preenchido) | Pedido de canal não perde a reserva por prazo (A-6) | MKT-00i2 |
| `sales.orders` | shipping_method, tracking_code, shipped_without_invoice_reason | **São da VND-02b-1**, não deste plano. O MKT só as preenche | VND-02b-1 |
| `SalesOrderStatus` (enum, `SalesOrderContracts.cs:11-18`) | `Picked`, `Shipped`, `Delivered` (VND-02b-1) e `Invoiced` (VND-02b-2) | Hoje o enum para em `Paid` | VND-02b |
| Devolução de venda | passa a aceitar venda fora do caixa | Hoje só existe para o caixa | MKT-00k2 |
| `inventory` | tabela `availability_interests` (item_id, location_id, interested_by) | O evento só sai para item com interesse registrado (A-2). O Marketplaces registra o interesse ao confirmar vínculo | MKT-00f |
| `catalog_products.price_lists` | **nenhuma coluna** | A tabela de canal `Marketplace` passa a ser criável (a recusa de `PriceListService.cs:599-602` sai). A ligação com a conta fica só em `channel_accounts.price_list_id` (revisão §7) | MKT-00h |
| `PriceContext` (`CatalogContracts.cs:237`) | parâmetro opcional com a tabela a usar | O Marketplaces passa a tabela da conta; sem ela, cai na padrão | MKT-00h |
| `DocumentOrigin` (enum do SharedKernel, `DocumentOrigin.cs:10-59`) | valor `MarketplaceOrder` | Um título por pedido do canal, contra o terceiro do canal. Como `Sale` e `CardSettlement`: fora da régua de cobrança e da receita por título | MKT-00l |
| Financeiro: características por origem de título | **uma tabela** (origem → entra na régua? conta na receita por título? aceita baixa manual?…) no lugar das listas espalhadas | Antes de acrescentar a origem nova (arquitetura 11) | MKT-00l0 |
| `PaymentMethodType` (`PaymentMethodContracts.cs:11-24`) | valor `Marketplace` | A forma "Pago no canal". O consumidor de recebíveis de venda (`SaleReceivablesConsumer.cs:18`) **ignora** esse tipo: o título nasce pelo `IChannelReceivables` | MKT-00l |
| `finance.receivables` | nenhuma coluna | Já tem `gross_amount`, `expected_fee`, `net_amount`, `settlement_date` e `sale_channel` (`Receivable.cs:89-100`). `origin_id` = `sales.orders.id` | MKT-00l |
| Financeiro: conta de recebimento | a conta do lojista no canal é cadastrada como conta de recebimento | É nela que as liberações entram e é o extrato dela que se confere. A história confere o tipo de conta que já existe | MKT-00m1 |
| `parties.parties` | origin (texto null: `marketplace`), origin_channel (texto null), origin_external_id (até 40 null) | Marca de origem do comprador (D-10). Só terceiro **criado pelo módulo** leva a marca, e só ele é alcançado pela eliminação (S-8). Índice único parcial `(origin_channel, origin_external_id)` para reaproveitar o cadastro de quem não tem documento | MKT-00j2 |
| `parties`: nome e endereço do terceiro | marcação `[PersonalData]` | **Decidida antes da importação de pedidos**, com adendo de ADR (S-7): afeta a auditoria de todos os terceiros | Antes da MKT-00j2 |

## 5. Contratos

### 5.1 O conector (`Marketplaces.Application`, implementado na infraestrutura)

Interno ao módulo. Recebe um `ChannelCall` montado pela fila, com a conta, os limites e um **autenticador** (`IChannelAuthenticator`) que **aplica a credencial à requisição**. O conector **nunca recebe o token cru** (A-3): há canal que assina cada chamada com o segredo do aplicativo e canal que pede um token restrito por chamada, e nos dois casos o segredo não sai do serviço de tokens. O conector nunca lê token, nunca grava em tabela e nunca decide regra: traduz o canal para os tipos neutros abaixo.

**O contrato cresce por história**: cada história acrescenta o grupo de operações que usa, e a MKT-00a entrega só o esqueleto, a autorização e o conector de teste. **Antes de fixar os tipos de pedido e de repasse, faz-se uma rodada em papel da Shopee contra eles** (A-3).

```
IMarketplaceConnector
  Channel                                   → "mercadolivre"
  Capabilities                              → o que o canal suporta: Variations, Cart, ChannelLabel, InvoiceUpload,
                                              PayoutReport, MissedNotifications, ChannelFulfillment, RefreshRotates, Pkce
  Limits                                    → padrões: chamadas por minuto (por conta e por aplicativo), validade do
                                              token, prazo de resposta do aviso, janela de avisos perdidos, itens por lote

  -- autorização (MKT-00b1, 00b2)
  BuildAuthorizationUrl(app, state, pkceChallenge)  → Uri
  ExchangeCodeAsync(appAuth, code, pkceVerifier)    → ChannelTokens (access, refresh, validades, escopos, sellerId)
  RefreshAsync(appAuth, refreshToken)       → ChannelTokens (o refresh novo, quando o canal gira)
  RevokeAsync(appAuth, tokens)              → best effort
  GetSellerAsync(call)                      → sellerId, apelido, tipo de conta

  -- avisos (MKT-00c2)
  ParseNotification(headers, body)          → ChannelNotice (sellerId, appId, tópico neutro, resourceId) ou inválido;
                                              confere o formato do id por tópico
  ListMissedNoticesAsync(call, since)       → avisos que o canal não conseguiu entregar (quando Capabilities diz que há)

  -- anúncios (MKT-00e1), estoque (00g2) e preço (00h)
  ListListingsAsync(call, cursor)           → página de anúncios com variações (sem foto)
  GetListingAsync(call, listingId)          → um anúncio
  SetStockAsync(call, listing, variation?, quantity)   → aceito | RejectedByChannel(code, safeMessage)
  SetPriceAsync(call, listing, variation?, price)      → aceito | RejectedByChannel(code, safeMessage)

  -- pedidos (MKT-00j1, 00j2)
  GetOrderAsync(call, orderOrCartId)        → ChannelOrderData (linhas, valores, situação, carrinho e membros, comprador mínimo)
  ListOrdersAsync(call, since, cursor)      → para a varredura
  GetBuyerBillingAsync(call, orderId)       → BuyerBillingData (nome, documento, endereço fiscal) [PD], só em memória
  GetFeesAsync(call, orderId)               → tarifas esperadas (tipo neutro, valor, origem)          (MKT-00l)

  -- nota e envio (MKT-00p, MKT-01g)
  SendInvoiceAsync(call, shipmentOrOrderId, xml)
  GetShipmentAsync(call, shipmentId)        → ChannelShipmentData (modo, situação, prazo, rastreio, custo do vendedor,
                                              endereço de entrega [PD])
  GetLabelsAsync(call, shipmentIds, format) → arquivo (PDF por padrão; ZPL só com comandos da lista permitida)

  -- repasse (MKT-00m1)
  GetPayoutReportAsync(call, from, to)      → linhas neutras de liberação, ou "não disponível por API" (o lojista sobe o arquivo)
  ParsePayoutFile(stream)                   → as mesmas linhas, a partir do arquivo do canal

  -- reclamações e devoluções (MKT-00k1, MKT-01i)
  GetIncidentsAsync(call, orderId)          → situação, motivo em código, prazo de resposta e valor
```

Erros do conector são neutros: `RateLimited(retryAfter, scope: Account|App)`, `Unauthorized(scope: Account|App)`, `NotFound`, `Conflict(code)`, `Transient`, `Rejected(code, safeMessage)`. **`Unauthorized` com escopo `App` é erro do aplicativo, não da conta** (S-1). `safeMessage` nunca leva dado do comprador. Um **conector de teste** (`test`, só nos testes) entra na MKT-00a; hub (D-18) seria só mais uma implementação.

### 5.2 Sales (`Sales.Contracts`)

Hoje o Sales só expõe leitura do pedido (`ISalesOrderLookup`); a escrita é do `SalesOrderService`, com ator de sessão ou de aplicativo. Entra um contrato de escrita **neutro**, para "pedido pago fora" (A-5), que **não** passa pelas regras de rascunho, de preço do resolvedor nem de `customer_not_billable` (`SalesOrderService.cs:263-280`). Nada nele leva nome de canal: serve ao marketplace e, depois, à loja virtual.

```
IExternallyPaidOrders
  ImportAsync(ExternalOrderImport)          → Result<ExternalOrderImported>
      ExternalOrderImport: Origin, SaleChannel, SourceId, ExternalKey, DisplayNumber, CustomerId, StoreId, StockLocationId,
                           PaidExternally, PaidAt?, ShippingAmount, ShipTo?, ShipBy?, ShippingMethod?, StockHandling,
                           Lines[{ ProductId, Quantity, UnitPrice, ListPrice?, MinimumPrice?, Discount }], Note?
      ExternalOrderImported: OrderId, Number, Status, SaleId?, Replayed, Shortages[{ ItemId, Requested, Reserved }]
      → cria o pedido já em Open (não pago) ou Paid (pago fora), reserva o que houver, grava sold_without_stock e
        below_minimum_external e, se pago, converte em venda com a forma de pagamento informada.
        StockHandling = None: sem reserva e sem baixa.
        Idempotente pelo índice único (origin, source_app_id, external_id) que já existe; o chamador monta a
        ExternalKey com a conta: "<canal>:<conta>:<id>".
  MarkPaidAsync(orderId, paidAt)            → Open → Paid (pagamento aprovado depois da importação)
  UpdateDeliveryAsync(orderId, ShipTo?, ShipBy?, ShippingMethod?, TrackingCode?)
  MarkShippedAsync(orderId, at, trackingCode?)     → só a partir do estado que o parâmetro permite; senão devolve
  MarkDeliveredAsync(orderId, at)                    a pendência e não muda o estado
  CancelExternalAsync(orderId, reason)      → Result<ExternalCancelOutcome>: Cancelled | NeedsInvoiceAction(invoiceLabel, cancelUntil)
  PurgeDeliveryDataAsync(orderIds)          → anula ship_to_* (eliminação)

ISaleMargins                                (A-8: a margem tem um dono)
  ForSalesAsync(saleIds)                    → receita, custo e margem por venda, como o Vendas já calcula
```

- A origem (`Marketplace`) e o canal vêm do contrato, nunca de corpo de requisição. **Aplicativo conectado não usa a origem `Marketplace`**; o critério que testava isso sai (A-4).
- `ISalesOrderLookup.FindByExternalAsync(SalesOrderOrigin.Marketplace, null, "<canal>:<conta>:<id>")` serve para a conferência.
- Eventos `OrderCreated`, `OrderConfirmed`, `OrderPaid` e `OrderCancelled` continuam os mesmos (`SalesOrderContracts.cs:52-66`).
- O módulo de canais **não tem fórmula de margem**: pega a do `ISaleMargins` e subtrai tarifas e imposto.

### 5.3 Inventory (`Inventory.Contracts`)

```
ISalesReservations (existe)
  + ReserveAvailableAsync(SourceReservationRequest) → SourceReservationOutcome
        reserva, por item, o mínimo entre o alvo e o disponível; devolve as faltas. Mesmas travas e mesma transação.

IStockAvailabilityInterest (novo, A-2)
  RegisterAsync(itemIds, locationId, interestedBy) / UnregisterAsync(...)
        o evento de disponível só sai para item com interesse registrado
```

`ReserveAsync` é tudo ou nada (`Reservations.cs:90-94` e `:108`): com falta, nada muda. O pedido de canal não pode ser recusado (D-07), então precisa do modo "o que houver". `IStockBalances.GetAsync(itemIds, locationId)` já devolve o disponível por local (`Stock.cs:132-138`).

### 5.4 Catalog e Pricing

Sem contrato novo. `IPriceResolver.ResolveAsync(productIds, PriceContext)` com `Channel = Marketplace` e a tabela da conta; `IKits.ForItemsAsync` e `KitStock.Available` para o disponível do kit; `IMinimumPrices.ForItemsAsync` para o mínimo (sem mínimo, o preço não é publicado); `ISellableProducts` resolve produto → item de estoque e traz o código de barras para a sugestão de vínculo.

### 5.5 Finance (`Finance.Contracts`)

```
IChannelReceivables
  PostAsync(ChannelReceivable)              → Result<ChannelReceivableWrite>
      ChannelReceivable: SalesOrderId, OrderNumber, ChannelPartyId, CostCenterId?, Channel, Gross, ExpectedFee, Net,
                         IssueDate, SettlementDate
      → um título MarketplaceOrder por pedido (origin_id = pedido). "Grava o valor", como o ISaleReceivables
        (SaleReceivableContracts.cs:46-58): repetir não duplica; valor zero cancela o título sem baixa.
  CancelAsync(salesOrderId, reason)         → cancela se não há baixa; com baixa, devolve "já liquidado"

IDirectExpenses                             (novo: despesa sem ordem de pagamento, A-7)
  PostAsync(DirectExpense)                  → Result<DirectExpenseWrite>
      DirectExpense: SourceType = "ChannelPayout", SourceId, LedgerAccountId, CostCenterId?, FinancialAccountId,
                     Amount, Date, Memo
      → lança a despesa do canal (uma por tipo de tarifa e repasse) direto na conta, sem título a pagar nem ordem.
        Idempotente por (SourceType, SourceId, LedgerAccountId).
  ReverseAsync(sourceType, sourceId)        → estorna (desfazer a confirmação)
```

**Não há `ISettlementBatches`.** O lote de liquidação da ADR 0058 foi desenhado para aplicativo parceiro e não é reaproveitado. A baixa dos títulos de um repasse usa a **conciliação de vários títulos para um lançamento, que já existe** (FIN-10b): o módulo apresenta os títulos do repasse e o valor, o casamento com a linha do extrato da conta de recebimento e a baixa são do Financeiro, com o parâmetro de autoconfirmação que ela já tem. O ponto de entrada por contrato fecha na MKT-00m1.

### 5.6 Fiscal (`Fiscal.Contracts`)

```
IOutgoingInvoices (existe)
  ForSalesOrderAsync(orderId)               → hoje devolve sempre null (OutgoingInvoicesContract.cs:74); passa a valer com a VND-02b-2
  + ForSalesOrdersAsync(orderIds)           → notas ativas de vários pedidos (a fila da lista de pedidos e o envio em lote)
  + AuthorizedXmlAsync(invoiceId)           → Result<FiscalFile>: o XML autorizado, para entregar ao canal
  + ReadExternalXmlAsync(stream)            → Result<ExternalInvoiceData>: chave, emitente, destinatário, total e impostos do
                                              XML que o lojista emitiu por fora (U-8); o Fiscal confere estrutura e emitente
```

O `IFiscalEmitter` (com `GetXmlAsync` e `GetDanfePdfAsync`) é da camada `Fiscal.Application` (`Emitter/IFiscalEmitter.cs:12-30`), não de `Contracts`: outro módulo não pode chamá-lo. A emissão em si continua do Fiscal; o Marketplaces não emite. A emissão sozinha por consentimento permanente (U-9) é o Fiscal emitindo a pedido de um job, com o consentimento da conta registrado.

### 5.7 Parties (`Parties.Contracts`)

```
IChannelBuyers
  EnsureAsync(ChannelBuyer)                 → Result<Guid>   (o party_id)
      ChannelBuyer: Channel, ExternalId, Name, Document?, BillingAddress?
      → com documento que já existe no cadastro: devolve o terceiro existente e NÃO preenche nem altera nada nele (S-8);
        sem cadastro: cria com o mínimo e a marca de origem;
        sem documento: reaproveita por (origin_channel, origin_external_id) ou cria só com nome. Papel Cliente.
        Não grava telefone nem e-mail (D-11).
  MinimizeAsync(partyIds)                   → só alcança terceiro criado pelo módulo (com a marca de origem) e sem outro
                                              documento no ERP
```

O `IParties` de hoje é leitura mais `FillEmptyContactAsync` (`PartiesContracts.cs:58-121`); criar cliente por contrato só existe na importação por planilha.

### 5.8 Platform (`Platform.Contracts`)

```
IMarketplaceDirectory
  AppAsync(channel)                         → client_id, redirect_uri, limites, origens dos avisos, situação (sem o segredo)
  ResolveSellerAsync(channel, sellerId)     → (tenantId, accountId) ou null
  ClaimSellerAsync(channel, sellerId, tenantId, accountId)   → Result (recusa se ativo em outra empresa)
  ReleaseSellerAsync(channel, sellerId, tenantId)
  PauseAppAsync(channel, until, reason)     → "muitas chamadas", erro de credencial do aplicativo ou disjuntor de renovações
  PlatformReturnUrlAsync(tenantId)          → endereço de tela sob o domínio da plataforma para a volta da autorização

IMarketplaceAppCredentials                  (só o serviço de tokens pode referenciar: teste de arquitetura, S-12)
  AuthenticatorAsync(channel)               → aplica a credencial do aplicativo; aceita a atual e a anterior no período de troca

IMarketplaceNoticeInbox
  EnqueueAsync(channel, sellerId, topic, resourceId)   → grava os quatro campos; mesma resposta em qualquer caso
  TakeForTenantAsync(tenantId, max) / AckAsync(ids)

IMarketplaceAppBudget
  ReserveAsync(channel, tenantId, accountId, calls)    → cota concedida (pode ser menor que a pedida)
  ReturnAsync(...)
```

### 5.9 O que o Marketplaces expõe (`Marketplaces.Contracts`)

Só os eventos da seção 6 e os tipos deles. Nenhuma interface: ninguém chama o módulo.

## 6. Eventos (outbox)

Nenhum evento leva nome, apelido, documento, endereço, telefone ou e-mail do comprador, nem token. O consumidor relê pelo contrato.

**Novos**

| Evento | Publicado por | Quando | Consumidor |
|---|---|---|---|
| `StockAvailabilityChanged(ItemId, LocationId)` | Inventory | O físico ou o reservado da posição mudou, **e o item tem interesse registrado** (A-2). Sai do `StockLedger` (onde o físico muda, `StockLedger.cs:126` e `:322`) e do `ReservationAllocator` (onde o reservado muda, `ReservationAllocator.cs:96`, `:174`, `:293`, `:403`, `:457`, `:470`), na transação do movimento, **um por item e local por transação**, como o `ItemAverageCostChanged` já faz (`StockLedger.cs:453-468`). Só os ids: o valor é lido na hora. A MKT-00g2 tem critério de latência do movimento à chamada ao canal | Marketplaces (estoque publicado). Depois, o PDV pode trocar a consulta por intervalo |
| `ChannelAccountConnected(AccountId, Channel)` / `ChannelAccountStatusChanged(AccountId, Channel, Status)` | Marketplaces | Conectar, pausar, acesso vencido, reautorizar, desconectar | Notificações (inclusive o e-mail aos Proprietários a cada conta conectada, S-5) |
| `ChannelOrderImported(ChannelOrderId, AccountId, Channel, SalesOrderId?, Pending[])` | Marketplaces | Pedido importado ou atualizado | Notificações (alertas com ação) |
| `ChannelOrderNeedsAction(ChannelOrderId, SalesOrderId?, Kind, DueAt?)` | Marketplaces | "Vendido sem saldo", "Aguardando vínculo", "Cancelar ou devolver a nota", nota não entregue ao canal, prazo de despacho vencendo | Notificações e Minha pauta; "Vendido sem saldo" e prazo de despacho também por e-mail (U-13) |
| `ChannelPublishHeld(AccountId, Count, Reason)` | Marketplaces | O disjuntor reteve uma publicação | Minha pauta de quem tem `marketplaces.approve` |
| `ChannelPayoutsImported(ImportId, AccountId)` | Marketplaces | Repasses importados: o resultado dos pedidos passa a "realizado" | Painel |
| `ChannelPayoutConfirmed(PayoutId, AccountId, Net)` | Marketplaces | Repasse confirmado (título baixado e despesas lançadas) | Painel |

**Consumidos**

| Evento | De | Para quê |
|---|---|---|
| `StockAvailabilityChanged` | Inventory | Enfileirar `PublishStock` dos vínculos do item (e dos kits que o usam) |
| `PriceChanged`, `PriceListRepriced` (`CatalogContracts.cs:133-140`) | Catalog | Enfileirar `PublishPrice` dos vínculos afetados |
| `ProductChanged` (`CatalogContracts.cs:128`) | Catalog | Produto desativado ou excluído: vínculo ganha `pending_reason`, estoque publicado vai a zero |
| `OrderPicked`, `OrderShipped`, `OrderDelivered` (VND-02b-1), `OrderInvoiced` (VND-02b-2) | Sales | Espelho do pedido; `OrderInvoiced` enfileira `SendInvoice` |
| `InvoiceAuthorized`, `InvoiceCancelled`, `InvoiceRejected` (`OutgoingInvoiceContracts.cs:23-38`, com o `SaleId` que a VND-02b-2 acrescenta) | Fiscal | Chave da nota no espelho; cancelamento da nota fecha a tarefa "Cancelar ou devolver a nota" |
| `OrderCancelled` (`SalesOrderContracts.cs:65`) | Sales | Pedido de canal cancelado no ERP: alerta "Cancele também no Mercado Livre (abre em outra aba)" e "Já fiz" |
| `SubjectAnonymized` (`PersonalDataAnonymization.cs:275`) | LGPD | Anonimizar o que o módulo guarda do titular |

Os avisos de canal **não** chegam pelo `WebhookReceived` dos provedores com `tenantKey`: vêm da caixa de entrada do catálogo, por job (S-3).

## 7. Permissões

Módulo `marketplaces` ("Canais de venda", área Loja), ações padrão e duas específicas, registradas no `ModuleCatalog` e no seed. Módulos `marketplace_<canal>` (o primeiro, `marketplace_mercadolivre`) têm `view` e `edit` (A-11).

| Ato | Permissão |
|---|---|
| Ver contas, anúncios, vínculos, estoque e preço publicados, pedidos do canal, tarifas, repasses e saúde | `marketplaces.view` |
| Conectar ou reautorizar conta | `marketplaces.create` + **2FA no ato** (`RequireRecentTwoFactor`) |
| **Vincular** (criar, confirmar, "Confirmar N sugestões", planilha), trocar e desfazer vínculo | **`marketplaces.edit`** |
| Parâmetros da conta, as três chaves, pausar e retomar, reenviar chamada, importar anúncios, importar repasses e subir arquivo de repasse | `marketplaces.edit` |
| Editar "Onde lançar cada tarifa" | `marketplaces.edit` e `finance.edit` |
| Liberar publicação retida pelo disjuntor | `marketplaces.approve` |
| Confirmar repasse | `marketplaces.approve` + 2FA no ato; entra na `ApproverRequiresTwoFactorRule` por terminar em `.approve`. Quem importou pode confirmar conforme o parâmetro de autoconfirmação da conciliação (FIN-10b), **exceto arquivo enviado por pessoa** (S-10) |
| Desconectar conta | `marketplaces.delete` + 2FA no ato |
| Ver documento, nome completo e endereço do comprador | `marketplaces.view_buyer_data` (específica, ADR 0003; nasce só com o Proprietário, sem seed patch, como a `sales.view_customer_document` em `ModuleCatalog.cs:115-116`). Cada leitura grava `SensitiveRead` |
| **Imprimir etiqueta e corrigir o endereço de entrega**, com o documento ainda mascarado | **`marketplaces.ship`** (específica, nova, U-3, [PO]). Grupo **"Expedição"** sugerido no seed. Cada impressão é registrada |
| Emitir a nota | `fiscal.create` (como hoje; não é do módulo) |
| Dar o consentimento permanente para a nota sem clique | `fiscal.approve` + `marketplaces.edit` + 2FA no ato |
| Tarefa "Cancelar ou devolver a nota" | `fiscal.approve` |
| Separar, informar envio e entrega | `sales.edit` (VND-02b-1) |
| Ver o resultado do canal (custo e margem) | `marketplaces.view` e **`sales.view_cost`**: sem custo não há margem |
| Cadastrar o aplicativo do canal, trocar o segredo e liberar vendedor preso no índice | Super admin da plataforma, com 2FA |

`marketplaces.approve`, `marketplaces.view_buyer_data` e `marketplaces.ship` nunca são concedidas a aplicativo conectado (ADR 0008 e 0058 §6). Sem `view_buyer_data`, a API devolve o comprador mascarado (apelido do canal e cidade/UF), não só a tela; com `ship` e sem `view_buyer_data`, o endereço de entrega vem completo e o documento, mascarado.

## 8. Segredos

| Segredo | `SecretKind` | Escopo e item | Onde fica |
|---|---|---|---|
| Token de acesso e de renovação do lojista | `MarketplaceToken` (novo) | `SecretScope.ForTenant(tenantId)`, item = `channel_accounts.id` (`ISecretProtector.cs:19-21`): o token de uma conta não decifra em outra | `marketplaces.channel_account_tokens` |
| Verificador do PKCE | `MarketplaceToken`, item = `oauth_states.id` | Vive 10 minutos | `marketplaces.oauth_states` |
| Segredo do aplicativo do ERP no canal (o atual e, na troca, o anterior) | `MarketplaceAppCredentials` (novo) | `SecretScope.Platform`, item = `marketplace_apps.id` | `catalog.marketplace_apps` |
| Assinatura do `state` | Chave de assinatura que já existe (`TokenSigning`), com propósito próprio | — | Configuração |

Regras: os dois tipos entram no `SecretProtector.Purposes` e no `SecretsStartupCheck` (adendo à ADR 0007); o tipo `Secret` impede que o valor vá para log ou JSON; **o segredo do aplicativo e o token só são lidos pelo serviço de tokens**, que entrega um autenticador, e um teste de arquitetura reprova outra referência (S-12); teste de canário no log da aplicação e no `error_log` do nginx com token, `code`, `state`, verificador do PKCE e segredo do aplicativo; o `HttpClient` de cada conector tem lista fixa de hosts do canal, sem redirecionamento, e o cabeçalho de autorização fora do log.

## 9. Numeração, auditoria, retenção e LGPD

- **Numeração.** O pedido de canal usa o número do pedido de venda (`PV`, `SalesOrderRules.cs:35`) e guarda o do canal em `channel_number`. O repasse ganha o tipo novo `REP` (`REP-2026-0001`). Conta, anúncio e vínculo não têm número.
- **Auditoria.** `IAuditable` em `module_settings`, `channel_accounts`, `channel_fee_accounts`, `safety_stock_overrides`, `listing_links`, `channel_orders`, `payout_imports` e `payouts`. Conectar, reautorizar, pausar, ligar e desligar cada chave, liberar publicação retida, dar e retirar o consentimento da nota, desconectar, confirmar repasse e cada leitura de dado do comprador ou impressão de etiqueta são auditados com quem e quando. `listings`, `published_states`, `sync_requests`, `sweep_cursors`, `denied_resources` e `health_events` são dados de máquina, de alto volume, e ficam fora do interceptor. O ator das gravações feitas por job é "Integração {canal} (conta {apelido})".
- **O que é guardado do comprador, e onde.**

| Dado | Onde | Por quê |
|---|---|---|
| Id e apelido no canal | `channel_orders.buyer_external_id`, `buyer_nickname` | Achar o pedido e falar dele com o canal |
| Nome, CPF/CNPJ e endereço fiscal **como o canal informou** | `channel_orders.buyer_*` | Destinatário da nota daquele pedido, sem escrever em cadastro alheio (S-8) |
| Terceiro (cliente) | `parties.parties`: o existente, intocado, ou um novo com a marca de origem | O pedido exige cliente |
| Endereço de entrega | `sales.orders.ship_to_*` | Entrega e etiqueta |
| Etiqueta | Anexo ligado a `channel_shipments` | Impressão |
| XML enviado pelo lojista | Anexo ligado a `channel_orders` | Nota emitida por fora (U-8); segue a guarda fiscal |
| Relatório de repasses bruto | Anexo ligado a `payout_imports` | Prova da conferência |
| Telefone e e-mail | **Não são guardados** (D-11) | — |

- **Nada de dado do comprador** em `sync_requests.payload`, `health_events.data`, evento, webhook de saída, log ou mensagem de erro. **Do aviso do canal nada do corpo é guardado**, nem no catálogo nem no tenant: só canal, vendedor, tópico e recurso (S-2).
- **Retenção e eliminação** (parâmetro `buyer_data_retention_days` **da empresa**, 30 a 365, padrão 90; D-11). **O job roda mesmo com o módulo desligado**, e é a única exceção à regra "módulo desligado, nada roda":

| Caso | Prazo | Como elimina |
|---|---|---|
| Pedido cancelado **sem nota** | N dias depois do cancelamento | Job diário por tenant: `PurgeDeliveryDataAsync` anula `ship_to_*`; `buyer_nickname` e `buyer_*` do espelho viram nulos; a etiqueta é apagada; `IChannelBuyers.MinimizeAsync` anonimiza o terceiro **se ele foi criado pelo módulo** e não tem outro documento no ERP. Grava `buyer_data_purged_at` |
| Pedido entregue **com nota** | Guarda fiscal: 5 anos a partir do fim do exercício | Segue a regra de retenção que já existe (`PersonalDataAnonymization.cs:43-44`). Só a etiqueta e o endereço de entrega saem antes: N dias depois da entrega |
| Pedido entregue **sem nota pelo sistema e sem XML do lojista** | Como o cancelado, contado da entrega | Igual |
| Relatório de repasses bruto | Prazo **contado da importação** (S-7), não da confirmação | Anexo apagado; as linhas `payout_releases` (sem dado pessoal) ficam |
| Conta desconectada | Os prazos acima continuam correndo | O token é apagado na hora; pedidos e títulos ficam |
| Empresa suspensa ou módulo desligado (S-12) | Prazo de saída | Job da plataforma: revoga o acesso no canal, apaga o token e libera o vendedor no índice |
| Backups | Retenção escrita na política (S-7) | O dado eliminado some dos backups ao fim da retenção deles |

- **Pedido do titular (LGPD-01).** O módulo registra um `IPersonalDataProvider` (`PersonalData.cs:66-103`): exporta o que tem do titular (pedidos, endereço de entrega) e, na anonimização, aplica as regras acima.
- **Inventário.** As colunas **[PD]** entram no inventário de dado pessoal da ADR 0037. A tabela da P-28 só documenta: o prazo é em dias e o job é do módulo.
- **Roteiro de restauração** ganha um item: banco restaurado em outro ambiente não pode renovar token (S-6).
- **Lacunas de `cadastros/00-pre-requisitos.md`** (cifragem em repouso do dado do comprador, backup externo, plano de incidente) não são fechadas por este modelo: continuam pré-condição do MKT-03 (Amazon).

## 10. Pontos da revisão, com a decisão

Onde o plano não batia com o código ou com outro documento, e o que a revisão decidiu.

| # | O ponto | Decisão | Id |
|---|---|---|---|
| 1 | A rota de avisos que existe é `/webhooks/{provider}/{tenantKey}`, só no host da plataforma; a ADR 0031 §1 diz que nenhuma rota resolve tenant fora do `tenantKey` | **Caminho de recepção novo**, com adendo à ADR 0031: rota sem `tenantKey` em host próprio, que grava na caixa de entrada do catálogo e não abre banco de empresa antes de responder | S-3, A-12 |
| 2 | Todo provedor precisa de validador de origem; o aviso do Mercado Livre, pelo levantamento, não é assinado | Além de "vendedor conhecido" e aplicativo conferido: limite por origem e por vendedor, lista de endereços de origem, formato do id por tópico, memória curta de recurso negado e fatia máxima do orçamento. O aviso nunca é verdade | S-2 |
| 3 | Fila "por conta", mas o limite do canal é principalmente por aplicativo | Fila serializada por (conta, tipo, chave); orçamento do aplicativo por cotas reservadas no catálogo, não fração fixa | A-1 |
| 4 | O único do pedido é `(origin, source_app_id, external_id)` e não leva a conta | Chave externa `<canal>:<conta>:<id>`. A origem `Marketplace` não é usada por aplicativo conectado | A-4 |
| 5 | `ReserveAsync` é tudo ou nada | Método novo `ReserveAvailableAsync` | Mantido (MKT-00i2) |
| 6 | A linha do pedido exige produto; o pedido com linha sem vínculo ficava só no espelho | **Nenhum pedido some:** aparece na lista de pedidos com "Aguardando vínculo", prazo e as saídas "Vincular agora" e "Usar produto genérico". O job que expira reservas ignora pedido de canal | A-6 |
| 7 | O pedido não tem canal e a venda nasce com `SaleChannel.Online` fixo | Valor novo no enum e `sales.orders.sale_channel`, pelo contrato neutro "pedido pago fora" | A-5 |
| 8 | A D-14 dizia "receita pela data da nota"; o código usa a data da venda | **Receita pela data da venda.** D-14 corrigida | A-9 |
| 9 | "Repasse vira lote de liquidação (BNK-04)": o lote é a INT-14a e entra só por aplicativo parceiro | **Sem lote.** Conta de recebimento do canal, liberações importadas, conciliação de vários títulos para um lançamento (existe) e contrato novo de despesa sem ordem de pagamento. A frente da API financeira deixa de ser dependência | A-7 |
| 10 | Linhas do lote caem fora da DRE (ADR 0058 §10) | Deixa de existir: sem lote, a tarifa é despesa direta pelo `IDirectExpenses` | A-7 |
| 11 | `IFiscalEmitter` é de `Fiscal.Application`, não de `Contracts` | Método novo `IOutgoingInvoices.AuthorizedXmlAsync` | Mantido (MKT-00p) |
| 12 | Recebível de venda nasce do consumidor por dia, canal e forma | Forma do tipo `Marketplace`, que o consumidor ignora; o título é do `IChannelReceivables`. As características por origem de título viram uma tabela antes | MKT-00l0 (arquitetura 11) |
| 13 | `PartyAddress` e `Party.LegalName` não têm `[PersonalData]` | Decidir a marcação **antes** da importação de pedidos, com adendo de ADR. Terceiro existente nunca é preenchido | S-7, S-8 |
| 14 | Retenção em dias contra a regra do produto em anos | Job próprio do módulo, prazo em dias **por empresa**, rodando mesmo com o módulo desligado | Revisão §7 |
| 15 | "Os módulos de canal não têm ações próprias", mas provedor de aviso exige dono com `view` e `edit` | Módulo de canal tem `view` e `edit` | A-11 |
| 16 | As filas do Hangfire são lista fixa, com poucos trabalhadores | Fila própria; premissa de um processo de jobs e dois trabalhadores para todas as filas. Os avisos só vão a produção com a fila própria. **Se não bastar, um segundo processo de jobs: continua em aberto** (revisão §8.6) | A-1, S-9 |
| 17 | Aviso com resposta em tempo curto contra abrir o banco do tenant antes de responder | Caixa de entrada no catálogo **desde o início**, não "se a medição mostrar" | S-3 |
| 18 | O plano citava `GetXml` e `GetDanfePdf` | Corrigido no plano §1.2 | — |
| 19 | Token cru na chamada do conector | Autenticador no lugar do token; rodada em papel da Shopee antes de fixar os tipos | A-3 |
| 20 | `pending` e `member_ids` em jsonb; cursor na linha auditada; `CHECK` fechado nos tipos de linha | Tabelas, cursor em tabela própria, tipo como texto conferido no domínio | A-10 |
| 21 | Se o acesso do Mercado Livre alcança o relatório de repasses do Mercado Pago | **Continua em aberto**: a MKT-000 responde (revisão §8.4) | — |
| 22 | Instalação dedicada (D-19) não está no catálogo que o domínio central lê | **Continua em aberto** | — |
