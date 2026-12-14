# ADR 0060 — Marketplaces: base de canais, conector por canal e roteador central

| Campo | Valor |
|---|---|
| Status | **Proposta** (03/12/2026). Aguarda a revisão independente de segurança, UX e arquitetura ([05-revisao.md](../integracoes/marketplaces/05-revisao.md)) e as decisões do PO em [duvidas.md](../integracoes/marketplaces/duvidas.md) |
| Contexto de produto | [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) · [fluxos](../integracoes/marketplaces/03-fluxos.md) |
| Detalha | ADR 0052 §5 e §6 (marketplaces em linhas gerais) |
| Relacionadas | ADR 0003 (ações), 0006 (módulos só por contratos, outbox), 0007 (segredos), 0008 (delegação e 2FA), 0009 (rotas anônimas), 0023 (motor de estoque), 0031 (webhooks de entrada; **adendo no §4**), 0037 (dado pessoal), 0046 (perfis e exceção manual), 0053 (aplicativos conectados), 0058 (lote de liquidação e mapa de contas) |

## Contexto

A ADR 0052 decidiu integrar marketplaces com um adaptador por canal, entrada por aviso com reconsulta, token do lojista cifrado e repasse no financeiro. Faltava o desenho. O levantamento no código (plano §1.3, conferido em 03/12/2026) mostrou o que pesa:

1. **O ERP nunca foi cliente OAuth.** Ele emite token para aplicativos (ADR 0053), mas não guarda nem renova token de terceiro. Em pelo menos um canal o token de renovação é de uso único: duas renovações em paralelo desconectam a conta.
2. **Um aplicativo por canal tem uma só URL de retorno e uma só de avisos**, e o ERP tem uma empresa por domínio. A rota de avisos que existe exige a chave do tenant na URL (`/webhooks/{provider}/{tenantKey}`, ADR 0031 §1), o que não serve.
3. **O Estoque não avisa quando o disponível muda.** Só há consulta (`IStockBalances`); o PDV consulta por intervalo.
4. **O pedido de venda foi feito para nascer no ERP:** rascunho, preço do resolvedor, cliente cobrável, reserva tudo ou nada. O pedido de canal chega vendido, pago, com o preço do canal e às vezes sem documento.
5. **Não há lote de repasse.** O lote de liquidação e a conciliação várias-para-um estão planejados na API financeira (ADR 0058), ainda sem código.
6. **Cada canal tem limite de taxa próprio**, em alguns casos somado por aplicativo, isto é, entre todas as empresas.

O diferencial pedido pelo PO é a **margem real por canal**: o repasse conciliado e as tarifas como despesa do canal. Os números de canal citados nesta ADR e nos fluxos vieram de trecho de busca e são tratados como configuração do conector, a confirmar na documentação oficial.

## Decisão

### 1. Módulos e liberação

Um módulo base, **`marketplaces`** ("Canais de venda", área Loja), e **um módulo por canal** (`marketplace_mercadolivre` e os demais), todos **fora de todos os perfis de negócio**, nunca em `plan_modules`, liberados por exceção manual (ADR 0046), como o `conecta`. O base tem as ações `view`, `create`, `edit`, `approve`, `delete` e a específica `view_buyer_data` (ADR 0003). Os de canal não têm ações: valem só na primeira camada (liberação do tenant).

Código: um projeto `src/Modules/Marketplaces/`, cinco camadas, schema `marketplaces`. As dependências são de **mão única**: o módulo referencia os `*.Contracts` de Vendas, Estoque, Catálogo, Precificação, Financeiro, Fiscal, Terceiros e Plataforma; **ninguém o referencia**. O que os outros precisam saber chega por evento.

**Módulo desligado fecha.** Endpoints respondem 403 `module_not_released`, avisos são gravados como ignorados, nenhum job roda, tokens não são renovados. Com só o módulo do canal desligado, as contas daquele canal ficam somente leitura.

### 2. Um conector por canal, atrás de um contrato neutro

`IMarketplaceConnector` (em `Marketplaces.Application`, uma implementação por canal na infraestrutura) cobre: autorização, leitura de aviso, anúncios, estoque, preço, pedido, dados fiscais do comprador, tarifas, nota, envio e etiqueta, repasse e incidentes. Ele declara **capacidades** (variação, carrinho, etiqueta do canal, envio de nota, relatório de repasse, avisos perdidos) e **limites** (taxa, validade de token, prazo de resposta do aviso), para o núcleo não ter `if` de canal.

