# Guia do integrador: API financeira para aplicativos parceiros

Este guia é para quem desenvolve um sistema (marketplace, plataforma de serviços, sistema vertical) que usa o **BemAqui Empresas** como retaguarda financeira. O seu sistema manda ao ERP o **resumo** da operação; o ERP cuida do DRE, do caixa, da conciliação, da cobrança e do resultado por contrato.

- **Especificação:** OpenAPI 3.1 `partner-finance-v1`, para baixar em `/developers/partner-finance-v1.json` (um exemplo por rota e por aviso, escopos em `x-scope` e erros em `x-error-codes`).
- **O que mudou:** o changelog do contrato, em `/developers/changelog`.
- **Versão:** `v1` só cresce de forma aditiva (campo, rota, erro ou aviso novo). Remover ou mudar o sentido de algo é `v2`, com convivência. O seu código deve **ignorar campo desconhecido**.
- **Todos os exemplos deste guia e do OpenAPI usam dados fictícios.** Nunca mande dado real ao ambiente de teste.

## Visão geral

| O que você manda | Rota | Quando |
|---|---|---|
| Cliente pagador (PJ ou PF) | `PUT /api/v1/integration/parties/{externalId}` | Quando o cliente começa a pagar |
| Contrato (um por cliente pagador) | `PUT /api/v1/integration/contracts/{externalId}` | Na adesão e quando o acordo comercial muda |
| Título a receber | `PUT /api/v1/integration/receivables/{externalId}` | A cada cobrança; cancelar em `POST …/{externalId}/cancel` |
| Lote de liquidação | `POST /api/v1/integration/settlement-batches` | Um por conta financeira e por dia |
| Fechamento de competência | `POST /api/v1/integration/period-closings` | Um por mês, depois do mês encerrado |

| O que você recebe | Como |
|---|---|
| Avisos (`receivable.*`, `period_closing.*`, `invoice.authorized`, `app.disconnected`) | `POST` assinado no endereço de avisos do seu aplicativo |
| Releitura de avisos perdidos | `GET /api/v1/integration/events?since=<cursor>` |
| Estado atual de cada recurso | `GET` do recurso pelo seu `externalId` |

O endereço base é o da **empresa** que autorizou o seu aplicativo: `https://<endereço da empresa>/api/v1/integration`. Cada empresa tem a sua conexão, o seu token e o seu segredo de avisos.

**O ERP nunca fica no caminho da sua operação.** Ele não paga terceiros, não faz checkout e não recebe dado de prestador. Se a integração cair, o seu sistema segue e reenvia depois.

## Conectar

1. **Cadastro.** O BemAqui cadastra o seu aplicativo (nome, `client_id`, contato técnico, endereço de início da conexão, URIs de retorno, endereço de avisos, escopos e tipos de aviso) e entrega a **credencial de teste** (segredo `bqa_test_…`). Depois da homologação, a **credencial de produção** (`bqa_live_…`). Guarde o segredo como segredo: ele não aparece de novo.
2. **A conexão começa no ERP.** Na empresa, um Proprietário abre Configurações → Integrações → Aplicativos → o seu aplicativo → **Conectar**. O ERP leva a pessoa ao seu endereço de início (`start_url`) com `erp=<endereço da empresa>` e `intent=<valor opaco>`.
3. **Autorização.** O seu sistema volta para `https://<endereço da empresa>/oauth/authorize` com `response_type=code`, `client_id`, `redirect_uri` (igual, caractere a caractere, a uma das cadastradas), `scope` (só o que você usa), `state`, `code_challenge` e `code_challenge_method=S256`, e o mesmo `intent`. O Proprietário vê em português o que o aplicativo poderá fazer e confirma com o código do autenticador.
4. **Troca do código.** O ERP volta ao `redirect_uri` com `code`, `state` e `iss`. Confira o `state` e o `iss` e troque o código em `POST /api/v1/oauth/token` (`grant_type=authorization_code`, `code`, `redirect_uri`, `code_verifier`), autenticando o aplicativo com `client_secret_basic`. O código vale 60 segundos e só uma vez.
5. **Tokens.** O acesso (`bqa_…`) vale 15 minutos e vai em `Authorization: Bearer …`. O *refresh* (`bqr_…`) é rotativo: cada uso devolve um novo e invalida o anterior; reapresentar um *refresh* já trocado fora de 10 segundos revoga a conexão por segurança. Sem uso por 90 dias, ele vence. A autorização precisa ser renovada pelo Proprietário a cada 12 meses.
6. **Segredo de avisos.** A resposta do `/oauth/token` traz `webhook_secret` quando há um segredo novo (conexão nova ou troca). Ele continua vindo em toda resposta até você renovar o acesso com o *refresh* de uma resposta que o levou. Guarde-o **por conexão**.
7. **Desconectar.** Qualquer lado desconecta a qualquer hora: o seu, por `POST /api/v1/oauth/revoke` (RFC 7009); o ERP manda `app.disconnected`. Depois disso, pare de enviar.

