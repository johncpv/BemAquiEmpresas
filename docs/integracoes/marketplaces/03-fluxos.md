# Marketplaces: fluxos e estados

Parte do [plano de marketplaces](00-plano.md). Usa as tabelas e os contratos de [02-modelo-de-dados.md](02-modelo-de-dados.md). Proposta de 03/12/2026, **com a revisão independente aplicada** ([05-revisao.md](05-revisao.md)): os ids S-x, A-x e U-x são as decisões dela.

Em cada fluxo: **quem age** (Pessoa, ERP, Canal), **o que é gravado**, **na falha** e **idempotência**. Regras que valem em todos:

- Toda chamada ao canal passa pela fila (`sync_requests`). O conector recebe um **autenticador**, nunca o token cru (A-3).
- Todo job recebe `tenantId` (`TenantJob`) e confere, no início, se `marketplaces` e o módulo do canal estão liberados, se a conta não está pausada nem desconectada, se a conta nasceu neste ambiente e se a chave daquele trabalho está ligada. **Única exceção:** a eliminação de dado pessoal roda mesmo com o módulo desligado.
- Nenhum efeito nasce do corpo de um aviso: dele só se leem quatro campos (canal, vendedor, tópico, recurso), e o resto é relido no canal.
- **Erro do aplicativo não é erro da conta** (S-1): falha de credencial do aplicativo pausa o aplicativo e alerta a plataforma; nenhuma conta muda de situação.
- Os números do Mercado Livre citados como exemplo (validade de token, prazo de resposta, tentativas) vieram de trecho de busca; a **MKT-000** os confere na documentação oficial. São configuração do conector (`Limits` e `catalog.marketplace_apps.connector_limits`), nunca constante do núcleo.

Ordem das entregas (revisão §2.1): M0 preparação, M1 conectar e vincular (seções 2 a 6), M2 pedidos e resultado previsto (7, 8, 9.1 e 14), M3 estoque e preço (10 e 11), M4 nota e envio (9.2, 12 e 13), M5 repasse (15).

## 1. Estados

### 1.1 Conta do canal (`channel_accounts.status`)

| Estado (na tela) | Significa | Chamadas saem? | Pedidos entram? | Como sai dele |
|---|---|---|---|---|
| (sem conta) | Autorização iniciada, ainda sem token | — | — | Volta da autorização com sucesso → `Connected` |
| `Connected` (**Conectada**) | Acesso válido. O que acontece depende das três chaves | Conforme as chaves | Se "Importar pedidos" está ligada | "Pausar" → `Paused`; falha definitiva de renovação **da conta**, depois da releitura → `Reauthorize`; "Desconectar" → `Disconnected` |
| `Reauthorize` (**Acesso vencido**) | O acesso não renova mais (revogado no canal, renovação perdida, validade vencida). A ação é "Reautorizar" | Não (os alvos ficam em `published_states`) | Não (os avisos viram varredura ao voltar) | "Reautorizar" com o **mesmo** vendedor → `Connected`; "Desconectar" |
| `Paused` (**Pausada**) | **Pausa pedida por pessoa.** Também é o tratamento de conta copiada de outro ambiente (motivo "Cópia de outro ambiente", S-6) | Não | Não (ao retomar, a varredura traz tudo) | "Retomar" → `Connected` (com varredura completa); "Desconectar". Conta de outro ambiente só sai por "Reautorizar" naquele ambiente |
| `Disconnected` (**Desconectada**) | Encerrada. Token apagado, índice do catálogo liberado | Não | Não | Final. Conectar de novo cria conta nova; os vínculos podem ser copiados da antiga |

**"Canal não liberado" não é estado da conta**: com o módulo do canal desligado, a conta mantém o estado e a tela mostra a marca "Canal não liberado", somente leitura (revisão §6).

Transição automática só existe de `Connected` para `Reauthorize`, e nunca por erro do aplicativo. Todas as outras são de pessoa, auditadas.

**As três chaves** (U-1), por conta, todas desligadas ao conectar:

| Chave | Liga quando | Efeito |
|---|---|---|
| **Importar pedidos** | A pessoa liga (`marketplaces.edit`) | Avisos e varredura criam pedido de venda com reserva |
| **Enviar estoque** | Só com "Importar pedidos" ligada; depois da prévia agrupada e da confirmação própria dos que zeram | `PublishStock` passa a sair |
| **Enviar preço** | A pessoa liga, depois da prévia | `PublishPrice` passa a sair. Nasce desligada e pode ficar assim |

Com as três desligadas, a conta importa anúncios e deixa vincular; nada é escrito no canal.

### 1.2 Pedido do canal × pedido de venda

Estados do pedido de venda: `Draft`, `Open`, `AwaitingPayment`, `Paid` e `Cancelled` são da VND-02a (`SalesOrderContracts.cs:11-18`); `Picked`, `Shipped` e `Delivered` chegam com a VND-02b-1 e `Invoiced` com a VND-02b-2. O pedido de canal **nunca** passa por `Draft` nem por `AwaitingPayment` (não há cobrança do ERP).

| Situação no canal (`channel_status`) | Pedido de venda | Quem move | Observação |
|---|---|---|---|
| `PendingPayment` | `Open` (estoque reservado; **a reserva de pedido de canal não expira por prazo**, A-6) | ERP, na importação | O canal já tirou a unidade da vitrine; reservar evita vender a mesma em outro canal |
| `Paid` | `Paid` (virou venda, com a forma "Pago no canal") | ERP, na importação ou ao reler | Daqui em diante entra na fila da lista de pedidos |
| `Paid` / `ReadyToShip` | `Picked` | **Pessoa** ("Marcar N como separados", `sales.edit`) | O canal não sabe da separação |
| `ReadyToShip` (nota pendente no canal) | `Invoiced` | **Pessoa** emite a nota (`fiscal.create`), ou o consentimento permanente da conta (U-9); o ERP entrega o XML ao canal | **A nota sai de `Paid` ou de `Picked`, conforme o parâmetro da conta; o padrão é pago no canal** (revisão §7) |
| `Shipped` | `Shipped` | ERP, ao reler o envio (fato do canal, sem efeito fiscal nem financeiro) | Se o ERP ainda não tem nota nem separação, o pedido **não** muda e ganha a pendência `ShippedAheadOfErp`. **Não existe "Marcar como despachado" para envio do canal** (revisão §7) |
| `Delivered` | `Delivered` | ERP, ao reler o envio | Mesma regra |
| `Cancelled` antes da nota | `Cancelled` (reserva liberada; se já era venda, venda estornada) | ERP, ao reler | Seção 9.1 |
| `Cancelled` depois da nota | Fica em `Invoiced` ou adiante, com a tarefa "Cancelar ou devolver a nota" | **Pessoa** (`fiscal.approve`) | Sem estorno automático |
| `Returned` | Fica `Delivered`, com incidente `Return` e a tarefa "Receber devolução" | **Pessoa** | Devolução de venda fora do caixa (MKT-00k2); o efeito financeiro vem no repasse |

Pendências do espelho (`channel_order_pendings`), **todas com saída** (U-10):