O conector **traduz e não decide**: não lê token, não grava em tabela, não conhece regra de negócio. Nada de um canal aparece fora da pasta do conector e do `ModuleCatalog` (teste de varredura). Hub para a cauda (PP-21) seria só mais um conector.

### 3. O ERP como cliente OAuth

1. A autorização é iniciada no ERP por quem tem `marketplaces.create`, com **2FA no ato**. Reautorizar e desconectar também pedem 2FA no ato. Este item é adendo à lista da ADR 0008.
2. Tokens de acesso e de renovação ficam **cifrados** com um tipo de segredo novo, `SecretKind.MarketplaceToken`, no escopo do tenant e com a **conta de canal como item**: o token de uma conta não decifra em outra. O segredo do aplicativo do ERP em cada canal fica no catálogo, cifrado com `SecretKind.MarketplaceAppCredentials`, escopo de plataforma. Adendo à ADR 0007.
3. Token nunca sai em resposta, log, evento, auditoria de valores, webhook de saída ou exportação.
4. **Renovação atômica.** Uma trava por conta, com validade, e a gravação condicionada a um contador de geração: só renova quem leu a geração vigente, e só um por vez. A chamada ao canal acontece fora de transação de banco. Falha transitória tenta de novo; falha definitiva põe a conta em **Reautorizar** e avisa. O caso "o canal girou o token e o ERP caiu antes de gravar" é risco residual aceito e também termina em Reautorizar.
5. Uma conta de vendedor fica ativa em **uma empresa por vez**.
6. **Token descartado não é revogado por padrão (revisão de segurança da MKT-00b1, 04/12/2026).** Quando a conclusão recusa a conexão (vendedor ativo em outra empresa) ou não consegue ler o vendedor, o token recém-obtido é **descartado** (só estava em memória). O ERP só chama a revogação do canal se o conector declara a capability `RevokesByToken` (revogar um token revoga só aquele token). Em canal cujo consentimento é por usuário e aplicativo (Mercado Livre: o mesmo usuário autorizando o mesmo aplicativo reaproveita a concessão), revogar o token novo derrubaria a conexão legítima já existente de outra empresa; por isso o padrão é não revogar.
7. **Cifras separadas e corrida na mesma empresa.** O token de renovação usa `SecretKind.MarketplaceRefreshToken` (propósito próprio), distinto do de acesso. Duas conclusões simultâneas do mesmo vendedor na mesma empresa: a reserva no índice troca por comparação; quem perde no índice único do tenant não solta a reserva, aponta o índice para a conta que ficou e responde "conta já conectada". Recusa da credencial do aplicativo levanta alerta de plataforma por canal (deduplicado), só com ids.