**Escopos.** Peça só o que usa. O aplicativo recebe a interseção entre o que pediu, o que o cadastro dele permite e o que a pessoa que autorizou pode fazer; perda de permissão vale na chamada seguinte (`403 insufficient_scope`). Aprovar e pagar nunca são concedidos.

| Escopo | Para quê |
|---|---|
| `parties.view`, `parties.create`, `parties.edit` | Ver, cadastrar e ligar clientes pagadores |
| `projects.view`, `projects.register_external` | Ver e registrar contratos do aplicativo |
| `finance.view`, `finance.create`, `finance.edit` | Ver; lançar títulos, lotes e fechamentos; alterar e cancelar títulos do aplicativo; reler avisos |
| `fiscal.view` | Ver notas fiscais |
| `subscriptions.view`, `subscriptions.edit` | Ver a assinatura (`GET /subscriptions/{externalId}`) e informar a quantidade do mês (`POST /subscriptions/{externalId}/usage`) |

## Idempotência e externalId

- **Toda escrita** leva o cabeçalho `Idempotency-Key` (um valor novo por operação lógica; reenvie o **mesmo** valor ao repetir a mesma operação). A mesma chave com o mesmo corpo devolve a mesma resposta; com outro corpo, `idempotency_key_reused`. Sem a chave, `idempotency_key_required`. Duas chamadas iguais ao mesmo tempo: a segunda recebe `409 idempotency_in_progress` e deve tentar de novo em instantes.
- **`externalId`** é a sua chave do recurso: até 80 caracteres, letras, números, `-`, `_`, `:` e `.`. É única por aplicativo e empresa. Nunca use dado pessoal (CPF, CNPJ, nome, e-mail ou telefone) como `externalId`: o ERP recusa com `personal_data_not_allowed`.
- `PUT …/{externalId}` é *upsert*: cria ou atualiza. A resposta diz o que aconteceu (`status` no cliente; `outcome` no contrato e no fechamento; `result` no título e no lote: `created`, `updated`, `matched`, `replaced` ou `unchanged`).
- **Lote de liquidação reenviado** com o mesmo `externalId` **substitui** o anterior até a competência travar. **Fechamento** com o mesmo `externalId` e outro corpo: `409 external_id_conflict`; mande outro `externalId`.
- O recurso de outro aplicativo não existe para você: a resposta é `404 not_found`, igual à de um recurso inexistente.

**Convenções.** Datas de negócio em `AAAA-MM-DD`; competência em `AAAA-MM` (mês calendário); valores com até 2 casas, positivos (o tipo da linha dá o sinal; só `ajuste` aceita negativo). Textos livres (`description`, `memo`) com até 80 caracteres e sem dado pessoal. `category` é uma chave livre sua (minúsculas e `_`, até 40), usada no mapa de contas.

## Fila de envio e nova tentativa

O seu sistema **não pode parar** porque o ERP não respondeu. Tenha uma fila de envio:

1. Grave cada escrita na fila com a `Idempotency-Key` e o corpo, na mesma transação da sua operação.
2. Um processo à parte envia em ordem (cliente antes do contrato, contrato antes do título) e marca como enviado só com resposta 2xx.
3. Erro de rede, `5xx`, `429` ou `409 idempotency_in_progress`: tente de novo com espera crescente (por exemplo 1 s, 5 s, 30 s, 2 min, 10 min…) e respeite o `Retry-After` quando vier. Use **a mesma chave e o mesmo corpo**.
4. `401 invalid_token`: renove o acesso com o *refresh* e repita. Se a renovação falhar, a conexão acabou: avise o cliente e pare.
5. `4xx` de regra (`422`, `409` que não seja de concorrência): não repita igual. Registre, corrija o dado e mande de novo (com chave nova, porque o corpo mudou).