| Pendência | Quando | Saídas |
|---|---|---|
| `AwaitingLink` ("Aguardando vínculo") | Alguma linha sem vínculo confirmado. Tem prazo (`due_at`) | "Vincular agora"; "Usar produto genérico" (se a conta tem um configurado) |
| `SoldWithoutStock` ("Vendido sem saldo") | A reserva não cobriu tudo. Mostra o prazo de despacho | "Ajustar estoque", "Transferir", "Comprar"; "Cancelar no Mercado Livre (abre em outra aba)" e depois "Já fiz" |
| `SoldBelowMinimum` | Preço do canal abaixo do mínimo | "Ver preço do anúncio"; **"Marcar como visto"** |
| `BuyerDataMissing` | Sem documento ou endereço fiscal para a nota | "Completar os dados do comprador" (com `view_buyer_data`) |
| `InvoiceBlocked` | DIFAL ou regra fiscal impede a emissão pelo sistema (D-03) | **"Enviar o XML da nota emitida por fora"** (U-8) |
| `InvoiceAwaitingChannel` | Nota enviada, o canal ainda não aceitou | Só acompanha |
| `InvoiceNotSent` | XML não entregue ao canal depois das tentativas | "Reenviar nota" |
| `ShippedAheadOfErp` | O canal diz enviado e o ERP ainda não separou ou não tem nota | "Separar" / "Emitir nota" |
| `CancelOrReturnInvoice` | Cancelado no canal com nota autorizada. **Mostra até quando dá para cancelar** | "Cancelar nota" / "Registrar devolução" |
| `ChannelFulfillment` | Pedido atendido pelo centro do canal (D-15) | Só leitura: virou venda e título, sem estoque |

## 2. Conectar conta

Pré-condições: `marketplaces` e `marketplace_<canal>` liberados; aplicativo do canal `Active` em `catalog.marketplace_apps`.

1. **Pessoa** (`marketplaces.create`) escolhe o canal em Canais de venda → "Conectar conta" e informa o código do autenticador. **ERP** confere o 2FA no ato (`RequireRecentTwoFactor`). A tela pergunta: "Outro sistema atualiza o estoque desta conta? Desligue lá antes de ligar aqui." (U-1); a resposta fica na conta.
2. **ERP** gera um `state` aleatório de 256 bits, assinado, com tenant, usuário, canal e validade de 10 minutos, e o par do **PKCE** (verificador e desafio; obrigatório, S-5). Grava em `oauth_states` o hash do `state`, o verificador cifrado e o hash de um **cookie de início** que entrega ao navegador (`HttpOnly`, `Secure`, curto). Devolve a URL de autorização do canal (`BuildAuthorizationUrl`, com o desafio), que aponta a volta para `https://integracoes.bemaquiapp.com.br/oauth/<canal>/callback`.
3. **Pessoa** autoriza no site do canal, logada na conta de vendedor.
4. **Canal** redireciona o navegador para o domínio central com `code` e `state`.
5. **ERP (domínio central)**, rota anônima: confere a assinatura e a validade do `state`, lê o tenant de dentro dele e responde 302 para uma **rota de tela** da empresa, `…/app/canais/contas/retorno`, com o mesmo `code` e `state`. **Só redireciona para endereço sob o domínio da plataforma** (`IMarketplaceDirectory.PlatformReturnUrlAsync`), nunca para domínio próprio de cliente nem para endereço vindo da requisição. Não abre banco de tenant, não troca o código, não grava nada. `state` inválido: página de erro genérica, sem redirecionar.
6. **ERP (tela)**: a rota de tela mostra "Concluindo a conexão" e chama a API com sessão (`POST /api/v1/marketplaces/oauth/complete`). **A volta é rota de tela, não da API** (revisão §7).
7. **ERP (API da empresa)**: exige a sessão do **mesmo usuário** do `state` e o **cookie de início** do mesmo navegador; consome o `state` (uso único); troca o `code` pelo token com o verificador do PKCE (`ExchangeCodeAsync`, credencial do aplicativo aplicada pelo serviço de tokens); lê o vendedor (`GetSellerAsync`).
8. **ERP** reserva o vendedor no índice (`ClaimSellerAsync`). Se já está ativo em outra empresa: revoga o token recém-obtido e mostra "Esta conta já está conectada em outra empresa.". Para vendedor preso no índice há procedimento da plataforma (S-5).
9. **ERP** grava `channel_accounts` (`Connected`, com o **ambiente de origem** e as **três chaves desligadas**) e `channel_account_tokens` (cifrados), na mesma transação; publica `ChannelAccountConnected`; audita.
10. **ERP** envia **e-mail aos Proprietários** da empresa: "Uma conta do Mercado Livre foi conectada por {pessoa}" (S-5).
11. **ERP** leva a pessoa aos Primeiros passos, que pedem o que falta e oferecem o próximo passo: "Importar anúncios".

| | |
|---|---|
| **Gravado** | `oauth_states`, `channel_accounts`, `channel_account_tokens`, `catalog.marketplace_seller_index`, auditoria |
| **Na falha** | Negado no canal ou `state` vencido: nada gravado, a tela explica e oferece tentar de novo. Cookie de início ausente ou de outro navegador: recusa, "Conclua a conexão no mesmo navegador em que começou". Troca do código falhou por credencial do **aplicativo**: aplicativo pausado, alerta à plataforma, a tela diz que não é erro da pessoa. Índice gravado e transação do tenant desfeita: um job solta entradas do índice sem conta correspondente |
| **Idempotência** | `state` de uso único; único parcial `(channel, seller_id)` na conta e no índice. Repetir a volta com o mesmo `state` dá erro, sem efeito |

**Reautorizar** é o mesmo fluxo com `account_id` no `oauth_states`; no passo 7, o vendedor devolvido precisa ser o da conta. Se for outro, o token é revogado e a mensagem é "Entre no canal com a conta {apelido} para reautorizar.". Reautorizar numa conta copiada de outro ambiente grava o ambiente atual como o de origem.

## 3. Renovar o acesso

O token de renovação pode ser de **uso único**: cada renovação devolve um novo e invalida o anterior (no Mercado Livre, pelo levantamento: acesso de 6 h e renovação válida por 6 meses). Duas renovações em paralelo perdem a conta.

1. **ERP**: o serviço de tokens monta o autenticador de cada chamada. Se `access_expires_at` está a menos da margem configurada, renova antes. Um job recorrente por tenant também renova o que vence na próxima hora e alerta o que está perto do fim da validade da renovação ("O acesso à conta vence em 3 dias").
2. **Guardas antes de renovar** (S-1, S-6): o aplicativo não está pausado; o disjuntor de renovações não está aberto; **o ambiente em execução é o `origin_environment` da conta** (cópia do banco em outro ambiente não renova: a conta é tratada como pausada).
3. **ERP** toma a trava **com dono**: `UPDATE channel_account_tokens SET refreshing_until = now() + <trava>, refresh_owner = <id desta execução> WHERE account_id = … AND (refreshing_until IS NULL OR refreshing_until < now()) AND refresh_generation = <lida>`. Zero linhas: outro já está renovando; espera um instante e relê o token (já novo).
4. **ERP** chama o canal (`RefreshAsync`) **fora** de transação de banco, com **tempo limite menor que a trava**: a trava nunca vence com a chamada ainda em curso.
5. **Canal** devolve o par novo.
6. **ERP** grava, num único `UPDATE` condicionado à geração lida **e ao dono da trava**: os dois cifrados, as validades, `refresh_generation + 1`, trava e dono nulos.