8. **Renovação, reautorização, desconexão e saída (MKT-00b2, 05/12/2026).**
   - A trava é a coluna `refreshing_until` com dono (`refresh_owner`), tomada condicionada à geração lida; o par novo é gravado num único `UPDATE` condicionado à geração e ao dono, antes de qualquer uso. O tempo limite da chamada mais uma folga mínima precisa caber na trava; a aplicação não sobe com configuração que viole isso. Falha passageira espera em degraus (`refresh_not_before`).
   - Erro da conta só leva a "Acesso vencido" depois de reler a linha. Erro do aplicativo nunca muda conta: passa pela corroboração entre empresas da fila (MKT-00d1) e, corroborado, dá a **pausa temporária escalonada** do canal; só a partir de um degrau alto da escala (`HoldAppFromPauseLevel`, padrão 3: recusas corroboradas que se repetem) o aplicativo fica pausado até a plataforma retomar (`paused_at` e motivo no catálogo, alerta de plataforma, retomada com 2FA). Uma pausa temporária nunca vira indeterminada por uma recusa só.
   - **Disjuntor de contas:** conta **vendedores** distintos com erro da conta numa janela, vindos de pelo menos `BreakerMinTenants` empresas distintas (nunca menos que 2); passado o limite, aplica a mesma pausa temporária escalonada, nunca a pausa indeterminada. Uma empresa sozinha não consegue parar o canal para as outras.
   - **A fila não espera a trava** de outra execução: adia o pedido sem contar tentativa e usa o acesso atual enquanto valer. Só o recorrente espera, no máximo uma trava. A renovação inteira (consultas ao catálogo e chamadas com o segredo atual e o anterior) corre num prazo único, a trava menos a folga; o que sobra não cabendo numa chamada, solta a trava e falha como passageira sem chamar o canal. Na subida: 2 × tempo limite + folga ≤ trava, e duas chamadas da fila mais a renovação cabem na reserva do pedido.
   - Na tabela de códigos 401/403 do endpoint de token, `invalid_grant` é **ambíguo** e tratado como do aplicativo até a tabela do conector real (MKT-000b) separar os casos. Consequência aceita: no canal real, uma conta revogada pode ficar parada sem ir a "Acesso vencido" até a tabela ser refinada. **Regra para cada conector:** ele precisa classificar `invalid_grant` na **renovação** (token de renovação usado, revogado ou vencido), normalmente como **erro da conta**; o padrão ambíguo da tabela neutra serve só até o conector declarar a sua.
   - **Troca do segredo do aplicativo:** o novo e o anterior valem juntos por um prazo (`previous_credentials_*`, padrão 7 dias); a renovação recusada como erro do aplicativo tenta uma vez com o anterior. A troca do código na conexão usa só o atual.
   - **Reautorizar** reaproveita o fluxo da conexão com o `state` preso à conta. Vendedor diferente: o token novo é descartado (revogado só com `RevokesByToken`, item 6) e nada muda.
   - **Desconectar** tenta revogar no canal com teto de tempo e segue se falhar; a conta vai a `Disconnected` e a linha de tokens é apagada. Conta gravada em **outro ambiente** nunca chama o canal (nem na desconexão nem na saída): o token é do ambiente de origem e revogá-lo derrubaria a conexão real de lá; só a eliminação local.
   - Gravação de reautorizar, desconectar, saída e liberação de vendedor: conflito de versão só na linha de tokens (renovação concorrente) é relido e refeito uma vez; de novo, ou na linha da conta, responde 409 "Tente de novo", nunca 500. Troca do segredo, conclusão e retomada do aplicativo gravam numa transação, com 409 no conflito.
   - **Ambiente de origem (S-6):** conta gravada em outro ambiente é pausada antes de qualquer chamada, na porta de tokens e na varredura da renovação; só reautorizar tira a pausa. `Marketplaces:EnvironmentId` (variável `Marketplaces__EnvironmentId`) é obrigatório fora de Development, com um valor próprio por ambiente; a aplicação não sobe sem ele.
   - **Pendências da revisão de segurança do PR #364** (para depois desta história, registradas também na story da MKT-00b2):
    - **7.** Quando o canal gira o token e devolve validade acima do teto ou escopo grande demais, o `CheckTokens` descarta o par novo, mas o token de renovação antigo já foi gasto, e a conta vai a "Acesso vencido". Avaliar limitar a validade ao teto em vez de descartar, ou ao menos registrar no log "par descartado".
    - **9.** Se alguém desconecta enquanto uma renovação está em voo, a revogação acontece antes e o par novo não é gravado, porque a linha sumiu. Esse token fica válido no canal, só em memória. Risco residual aceito.
    - **10.** A liberação do vendedor no índice, na desconexão, é feita depois do commit e por melhor esforço. Se falhar, o vendedor fica preso até a plataforma usar "Liberar vendedor". Criar um job de repetição ou um alerta.
    - **12.** Se o banco do tenant não existe mais (empresa encerrada), o `MarketplaceSellerExitJob` falha todo dia e a entrada do índice nunca é liberada. Liberar a entrada no catálogo mesmo assim.
   - **Saída da empresa (S-12):** a varredura diária da plataforma marca o prazo de quem ficou suspenso ou com o módulo desligado e, vencido, roda por `tenantId` a revogação e a eliminação do token, levando a conta a "Acesso vencido". É a mesma exceção da eliminação de dado pessoal (revisão §7): a única rotina do módulo que roda com ele desligado, porque apagar credencial é eliminação.

### 4. Roteador central e índice no catálogo (adendo à ADR 0031)