Avisos que você recebe também podem chegar **repetidos e fora de ordem**: guarde o `id` do aviso para não processar duas vezes e consulte o `resource` para saber o estado atual.

## Mapa de contas

Você fala em **tipos** e **categorias**; a empresa decide as contas. Em Configurações → Integrações → o seu aplicativo → **Mapa de contas**, o Financeiro liga:

- cada **tipo de linha** (do título, do lote e do fechamento), com ou sem `category`, a uma conta do plano e a um centro de custo. Categoria sem mapa próprio usa o mapa do tipo;
- cada **`accountKey`** que você declara (ex.: `bank_main`, `gateway`) a uma conta financeira do ERP (banco, caixa ou conta de pagamento).

Linha sem mapa: `account_mapping_missing`; `accountKey` sem conta ligada: `unknown_account_key`. Combine as chaves com a empresa antes de começar e mande sempre as mesmas.

## Um caminho só para cada efeito

Cada efeito entra por **um** caminho. Nada é contado duas vezes.

| Efeito | Entra por | Onde aparece |
|---|---|---|
| Caixa | Lote de liquidação (por conta e por dia) | Saldo, fluxo de caixa e conciliação com o extrato |
| Resultado | Fechamento de competência (por mês) | DRE e resultado do contrato |
| Cobrança | Título a receber | Contas a receber, boleto com Pix, inadimplência |
| Mensalidade por uso | Uso da assinatura (por mês calendário) | Título único da assinatura no mês, uma linha por item |

- **Recebimento:** ou pelo `settlement` do título (o título nasce já liquidado), ou por uma linha `recebimento` do lote que cita o título em `receivableExternalIds`. Nunca pelos dois: o segundo recebe `409 receivable_already_settled`.
- **`recebimento`** entra no lote da **data em que o dinheiro fica disponível na conta** (cartão parcelado cai em várias datas), não na data da venda.
- **`adiantamento_cliente`** (recarga pré-paga) não é receita: entra como passivo, por contrato. O consumo do mês sai no fechamento (`totals.customerAdvances`), e o ERP confere `opening + topups − consumed = closing` com o que acumulou dos lotes (`advances_mismatch`).
- **`repasse_terceiros`** é o total pago a terceiros no dia, **sem nome, CPF ou chave de ninguém**. Prestador terceiro nunca é enviado, nem como cliente.
- **Assinatura por uso:** a assinatura do contrato tem um ou mais itens com quantidade. No mês, mande `POST /subscriptions/{externalId}/usage` com `competence` (`AAAA-MM`, mês calendário) e a quantidade de cada `itemCode` (item que não está na assinatura: `422`). Reenviar antes de o título sair **substitui** a quantidade; depois, `409 usage_period_billed` (a diferença vai no mês seguinte). Sem envio no mês, vale a última quantidade. Variação acima do limite da empresa (padrão 30%) fica `pending_confirmation` e só vira título depois que uma pessoa confirmar. Variação é comparada com o último mês já cobrado ou confirmado (sem nenhum, com a quantidade contratada). A competência vai até o mês seguinte ao atual. Reenviar as **mesmas** quantidades não muda nada e responde igual; mudar a quantidade de um mês informado ou confirmado por uma pessoa no ERP é `409 usage_period_locked`.
- **Quem cobra a mensalidade (opt-in):** por padrão, o ERP **não** gera título da assinatura do aplicativo: quem cobra é o aplicativo (pelo título a receber). Para o ERP gerar **um** título por assinatura e mês com o uso informado, mande `billingByErp: true` na assinatura do `PUT /contracts/{externalId}` (campo opcional; sem ele nada muda, e `false` desliga) ou peça ao financeiro da empresa para ligar no ERP. Ao ligar, nada é retroativo: o primeiro título é o do mês com vencimento a pelo menos 3 dias. Com a cobrança pelo ERP ligada, **não** mande a mesma mensalidade também como título a receber. A leitura do contrato e da assinatura mostra `billingByErp`.
- O **fechamento** é validado inteiro: qualquer erro, `422 closing_rejected` com os motivos por contrato, e nada é gravado. Válido, ele fica "Aguardando aceite" até uma pessoa aceitar (ou o aceite automático, se a empresa ligou). Aceito, **a competência trava** para o aplicativo: nova escrita nela é `409 period_closed`; correção vai como `ajuste` no fechamento seguinte, com `adjustsCompetence`.