| Falha | O que acontece |
|---|---|
| **Transitória** (rede, 5xx, limite) | Solta a trava, tenta de novo com espera crescente; o acesso atual continua em uso enquanto valer |
| **Credencial do aplicativo** (`Unauthorized` com escopo `App`) | **Não é erro da conta.** Aplicativo `Paused` (`CredentialError`), alerta à plataforma, nenhuma conta muda de situação |
| **Definitiva da conta** (concessão inválida) | **Relê a linha antes de marcar**: se a geração mudou (outro processo renovou), usa o token novo e não marca nada. Se não mudou: conta → `Reauthorize` ("Acesso vencido"), `health_events` `TokenRefreshFailed` crítico, aviso a quem tem `marketplaces.create` |
| **Várias definitivas em contas diferentes numa janela** | Disjuntor: aplicativo `Paused` (`RefreshBreaker`), as renovações param e a plataforma é alertada. Protege contra um problema nosso ou do canal derrubar todas as contas |
| **Processo morto entre o passo 5 e o 6** (o canal girou e o ERP não gravou) | A trava vence, a próxima tentativa falha como definitiva e a conta vai a "Acesso vencido". Risco residual aceito; a mitigação é a chamada mais curta que a trava e renovar com folga |

**Troca do segredo do aplicativo** (super admin, 2FA): o novo e o antigo valem juntos até `previous_valid_until`; o serviço de tokens tenta o atual e, se recusado, o anterior. Passado o prazo, o anterior é apagado (S-1).

| | |
|---|---|
| **Gravado** | `channel_account_tokens`; auditoria "token renovado, geração N" (sem valor) |
| **Idempotência** | A geração e o dono são a chave: só grava quem leu a geração vigente e tem a trava |

## 4. Aviso do canal

Caminho de recepção **novo**, separado do receptor de webhooks com `tenantKey` (adendo à ADR 0031): aquele só valida credencial guardada por tenant e responde de formas diferentes (S-3).

1. **Canal** faz `POST https://integracoes.bemaquiapp.com.br/webhooks/<canal>`.
2. **ERP (rota de avisos)**, sem abrir banco de empresa:
   - confere tamanho, tipo de mídia e **endereço de origem** contra a lista do canal (`notice_source_ranges`, configuração);
   - aplica o **limite por origem** e o **limite por vendedor**;
   - o conector lê **quatro campos** do corpo (`ParseNotification`): vendedor, aplicativo, tópico e recurso, e confere o **formato do id para aquele tópico**;
   - resolve `(canal, vendedor)` no índice do catálogo e confere que o aplicativo do corpo é o nosso;
   - grava na **caixa de entrada do catálogo** (`marketplace_notice_inbox`) só canal, vendedor, tópico e recurso. **Nada do corpo é guardado.**
3. **ERP** responde **sempre a mesma coisa, no mesmo tempo**: 200 com corpo vazio, tenha gravado, descartado (vendedor desconhecido, aplicativo errado, formato inválido, origem fora da lista, limite) ou repetido. A rota não serve de oráculo. O que foi descartado conta para o alerta de recusas.
4. **ERP (job de entrega)** leva as linhas pendentes à empresa dona: confere módulos, situação da conta e a chave "Importar pedidos" (para tópico de pedido) e cria um `sync_request` do tipo do tópico (`FetchOrder`, `FetchShipment`, `FetchListing`…), com `coalesce_key` = recurso e origem `Notice`. Módulo desligado: descarta. Conta pausada ou com acesso vencido: descarta; a varredura recupera ao voltar.
5. **Teto de pendentes**: vendedor com mais linhas pendentes que o teto tem as linhas trocadas por **um pedido de varredura** daquela conta. Nunca descarte (S-2).
6. **ERP (fila)** relê o recurso no canal **com a credencial da conta dona** e aplica o fluxo correspondente. A reconsulta de aviso tem **fatia máxima do orçamento** da conta e do aplicativo: enxurrada de avisos não tira a vez de estoque e pedidos legítimos. Recurso que o canal **nega** àquela conta entra em `denied_resources` por alguns minutos: o mesmo aviso repetido não gasta outra chamada.

| | |
|---|---|
| **Gravado** | `catalog.marketplace_notice_inbox` (quatro campos), `sync_requests`, `denied_resources` |
| **Na falha** | Catálogo fora: 503 e o canal repete. Job de entrega com erro: nova tentativa; a linha continua pendente. Aviso perdido de vez: a **varredura** consulta os avisos que o canal não conseguiu entregar, quando o canal oferece isso (no Mercado Livre, pelo levantamento, ficam 2 dias disponíveis), e relista pedidos por data |
| **Idempotência** | Único parcial na caixa de entrada por `(canal, vendedor, tópico, recurso)` pendente; serialização na fila (dez avisos do mesmo pedido = uma reconsulta); a reconsulta é idempotente pelo único de cada tabela de destino |

**Por que um aviso forjado não faz estrago:** quem conhece o id de um vendedor só consegue fazer o ERP reler, com a credencial daquele vendedor, um recurso que o canal vai confirmar ou negar. O custo do abuso é chamada gasta, contida pelos dois limites da rota, pela lista de origens, pela memória de recurso negado e pela fatia máxima do orçamento. **Os avisos só vão a produção com a fila própria** (S-9).

## 5. Fila de chamadas

1. **Entrada**: evento, aviso, varredura ou pessoa criam um `sync_request`. Havendo um pendente da mesma `(conta, tipo, chave)`, não entra outro.
2. **Serialização** (A-1): um pendente **não é retirado enquanto o anterior da mesma chave está em execução**. A mudança que chega durante a execução fica pendente e roda depois, lendo o valor do momento.
3. **Orçamento**: antes de chamar, a execução reserva uma **cota** do orçamento do aplicativo no catálogo (`IMarketplaceAppBudget.ReserveAsync`) e respeita o ritmo da conta (`channel_throttle`). Devolve o que não usou. Não há fração fixa por conta: conta parada não segura orçamento.
4. **Uma empresa não ocupa a fila** (S-9): cada execução tem lote e tempo máximos e as contas entram em rodízio.
5. **Prioridade**: pedido antes de estoque, estoque antes de preço, varredura por último.
6. **"Muitas chamadas"**: pausa a conta (`channel_throttle.paused_until`) ou o aplicativo inteiro (`marketplace_apps.paused_until`), conforme o escopo que o conector informa.
7. **Falha**: nova tentativa com espera crescente; no fim, `DeadLettered` com alerta e "Reenviar". `RejectedByChannel` não é falha: é estado, sem repetição.

Premissa registrada: **um processo de jobs e dois trabalhadores para todas as filas**, com a fila própria do módulo. Se não bastar, entra uma história de infraestrutura para um segundo processo (revisão §8.6).

## 6. Importar e vincular anúncios