1. Um host próprio, `integracoes.bemaquiapp.com.br`, recebe o retorno da autorização (`/oauth/<canal>/callback`) e os avisos (`/webhooks/<canal>`) de todas as empresas. Ele não é host de tenant nem o painel da plataforma, e só atende essas duas famílias de rota. Adendo à ADR 0009 (rotas anônimas).
2. **Retorno da autorização.** O `state` é aleatório, assinado, de uso único e válido por 10 minutos, com tenant, usuário e canal. O roteador **só confere a assinatura e redireciona** para o host principal do tenant (`tenant_domains`). A troca do código pelo token acontece no host do tenant, **com a sessão do mesmo usuário** que iniciou, e é ali que o `state` é consumido. O roteador não abre banco de tenant nem guarda token.
3. **Avisos.** A rota não tem `tenantKey`: o tenant vem de um **índice no catálogo**, `(canal, id do vendedor) → (tenant, conta)`, **sem dado pessoal** e sem dado de negócio. Isso muda a regra da ADR 0031 §1 ("nenhuma outra rota resolve tenant fora do `tenantKey`") para essa rota, e revisa o trecho da ADR 0052 §5 que citava o `tenantKey`.
4. **Validador de origem.** Onde o canal assina o aviso, vale a assinatura. Onde não assina, o validador é "vendedor conhecido": o aviso só é aceito se o vendedor está ativo no índice e o aplicativo do corpo é o nosso. É mais fraco que HMAC, e por isso vale o §5.
5. Daí em diante o aviso segue a ADR 0031: gravado em `shared.webhook_events` do tenant junto com a mensagem do outbox, deduplicado, processado por handler com inbox, ignorado quando o módulo não está liberado. Aviso de vendedor desconhecido recebe 200 e é descartado, sem servir de oráculo.
6. Se o prazo de resposta do canal não couber nesse caminho (medição na MKT-00c), o roteador grava primeiro numa caixa de entrada do catálogo, só com canal, vendedor, tópico e recurso, e um job leva ao tenant.
7. O roteador tem política de limite de taxa própria e alerta de recusas, separados dos provedores com `tenantKey`.

### 5. Aviso só dispara reconsulta

Nada é gravado a partir do corpo de um aviso, em canal algum. O handler cria um pedido de reconsulta na fila; a reconsulta usa **o token da conta dona** e o canal confirma ou nega o recurso. Um aviso forjado ou com o vendedor trocado custa uma chamada e não muda dado. A **varredura periódica** cobre aviso perdido: relista o que mudou e consulta os avisos não entregues, quando o canal os oferece.

### 6. Fila de chamadas com limite de taxa

Toda chamada ao canal passa por uma fila no banco do tenant (`sync_requests`), executada por jobs com `tenantId`:

- **coalescência**: um pedido pendente por conta, tipo e chave; mudança repetida do mesmo anúncio vira uma chamada, e a execução lê o valor do momento;
- **prioridade**: pedido antes de estoque, estoque antes de preço, varredura por último;
- **dois orçamentos**: por conta, e por aplicativo (no catálogo), porque há canal que soma o limite entre todas as empresas;
- **"muitas chamadas"** pausa a conta ou o aplicativo inteiro pelo tempo que o canal pede;
- **nova tentativa** com espera crescente e, no fim, registro morto com alerta e "Reenviar".

Os jobs rodam numa fila própria do Hangfire, para a sincronização não disputar com outbox e fiscal.

**Premissa registrada (MKT-00d1, 04/12/2026).** Há **um processo de jobs e dois trabalhadores para todas as filas** (`JobQueues.All`, `WorkerCount` padrão 2): a fila `channels` é só uma fila a mais nesse servidor, **sem trabalhador próprio**; trabalhador próprio pediria um segundo processo, que não existe. O que impede a sincronização de ocupar `outbox` e `fiscal` são: a ordem das filas no servidor (`channels` é a última), o **lote** e o **tempo máximos** de cada execução (um job por conta, que termina e volta ao **fim** da fila `channels`) e o **rodízio** entre contas e empresas. Se a medição da carga (conta com milhares de pedidos e a espera de `outbox` e `fiscal`) mostrar que não basta, entra uma história de infraestrutura para o segundo processo (revisão §8, item 6).

**Cotas do aplicativo.** O orçamento do aplicativo entre empresas é reservado no catálogo (`catalog.marketplace_app_quotas`) em blocos por janela de um minuto; a soma dos blocos de todas as empresas nunca passa do limite do aplicativo, e conta sem pedido pendente não reserva nada. Até a tabela de aplicativos do catálogo existir (MKT-00b2), a pausa do aplicativo mora numa linha de controle da mesma tabela. Todo número de canal (limite por conta e por aplicativo) vem do `Limits` do conector; o núcleo só tem os limites de configuração (`Marketplaces:Queue`).

### 7. Um estoque só, com reserva de segurança e evento

