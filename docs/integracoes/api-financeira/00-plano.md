# Plano: API de integração financeira para aplicativos parceiros

Plano de 01/12/2026. Substitui o rascunho "integração leve com o Squad Services" de 30/11/2026, que era específico de um integrador. A decisão técnica está na [ADR 0058](../../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md), em **Proposta**. As stories estão no [backlog](../../05-backlog.md#pós-go-live-api-de-integração-financeira-para-aplicativos-parceiros).

Este documento é só planejamento. Nada aqui está implementado.

## 1. Resumo

- **O que é:** uma API pública e versionada para um sistema de fora mandar ao ERP o resumo financeiro da operação dele. O ERP faz a administração da empresa: DRE, caixa, conciliação, cobrança, assinatura, nota de serviço e resultado por contrato.
- **Para quem:** empresas cuja operação roda em outro sistema (marketplace, plataforma de serviços, sistema vertical) e que usam o BemAqui Empresas como retaguarda financeira.
- **Como entra:** por **aplicativo parceiro**, cadastrado pela plataforma e autorizado pelo Proprietário de cada empresa, com 2FA.
- **Mão única, por resumo.** O parceiro envia cadastro (cliente e contrato), títulos a receber, um lote de liquidação por dia e um fechamento por mês. O ERP devolve avisos: título emitido, pago, vencido, cancelado; nota autorizada; fechamento aceito ou recusado.
- **O ERP nunca fica no caminho da operação do parceiro.** Não paga terceiros, não faz checkout e não recebe dado de pessoa física terceira.
- **Nível de abertura desta versão: parceiro homologado.** Documentação pública, sandbox e checklist. Portal self-service fica para depois.
- **Primeiro integrador: Squad Services** (seção 13). Nada dele aparece em código, módulo, permissão ou rota.
- **Uma premissa fiscal em aberto** (contadora): receita de marketplace = intermediação; NFS-e mensal consolidada por cliente. É configuração, e a story fiscal fica bloqueada até a resposta.

## 2. Objetivo de produto

O objetivo central do ERP é visibilidade financeira. Hoje ela depende de a operação acontecer **dentro** do ERP (orçamento, projeto, pedido, estoque). Empresas de plataforma não operam assim: a operação é o produto delas e roda no sistema delas.

Esta API abre um segundo caminho para o mesmo objetivo: **a operação fica onde está, e o ERP recebe o dinheiro já resumido.**

| Quem | O que ganha |
|---|---|
| Dono da empresa | Caixa, DRE e lucro por contrato num lugar só, fechados mês a mês, sem planilha e sem um segundo sistema financeiro |
| Financeiro | Cobrança com boleto com Pix e régua, conciliação com o extrato, despesas e impostos no mesmo sistema |
| Parceiro (integrador) | Não precisa construir financeiro administrativo. Integra uma vez e serve a todos os clientes dele que usam o ERP |
| BemAqui | Um produto vendável a um público novo (plataformas e marketplaces) e um canal de entrada por parceiro |

**Indicadores de sucesso** (medidos no primeiro integrador):
- fechamento do mês aceito em até 1 dia útil depois do envio;
- 100% dos lotes diários conciliados com o extrato até o dia útil seguinte;
- zero dado de pessoa física terceira no ERP;
- o segundo integrador entra **sem mudança de código** no ERP (só cadastro, mapa de contas e homologação).

## 3. Princípios

1. **Produto genérico.** O parceiro é dado, não código.
2. **O ERP fora do caminho.** Nenhuma operação do parceiro espera o ERP. Se a integração cair, o parceiro segue e reenvia.
3. **Mão única, por resumo.** O detalhe (cada operação, cada prestador) fica no sistema do parceiro. O ERP recebe somas por contrato.
4. **Um caminho só para cada efeito.** Caixa pelo lote, resultado pelo fechamento, cobrança pelo título. Nada é contado duas vezes.
5. **Dado pessoal mínimo.** Cliente é só quem paga (PJ ou PF). Nenhum CPF, chave Pix ou dado bancário de prestador terceiro.
6. **O ERP não movimenta dinheiro do parceiro.** Só lê extrato e emite cobrança (ADR 0032 §4).
7. **O parceiro fala em tipos, o tenant decide as contas.** O mapa de contas é configurado em tela.
8. **O sistema sugere, a pessoa confirma.** O fechamento é conferido sozinho e aceito por alguém.
9. **Tudo se repete sem medo.** `Idempotency-Key` e `externalId` em toda escrita.
10. **Cada solução funciona sozinha** (ADR 0052). A conexão é opcional e desligável dos dois lados.
11. **Contrato estável.** `v1` só cresce; quebra é `v2`, com convivência.

## 4. Contrato v1

Base: `https://<domínio da empresa>/api/v1/integration`. Documento OpenAPI: `partner-finance-v1`.

### 4.1 Autorização

- OAuth 2.0 *authorization code* com **PKCE S256**, igual à ADR 0053.
- O aplicativo é cadastrado pela plataforma. Cliente confidencial, `client_secret_basic`, **um segredo por aplicativo e por ambiente** (teste e produção).
- A conexão começa no ERP: Configurações → Integrações → o aplicativo → **Conectar**. O **Proprietário** confirma com o código do autenticador.
- Token de acesso opaco de 15 min; *refresh* rotativo; nova autorização a cada 12 meses.
- **Escopos mínimos.** O aplicativo só pede o que usa. `finance.approve` e `finance.pay` nunca são concedidos.
- **Desconectar a qualquer hora**, dos dois lados. O ERP manda `app.disconnected`.

| Escopo | Texto no consentimento |
|---|---|
| `parties.view`, `parties.create`, `parties.edit` | Ver, cadastrar e completar clientes (empresas) |
| `projects.view`, `projects.register_external` | Ver projetos; registrar contratos e projetos do aplicativo |
| `finance.view`, `finance.create`, `finance.edit` | Ver cobranças; lançar títulos, liquidações e fechamentos; cancelar títulos do aplicativo |
| `subscriptions.view`, `subscriptions.edit` | Ver assinaturas; informar a quantidade do mês |
| `fiscal.view` | Ver notas fiscais |

### 4.2 Convenções

- **Toda escrita** leva o cabeçalho `Idempotency-Key` e um `externalId` único por aplicativo.
- `externalId`: até 80 caracteres, letras, números, `-`, `_`, `:` e `.`. O parceiro escolhe.
- `PUT …/{externalId}` é *upsert*. Lote de liquidação e uso de assinatura reenviados com o mesmo `externalId` **substituem** o anterior até a trava. No fechamento, `externalId` repetido com corpo diferente responde 409.
- Datas de negócio em `AAAA-MM-DD`; competência em `AAAA-MM`, sempre **mês calendário**; valores com 2 casas, positivos (o tipo da linha dá o sinal). Só `ajuste` aceita valor negativo.
- Erros em ProblemDetails (RFC 9457), com `code` estável e mensagem em português.
- **`category`** (opcional, até 40 caracteres, minúsculas e `_`): chave livre do parceiro para o mapa de contas. Ex.: `marketplace`, `saas`, `agencias`.
- **`accountKey`**: chave da conta financeira, declarada pelo parceiro e ligada a uma conta do ERP pelo tenant. Ex.: `bank_main`, `gateway`.
- Texto livre (`memo`, `description`): até 80 caracteres, sem dado pessoal (seção 7).
- Limites: 256 KB por corpo; 500 linhas por lote; 2.000 linhas por fechamento; limite de uso `app-api` por conexão (429 `rate_limited` com `Retry-After`).

### 4.3 Rotas

**Cliente** — `PUT /parties/{externalId}` · `GET /parties/{externalId}`

| Campo | Regra |
|---|---|
| `document` | CNPJ ou CPF válido, obrigatório. PF só como **cliente pagador** |
| `legalName`, `tradeName` | Razão social ou nome obrigatório |
| `email`, `phone`, `address`, `municipalRegistration` | Opcionais. Gravados só no cliente novo; em cliente que já existe (`matched`) são ignorados |

- Documento que já existe no tenant: **liga** ao cadastro existente, não duplica. A resposta diz `created`, `updated` ou `matched`.
- O documento nunca muda. Mudança de documento é pelo ERP.
- **Prestador terceiro (promotor, entregador) nunca é enviado**, nem como cliente. Regra de LGPD na seção 7.
- CPF sai mascarado no `GET`.
- **`externalId` nunca é dado pessoal:** código do aplicativo, sem CPF, CNPJ, nome, e-mail ou telefone (CPF ou CNPJ válido é recusado). Em cliente que já existe (`matched`), o contato enviado é ignorado; só no `created` ele é gravado.

**Contrato** — `PUT /contracts/{externalId}` · `GET /contracts/{externalId}`

| Campo | Regra |
|---|---|
| `partyExternalId` | Cliente já enviado |
| `title`, `startsOn`, `endsOn` | Título e vigência. `endsOn` opcional |
| `category` | Categoria padrão das linhas deste contrato |
| `agreement` | Opcional: referência, início e fim do **acordo comercial vigente**. Pode mudar sem criar contrato novo |
| `status` | `active` ou `ended` |
| `subscriptions[]` | Opcional: `externalId`, `billingDay`, `startsOn` e `items[]` (`itemCode` do item recorrente do ERP, `unitPrice`, `quantity`) |

- **O `externalId` é estável pelo pagador:** um contrato por cliente pagador, que dura enquanto durar a relação. Trocar o acordo comercial atualiza o atributo `agreement` e guarda o histórico; não cria contrato nem projeto novo.
- Cria **Contrato** (numeração do tenant, origem "Aplicativo {nome}") e **Projeto** de serviço, **sem orçamento**.
- O contrato aparece no Comercial como "Contrato externo" e no resultado do contrato (EXE-07).
- `ended` conclui o contrato se não houver título em aberto nem fechamento pendente.

**Título a receber** — `PUT /receivables/{externalId}` · `POST /receivables/{externalId}/cancel` · `GET /receivables/{externalId}`

| Campo | Regra |
|---|---|
| `partyExternalId`, `contractExternalId` | Cliente obrigatório; contrato opcional |
| `category`, `description`, `competence` | Para o mapa e para o DRE |
| `issueDate`, `dueDate`, `amount` | Obrigatórios |
| `composition[]` | Opcional: linhas por natureza, `receita_propria` e `repasse_terceiros`, com valor. A soma é o `amount`. Sem composição, tudo é `receita_propria` |
| `collection` | `erp`: o ERP emite boleto com Pix e aplica a régua. `none`: só o título |
| `settlement` | Opcional: `paidOn`, `amount`, `accountKey`, `method`. O título nasce **já liquidado** nessa conta |

- A composição decide a conta de cada parte (mapa) e a base da nota: **a NFS-e consolidada sai só sobre a `receita_propria`** (premissa fiscal, P-31 e P-32).
- O `GET` devolve a situação, o boleto e o Pix (linha digitável, copia e cola, link do PDF) e a nota ligada, quando houver.
- Título aberto sem pagamento aceita mudar vencimento, valor, composição e descrição. Com boleto emitido, o ERP cancela e emite outro.
- Título pago não muda: 409 `receivable_not_editable`.
- Cancelar só sem pagamento, com `reason`. Pago: 409 `receivable_not_cancellable`.
- Sem integração bancária configurada, o título nasce e a cobrança fica "pendente de configuração".

**Lote de liquidação** — `POST /settlement-batches` · `GET /settlement-batches/{externalId}`

Um lote por **conta financeira e data**.

| Campo | Regra |
|---|---|
| `externalId`, `accountKey`, `date` | Data não futura e dentro da janela (padrão: 45 dias) |
| `lines[].type` | `recebimento`, `adiantamento_cliente`, `repasse_terceiros`, `taxa_gateway`, `transferencia`, `ajuste` |
| `lines[].amount`, `count` | Valor somado e quantidade de movimentos que ele resume |
| `lines[].contractExternalId`, `category`, `memo` | Opcionais. `adiantamento_cliente` exige contrato; `repasse_terceiros` aceita contrato vazio |
| `lines[].receivableExternalIds[]` | Só em `recebimento`: a linha **é** a baixa desses títulos |
| `lines[].counterAccountKey` | Só em `transferencia`: a conta de destino |
| `lines[].amount` em `ajuste` | Aceita valor negativo (saída) |
| `totals` | `in`, `out`, `net` e `lines`. Diferente da soma: 422 `totals_mismatch` |

- Cada linha vira **um lançamento resumido** na conta, pendente de conciliação.
- **`adiantamento_cliente`** é a recarga pré-paga: entra como passivo (adiantamento de cliente), por contrato. Não é receita. É tipo próprio, separado de `recebimento`.
- **`recebimento`** entra no lote da **data em que o dinheiro fica disponível na conta** (ex.: cartão parcelado cai em várias datas), não na data de confirmação da venda.
- `repasse_terceiros` é o total pago a terceiros no dia. **Sem nome, CPF ou chave de ninguém.** Sem contrato (ex.: bônus de campanha), vai para o **centro de custo padrão** do mapa do aplicativo.
- Um recebimento entra por **um** caminho: `settlement` no título ou linha `recebimento` do lote. Referenciar título já liquidado: 409 `receivable_already_settled`.
- **Reenvio substitui.** O mesmo `externalId` reenviado troca o lote inteiro, até a competência da data ser travada; depois, 409 `period_closed`. Linha conciliada que não mudou continua conciliada; a que mudou volta a pendente, com aviso na tela.

**Fechamento de competência** — `POST /period-closings` · `GET /period-closings/{externalId}`

| Campo | Regra |
|---|---|
| `externalId`, `competence` | Competência encerrada, e a anterior já aceita |
| `lines[].contractExternalId`, `type`, `amount` | `receita`, `deducao_imposto`, `custo_repasse`, `taxa`, `ajuste` |
| `lines[].category`, `memo` | Opcionais |
| `lines[].adjustsCompetence` | Só em `ajuste`: a competência de origem. O valor aceita negativo |
| `totals` | Por tipo, número de contratos e resultado |
| `totals.customerAdvances` | Saldo de adiantamentos (carteiras): `opening`, `topups`, `consumed`, `closing`, no total e por contrato |
| `cashCheck` | Opcional: recebido, repassado e taxas do mês, para conferir com os lotes |

- O ERP valida tudo de uma vez. Qualquer erro: **422 `closing_rejected`** com a lista por contrato (`contract_not_found`, `account_mapping_missing`, `totals_mismatch`, `contract_not_active`). Nada é gravado como resultado.
- **Consumo do adiantamento:** o `consumed` do mês **baixa o adiantamento contra a receita**. O passivo diminui pelo consumo e a receita do fechamento o explica. O ERP confere `opening + topups − consumed = closing` e compara com o saldo que acumulou dos lotes (`adiantamento_cliente`). Diferença: recusa com `advances_mismatch` no contrato.
- Válido: fica **"Aguardando aceite"**. Uma pessoa com `finance.approve` aceita ou recusa com motivo. O tenant pode ligar o aceite automático.
- Aceito: os lançamentos entram no DRE e no resultado do contrato, e **a competência trava para o aplicativo**. Nova escrita nela (título, lote reenviado, fechamento): 409 `period_closed`.
- Recusado por pessoa: o parceiro corrige e manda outro, com `externalId` novo. Só um fechamento aceito por competência.
- Correção depois do aceite: linha `ajuste` no fechamento seguinte.

**Uso da assinatura** — `POST /subscriptions/{externalId}/usage` · `GET /subscriptions/{externalId}`

| Campo | Regra |
|---|---|
| `competence` | Mês calendário |
| `items[]` | `itemCode` + `quantity` (inteiro maior ou igual a zero), um por item da assinatura. Ex.: usuário administrativo e usuário operacional, com preços diferentes |

- **A assinatura é por mês calendário.** Não há aniversário por cliente nesta versão; o integrador se adapta.
- `itemCode` que não está na assinatura: 422.
- Pode ser reenviado até o título daquela competência ser gerado. Depois: 409 `usage_period_billed`.
- Sem uso informado, vale a última quantidade. Variação acima do limite configurado pede confirmação de uma pessoa antes de gerar o título.

**Avisos, por leitura** — `GET /events?since=<cursor>`

- Devolve os avisos da conexão em ordem, com um cursor para a próxima página. Guarda 90 dias.
- Serve para **reler aviso perdido**. Só traz os tipos que a concessão permite.
- **Regra do contrato: aviso perdido não pode deixar cliente bloqueado.** Antes de bloquear ou manter alguém bloqueado, o parceiro confere por `GET /receivables/{externalId}` ou relê `/events`. É item do checklist.

### 4.4 Avisos de saída

Assinados com HMAC-SHA256 sobre `{timestamp}.{corpo}`, com nova tentativa e registro de entregas (INT-02). O corpo leva só ids, `external_id`, número, situação, valor e datas.

| Aviso | Quando | Uso típico no parceiro |
|---|---|---|
| `receivable.issued` | Título criado e cobrança emitida | Mostrar boleto e Pix ao cliente |
| `receivable.settled` | Título baixado (banco ou manual) | Liberar acesso, marcar a fatura como paga |
| `receivable.overdue` | Passou do vencimento sem baixa (uma vez por título) | Avisar e, pela regra do parceiro, suspender |
| `receivable.cancelled` | Título cancelado, pelo aplicativo ou no ERP | Atualizar a fatura |
| `invoice.authorized` | Nota autorizada (já existe) | Mostrar o link da nota |
| `period_closing.accepted` | Fechamento aceito e competência travada | Travar o mês do lado do parceiro |
| `period_closing.rejected` | Fechamento recusado por uma pessoa, com o motivo | Corrigir e reenviar com `externalId` novo |
| `app.disconnected` | Conexão encerrada (já existe) | Parar de enviar; seguir sozinho |

Fechamento (INT-09b, 06/12/2026): os dois avisos vão só para o aplicativo que enviou o fechamento. `data` do aceito: `external_id`, `competence` (`AAAA-MM`), `status` (`accepted`), `result` e `automatic` (aceite automático); do recusado: `external_id`, `competence`, `status` (`rejected`) e `reason`. O `resource` é `/api/v1/integration/period-closings/{externalId}`.

Título (INT-10, 07/12/2026): os quatro avisos `receivable.*` vão só para o aplicativo que enviou o título, com `finance.view`. `data`: `id` (o título no ERP, o mesmo `receivable_id` dos `billing_slip.*`), `external_id`, `number`, `status` (`open`, `partially_paid`, `paid` ou `cancelled`), `amount`, `due_date`, `paid_on` (só no `settled`) e `party_id`. O `resource` é `/api/v1/integration/receivables/{externalId}`. `issued` sai na criação quando a cobrança é do aplicativo (`collection: none`) e na emissão do boleto quando é do ERP (de novo a cada reemissão), e outra vez quando uma baixa é estornada. `settled` só quando o título fica pago (baixa parcial não avisa). `overdue` pela rotina diária das 08:00, um por título, vencimento e ciclo (cada baixa estornada abre um ciclo). Releitura: `GET /api/v1/integration/events?since=<cursor>&limit=<1..500>` (padrão 100) devolve `items` (o envelope do aviso, como entregue, sem a assinatura), `nextCursor` (opaco; guardar e reenviar) e `hasMore`. Traz os avisos que tiveram entrega para qualquer conexão do aplicativo nesta empresa nos últimos 90 dias, inclusive os parados ou ignorados, filtrados pelos tipos que a conexão pode receber agora. Aviso gravado há menos de 5 s fica para a próxima leitura.

### 4.5 Erros novos (aditivos)

`personal_data_not_allowed`, `advances_mismatch`, `contract_not_found`, `contract_not_active`, `account_mapping_missing`, `unknown_account_key`, `totals_mismatch`, `date_out_of_window`, `receivable_not_editable`, `receivable_not_cancellable`, `receivable_already_settled`, `closing_rejected`, `previous_period_open`, `period_closed`, `usage_period_billed`, `app_not_released`, `sandbox_only`.

Fechamento de competência (INT-09a, 05/12/2026): `closing_pending` (409: outro fechamento da mesma competência aguardando aceite) e `contract_has_pending_closing` (409 no `PUT /contracts` com `status: ended` enquanto há fechamento aguardando aceite com linha do contrato). Na recusa `closing_rejected`, `reasons` traz os motivos gerais e `contracts[]` os de cada contrato.

Aceite do fechamento (INT-09b, 06/12/2026): `advances_opening_missing` (motivo por contrato em `closing_rejected`: o saldo inicial de adiantamentos é anterior à integração e o Financeiro ainda não informou o saldo de abertura no ERP; falha fechada, decisão do PO). Lote de liquidação com data em competência aceita, inclusive o reenvio igual: 409 `period_closed`. Só na tela (não chegam ao aplicativo): `closing_contracts_inactive` (409 no aceite: contrato cancelado ou concluído antes da competência, exige confirmação), `advances_opening_locked` (409: o saldo de abertura já foi usado por um fechamento aceito) e `advances_opening_pending` (409: há fechamento aguardando aceite que usou o saldo).

Ambiente de teste (INT-12a, 03/12/2026): `sandbox_only` e `live_only` (credencial ou ação do ambiente errado; no `/oauth/token`, 401 `invalid_client` com o `code`, decidido só pelo prefixo do segredo), `sandbox_disabled`, `sandbox_limit_reached`, `sandbox_app_limit`, `sandbox_invite_needs_approval`, `sandbox_test_document_required` e `sandbox_quota_exceeded` (cota da empresa de teste: 409 no total de arquivos, 429 no teto diário de escritas na API de integração). Os avisos de saída ganham o cabeçalho `BemAqui-Environment: test|live`; o aviso de exemplo da rota `POST /integration/sandbox/events` leva `"sample": true` no fim do envelope.

**Como o parceiro sabe o ambiente (para o guia do integrador, INT-16):** o ambiente se deduz pela **conexão e pelo segredo**, não pelo cabeçalho. A credencial `bqa_test_` só autentica em empresa de teste e a `bqa_live_` só em empresa real; cada conexão tem o próprio segredo de avisos, então o parceiro guarda, por conexão, de qual ambiente ela veio e confere a assinatura com o segredo dela. O cabeçalho `BemAqui-Environment` fica fora da assinatura: serve para roteamento e log, nunca para decidir. Dentro do corpo assinado, o aviso de empresa de teste leva `"environment": "test"` no fim do envelope (antes do `sample`, quando houver); o de empresa real não muda (sem o campo = `live`). Campo aditivo: quem lê o envelope ignora campo desconhecido.

Continuam valendo os da ADR 0053 §7 (`invalid_token`, `insufficient_scope`, `module_not_released`, `rate_limited`, `idempotency_*`, `external_id_conflict`).

## 5. Desenho

```mermaid
flowchart LR
  subgraph P[Sistema do parceiro: operação e dinheiro da operação]
    OP[Operação]
    FE[Fila de envio]
    RA[Recebedor de avisos]
  end
  subgraph ERP[BemAqui Empresas: administração da empresa]
    AP[Aplicativos parceiros: conexão, escopos, saúde]
    MC[Mapa de contas do aplicativo]
    CR[Títulos a receber, boleto com Pix, régua]
    LQ[Lotes de liquidação]
    CC[Conciliação com o extrato]
    FC[Fechamentos de competência]
    RS[DRE, caixa e resultado do contrato]
    NF[NFS-e]
  end
  BK[Banco e conta de gateway]
  OP --> FE
  FE -- "cliente, contrato" --> AP
  FE -- "títulos" --> CR
  FE -- "diário: lote" --> LQ
  FE -- "mensal: fechamento e uso" --> FC
  AP --- MC
  MC --> LQ
  MC --> FC
  LQ --> CC
  BK -- extrato --> CC
  CR --> RS
  CC --> RS
  FC --> RS
  FC -.-> NF
  CR -- "avisos" --> RA
  FC -- "avisos" --> RA
```

### 5.1 Um caminho só para cada efeito

| Efeito | Entra por | Conta do mapa | Onde aparece |
|---|---|---|---|
| Caixa | Lote de liquidação | Transitória (grupo **Fora da DRE**) | Saldo, fluxo de caixa, conciliação |
| Resultado | Fechamento de competência | Receita, Deduções, Custos, Despesas | DRE e resultado do contrato |
| Cobrança | Título a receber | Receita (se o fechamento não a traz) ou transitória | Contas a receber, inadimplência |

A tela do mapa avisa quando uma categoria aponta para conta de resultado em dois caminhos.

### 5.2 Situações

| Recurso | Situações |
|---|---|
| Aplicativo (plataforma) | Rascunho → Em teste → Em homologação → Homologado → Suspenso |
| Conexão (tenant) | Ativa → Suspensa → Desconectada (como hoje) |
| Lote de liquidação | Recebido → Parcialmente conciliado → Conciliado (reenvio substitui até a trava) |
| Fechamento | Aguardando aceite → Aceito · Recusado |
| Competência do aplicativo | Aberta → Fechada |

### 5.3 Conferências automáticas

- **Lote:** soma das linhas = totais informados.
- **Lote × extrato:** valor do lançamento resumido = soma das linhas do extrato ligadas a ele. Diferença fica visível e bloqueia "Conciliado".
- **Fechamento:** soma por contrato e por tipo = totais; todo contrato existe e está ativo; toda chave tem mapa.
- **Adiantamentos:** saldo inicial + recargas − consumo = saldo final, no total e por contrato, e igual ao acumulado dos lotes.
- **Fechamento × lotes:** recebido, repassado e taxas do mês (se o parceiro mandar `cashCheck`) contra a soma dos lotes. Diferença é **aviso**, com o valor em trânsito, e não recusa (caixa e competência têm datas diferentes).
- **Fechamento × títulos:** receita do fechamento contra títulos do mês nas mesmas categorias, para pegar conta em dobro.

## 6. Impactos por módulo

Marcação: **NOVO** = não existe hoje · **MUDA** = comportamento existente muda. "Hoje" foi conferido no código em 01/12/2026.

| Módulo | Ajuste | Hoje | O que muda | Story |
|---|---|---|---|---|
| **Identity** | **MUDA** Vários aplicativos | `ConnectedAppOptions` lê só `Integrations:Conecta`; `ConnectedAppScopes.Conecta` é a única lista; `ConnectedAppEndpoints.ModuleCode = "conecta"` vale para toda rota de aplicativo | Aplicativo vem de um registro; escopos, módulo e avisos por aplicativo; o Conecta segue igual | INT-06a |
| **Identity** | **MUDA** Tela Integrações | Uma página, do Conecta | Lista de aplicativos liberados e uma página por aplicativo | INT-06b |
| **Platform** | **NOVO** Cadastro de aplicativo parceiro | Só o registro de ambiente do Conecta (`catalog.conecta_registrations`) | `catalog.partner_apps`, segredo por aplicativo e ambiente, ciclo de homologação, liberação por tenant | INT-11 |
| **Platform** | **NOVO** Sandbox | Não existe tenant de teste | Tenant marcado como teste, dados de exemplo, simuladores | INT-12 |
| **Platform** | **NOVO** Homologação | Não existe | Checklist conferido pelo sistema e promoção a produção | INT-17 |
| **BuildingBlocks** | **MUDA** Catálogo de módulos | Módulo `conecta` | Módulo `partner_apps` e ação `projects.register_external` | INT-06a, INT-07b |
| **Parties** | **NOVO** Cliente por `externalId` | `POST /integration/customers` cria por id do ERP, sem `externalId` | `PUT /integration/parties/{externalId}`, pagador PJ ou PF, liga pelo documento | INT-07a |
| **Commercial** | **NOVO** Contrato externo | Contrato só nasce da aprovação de orçamento (`quotes.approve`) | Contrato e projeto de serviço criados por aplicativo, sem orçamento | INT-07b |
| **Commercial** | **MUDA** Assinatura | Quantidade sempre 1 (ADR 0056 §2) | Vários itens com quantidade e preço unitário; uso do mês informado por item; mês calendário | REC-01g |
| **Finance** | **NOVO** Mapa de contas do aplicativo | Não existe | Tipo e categoria → conta e centro de custo; chave de conta → conta financeira | INT-13 |
| **Finance** | **NOVO** Título pela API | A API só lê cobranças (`/integration/charges`); `Receivable` não tem `externalId` | Criar, alterar, cancelar e nascer liquidado; origem e aplicativo no título | INT-08a, INT-08b |
| **Finance** | **NOVO** Avisos de título | Catálogo tem `billing_slip.*` e `invoice.*`; "vencido" é calculado, não avisado; não há releitura de avisos | Quatro avisos `receivable.*` e `GET /integration/events` | INT-10 |
| **Finance** | **NOVO** Conta de gateway | `BankAccountKind` tem `Bank` e `Cash` | Tipo "Conta de pagamento (gateway)" com saldo e transferência | BNK-04 |
| **Finance** | **NOVO** Lote de liquidação | Lançamento bancário sem OP é manual (`bank_entries`, FIN-04) | Lote com linhas tipadas que viram lançamentos resumidos | INT-14a |
| **Finance** | **MUDA** Conciliação | Um par por linha do extrato (BNK-03b) | Várias linhas do extrato ↔ um lançamento resumido | INT-14b |
| **Finance** | **NOVO** Fechamento de competência | Não existe | Entrada, conferência, aceite, trava e ajuste | INT-09a, INT-09b |
| **Finance** | **MUDA** DRE e caixa | Títulos têm centro de custo; DRE e fluxo de caixa não filtram por ele | Filtro e quebra por centro de custo; fonte nova (fechamento) | FIN-11, INT-09b |
| **Fiscal** | **MUDA** NFS-e | NFS-e só nasce de OS de instalação (FIS-06) | NFS-e mensal consolidada por cliente. **Bloqueada** | FIS-07 |
| **Web** | **NOVO** Telas | — | Página do aplicativo, mapa de contas, lotes, fechamentos, saúde; ajuda de cada uma | várias |
| **Docs públicas** | **NOVO** | `integration-v1` é interno | OpenAPI `partner-finance-v1`, guia do integrador, *changelog* (feito em 07/12/2026: `/developers` no host da plataforma; arquivos em `docs/integracoes/api-financeira`) | INT-16 |

**O que o Conecta percebe:** nada. Mesmo contrato, mesmo token, mesma tela. É critério de aceite da INT-06a.

**O que os outros tenants percebem:** nada. O módulo `partner_apps` fica fora de todos os perfis e as migrations são aditivas.

## 7. Segurança e LGPD

- **Consentimento:** só o Proprietário, com 2FA de novo. A tela diz em português o que o aplicativo poderá fazer.
- **Delegação (ADR 0008):** o aplicativo recebe a interseção entre o que pediu, o que o cadastro dele permite e o que quem autorizou tem. Perda de permissão vale na chamada seguinte.
- **Ações nunca concedidas:** `*.approve`, `finance.pay`, as reservadas e as que pedem 2FA. O cadastro de aplicativo recusa a lista.
- **Segredos:** `client_secret` e segredo de avisos por aplicativo e por ambiente; só hash no banco; nunca em log; troca com sobreposição.
- **Isolamento:** `externalId`, idempotência e trava de competência são por aplicativo + tenant. Um aplicativo nunca lê nem altera recurso de outro: a resposta é 404 igual.
- **Dado pessoal:**
  - cliente é só o **pagador**, PJ ou PF. PF entra com o mínimo para cobrar e emitir nota (nome, CPF, contato, endereço); base legal: execução de contrato e obrigação fiscal;
  - **prestador terceiro é proibido** (promotor, entregador, qualquer pessoa paga pela operação): nenhuma rota tem campo para ele, e mandá-lo como cliente viola o termo de parceiro e suspende o aplicativo;
  - CPF de cliente sai mascarado nas leituras da API e nunca vai em aviso;
  - o cliente PF entra nos direitos do titular e na retenção que o ERP já tem (ADR 0018 e 0037);
  - texto livre curto e com detector de CPF, telefone, e-mail e chave Pix;
  - avisos sem nome, documento ou contato (regra atual do catálogo de avisos).
- **Base legal e papéis:** o tenant é o controlador dos dados dos clientes dele; o BemAqui é operador; o parceiro é operador do mesmo controlador. O termo de parceiro (fora do código) registra isso.
- **Auditoria:** toda escrita grava origem "Integração {aplicativo} (autorizada por Fulano)". Aceite, recusa, mapa de contas, liberação, troca de segredo e promoção a produção são auditados com antes e depois.
- **Abuso e falha:** limite de uso por conexão; corpo limitado; janela de data; alerta aos Proprietários em reuso de *refresh token* (já existe).
- **Sandbox isolado:** credencial de teste não conecta em tenant real, e o contrário também não.
- **Rotas públicas novas:** só o OpenAPI e o guia, sem dado de tenant (adendo à ADR 0009).
- **Revisão de segurança** antes de codar a INT-06a, a INT-11 e a INT-12 (regra do repositório: revisar com os agentes antes de executar).

## 8. Homologação do parceiro

1. **Cadastro** pela plataforma (INT-11): aplicativo em Rascunho, escopos permitidos e contato técnico.
2. **Em teste:** credencial de teste e tenant de sandbox (INT-12). O parceiro desenvolve contra a OpenAPI pública (INT-16).
3. **Em homologação:** o parceiro executa o checklist. O ERP confere sozinho o que dá para conferir pelos registros do sandbox (INT-17).
4. **Homologado:** credencial de produção emitida; a plataforma libera o aplicativo para os tenants do parceiro.
5. **Operação:** tela de saúde da integração em cada tenant (INT-15).

**Checklist de homologação (v1):**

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
| 11 | Tem fila de envio: a operação dele não para com o ERP fora | Declaração do parceiro + teste guiado |
| 12 | Termo de parceiro e contato de segurança | Plataforma |

## 9. Benchmark (piso de mercado)

Tabela escrita em 01/12/2026 com o que se conhecia das plataformas; **conferida nas documentações públicas em 07/12/2026 (INT-16)**, resultado logo abaixo da tabela.

| Referência | O que oferece | Como o plano responde |
|---|---|---|
| **Omie** | API aberta com chave e segredo por aplicativo, programa de parceiros, webhooks, contas a receber e a pagar, lançamentos de conta corrente | OAuth com consentimento e escopos (mais seguro que chave fixa); títulos, liquidação e fechamento; programa de parceiro homologado |
| **Conta Azul** | OAuth 2.0 *authorization code*, portal do desenvolvedor, aplicativo aprovado antes de produção, vendas e financeiro | Mesmo fluxo, com PKCE e 2FA; aprovação por checklist; portal fica para a fase seguinte |
| **NetSuite** | REST com OAuth 2.0, `externalId` para *upsert*, lançamentos por período e **trava de período contábil**, sandbox | `externalId` em tudo, fechamento com trava, sandbox; sem lançamento contábil livre (ERP gerencial) |
| **QuickBooks Online** | OAuth 2.0, empresa de sandbox, webhooks assinados com HMAC, avaliação do aplicativo antes das chaves de produção, versões menores da API | Sandbox, avisos HMAC, homologação antes de produção, `v1` aditiva |
| **Stripe** (conceito de liquidação) | `Idempotency-Key`, modo de teste, webhooks com assinatura e *timestamp*, **relatório de conciliação por repasse** (um crédito no banco ↔ várias transações) | Mesmo cabeçalho de idempotência, assinatura com *timestamp*, lote de liquidação com conciliação N ↔ 1 e tipo `transferencia` para o saque |
| **Asaas** (conceito de liquidação) | Sandbox, webhooks, extrato da conta, split e transferências | Conta de gateway com saldo e transferência; taxa de gateway como linha própria |

**Piso que o plano cumpre:** autorização por consentimento com escopos; idempotência; `externalId` com *upsert*; sandbox; webhooks assinados com nova tentativa; documentação OpenAPI pública e versionada; homologação antes de produção; conciliação de liquidação resumida; fechamento de período com trava.

**Onde ficamos acima:** 2FA no consentimento, delegação que nunca passa do que a pessoa tem, mapa de contas em tela (o parceiro não conhece o plano de contas), conferência automática entre lote, fechamento e títulos, e bloqueio de dado pessoal na entrada.

**Conferência de 07/12/2026 (INT-16).** Lida a documentação pública de cada fornecedor; onde a página não abriu ou veio incompleta, o item fica **pendente de conferência**, sem suposição.

| Referência | Confirmado | Pendente de conferência | Novidade em relação à tabela |
|---|---|---|---|
| **Omie** | Webhooks; contas a pagar e a receber (developer.omie.com.br) | Nome `app_key`/`app_secret`, programa de parceiros e lançamentos de conta corrente | A API aceita SOAP ou JSON |
| **Conta Azul** | OAuth 2.0 *authorization code*; vendas e financeiro (pagar, receber, baixas, conciliações, cobranças) | Aprovação do aplicativo antes da produção | Código de 3 min, acesso de 1 h, *refresh* rotativo; **changelog público da API** |
| **NetSuite** | REST com OAuth 2.0; *upsert* por `externalId` (PUT com `eid:` na URL); fechamento de período trava lançamentos | Sandbox; fechar período pela REST (a página indica só SOAP) | — |
| **QuickBooks Online** | Webhooks com HMAC-SHA256 no cabeçalho `intuit-signature` | OAuth, sandbox e avaliação antes das chaves de produção (página incompleta); `minorversion` | Formato CloudEvents citado nos avisos |
| **Stripe** | `Idempotency-Key` (resposta guardada por pelo menos 24 h; parâmetros diferentes dão erro); modo de teste; webhooks assinados com segredo por endpoint e nova tentativa; relatório de conciliação por repasse (resumo e detalhe, também pela API) | Formato literal `t=,v1=` (não aparecia na página lida) | Aviso quando o relatório fica pronto |
| **Asaas** | Sandbox com conta e chave próprias; webhooks com entrega "pelo menos uma vez" e o `id` como idempotência; extrato (`/v3/financialTransactions`); split | Transferências (o extrato as cita) | Webhook autenticado por token fixo, não por HMAC; fila interrompida após 15 falhas, 14 dias de retenção; **changelog público** |

**O que a conferência mudou no plano:** o changelog público, que Conta Azul e Asaas têm, entrou na INT-16 (`/developers/changelog`, com regra de teste para toda mudança da superfície ganhar uma linha datada). O piso continua cumprido. Fica como ideia para depois, sem story: avisar o parceiro quando a conciliação de um lote termina (a Stripe avisa quando o relatório fica pronto). Nas páginas consultadas, nenhum dos fornecedores mostrava OpenAPI público versionado; o nosso já é.

**Onde ficamos abaixo, de propósito, nesta versão:** portal self-service do desenvolvedor, leitura ampla do financeiro (contas a pagar, extrato), SDKs e *marketplace* de aplicativos. Estão na seção 11.

## 10. Riscos

| Risco | Impacto | Mitigação |
|---|---|---|
| **Mexer na autenticação em produção** (INT-06a) | Alto | Story só de motor, sem tela; regressão completa do Conecta; contrato `integration-v1` sem diferença no teste de contrato; deploy SaaS antes da Konebras |
| **Conta em dobro** (o mesmo valor por título e por fechamento, ou por baixa e por lote) | Alto | Regra "um caminho só" (5.1); aviso no mapa; conferências 5.3; 409 `receivable_already_settled` |
| **Premissa fiscal errada** (receita cheia em vez de intermediação; nota por operação) | Médio | Mapa de contas é configuração; FIS-07 bloqueada; contas marcadas "A confirmar com a contadora" (ADR 0042) |
| **Parceiro manda dado pessoal** em texto livre | Médio | Detector e recusa; item 10 do checklist; campos sem espaço para isso |
| **Fechamento não bate** e o mês não fecha | Médio | Recusa com motivo por contrato; conferências antes do aceite; ajuste na competência seguinte |
| **Conciliação N ↔ 1 confusa** para o usuário | Médio | Sugestão automática pela data, sentido e soma; revisão de UX antes de codar a INT-14b |
| **Contrato sem orçamento** quebra relatório comercial | Médio | Origem "Contrato externo" e filtro; teste de regressão dos relatórios que partem do orçamento |
| **Mesma conta do banco usada por dois sistemas** (o parceiro paga por ela; o ERP lê o extrato e cobra) | Médio | Credenciais separadas no banco; a do ERP sem escopo de pagamento (ADR 0032 §4); roteiro de virada confere |
| **Escopo grande para um executor** | Médio | Stories P e M; marcos que já entregam valor (cobrança B2B primeiro); nada depende da FIS-07 |
| **Sandbox diverge da produção** | Baixo | Mesmo código, só banco e emissor simulados; E2E roda no sandbox |
| **Segundo integrador exige mudança de contrato** | Baixo | Tipos de linha e categorias são aditivos; `v1` só cresce |

## 11. Fora do escopo

**Nunca, por princípio:**
- Pagamento de terceiros, checkout ou Pix de cobrança da operação do parceiro pelo ERP.
- Dado por operação ou por pessoa física terceira no ERP.
- Lançamento contábil livre (partidas dobradas) pela API.
- `finance.approve` e `finance.pay` para aplicativo.

**Fase futura (só listado):**
- **Portal self-service do integrador:** autocadastro, chaves, registros de chamadas e reenvio de avisos pelo próprio parceiro (parte da API-01).
- Cadastro de aplicativo pelo Proprietário do tenant (aplicativo privado de um cliente).
- Leitura ampla do financeiro (contas a pagar, extrato, DRE) pela API.
- Contas a pagar pela API (o ERP pagar por ordem do parceiro continua fora).
- Servidor MCP (API-02).
- SDKs e coleção de exemplos por linguagem.
- Limites e preço por plano; página pública de situação da API.
- Cartão e Pix recorrente na assinatura.
- Vários aplicativos do mesmo parceiro por tenant com trava de competência compartilhada.

## 12. Fases, marcos e ordem

Cada marco pode ir para produção sozinho e já entrega valor.

| Marco | Stories, em ordem | Entrega |
|---|---|---|
| **M1 — Base de parceiros** | INT-06a-1 → INT-06a-2 → INT-06b → INT-11 → INT-12 | Um segundo aplicativo conecta, com credencial de teste e sandbox. O parceiro já pode desenvolver |
| **M2 — Cadastro e cobrança** | INT-13 → INT-07a → INT-07b → INT-08a → INT-10 → INT-08b | Cliente, contrato e título a receber pela API; boleto com Pix e régua pelo ERP; avisos de pago e vencido |
| **M3 — Caixa** | BNK-04 → INT-14a → INT-14b | Lote diário conciliado com o extrato do banco e da conta de gateway |
| **M4 — Competência** | INT-09a → INT-09b → REC-01g → FIN-11 | Fechamento mensal com trava, resultado por contrato, assinatura por quantidade, DRE por centro de custo |
| **M5 — Abertura** | INT-15 → INT-16 → INT-17 → INT-99 | Saúde da integração, documentação pública, homologação e E2E da feature |
| **Primeiro integrador** | SQD-00a (em paralelo desde o M2) → SQD-00b (depois do M5) | Tenant configurado e virada com 1 mês em paralelo |
| **Bloqueada** | FIS-07 | NFS-e mensal consolidada, quando a contadora responder |

- **Soma:** 8 P, 15 M e 1 G bloqueada. Pela escala do repositório (P = 1 sessão, M = 2 a 3), são cerca de 38 a 53 sessões de trabalho, sem a FIS-07.
- **Dependência externa:** o lado do parceiro é desenvolvido em paralelo, contra o sandbox do M1.
- **Antes de codar:** ADR 0058 aceita; revisão de arquitetura, segurança e UX das stories do M1.

## 13. Primeiro integrador: Squad Services

Esta seção é **dado e configuração**. Nada dela vira código.

### 13.1 O que o Squad faz e o que vai para o ERP

O Squad Services é uma plataforma de trade marketing: contratantes abrem demandas e promotores as executam em pontos de venda. Ele continua dono da operação e do dinheiro da operação: checkout, carteira pré-paga e **pagamento do promotor por Pix do Inter, feito pelo próprio Squad** (decisão de 01/12/2026).

Vai para o ERP, num tenant único da empresa Squad: DRE, caixa, conciliação, cobrança da fatura B2B, licença SaaS por usuário, NFS-e, despesas e resultado por contrato.

### 13.2 Mapeamento Squad → API

| No Squad | Rota | `externalId` sugerido | Quando |
|---|---|---|---|
| Contratante faturável (indústria, agência) | `PUT /parties` | `contratante:<id>` | Ao ficar faturável |
| Contratante pagador | `PUT /contracts` | `contrato:<id do pagador>` | Ao ativar. **Projeto = contrato do cliente.** O acordo comercial vigente vai em `agreement` e muda sem criar contrato |
| Cliente pessoa física que paga | `PUT /parties` | `contratante:<id>` | Só pagador. **Promotor nunca** |
| Licença SaaS do contratante | bloco `subscriptions` do contrato, um item por tipo de usuário (administrativo, operacional) | `licenca:<id>` | Com o contrato |
| Fatura B2B e de agência fechada, com `composition` (taxa da plataforma = `receita_propria`; serviço do promotor = `repasse_terceiros`) | `PUT /receivables`, `collection: erp` | `fatura:<id>` | No fechamento da fatura |
| Fatura cancelada | `POST /receivables/…/cancel` | o mesmo | No cancelamento |
| Recarga da carteira pré-paga | `POST /settlement-batches`, conta `gateway`, linha `adiantamento_cliente` | `liq:gateway:<data>` | Todo dia |
| Checkout por demanda (Pix e cartão) | linha `recebimento`, na data em que o dinheiro fica disponível | no mesmo lote | Todo dia |
| Taxas do gateway | linha `taxa_gateway` | no mesmo lote | Todo dia |
| Saque do gateway para o Inter | linha `transferencia` | no mesmo lote | Todo dia |
| **Total de repasses pagos a promotores** (Pix do Inter) | `POST /settlement-batches`, conta `bank_main`, linha `repasse_terceiros` com `count`, por contrato | `liq:inter:<data>` | Todo dia |
| Bônus de campanha a promotores | linha `repasse_terceiros` **sem contrato** | no mesmo lote | Todo dia |
| Fechamento mensal por contrato, com o saldo das carteiras | `POST /period-closings` | `fechamento:<competência>:<n>` | Depois de fechar o mês calendário |
| Usuários ativos do SaaS, por tipo | `POST /subscriptions/…/usage` com `items[]` | — | Antes do dia de gerar o título |
| Demanda, atendimento, promotor, carteira | **não vai** | — | — |

Exemplo do repasse: num dia o Squad paga 38 promotores por Pix. O extrato do Inter mostra 38 débitos. O lote traz **uma** linha `repasse_terceiros` de R$ X com `count: 38`. A conciliação liga os 38 débitos a esse lançamento. O ERP nunca sabe quem são os 38.

Avisos que o Squad usa: `receivable.issued` (mostra o boleto na área financeira do cliente), `receivable.settled` (libera o acesso), `receivable.overdue` (avisa e, no prazo dele, suspende), `invoice.authorized`, `period_closing.accepted` e `period_closing.rejected`.

### 13.3 Configuração do tenant (SQD-00a)

- **Tenant:** empresa Squad, perfil **Prestação de serviços** (`services`), no ambiente SaaS.
- **Módulos por exceção:** `partner_apps`. Assinaturas, Financeiro, Fiscal e Projetos já vêm do perfil.
- **Usuários e grupos:** Proprietário (sócios), Financeiro (lança, concilia, cobra; sem `finance.approve`), Diretoria (leitura de painel, DRE e resultado).
- **Centros de custo:** `Marketplace`, `SaaS`, `Agências` e `Administrativo`.
- **Plano de contas:** o seed do perfil, mais as contas abaixo. As de receita e dedução nascem "A confirmar com a contadora".

| Conta | Grupo da DRE | Uso |
|---|---|---|
| Receita de intermediação | Receita bruta | `receita` / `marketplace` |
| Receita de licenças SaaS | Receita bruta | Assinatura (título) |
| Receita de repasse de agências | Receita bruta | `receita` / `agencias` |
| Impostos sobre a receita | Deduções | `deducao_imposto` |
| Custo de repasse a promotores | Custos | `custo_repasse` (se a contadora definir receita pelo valor cheio) |
| Taxas de gateway | Despesas operacionais | `taxa` |
| Adiantamentos de clientes (carteira pré-paga) | Fora da DRE | `adiantamento_cliente`; baixado pelo consumo do fechamento |
| Recebimentos de operação em trânsito | Fora da DRE | `recebimento` |
| Valores de terceiros a repassar | Fora da DRE | parte `repasse_terceiros` do título |
| Repasses a terceiros em trânsito | Fora da DRE | `repasse_terceiros` |
| Taxas de gateway em trânsito | Fora da DRE | `taxa_gateway` |
| Ajustes de integração | Outros resultados | `ajuste` |

- **Contas financeiras:**
  - **Inter** (conta corrente): integração de cobrança e extrato do ERP, **sem pagamento**. Chave `bank_main`. É a mesma conta de onde o Squad paga os promotores, com a credencial dele.
  - **Gateway** (conta de pagamento, BNK-04): chave `gateway`. Extrato por arquivo ou só pelo lote.
- **Mapa de contas do aplicativo (INT-13):** a tabela acima, por tipo e categoria, com o centro de custo de cada categoria. Centro de custo padrão do aplicativo: `Marketplace` (recebe o repasse sem contrato).
- **Assinatura:** por mês calendário. O Squad hoje cobra por aniversário do cliente; ele se adapta (primeiro mês proporcional do lado dele).
- **Fiscal:** emissor configurado para NFS-e do município da Squad; série e serviço "A confirmar com a contadora". Emissão consolidada só com a FIS-07.
- **Saldos de abertura (FIN-00):** saldo do Inter e do gateway na data de corte; títulos a receber em aberto (faturas B2B não pagas); contas a pagar em aberto da empresa; saldo de adiantamentos de clientes (carteira pré-paga) como passivo. Histórico anterior ao corte **não** entra.
- **Parâmetros:** aceite do fechamento por pessoa (padrão); régua de cobrança da Squad; antecedência do título da assinatura.

### 13.4 Roteiro de virada, com 1 mês em paralelo ao Nibo (SQD-00b)

| Quando | O que acontece | Critério para seguir |
|---|---|---|
| **D−30** | Tenant configurado (SQD-00a). Squad conectado ao **sandbox**; checklist de homologação em andamento | Checklist aprovado |
| **D−15** | Conexão de produção. Cliente e contrato enviados. Conferência do cadastro com o Nibo | 100% dos clientes faturáveis e contratos ativos no ERP |
| **D0 (dia 1 do mês)** | Saldos de abertura na data de corte. **Começa o mês em paralelo**: Nibo continua cobrando e conciliando; o ERP recebe lotes e títulos em modo de conferência (`collection: none`) | Saldos do Inter e do gateway batem com o extrato |
| **D0 a D+30** | Toda semana: comparar caixa (ERP × Nibo × extrato) e contas a receber (ERP × Nibo). Diferença vira item do roteiro, com dono e data | Diferença de caixa igual a zero em duas semanas seguidas |
| **D+30 a D+35** | Primeiro fechamento de competência pelo ERP. Comparar DRE do ERP com o resultado do Nibo e o relatório do Squad | Fechamento aceito; diferença explicada por escrito |
| **D+35** | **Decisão de virada** pelo PO e pelo sócio do Squad | Os três critérios acima |
| **Mês 2** | Cobrança B2B passa para o ERP (`collection: erp`): boleto com Pix do Inter e régua. Nibo para de emitir cobrança nova e fica só para consulta | Primeiro ciclo de faturas emitido e pago pelo ERP |
| **Fim do mês 2** | Nibo desligado. Exportação final do Nibo arquivada | Segundo fechamento aceito |

- **Nunca cobrar em dobro:** durante o paralelo, o título do ERP não emite boleto. Na virada, cada fatura é cobrada por um sistema só, pela data de fechamento da fatura.
- **Volta atrás:** até a decisão de virada, basta desconectar o aplicativo; o Squad e o Nibo seguem como estavam. Depois da virada, a volta é só para faturas novas.
- **NFS-e:** segue pelo processo atual da Squad até a FIS-07.

## 14. Decisões e pendências

**Decisões do PO**
1. (30/11/2026) Integração leve: o dinheiro da operação fica no sistema do parceiro; a administração vai para o ERP, por resumo, em mão única.
2. (30/11/2026) Projeto = contrato do cliente; a margem aparece no resultado do contrato.
3. (01/12/2026) Do lado do ERP é **produto genérico**, para vários integradores. Nada do primeiro integrador no código.
4. (01/12/2026) Nível de abertura: **parceiro homologado**. Portal self-service depois.
5. (01/12/2026) O pagamento de promotor continua no Pix do Inter feito pelo Squad. O ERP recebe só o total diário de repasses, para conciliar.

**Pendências com a contadora** (registradas em `06-pendencias-riscos.md`)
- **P-31:** a receita de um integrador marketplace é só a intermediação, ou o valor cheio com o repasse como custo?
- **P-32:** a NFS-e da operação pré-paga sai mensal e consolidada por cliente?

**Decisões do mantenedor nesta proposta (o PO pode rever)**
- Módulo `partner_apps` e ação `projects.register_external`.
- Aceite do fechamento por pessoa como padrão.
- Fechamentos em ordem de competência.
- Um lote por conta e data.
- Sobreposição de 24 h na troca do segredo do aplicativo.

## 15. Mudanças no contrato v1

O contrato combinado em 01/12/2026 foi mantido na estrutura. Abaixo, o que mudou. **Tudo precisa estar igual no plano do lado do parceiro.**

### 15.1 Ajustes decididos em 01/12/2026, vindos da análise do código do Squad Services

| # | Mudança | Onde está neste plano |
|---|---|---|
| D1 | Recarga pré-paga é adiantamento de cliente. O lote ganha o tipo **`adiantamento_cliente`**, separado de `recebimento`. O fechamento leva o **saldo de adiantamentos** nos totais de conferência, e o consumo do mês baixa o adiantamento contra a receita | §4.3 (lote e fechamento), §5.3, INT-14a, INT-09a, INT-09b |
| D2 | O título aceita **composição por natureza**: `receita_propria` e `repasse_terceiros`. A NFS-e consolidada sai só sobre a `receita_propria` (**premissa fiscal**, P-31 e P-32) | §4.3 (título), INT-08a, FIS-07 |
| D3 | O uso da assinatura aceita **vários itens** (`itemCode` + `quantity`), com preços diferentes | §4.3 (uso), REC-01g |
| D4 | A assinatura é por **mês calendário**. Sem aniversário por cliente nesta versão; o integrador se adapta | §4.2, §4.3, REC-01g |
| D5 | `repasse_terceiros` do lote aceita **contrato vazio** e cai no centro de custo padrão do mapa do aplicativo | §4.3 (lote), INT-13, INT-14a |
| D6 | Leituras novas: **`GET /receivables/{externalId}`** (situação, boleto e Pix, nota) e **`GET /events?since=<cursor>`** para reler avisos. Aviso perdido não pode deixar cliente bloqueado | §4.3, §8 (item 8b), INT-08a, INT-10 |
| D7 | `ajuste` aceita **valor negativo**. O lote pode ser **reenviado com o mesmo `externalId`** e substitui o anterior até a competência ser travada; depois é recusado | §4.2, §4.3, INT-14a, INT-09b |
| D8 | `recebimento` usa a **data de disponibilidade** do dinheiro na conta (cartão parcelado), não a de confirmação | §4.3 (lote), INT-14a |
| D9 | `parties` aceita **PJ e PF** (cliente pessoa física pagador). Prestador terceiro continua proibido; regra de LGPD registrada | §4.3 (cliente), §7, INT-07a |
| D10 | O `externalId` do contrato é **estável pelo pagador**. O acordo comercial vigente é atributo (`agreement`) e muda sem criar contrato novo | §4.3 (contrato), INT-07b |

### 15.2 Refinamentos feitos ao escrever este plano (o PO pode rever)

| # | Mudança | Motivo |
|---|---|---|
| R1 | Aviso **`receivable.cancelled`** (dois "l"), no lugar de `receivable.canceled` | O catálogo de avisos em produção usa `billing_slip.cancelled`, `invoice.cancelled` e `sales_order.cancelled` |
| R2 | Rotas `GET` também para cliente, contrato, lote, fechamento e assinatura, por `externalId` | Todo aviso aponta um `resource` consultável (regra da INT-04), e o parceiro precisa conferir a situação |
| R3 | Campo opcional **`category`** em contrato e em linha de título, lote e fechamento | É a chave do mapa de contas. Sem ela, um tipo de linha só poderia ir para uma conta |
| R4 | Conta identificada por **`accountKey`**, ligada à conta do ERP em tela | O parceiro não conhece ids nem dados bancários do tenant |
| R5 | Tipo de linha **`transferencia`** no lote, com `counterAccountKey` | Saque da conta de gateway para o banco. Sem ele, o saldo do gateway não fecha |
| R6 | **`receivableExternalIds`** na linha `recebimento` | Deixa claro se o recebimento do lote é a baixa de títulos ou um valor resumido. Evita caixa em dobro |
| R7 | Fechamento: validação na hora (422 `closing_rejected` com motivo por contrato) e **aceite por uma pessoa** (padrão), com os avisos `period_closing.accepted` e `.rejected` | Regra do produto: efeito financeiro exige confirmação. O tenant pode ligar o aceite automático |
| R8 | Um `externalId` por **tentativa** de fechamento; um aceito por competência; competências em ordem | Reenvio depois de recusa sem conflito de idempotência |
| R9 | Bloco opcional **`subscriptions`** no `PUT /contracts`, com `items[]` | O contrato não tinha como criar a assinatura a que o `usage` se refere |
| R10 | `cashCheck` opcional no fechamento | Conferência entre competência e caixa, como aviso |
| R11 | Rotas `/integration/sandbox/*` (simular pagamento, vencimento, extrato e nota), só em tenant de teste | Homologação sem banco nem prefeitura reais |
| R12 | Na substituição do lote (D7), linha conciliada que não mudou continua conciliada; a que mudou volta a pendente | D7 não dizia o que acontece com a conciliação já feita |
| R13 | `GET /events` guarda 90 dias e só traz tipos que a concessão permite | D6 não fixava prazo nem escopo |

**Retirado em relação à primeira versão deste plano:** a rota de cancelar lote (D7 a substitui) e o erro `party_must_be_company` (D9).