### 6.1 Importar (MKT-00e1)

1. **Pessoa** (`marketplaces.edit`) aciona "Importar anúncios". Também roda sozinho na primeira conexão e na varredura diária.
2. **ERP** cria um `sync_request` `ImportListings`; a fila pagina `ListListingsAsync` (cursor em `sweep_cursors`) e faz *upsert* de `listings` e `listing_variations`. **Sem foto.** O link "Ver no canal" só é gravado se for `https` e no endereço do canal (S-11). Anúncio que deixou de vir ganha `removed_at`.
3. **Anúncio novo** detectado depois da primeira importação vira o aviso "1 anúncio novo para vincular" (U-15).
4. Aviso de anúncio alterado → `FetchListing` → atualiza `listings`; variação nova aparece em "Sem vínculo".

### 6.2 Vincular (MKT-00e2, `marketplaces.edit`)

1. **ERP** sugere vínculos (`Suggested`, `units_per_sale = 1`), só quando o produto é **um só**:

| Critério | Rótulo | No lote |
|---|---|---|
| SKU do anúncio igual ao código do produto | "SKU igual" | Marcado |
| Código de barras igual | "Código de barras igual" | Marcado |
| SKU igual sem diferença de maiúsculas e espaços | **"Quase igual: confira"** | Desmarcado |

2. **Pessoa** revê as sugestões e confirma em lote, vincula à mão (produto, que pode ser kit, e **quantidade inteira por unidade vendida, maior ou igual a 1**, S-4) ou **exporta a planilha, preenche e importa**. A importação da planilha mostra a prévia e os erros por linha antes de gravar.
3. "Sem vínculo" vem **ordenado pelas vendas dos últimos 30 dias**, e o passo mostra o peso: "21 anúncios sem vínculo respondem por 34% das suas vendas" (U-2).
4. **ERP**, ao confirmar: cria `published_states`, registra o interesse no item (`IStockAvailabilityInterest`) e calcula os alvos. **Nada é enviado**: o envio depende das chaves (seção 10). Lote acima de N anúncios com as chaves ligadas fica **retido** pelo disjuntor (S-4).
5. No produto: "Copiar o código para o SKU do anúncio" e o link para criar o anúncio no canal (U-15).

| | |
|---|---|
| **Gravado** | `listings`, `listing_variations`, `listing_links`, `published_states`, auditoria dos vínculos |
| **Na falha** | Página com erro: o cursor fica e a importação retoma. Produto do vínculo desativado ou excluído (`ProductChanged`): o vínculo ganha `pending_reason`, o alvo de estoque vai a zero e a tela avisa |
| **Idempotência** | *Upsert* por `(account_id, external_id)`; vínculo único por anúncio e variação; reimportar não mexe em vínculo confirmado |

Regras: anúncio com `fulfillment = Channel` pode ser vinculado (para o pedido resolver o produto), mas nunca recebe estoque. Anúncio com variações só é vinculado por variação.

## 7. Pedido de venda pago fora (Vendas)

### 7.1 Origem, canal, preço, pagamento, entrega e reserva (MKT-00i1, 00i2)

O Vendas ganha o contrato **neutro** `IExternallyPaidOrders` (A-5), sem nome de canal, que serve ao marketplace e, depois, à loja virtual. Numa transação do Sales, `ImportAsync`:

- cria o pedido com a origem e o canal informados, o número de exibição, a chave externa **com a conta** (`<canal>:<conta>:<id>`, A-4), o **preço praticado fora** em cada linha (com o de tabela e o mínimo ao lado), frete, endereço de entrega e prazo de despacho;
- reserva o que houver (`ReserveAvailableAsync`); faltou: `sold_without_stock` e a lista de faltas;
- preço abaixo do mínimo: `below_minimum_external` (só marca; nada é bloqueado, D-08);
- não pago → `Open`; pago → `Paid` e vira venda com a forma informada (a baixa de estoque segue o consumidor de hoje, que estaciona a baixa como falta quando não há saldo, `SaleStockConsumer.cs:98-104`);
- `StockHandling = None`: **sem reserva e sem baixa** (pedido atendido pelo centro do canal).

O job que expira reservas **ignora** pedido pago fora (A-6). Aplicativo conectado não usa a origem `Marketplace`.

### 7.2 Depois do pedido

Separação, envio e entrega são da VND-02b-1; a nota da venda, da VND-02b-2; o frete na venda e na nota, também da VND-02b-2 (a antiga VND-02b-3 foi absorvida). A devolução de venda fora do caixa é a MKT-00k2 (seção 9.2).

## 8. Importar pedido

Pré-condição: chave **"Importar pedidos"** ligada.

1. **Gatilho**: aviso (seção 4), varredura ou "Buscar pedido" pela tela. A fila executa `FetchOrder`.
2. **ERP** relê o pedido no canal (`GetOrderAsync`). Se ele pertence a um **carrinho** (no Mercado Livre, pelo levantamento, o `pack_id`), relê o carrinho inteiro: o espelho é **um** (`is_cart`, membros em `channel_order_members`), com `external_id` = id do carrinho.
3. **ERP** faz *upsert* do espelho (`channel_orders`, `channel_order_lines`) pelo único `(account_id, external_id)`. Se o `raw_hash` não mudou, para aqui.
4. **ERP** resolve cada linha pelo vínculo confirmado do anúncio ou variação: produto, quantidade × quantidade por unidade vendida, preço do canal, preço de tabela e mínimo (para comparar).
5. **Linha sem vínculo: o pedido não some** (A-6). O espelho ganha a pendência `AwaitingLink`, com prazo (`unlinked_order_deadline_hours`), e **aparece na lista de pedidos** com "Aguardando vínculo". As linhas já vinculadas reservam em nome do espelho (`ReserveAvailableAsync`, origem `ChannelOrder`). Saídas:
   - **"Vincular agora"**: a pessoa vincula, o `FetchOrder` roda de novo e segue do passo 6;
   - **"Usar produto genérico"** (se a conta tem `generic_product_id`): as linhas sem vínculo entram com o produto genérico, marcadas, e o pedido segue. Sem reserva para elas; o resultado mostra "Sem custo".
6. **Comprador** (S-8): o ERP lê os dados fiscais (`GetBuyerBillingAsync`) e grava **no espelho** o que o canal informou. `IChannelBuyers.EnsureAsync`: documento que já existe no cadastro → usa o terceiro existente **sem preencher nem alterar nada nele**; sem cadastro → cria com o mínimo e a marca de origem; sem documento → nasce só com o nome e a marca, e o pedido ganha `BuyerDataMissing`. Telefone e e-mail não são gravados. A marcação de nome e endereço do terceiro como dado pessoal já está decidida antes desta história (S-7).
7. **Envio**: lê o envio (`GetShipmentAsync`) para o endereço de entrega, o modo, o prazo de despacho e o custo do vendedor; grava `channel_shipments`.
8. **Pedido de venda**: `IExternallyPaidOrders.ImportAsync` (seção 7.1), com `ExternalKey = "<canal>:<conta>:<id>"`.
9. **Pedido do Full** (D-15, [PO]): `fulfillment = Channel` → `StockHandling = None`. **Vira venda e título, sem reserva e sem baixa de estoque**, com a marca `ChannelFulfillment`.
10. **ERP** grava no espelho `sales_order_id`, `sale_id` e as pendências; libera a reserva feita em nome do espelho; publica `ChannelOrderImported` e, havendo pendência, `ChannelOrderNeedsAction` (com o prazo). "Vendido sem saldo" e prazo de despacho vencendo vão também por e-mail (U-13).
11. **ERP** enfileira `FetchFees` (seção 14).