1. **Não há quota por canal.** Todo canal enxerga o disponível do local da conta menos a **reserva de segurança** (unidades ou %, por conta, com exceção por produto, padrão zero), nunca negativo; kit pelo menor componente; dividido pela quantidade por unidade vendida do vínculo.
2. O Estoque passa a publicar **`StockAvailabilityChanged(ItemId, LocationId)`** no outbox, na transação do movimento ou da reserva, um por item e local por transação, só com os ids. É o único acréscimo no Estoque além de um modo de reserva (§8).
3. O Marketplaces consome o evento, enfileira e **calcula na execução**. A chamada envia o valor absoluto e só sai quando o alvo difere do publicado.
4. A varredura confere o publicado contra o canal, corrige e **registra** a divergência.
5. Anúncio sem vínculo confirmado, ou atendido pelo centro do canal, não recebe estoque.

### 8. Pedido de canal é pedido de venda, e nunca é recusado

1. O pedido do canal vira **pedido de venda** (`Sales`), com origem e canal `Marketplace`, por um contrato de escrita novo (`IChannelOrders`) que não passa pelo rascunho, pelo preço do resolvedor nem pela exigência de cliente cobrável.
2. Vale o **preço do canal**. A diferença para a tabela e para o mínimo fica registrada; abaixo do mínimo é marca e alerta, nunca bloqueio.
3. **Reserva na hora**, pelo que houver (`ReserveAvailableAsync`, novo). Faltou: o pedido entra com "Vendido sem saldo" e alerta com ação. Pago no canal vira venda de imediato, com a forma "Pago no canal".
4. Idempotente pelo id do pedido (ou do carrinho) no canal. Carrinho vira um pedido só.
5. O espelho do pedido (`marketplaces.channel_orders`) guarda o que é do canal: situação, tarifas, envio, incidentes e pendências.
6. Linha de anúncio **sem vínculo**: o pedido fica no espelho, com alerta, e o pedido de venda nasce quando todas as linhas têm vínculo (o pedido de venda não aceita linha sem produto).
7. Cancelamento vindo do canal cancela o pedido e libera a reserva; **depois da nota autorizada**, nada é desfeito sozinho: vira tarefa "Cancelar ou devolver a nota".
8. O comprador vira cliente (terceiro) com o mínimo e a marca de origem; o mesmo documento reaproveita o cadastro.

### 9. Nota com confirmação

A nota do pedido de canal nasce da VND-02b e é **sempre emitida por pessoa**, uma a uma ou "Emitir N notas" com um clique. Autorizada, o XML vai ao canal sozinho, pela fila, com nova tentativa. O Marketplaces não emite: lê o XML por contrato do Fiscal. Quando o sistema não pode emitir (DIFAL, módulo fiscal não liberado), o lojista informa a chave da nota emitida por fora; o ERP não envia XML que não emitiu. Emissão automática só com decisão registrada (D-06) e parâmetro por conta, desligado por padrão.

### 10. Título contra o canal, lote de liquidação e resultado do canal

1. Cada pedido que virou venda gera **um título a receber contra o canal** (origem nova `MarketplaceOrder`), com bruto, tarifas esperadas, líquido e data prevista de liberação. A receita vem da venda, pelo canal `Marketplace`, não do título.
2. O extrato de liberações do canal vira **lote de liquidação** (ADR 0058 §11), por conta de recebimento e data: recebimentos (que são a baixa dos títulos), tarifas por tipo, estornos, saques e ajustes. O ERP **não baixa sozinho**: a pessoa concilia com o extrato e confirma com `marketplaces.approve` e 2FA no ato.
3. As tarifas viram **despesa** nas contas do **mapa de contas da conta de canal**, no centro de custo dela. Tipo de tarifa sem conta bloqueia a confirmação.
4. O **Resultado do canal** soma, por pedido, receita, custo da baixa, tarifas, frete do vendedor e imposto da nota, em "previsto" (tarifas esperadas) e "realizado" (repasse confirmado).
5. Diferença entre o esperado e o liberado nunca é escondida nem ajustada sozinha.

Este item depende da ADR 0058 em dois pontos que precisam ser fechados antes do MKT-00m (ver Pontos em aberto): o lote hoje só entra pela API de aplicativo parceiro, e as linhas dele caem em contas fora da DRE.

### 11. Dado do comprador