## Validar a assinatura dos avisos

Cada aviso é um `POST` com JSON UTF-8 no endereço de avisos do seu aplicativo:

```json
{"id":"…","type":"receivable.settled","contract":1,"occurred_at":"2026-12-10T14:03:22.120Z","tenant":"empresa-exemplo","connection_id":"…","data":{…},"resource":"/api/v1/integration/receivables/fat_2026_12_000123"}
```

Cabeçalhos: `BemAqui-Event-Id`, `BemAqui-Event-Type`, `BemAqui-Timestamp`, `BemAqui-Signature`, `BemAqui-Connection` e `BemAqui-Environment`; `User-Agent: BemAqui-Webhooks/1`.

1. Pelo `BemAqui-Connection` (fora da assinatura), ache o segredo de avisos **daquela conexão**. Não leia o corpo antes de conferir.
2. Monte `"{BemAqui-Timestamp}.{corpo cru, byte a byte}"` e calcule o HMAC-SHA256 com o segredo (bytes UTF-8) como chave, em hexadecimal minúsculo.
3. O `BemAqui-Signature` traz `v1=<hex>`; na troca de segredo, `v1=<nova>,v1=<antiga>`. Aceite se **qualquer uma** bater, comparando em **tempo constante**.
4. Recuse `BemAqui-Timestamp` com mais de **5 minutos** de diferença do seu relógio.
5. Guarde o `id`: o mesmo aviso pode chegar mais de uma vez. Responda **2xx em até 10 segundos** e processe depois. Redirecionamento não é seguido.

```js
// Node.js: conferência da assinatura (ilustrativo)
const crypto = require('crypto')
function avisoValido(segredo, timestamp, corpoCru, cabecalho) {
  if (Math.abs(Date.now() / 1000 - Number(timestamp)) > 300) return false
  const esperado = Buffer.from('v1=' + crypto.createHmac('sha256', segredo).update(timestamp + '.').update(corpoCru).digest('hex'))
  return cabecalho.split(',').some(v => { const b = Buffer.from(v.trim()); return b.length === esperado.length && crypto.timingSafeEqual(b, esperado) })
}
```

**Nova tentativa do ERP.** Sem 2xx, o ERP tenta de novo em 1 min, 5 min, 30 min, 2 h, 6 h, 12 h e 24 h (8 envios, cerca de 2 dias); `Retry-After` do seu `429` ou `503` é respeitado até 1 hora. Depois, o aviso fica "Parado" e os Proprietários da empresa são avisados.

**Ambiente.** Decida pelo segredo e pela conexão, nunca pelo cabeçalho `BemAqui-Environment` (fora da assinatura, só para roteamento e log). Dentro do corpo assinado, o aviso de empresa de teste leva `"environment": "test"`; o de produção não leva o campo.

**Aviso perdido não pode deixar cliente bloqueado.** Antes de bloquear ou manter alguém bloqueado por falta de pagamento, confira `GET /receivables/{externalId}` ou releia os avisos por `GET /events?since=<cursor>` (guarde o `nextCursor` e siga enquanto `hasMore`; o ERP guarda 90 dias).

## Ambiente de teste (sandbox)

- O BemAqui cria uma **empresa de teste** (endereço `sbx-…`) para o seu aplicativo e entrega o endereço e a credencial de teste (`bqa_test_…`). A credencial de teste só funciona em empresa de teste, e a de produção só em empresa real (`sandbox_only` e `live_only`).
- **Banco e emissor simulados:** boleto, pagamento, extrato e nota fiscal são simulados, sem banco, prefeitura ou SEFAZ. Valor terminado em ,91 recusa o boleto; ,92 simula banco indisponível; ,81 rejeita a nota; ,82 simula emissor indisponível.
- **Rotas de simulação** (só existem na empresa de teste):
  - `POST /api/v1/integration/sandbox/receivables/{externalId}/pay`: paga o título (sem corpo, o saldo e hoje) e dispara `receivable.settled`;
  - `POST /api/v1/integration/sandbox/receivables/{externalId}/overdue`: vence o título e dispara `receivable.overdue`;
  - `POST /api/v1/integration/sandbox/statement-lines`: põe linhas no extrato da `accountKey`, para testar a conciliação do lote;
  - `POST /api/v1/integration/sandbox/events`: manda um aviso de exemplo do tipo pedido, com `"sample": true` no envelope.