| | |
|---|---|
| **Gravado** | `channel_orders`, `channel_order_members`, `channel_order_lines`, `channel_order_pendings`, `channel_shipments`; `parties` (só terceiro novo); `sales.orders`, `order_lines`, `order_transitions`; reservas; venda; eventos `OrderCreated`, `OrderConfirmed`, `OrderPaid` |
| **Na falha** | Qualquer erro desfaz a transação daquele passo e o `sync_request` volta à fila. Espelho gravado e pedido de venda não: a próxima execução retoma do passo 4. Canal fora: espera crescente. Depois do limite: `DeadLettered` com alerta crítico (pedido sem importar custa reputação) |
| **Idempotência** | Único do espelho; chave com a conta no pedido de venda; `Replayed` devolve o mesmo pedido. Pedido relido com situação nova só aplica a transição que falta (`MarkPaidAsync`, cancelamento) |

**Pedido novo num carrinho já importado:** se o conjunto de membros mudar depois de o pedido de venda existir, o ERP não edita o pedido: abre a pendência e alerta, porque isso não deveria acontecer depois do pagamento.

## 9. Cancelamento e devolução

### 9.1 Cancelamento vindo do canal (MKT-00k1, M2)

1. **Canal** avisa; **ERP** relê o pedido e vê `Cancelled`.
2. **ERP** chama `IExternallyPaidOrders.CancelExternalAsync`:

| Pedido de venda em | O que acontece |
|---|---|
| Sem pedido de venda (só espelho, "Aguardando vínculo") | Libera a reserva do espelho; espelho `Cancelled`; pendência resolvida |
| `Open` | `Cancelled`; reserva liberada (o evento de estoque devolve o disponível aos canais) |
| `Paid` ou `Picked`, sem nota autorizada | `Cancelled`; venda estornada pela regra da VND-02a/02b; rascunho de nota descartado; título contra o canal cancelado (`IChannelReceivables.CancelAsync`) |
| Nota em processamento | Espera a resposta da SEFAZ e reavalia |
| `Invoiced` em diante | **Nada muda sozinho.** Devolve `NeedsInvoiceAction` com o **prazo até quando dá para cancelar a nota**: pendência `CancelOrReturnInvoice`, tarefa na Minha pauta para quem tem **`fiscal.approve`** ("Cancelar NF-e" dentro do prazo, ou nota de devolução). Depois da nota cancelada (`InvoiceCancelled`), o cancelamento é reaplicado |

3. **ERP** grava `cancelled_at`, `cancel_origin` e publica `ChannelOrderNeedsAction` quando sobra tarefa.

**Cancelado no ERP por pessoa** (`OrderCancelled` de um pedido de canal): o ERP não cancela a venda no canal nesta fase. Abre o alerta "Cancele também no Mercado Livre (abre em outra aba)" e, depois, "Já fiz" (U-10).

### 9.2 Devolução de venda fora do caixa (MKT-00k2, M4)

A devolução de venda hoje só existe para o caixa. Entra a devolução de venda de pedido pago fora:

1. **Canal** avisa a devolução; **ERP** relê (`GetIncidentsAsync`) e faz *upsert* de `channel_order_incidents` (tipo, situação, **motivo em código**, **prazo de resposta**, valor). Isso já existe desde o M2, só como leitura (MKT-01i).
2. Devolução aprovada: tarefa `ReceiveReturn`. **Pessoa** dá entrada da mercadoria pela devolução de venda fora do caixa, com a confirmação de estoque, e emite a nota de devolução quando a nota existe (VND-02b-2).
3. O efeito financeiro (estorno ao comprador, devolução de tarifa) **não** é lançado aqui: chega como linha `Refund` ou `Chargeback` no repasse (seção 15).

| | |
|---|---|
| **Na falha** | Cancelamento ou devolução que não pôde ser aplicado fica como pendência visível, nunca silenciosa |
| **Idempotência** | Cancelar pedido já cancelado não faz nada; incidente por `(pedido, tipo, id externo)` |

## 10. Estoque publicado

Entrega M3, **depois dos pedidos**: sem importar pedidos, o canal baixa a própria quantidade a cada venda e a varredura devolveria a unidade vendida.

### 10.1 Cálculo (MKT-00g1)

Para cada vínculo confirmado, sem pendência e com `publish_stock`:

```
disponível  = IStockBalances.GetAsync(itens, local da conta)        (físico − reservado)
se kit      → KitStock.Available(componentes, disponível)           (kits inteiros, pelo menor componente)
segurança   = exceção do produto, senão a da conta                  (só unidades, U-12)
alvo        = piso( max(0, disponível − segurança) ÷ quantidade por unidade vendida )
```

O mesmo disponível vale para todos os vínculos e todas as contas do mesmo local: não há quota por canal. Em percentual, a última unidade nunca venderia: por isso só unidades nesta fase.

### 10.2 Ligar "Enviar estoque" (MKT-00g1, U-1)

1. Só liga com "Importar pedidos" ligada.
2. **ERP** calcula a **prévia completa e agrupada**: "37 vão a zero · 12 caem mais da metade · 45 sobem · 61 não mudam", cada grupo abrindo a lista.
3. **Pessoa** (`marketplaces.edit`) confirma. Os que **vão a zero** têm confirmação própria.
4. **ERP** liga a chave e enfileira `PublishStock` de todos os vínculos.

### 10.3 Por evento (MKT-00f, 00g2)

1. **ERP (Estoque)**: movimento ou reserva de **item com interesse registrado** publica `StockAvailabilityChanged(ItemId, LocationId)` no outbox, na transação do movimento, um por item e local por transação (A-2).
2. **ERP (Marketplaces)**: o consumidor acha os vínculos do item (direto ou como componente de kit) nas contas daquele local com a chave ligada e enfileira `PublishStock` com `coalesce_key = stock:<link_id>`. Não calcula nada aqui.
3. **ERP (fila)**: ao executar, calcula o alvo **com o saldo do momento**, grava `stock_target` e compara com `stock_published`. Igual: `InSync`, sem chamada.
4. **Disjuntor de publicação** (S-4): se o estoque **sobe** acima do limite em relação ao publicado, a linha fica `Held`, publica `ChannelPublishHeld`, e só sai quando alguém com `marketplaces.approve` confirma. Queda de estoque nunca é retida.
5. Diferente e não retido: `SetStockAsync`. **Canal** aceita: grava `stock_published` e a hora. Canal recusa por regra dele: `RejectedByChannel`, com o código e a mensagem segura.

Critério de aceite de latência: do movimento de estoque à chamada ao canal, dentro do tempo fixado na MKT-00g2.

### 10.4 Varredura