1. Entra **só o que o pedido, a nota e a entrega exigem**: nome, documento, endereço fiscal, endereço de entrega e o apelido no canal. **Telefone e e-mail não são guardados.**
2. Tudo marcado como dado pessoal e visto só com `marketplaces.view_buyer_data` (nasce com o Proprietário; cada leitura é registrada). Sem a ação, a API devolve o dado mascarado.
3. **Nada do comprador** em evento, webhook de saída, log, fila de chamadas, mensagem de erro ou no índice do catálogo.
4. **Eliminação no prazo**, por job diário: pedido cancelado sem nota tem os dados eliminados no prazo da empresa (30 a 365 dias, padrão 90; um por empresa, revisão §7 — MKT-00o); pedido com nota segue a guarda fiscal, mas a etiqueta e o endereço de entrega saem no mesmo prazo, contado da entrega. O pedido continua existindo, sem quem comprou. O job `marketplaces-buyer-data-purge` (MKT-00o) roda por `tenantId` na fila de manutenção mesmo com o módulo desligado: é a exceção da revisão §7, conferida por teste de arquitetura.
5. O módulo registra um provedor de dado pessoal (ADR 0037) para exportação e anonimização a pedido do titular.
6. **Apelido da conta do canal (base LGPD).** É a identidade comercial da conta do próprio cliente (controlador), pública no canal e sem ligação a titular do ERP; quando o vendedor é pessoa física ou MEI, pode ser o nome dela. Fica no banco do tenant, fora de eventos e logs, e sai junto com o banco.

## Alternativas consideradas

| Alternativa | Por que não |
|---|---|
| **Hub (Anymarket, Plugg.to, Ideris) como único caminho** | Custo mensal por lojista, um terceiro entre o ERP e o canal, e as tarifas e o repasse chegam resumidos ou não chegam: sem eles não há margem real por canal, que é o diferencial. O hub continua possível para a cauda, como mais um conector (PP-21) |
| **Módulo único, sem módulo por canal** | Não deixa ligar nem cobrar por canal, contra a decisão de 26/11/2026 ("cada marketplace é módulo ativado por empresa"). Um canal com problema não poderia ser desligado sem derrubar os outros |
| **Quota de estoque por canal** | Protege um canal às custas de vender menos nos outros, exige alguém redistribuindo e cria um segundo saldo para conciliar. Reserva na importação, envio por evento e reserva de segurança dão a proteção com um saldo só |
| **Gravar a partir do corpo do aviso** | É mais rápido e gasta menos chamada, mas torna o aviso fonte de verdade num endpoint anônimo que, em alguns canais, não é assinado. Contraria a ADR 0031 §2 |
| **Emissão automática da nota** | Reduz um clique por pedido, mas é efeito fiscal sem confirmação, com DIFAL ainda bloqueado e dado do comprador às vezes incompleto. Fica como parâmetro futuro, desligado |
| **Varredura (polling) em vez de evento** | Com intervalo curto, estoura o limite de taxa em conta grande; com intervalo longo, vende o que não tem. A varredura fica só como conferência |
| **Roteador trocar o código e gravar o token** | O roteador é anônimo e não vê a sessão do usuário; teria de abrir o banco do tenant a partir de um `state`. Redirecionar e trocar no host do tenant amarra a conexão a quem a iniciou |
| **`tenantKey` na URL de avisos de cada empresa** | O canal aceita uma URL por aplicativo: exigiria um aplicativo por lojista, com cadastro e aprovação por empresa |
| **Token do lojista no catálogo** | Juntaria as credenciais de todas as empresas num banco só. Ficam no banco do tenant, cifradas por conta |
| **Linha de pedido de venda sem produto, para o anúncio sem vínculo** | Mexe em todo o Vendas (reserva, venda, nota, relatórios). Segurar no espelho até vincular isola o caso. Fica registrada para a revisão |

## Consequências