- **Pessoa física** só com CPF da lista de teste: `123.456.789-09`, `111.444.777-35`, `529.982.247-25` e `987.654.321-00`. Para empresa, use o CNPJ fictício dos exemplos (`11.222.333/0001-81`) ou outro de teste.
- Cotas da empresa de teste: 5.000 escritas por dia na API de integração (`429`), 120 leituras e 30 escritas por minuto por conexão, 200 MB de arquivos.

## Limites

| Limite | Valor |
|---|---|
| Uso por conexão (produção) | 600 leituras e 120 escritas por minuto (`429 rate_limited` com `Retry-After`) |
| Corpo do título e das rotas de simulação | 64 KB |
| Corpo do lote de liquidação | 256 KB, até 500 linhas e até 100 títulos por linha `recebimento` |
| Fechamento | até 2.000 linhas |
| Janela do lote | data não futura e até 45 dias atrás |
| `externalId` | até 80 caracteres |
| Texto livre (`description`, `memo`) | até 80 caracteres, sem dado pessoal |
| Releitura de avisos | até 500 por página (padrão 100), 90 dias |
| Resposta ao aviso | 2xx em até 10 segundos |
| Teto de baixas automáticas | por aplicativo, definido pela empresa (padrão: 10 baixas e R$ 20.000,00 por dia, R$ 5.000,00 por baixa) |

### Teto de baixas automáticas (resposta 202)

A empresa define, por aplicativo, quantas baixas e quanto valor o aplicativo pode informar por dia (dia de São Paulo) e o valor máximo de uma baixa. Contam a baixa de título (`settlement`), a criação de título já liquidado, a redução de valor (a diferença) e o cancelamento abaixo da alçada da empresa. O cancelamento acima da alçada sempre espera aprovação. Acima do teto **nada é recusado**:

1. A resposta é **202** com o próprio título (ainda `open`), `result: "pending_approval"`, `pendingOperationId` e `reason`. Não reenvie: o reenvio igual devolve a mesma operação.
2. Uma pessoa aprova ou recusa no ERP. Aprovada, a operação roda como se tivesse chegado agora e você recebe os avisos de sempre (`receivable.settled`, `receivable.cancelled`). Recusada, chega `receivable.operation_rejected` com o código do motivo; se uma regra não valia mais, `receivable.operation_not_executed`.
3. Releia quando quiser em `GET /pending-operations/{id}`. O mesmo corpo depois da recusa devolve `result: "rejected"` e não executa; um recebimento diferente no mesmo título vai sempre para aprovação.

## Erros

Toda recusa é ProblemDetails (RFC 9457) com `code` estável e mensagem em português. Trate pelo `code`, não pelo texto; o status HTTP segue o sentido (401 token, 403 permissão, 404 inexistente, 409 conflito de estado, 422 regra ou campo, 429 limite). A lista completa está em `x-error-codes` no OpenAPI.