Job recorrente global que enfileira um job por tenant com o módulo liberado (`GlobalRecurringJob.ShouldEnqueueAsync`), em janelas, com a menor prioridade da fila:

1. Recalcula o alvo de todos os vínculos da conta e enfileira o que difere.
2. Relê os anúncios no canal e compara `channel_quantity` com `stock_published`. Diferente (alguém mexeu no canal, ou uma chamada se perdeu): corrige e registra `StockDivergenceFixed`. **Só com "Importar pedidos" ligada**, para não devolver ao canal a unidade de uma venda que o ERP não viu.
3. Consulta os avisos não entregues, quando o canal oferece, e relista pedidos e envios alterados desde a última varredura (cursores em `sweep_cursors`).
4. Registra `NoticeGap` quando achou pedido que nenhum aviso trouxe.

### 10.5 Conta parada

- Pausada, com acesso vencido ou com a chave desligada: os eventos continuam sendo consumidos e os alvos ficam em `published_states`; nada sai. Ao voltar, a varredura completa roda antes de qualquer outra coisa.
- Canal respondeu "muitas chamadas": seção 5, passo 6.

| | |
|---|---|
| **Gravado** | `sync_requests`, `published_states`, `health_events` |
| **Na falha** | Nova tentativa com espera crescente; depois do limite, `DeadLettered`, `stock_status = Failed` e alerta com "Reenviar" |
| **Idempotência** | A chamada envia o valor absoluto, não a diferença: repetir não soma. Serialização por vínculo. Evento fora de ordem não importa, porque o valor é lido na execução |

## 11. Preço publicado (MKT-00h)

Chave **"Enviar preço"**, desligada por padrão. Ligar mostra a prévia agrupada (sobem, caem, caem mais que o limite, sem mínimo).

1. **Gatilhos**: `PriceChanged` e `PriceListRepriced` do Catálogo; troca da tabela da conta; vínculo confirmado; varredura.
2. **ERP (fila)**, por vínculo com `publish_price`: resolve o preço do produto com `IPriceResolver` (`Channel = Marketplace`, **a tabela da conta: uma fonte só, em `channel_accounts.price_list_id`**); multiplica pela quantidade por unidade vendida; lê o mínimo (`IMinimumPrices`), também multiplicado.
3. **Produto sem preço mínimo**: `NoMinimum`. **Não tem preço publicado** ([PO], S-4), com a ação "Definir o mínimo".
4. **Abaixo do mínimo**: não chama o canal. `BelowMinimum`, com o alvo e o mínimo, e `PriceBelowMinimum` com a ação "Ajustar tabela". O anúncio fica com o preço que tinha.
5. **Sem preço na tabela** para o produto: `Skipped`, com alerta.
6. **Disjuntor** (S-4): preço que **cai** acima do limite em relação ao publicado fica `Held` até alguém com `marketplaces.approve` confirmar. Lote acima de N anúncios, idem.
7. Caso contrário, e se diferente do publicado: `SetPriceAsync`; grava `price_published`, a versão da tabela e a hora. Recusa do canal por regra dele (automatização de preço ativa, faixa da categoria, promoção): **`RejectedByChannel`**, estado e não falha, sem repetir até o alvo mudar.

| | |
|---|---|
| **Gravado** | `published_states`, `health_events` |
| **Idempotência** | Valor absoluto; serialização por vínculo; só chama quando o alvo difere do publicado |

Promoção com vigência entra sozinha, porque o resolvedor já a considera; a varredura diária pega a virada da data.

## 12. Nota (M4)

Depende da VND-02b-2 (nota da venda) e do DIFAL, que é o **portão de entrada do M4**.

### 12.1 Emitida pelo sistema

1. **ERP (Fiscal)** cria o rascunho da nota no `OrderPaid` (VND-02b-2), com os dados do comprador que a importação gravou.
2. A nota pode ser emitida **a partir de `Paid` ou de `Picked`**, conforme `invoice_from` da conta; o padrão é pago no canal (revisão §7).
3. **Pessoa** (`fiscal.create`) trabalha na **fila da lista de pedidos** (uma fila só, U-7), ordenada pelo prazo de despacho: emite uma a uma ou aciona **"Emitir todas (12)"**, com **uma** confirmação. A tela mostra antes o que não vai sair e por quê (`BuyerDataMissing`, `InvoiceBlocked`).
4. **Ou sem clique, por consentimento permanente** (U-9, [PO]): se a conta tem o consentimento ("Autorizo emitir sozinho as notas dos pedidos pagos deste canal", dado com `fiscal.approve`, 2FA no ato, desligado por padrão), o ERP emite ao chegar no estado do passo 2. O consentimento é a confirmação, dada uma vez, auditada, e pode ser retirado. O que não sai sozinho cai na fila com o motivo.
5. **ERP (Fiscal)** emite cada uma pelo fluxo da FIS-03a, com a chave de idempotência `nfe-sale-{saleId}`. O lote é só um laço: cada nota tem o seu resultado.
6. **SEFAZ** autoriza. `InvoiceAuthorized` → o pedido vai a `Invoiced`.
7. **ERP (Marketplaces)** consome `OrderInvoiced`: grava `invoice_id` e a chave no espelho e enfileira `SendInvoice`.
8. **ERP (fila)** lê o XML (`IOutgoingInvoices.AuthorizedXmlAsync`) e o entrega ao canal (`SendInvoiceAsync`). Estado **"Aguardando o canal aceitar a nota"** (`AwaitingChannel`) até o canal confirmar; então `Sent`.
9. **ERP** oferece o próximo passo: "Imprimir etiqueta".

### 12.2 XML do lojista (U-8)

Enquanto o sistema não emite a nota interestadual a pessoa física (DIFAL), ou sem o módulo fiscal:

1. `InvoiceBlocked`: a tela avisa que a nota daquele pedido não sai pelo sistema e oferece **"Enviar o XML da nota emitida por fora"**.
2. **Pessoa** envia o XML. **ERP (Fiscal)** lê chave, emitente, destinatário, total e impostos (`ReadExternalXmlAsync`) e **confere**: emitente é a empresa, valor bate com o pedido, a chave não foi usada em outro pedido.
3. **ERP** guarda o XML como anexo (`invoice_source = SellerXml`), grava a chave e os impostos (que entram no resultado como imposto da nota) e **encaminha o XML ao canal** pela fila, como em 12.1.

| Caso | O que acontece |
|---|---|
| Nota rejeitada | Pedido fica como estava, com "Nota rejeitada" e "Corrigir nota". Nada vai ao canal |
| XML do lojista não confere | Recusado com o motivo; nada vai ao canal |
| Canal recusa o XML | Nova tentativa com espera; depois, `InvoiceNotSent` com "Reenviar nota" e a mensagem segura do canal |
| Canal não aceita mais (envio já saiu ou foi cancelado) | `NotRequired`, registrado |

| | |
|---|---|
| **Gravado** | Nota (Fiscal); `channel_orders.invoice_*`; anexo do XML; `sync_requests` |
| **Idempotência** | Emissão: chave por venda e índice único de nota ativa por venda (VND-02b-2). Envio: `coalesce_key = invoice:<pedido>`; reenviar a mesma nota é aceito ou respondido como "já enviada" pelo canal, tratado como sucesso |