- **Positivas.** O lojista para de vender o que não tem e de redigitar pedido. A margem por canal sai de dado real: custo da baixa, tarifas do canal e repasse conciliado. Um canal novo é um conector, sem tocar no núcleo. Quem não vende em marketplace não percebe mudança. O evento de disponível serve depois ao PDV e à loja virtual.
- **Negativas.** Uma rota anônima nova que resolve tenant por dado do corpo, com validação de origem mais fraca que HMAC onde o canal não assina. Um ponto único (o roteador) para todas as empresas. Um token de renovação de uso único a proteger, com um risco residual que termina em reautorização. O `ISalesReservations` ganha um modo que não é tudo ou nada. O pedido de venda ganha um segundo caminho de criação, com regras diferentes do primeiro. A fila de chamadas é mais uma fila a operar e a observar.
- **Dependências.** VND-02b (nota a partir do pedido, envio) para o marco 4; DIFAL na emissão para venda interestadual a pessoa física; BNK-04, INT-14a e INT-14b da ADR 0058 para o marco 5. Os marcos 1 a 3 não dependem de nenhuma.
- **Migração.** Só aditiva: schema `marketplaces`; duas tabelas no catálogo; colunas anuláveis ou com padrão em `sales.orders`, `sales.order_lines`, `catalog_products.price_lists` e `parties.parties`; valores novos em enums gravados como texto (`SaleChannel`, `DocumentOrigin`, `PaymentMethodType`); dois tipos de segredo; um evento novo no Estoque.
- **Testes.** Respostas montadas de cada canal (nenhuma resposta real, credencial ou dado de lojista em código, seed ou teste); teste com dois tenants no roteador (aviso de um nunca chega ao outro, nem com o vendedor trocado); teste de corrida na renovação do token; canário de token, `code`, `state` e segredo do aplicativo nos logs.

## Pontos em aberto

As dúvidas de [duvidas.md](../integracoes/marketplaces/duvidas.md), todas com a premissa mais segura adotada:

| Dúvida | Afeta |
|---|---|
| D-01 cadastros enviados e aprovados nos canais | Calendário da homologação |
| D-02 módulo base mais um por canal | §1 |
| D-03 DIFAL e VND-02b como pré-requisito do marco 4 | §9 |
| D-04 repasse sobre o lote de liquidação | §10 |
| D-05 publicar anúncio fora desta fase | Escopo |
| D-06 nota sempre com um clique | §9 |
| D-07 pedido sem saldo nunca recusado | §8 |
| D-08 preço do pedido é o do canal | §8 |
| D-09 reserva de segurança | §7 |
| D-10 comprador vira cliente | §8, §11 |
| D-11 retenção do dado do comprador | §11 |
| D-12 quem vê o dado do comprador | §11 |
| D-13 contas das tarifas | §10 |
| D-14 receita e imposto no resultado do canal | §10 |
| D-15 estoque no centro do canal | §7, §8 |
| D-16 mais de uma conta por canal | §3 |
| D-17 frete fora do canal | Escopo |
| D-18 hub para a cauda | §2 |
| D-19 domínio central para instalação dedicada | §4 |
| D-20 prioridade e estimativa | Calendário |

Pontos que esta ADR abre, além das dúvidas (detalhe em [02-modelo-de-dados.md](../integracoes/marketplaces/02-modelo-de-dados.md) §10):

1. **Lote de liquidação.** No plano da API financeira, BNK-04 é só a conta de gateway; o lote é a INT-14a e a conciliação várias-para-um, a INT-14b. O lote lá entra só por aplicativo parceiro. O MKT-00m precisa de um contrato interno e de um dono "conta de canal".
2. **Tarifa como despesa direta no lote.** A ADR 0058 §10 põe as linhas do lote fora da DRE e o resultado no fechamento de competência; canal não tem fechamento. A exceção precisa constar na INT-14a.
3. **Data da receita.** A D-14 diz "pela data da nota"; o código reconhece a receita de venda pela data de negócio da venda, e a VND-02b tira a nota da venda da receita por nota.
4. **Prazo de resposta do aviso** contra o custo de abrir o banco do tenant antes de responder (§4.6).
5. **Nome e endereço de terceiro** não estão marcados como dado pessoal no cadastro de terceiros de hoje; marcar afeta a auditoria de todos os terceiros.
6. **Módulo sem ação** (os de canal) no `ModuleCatalog` e nas varreduras de acesso.
7. **Instalação dedicada** (D-19): empresa fora do ambiente compartilhado não está no catálogo que o roteador lê; o registro dela no roteador não está desenhado.

## Anexo A — Rodada em papel da Shopee sobre o núcleo do conector (MKT-00a, CA 9)

**Quando e o que.** 04/12/2026, na MKT-00a. O núcleo do contrato (`IMarketplaceConnector`, `IChannelAuthenticator`, `ChannelCall`, `ConnectorLimits`, erros neutros) foi conferido contra a tabela "Mercado Livre × Shopee" de [07-achados-mercado-livre.md](../integracoes/marketplaces/07-achados-mercado-livre.md) §7.