| `code` | O que fazer |
|---|---|
| `invalid_token` | Renove o acesso; se falhar, conecte de novo |
| `app_grantor_inactive` | Quem autorizou perdeu o acesso: um Proprietário autoriza de novo |
| `insufficient_scope` | Falta o escopo (vem em `scope`): peça na próxima autorização |
| `module_not_released` | O módulo não está liberado na empresa: fale com o BemAqui |
| `validation` | Campo inválido: veja `errors` |
| `not_found` | Não existe (ou é de outro aplicativo) |
| `rate_limited` | Espere o `Retry-After` |
| `idempotency_key_required` | Mande `Idempotency-Key` |
| `idempotency_key_reused` | A chave já foi usada com outro corpo: use chave nova |
| `idempotency_in_progress` | A mesma chamada ainda está em curso: tente de novo em instantes |
| `external_id_conflict` | O `externalId` já existe com outro conteúdo |
| `concurrency_conflict` | O recurso mudou ao mesmo tempo: leia de novo e repita |
| `personal_data_not_allowed` | Dado pessoal em `externalId` ou texto livre: tire |
| `party_unavailable` | O cliente foi inativado, excluído ou anonimizado no ERP |
| `contract_not_found` | Contrato não enviado (ou de outro aplicativo) |
| `contract_not_active` | Contrato encerrado ou cancelado |
| `subscription_not_active` | A assinatura está suspensa, encerrada ou cancelada: não recebe uso |
| `usage_period_billed` | O título da competência já saiu: mande a quantidade no mês seguinte |
| `usage_period_locked` | A quantidade da competência foi informada ou confirmada por uma pessoa no ERP e não muda pelo aplicativo |
| `contract_has_open_receivables` | Não dá para encerrar o contrato com título em aberto |
| `contract_exists_for_party` | Já há contrato do aplicativo para esse cliente pagador: use o mesmo `externalId` |
| `contract_has_pending_closing` | Há fechamento aguardando aceite com linha do contrato |
| `receivable_not_found` | O lote cita título que não existe |
| `receivable_not_editable` | Título pago não muda |
| `receivable_not_cancellable` | Título pago não é cancelado |
| `receivable_already_settled` | O título já foi baixado por outro caminho |
| `settlement_amount_mismatch` | O `settlement` precisa ter o valor do título (sem baixa parcial) |
| `account_mapping_missing` | Falta o mapa do tipo ou da categoria: peça ao Financeiro |
| `unknown_account_key` | A `accountKey` não está ligada a uma conta |
| `totals_mismatch` | A soma das linhas difere dos totais informados (vem o esperado) |
| `date_out_of_window` | Data futura ou fora da janela |
| `period_closed` | A competência já foi fechada e travada: corrija com `ajuste` no próximo fechamento |
| `settlement_batch_exists` | Já existe lote dessa conta nessa data com outro `externalId`: reenvie com o mesmo para substituir |
| `settlement_reconciliation_mixed` | Linha que mudou ou saiu do lote está conciliada junto com movimentos de fora dele: peça ao Financeiro para desfazer a conciliação e reenvie |
| `closing_rejected` | Fechamento recusado inteiro: veja `reasons` e `contracts[]` |
| `previous_period_open` | A competência anterior ainda não foi aceita |
| `closing_pending` | Já há fechamento dessa competência aguardando aceite |
| `advances_mismatch` | Saldo de adiantamentos não fecha com os lotes |
| `advances_opening_missing` | Falta o saldo de abertura de adiantamentos no ERP |

No OAuth (`/oauth/token` e `/oauth/revoke`) valem os erros da RFC 6749 §5.2 (`invalid_client`, `invalid_grant`…); credencial do ambiente errado traz `code` `sandbox_only` ou `live_only`.

## Checklist de homologação

Para sair do teste e receber a credencial de produção, o aplicativo mostra, na empresa de teste:

| # | Item | Conferido por |
|---|---|---|
| 1 | Conectou e desconectou, e tratou `app.disconnected` | Sistema |
| 2 | Renovou o token e sobreviveu a um 401 | Sistema |
| 3 | Reenviou a mesma escrita com a mesma `Idempotency-Key` sem duplicar | Sistema |
| 4 | Enviou cliente, contrato e título, e alterou e cancelou um título | Sistema |
| 5 | Enviou lote de liquidação, reenviou um corrigido e usou `ajuste` | Sistema |
| 6 | Teve um fechamento recusado, corrigiu e teve um aceito | Sistema |
| 7 | Enviou uso de assinatura (se usar) | Sistema |
| 8 | Validou a assinatura dos avisos e respondeu em até 10 s | Sistema |
| 8b | Releu avisos por `GET /events` depois de uma falha simulada, e não bloqueou cliente sem conferir o título | Sistema + teste guiado |
| 9 | Recebeu 429 e respeitou o `Retry-After` | Sistema |
| 10 | Nenhuma recusa por `personal_data_not_allowed` nos últimos 7 dias de teste | Sistema |
| 11 | Tem fila de envio: a operação não para com o ERP fora | Declaração do parceiro + teste guiado |
| 12 | Termo de parceiro e contato de segurança | Plataforma |

## Dados pessoais

Cliente é só **quem paga** (PJ ou PF), com o mínimo para cobrar e emitir nota. CPF sai mascarado nas leituras e nunca vai em aviso. Prestador terceiro (promotor, entregador, qualquer pessoa paga pela operação) é proibido em todas as rotas; mandá-lo viola o termo de parceiro e suspende o aplicativo. A empresa é a controladora dos dados dos clientes dela; o BemAqui e o parceiro são operadores.