**Homologação** (revisão §8.5, em aberto): o usuário de teste do canal roda em produção e nota de homologação não sai do ambiente fiscal de teste. A MKT-01z confere por resposta gravada e acompanha a primeira nota real na implantação.

## 13. Envio e etiqueta (M4)

1. **ERP** mantém `channel_shipments` atualizado pelo aviso de envio → `FetchShipment`.
2. **Envio do canal** (`logistic_kind = ChannelLabel`): com a nota aceita pelo canal e o envio pronto, **Pessoa** com **`marketplaces.ship`** aciona "Imprimir etiqueta" de um ou de vários pedidos, na mesma fila. **Sem confirmação**: etiqueta não tem efeito fiscal, financeiro nem de estoque (U-7). `ship` também permite corrigir o endereço de entrega; o documento do comprador continua mascarado (U-3).
3. **ERP (fila)** busca as etiquetas (`GetLabelsAsync`), em lotes do tamanho que o conector declara. **PDF 10 × 15 por padrão**; o formato é escolha do **usuário**, não da conta, e troca no diálogo (U-11). **ZPL só passa com comandos da lista permitida** (S-11); fora dela, o arquivo é recusado. Guarda como anexo e registra quem imprimiu. **A etiqueta pode ser buscada e impressa de novo** (a regra "só uma vez" saiu, revisão §7).
4. **Pessoa** despacha. **Canal** avisa a coleta ou postagem → `FetchShipment` → `MarkShippedAsync` (rastreio e data) → pedido `Shipped`. **Não há "Marcar como despachado"** para envio do canal: quem diz é o canal.
5. **Canal** avisa a entrega → `MarkDeliveredAsync` → `Delivered`.
6. **Envio por conta do vendedor** (`SellerCarrier`): **Pessoa** informa o envio pela tela da VND-02b-1 ("Informar envio", com forma e rastreio). O ERP não informa o rastreio ao canal nesta fase (entra com o FRT-01).
7. **Atendido pelo centro do canal** (`ChannelFulfillment`): sem etiqueta; a tela nem oferece.

| | |
|---|---|
| **Gravado** | `channel_shipments`, anexo da etiqueta, `sales.orders` (forma de envio, rastreio, estado), registro de cada impressão |
| **Na falha** | Etiqueta indisponível (nota ainda não aceita, envio não pronto): mensagem com o motivo e o passo que falta. `ShippedAheadOfErp` quando o canal anda mais rápido que o ERP |
| **Idempotência** | Etiqueta buscada de novo substitui o anexo; `MarkShippedAsync` e `MarkDeliveredAsync` não repetem transição |

A etiqueta é apagada N dias depois da entrega (seção 16).

## 14. Tarifas, título e resultado previsto (M2)

1. **ERP (fila)** executa `FetchFees` depois da importação e a cada mudança relevante do pedido (pago, envio definido, cancelado).
2. **ERP** lê as tarifas (`GetFeesAsync`: no Mercado Livre, pelo levantamento, a tarifa de venda vem por item do pedido; o frete do vendedor vem do envio) e regrava as linhas `Expected` de `channel_order_fees`, cada uma com tipo neutro e origem. **A comissão é uma das tarifas do canal**, não uma parcela à parte.
3. **ERP** calcula: bruto = mercadoria + frete pago pelo comprador − descontos; tarifas esperadas = soma das cobranças menos os créditos; líquido = bruto − tarifas.
4. **ERP** grava o título com `IChannelReceivables.PostAsync`: origem `MarketplaceOrder` (com as características na tabela da MKT-00l0), contra o terceiro do canal, com bruto, tarifa esperada, líquido e a data prevista de liberação. Grava `receivable_id` e `fees_expected` no espelho.
5. Só nasce título para pedido que **virou venda** (`Paid`). Pedido do Full também tem título.
6. **Resultado previsto** (MKT-00n, U-4), por pedido:

```
margem da venda (ISaleMargins: receita − custo, calculada pelo Vendas)
  − tarifas do canal (comissão, tarifa fixa, frete…)
  − imposto
= resultado do pedido
```

**A margem tem um dono** (A-8): o módulo não refaz a conta de receita e custo, só subtrai tarifas e imposto. **A receita entra pela data da venda** (A-9). Ver o resultado exige `sales.view_cost`.

Imposto (U-5, [PO]):

| Situação | Imposto usado | Chip |
|---|---|---|
| Nota do sistema, ou XML do lojista lido | O da nota | — |
| Sem nota, com o percentual informado pelo dono | Percentual × receita | **"Imposto estimado"** |
| Sem nota e sem o percentual | Nenhum | **"Sem imposto: falta a nota"** |

| | |
|---|---|
| **Gravado** | `channel_order_fees`, `finance.receivables` (um por pedido), `channel_orders.tax_*` |
| **Na falha** | Tarifas indisponíveis: o título nasce com tarifa zero e o selo "Tarifas a confirmar"; a varredura tenta de novo |
| **Idempotência** | `PostAsync` grava o valor, não soma; repetir não duplica. Pedido cancelado: valor zero cancela o título sem baixa |

A receita não vem do título (ele fica fora da receita por título, como os de venda): vem da venda, pelo canal `Marketplace`. Até o M5, o título contra o canal é baixado à mão no Financeiro, pelo líquido, e o resultado é só "previsto".

## 15. Repasse (M5)

**Próprio, sem o lote de liquidação da API financeira** (A-7). A conta do lojista no canal é uma conta de recebimento ("Onde o dinheiro cai").

### 15.1 Importar e conferir (MKT-00m1)

1. **Gatilho**: job diário por conta (`ImportPayouts`) ou **Pessoa** (`marketplaces.edit`) sobe o arquivo do canal. O conector busca o relatório do período (`GetPayoutReportAsync`) ou lê o arquivo (`ParsePayoutFile`). Se o acesso do Mercado Livre não alcançar o relatório do Mercado Pago, o M5 pede uma segunda autorização ou o arquivo (a MKT-000 responde).
2. **ERP** grava `payout_imports` e as linhas `payout_releases`, cada uma com o tipo neutro, agrupa em **repasses** (`payouts`: uma conta, uma data) e casa com o pedido pelo id externo:
   - `Matched`: achou o pedido e o líquido bate com o título;
   - `WithinTolerance`: diferença dentro da **tolerância por pedido** da conta;
   - `AmountDiffers`: diferença acima da tolerância;
   - `NoOrder`: movimentação sem pedido no ERP (anterior à conexão, ou de outro negócio);
   - `AlreadySettled`: título já baixado à mão.
3. **ERP** grava as tarifas `Final` em `channel_order_fees` e `fees_final` no espelho. **Neste momento o resultado dos pedidos passa a "realizado"** (U-6): não espera a confirmação. A tela diz "62% já confirmado pelo repasse".
4. Arquivo **enviado por pessoa** leva o selo "arquivo enviado por {pessoa}" (S-10). O anexo bruto tem prazo de eliminação **contado da importação** (S-7).

### 15.2 Confirmar (MKT-00m2)

A confirmação governa só a **baixa do título** e o **resultado contábil** (as despesas do canal).