**A coluna da Shopee é provisória.** A documentação oficial da Shopee não foi lida (o portal não entrega o conteúdo ao leitor automático). Os valores dela vêm só de pistas de guias de terceiros e do cadastro em [02-shopee.md](../integracoes/cadastros/02-shopee.md) e **não valem como fonte**. A conferência com navegador ou com o aplicativo de teste fica para a **MKT-000b** (e o benchmark em [01-benchmark.md](../integracoes/cadastros/01-benchmark.md) não a substitui). Se a leitura oficial divergir da pista, esta rodada é refeita antes de a MKT-00b1 fixar o autenticador do canal.

| Ponto da tabela | Pergunta ao núcleo | Resultado |
|---|---|---|
| Assinatura por chamada (ML: só `Bearer`; Shopee, pista: HMAC com texto-base que varia por chamada) | O contrato aguenta credencial que depende do método, do endereço e do corpo? | **Sim, com um ajuste de texto.** `ApplyAsync` recebe a `HttpRequestMessage` inteira, já montada, e pode mexer no endereço (a assinatura da Shopee, pela pista, vai na query). O conector monta a requisição completa e só então chama o autenticador. Nenhum método do contrato leva token em texto (teste de arquitetura). A documentação do `IChannelAuthenticator` passou a dizer isso. |
| Identificador da loja na autorização (ML: `user_id` no token; Shopee, pista: `shop_id` na volta, e possivelmente contas de loja agrupadas por parceiro) | O id do vendedor cabe no núcleo? | **Sim.** `SellerId` é texto até 40 caracteres, só letras, dígitos, hífen e sublinhado: um número de loja ou um id alfanumérico passam. Quem recebe a volta da autorização é a MKT-00c1, não o núcleo. **A conferir:** se a Shopee devolver mais de uma loja por autorização, a MKT-00b1 precisa de uma escolha; a conta de canal já é uma por vendedor (D-16). |
| Validade do acesso (ML: 6 h e renovação de 6 meses de uso único; Shopee, pista: cerca de 4 h e 30 dias) | O núcleo fixa validade ou uso único? | **Corrigido.** `ConnectorLimits.AccessLifetime` ficou documentado como **valor inicial prudente**: vale o prazo da resposta do canal. O uso único é a capacidade `RefreshRotates`, não uma regra do núcleo. A renovação (MKT-00b2) lê `expire_in` e grava o novo token antes de usar. |
| Formato do aviso (ML: JSON sem assinatura, 200 em 500 ms; Shopee: não lido) | O núcleo assume aviso sem assinatura ou com um tamanho? | **Nada a mudar agora.** O núcleo não tem o grupo de avisos (entra com a MKT-00c). `NoticeAnswerDeadline` e `MissedNoticeWindow` ficam em `ConnectorLimits` como número do conector; a verificação de assinatura fica com o provedor de avisos do canal. **A conferir** na MKT-000b. |
| Anúncio e variação (ML: variações em lista e SKU em `SELLER_SKU`; Shopee, pista: item e modelo como recursos distintos) | O núcleo assume o formato do anúncio? | **Nada a mudar agora.** O grupo de anúncios entra com a MKT-01c, com o conector de teste implementando junto, e a rodada se repete lá. |

**O que ficou fora de propósito.** Os tipos neutros de **pedido** e de **repasse** não existem no núcleo. Só serão fixados depois de repetir esta mesma rodada na MKT-00j1 (pedido) e na MKT-00m1 (repasse), com a coluna da Shopee já conferida pela MKT-000b. Nada de nome de canal entrou no `Domain`, no `Application`, no `Contracts` nem nos `Endpoints` do módulo.

**Em resumo:** o autenticador sem token cru continua certo; uma frase do contrato foi corrigida (validade vem da resposta); três pontos seguem "a conferir" na MKT-000b (loja por autorização, aviso e anúncio da Shopee).

### Linha "publicar" (MKT-06a, 13/12/2026)

| Ponto | Pergunta ao núcleo | Resposta |
|---|---|---|
| Publicar anúncio (ML: título montado pelo canal em parte das contas e variações num anúncio ou um anúncio por variação, conforme a conta; Shopee, pista: item e modelo como recursos distintos) | O contrato de publicação assume título enviado pelo vendedor ou variações num anúncio só? | **Não.** O formato vem do **perfil de publicação da conta** (`GetPublishProfileAsync`: variações num anúncio ou um por variação, canal monta o título, limite do título), relido a cada 24 h e antes de publicar. Canal sem publicação responde `publish_not_supported` por padrão. Os tipos da ficha (`ListingDraftData`) levam só ids, texto e atributos neutros. **A conferir** com a coluna da Shopee na MKT-000b, antes da MKT-06h1. |