1. **Pessoa** vê os repasses por semana, com os sem diferença separados dos com diferença.
2. **"Confirmar N repasses sem diferença"**, com **um** 2FA para o conjunto (`marketplaces.approve`). Os com diferença são confirmados um a um, com a justificativa.
3. **Quem pode**: quem importou pode confirmar **conforme o parâmetro de autoconfirmação da conciliação que já existe** (FIN-10b). **Exceção** (S-10): repasse vindo de **arquivo enviado por pessoa** sempre exige a conciliação com o extrato da conta de recebimento fechada e **não aceita autoconfirmação**: quem enviou não confirma.
4. Tipo de tarifa sem conta em "Onde lançar cada tarifa" **bloqueia** a confirmação daquele repasse.
5. **ERP**, ao confirmar:
   - baixa os títulos do repasse pela **conciliação de vários títulos para um lançamento**, que já existe, contra a entrada na conta de recebimento;
   - lança as **despesas do canal**, uma por tipo de tarifa, pelo `IDirectExpenses` (despesa sem ordem de pagamento), na conta escolhida e no centro de custo da conta do canal;
   - marca o repasse `Confirmed` e publica `ChannelPayoutConfirmed`.
6. Saque do canal para o banco é transferência entre contas no Financeiro, conferida no extrato; estornos e ajustes aparecem com sinal, sempre visíveis.

| | |
|---|---|
| **Gravado** | `payout_imports`, `payouts`, `payout_releases`, `channel_order_fees` (`Final`), baixas dos títulos e despesas (Financeiro) |
| **Na falha** | Relatório ilegível ou de outro vendedor: `Rejected`, nada lançado. Diferença: nunca escondida nem ajustada sozinha; a pessoa decide. Competência travada: o Financeiro recusa e a tela diz |
| **Idempotência** | Único por arquivo (`file_sha256`) e por período; único `(account_id, external_ref)` em cada movimentação; despesa idempotente por repasse e conta. Um recebimento entra por um caminho só: título já baixado à mão aparece como `AlreadySettled` |

## 16. Eliminação do dado do comprador

Roda **mesmo com o módulo desligado** (revisão §7). Prazo **da empresa** (`module_settings.buyer_data_retention_days`, 30 a 365 dias, padrão 90).

1. **ERP**: ao cancelar sem nota, ou ao entregar, grava `buyer_data_purge_after` = data do fato + o prazo. Pedido com nota (do sistema ou XML do lojista) marca só a etiqueta e o endereço de entrega para sair; nome, documento e endereço fiscal seguem a guarda fiscal.
2. **ERP**: job diário por tenant (fila de manutenção) pega os espelhos vencidos e, por pedido:
   - `PurgeDeliveryDataAsync` anula `ship_to_*`;
   - `buyer_nickname` e os `buyer_*` do espelho viram nulos; o anexo da etiqueta é apagado;
   - sem nota: `IChannelBuyers.MinimizeAsync` anonimiza o terceiro **só se ele foi criado pelo módulo** e não tem outro documento no ERP (S-8). Terceiro que já existia nunca é tocado;
   - grava `buyer_data_purged_at` e uma linha de auditoria "dado do comprador eliminado" (sem o dado).
3. **Pedido do titular** (LGPD-01): o provedor do módulo exporta o que tem e aplica o mesmo procedimento na anonimização (`SubjectAnonymized`).
4. O anexo do relatório de repasses é apagado no prazo **contado da importação** (S-7).
5. A retenção dos backups fica escrita na política: o dado eliminado some deles ao fim dessa retenção.

| | |
|---|---|
| **Na falha** | O job é reexecutável; o que falhou fica para o dia seguinte e conta em `health_events` |
| **Idempotência** | `buyer_data_purged_at` preenchido tira o pedido da lista; anular coluna já nula não muda nada |

Pedido eliminado continua existindo com número, valores, tarifas e resultado. Some só quem comprou.

## 17. Desconectar, módulo desligado e saída da empresa

### 17.1 Desconectar

1. **Pessoa** (`marketplaces.delete`, 2FA no ato) aciona "Desconectar". A tela mostra o que fica em aberto: pedidos sem nota, sem envio, repasses ainda não conferidos, e pede o nome da conta digitado.
2. **ERP**: conta → `Disconnected`; apaga `channel_account_tokens`; libera o vendedor no índice do catálogo; cancela os `sync_requests` pendentes; tenta revogar o acesso no canal (`RevokeAsync`, sem bloquear se falhar).
3. **ERP** mantém pedidos, títulos, tarifas, repasses, vínculos e anúncios (somente leitura). Os prazos de eliminação continuam correndo.
4. O anúncio no canal **não** é zerado nem pausado: o ERP só deixa de atualizá-lo. A tela avisa isso antes de confirmar.

O lojista revogar o aplicativo direto no canal chega como falha definitiva de renovação da conta: ela vai a "Acesso vencido", e é a pessoa que decide reautorizar ou desconectar.

### 17.2 Módulo desligado

| Desligado | Efeito |
|---|---|
| `marketplaces` | Endpoints: 403 `module_not_released`, com a tela padrão. Avisos: recebidos com a resposta de sempre e descartados na entrega. Jobs de sincronização: o recorrente global não enfileira e o job do tenant confere de novo. Tokens **não são renovados**. **A eliminação de dado pessoal continua rodando.** Pedidos de venda, vendas e títulos já criados continuam nos módulos deles. Corre o prazo de saída (17.3) |
| Só `marketplace_<canal>` | As contas daquele canal mostram **"Canal não liberado"** (não "Pausada"), somente leitura. Sem chamada, sem importação. Outros canais não percebem |
| `fiscal` | Pedido e estoque funcionam; a nota entra pelo XML do lojista |
| `finance` | Sem título contra o canal e sem repasse; o Resultado do canal mostra só receita, custo e tarifas esperadas |

Religar: as contas voltam ao estado anterior, com as chaves como estavam, e a varredura completa roda antes do primeiro envio de estoque. O que foi vendido no canal nesse intervalo entra pela varredura, dentro da janela que o canal permite listar.

### 17.3 Saída da empresa (S-12)

Empresa suspensa ou módulo `marketplaces` desligado: o `TenantJob` não roda para tenant inativo e a entrega de avisos descarta os dele. Corre um **prazo de saída** (`marketplace_seller_index.release_due_at`); vencido, um job da plataforma:

1. revoga o acesso no canal (melhor esforço);
2. apaga o token do lojista;
3. libera o vendedor no índice, para a conta poder ser conectada em outra empresa.

Reativar antes do prazo: vale o caminho de religar. Depois do prazo: as contas voltam em "Acesso vencido" e precisam de "Reautorizar". O segredo do aplicativo só é lido pelo serviço de tokens, com teste de arquitetura.

### 17.4 Cópia do banco em outro ambiente (S-6)

Banco restaurado em homologação ou em outro servidor traz os tokens. Como a conta guarda o ambiente em que nasceu, ali ela **nasce pausada** ("Cópia de outro ambiente"): não renova (o que invalidaria o token de produção) e não chama o canal. O roteiro de restauração tem um item para isso.
