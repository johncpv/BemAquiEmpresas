# REC-01g — Assinatura com vários itens e quantidade variável, por mês calendário, com uso informado por aplicativo

| Campo | Valor |
|---|---|
| ID | REC-01g |
| Título | A assinatura passa a ter um ou mais itens (quantidade × preço unitário); o aplicativo parceiro informa a quantidade do mês por `POST /api/v1/integration/subscriptions/{externalId}/usage`; a cobrança da REC-01b usa a quantidade informada (sem uso, a última), com uma linha por item no título; variação acima do limite vai para a pauta "Confirmar quantidade da assinatura" |
| Tamanho | M |
| Status | Done (07/12/2026; aguarda revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §7, §8, §13 e §19 · [ADR 0056](../adr/0056-assinatura-no-orcamento-e-contrato.md) §2 (revisada) · [plano](../integracoes/api-financeira/00-plano.md) §4.3 (uso da assinatura) · [REC-01b](REC-01b-cobranca-mensal-automatica.md) · [REC-01f](REC-01f-painel-receita-recorrente.md) · [INT-07b](INT-07b-contrato-externo.md) |
| Dependências | REC-01b (Done), INT-07b (Done), ADR 0058 |
| Bloqueia | — |
| Repositórios | ERP |
| Ordem | 16 |

## User story
Como **financeiro**, quero **cobrar a assinatura por quantidade (usuários, unidades), informada todo mês pelo sistema que mede o uso**, para **a fatura sair certa sem digitação**.

## Critérios de aceite (do backlog, detalhados)
1. **Dado** uma assinatura, **quando** edito, **então** há um ou mais itens, cada um com quantidade e preço unitário; a mensalidade é a soma; assinatura antiga fica com um item, quantidade 1 e o mesmo valor (regressão).
   - Tabela nova `commercial.subscription_items` (`subscription_id`, `item_id`, `description`, `unit_price` `decimal(18,2)`, `quantity` `decimal(18,4)`, `position`). A migration cria **um item** para cada assinatura existente: a do orçamento e a migrada com quantidade 1 e preço = `monthly_amount`; a do aplicativo (INT-07b) com o preço e a quantidade que ela já guardava.
   - No **orçamento**, a linha do plano deixa de travar a quantidade em 1: quantidade × preço unitário = mensalidade (a quantidade 1 continua o padrão). "Salvar condições" com quantidade diferente de 1 recalcula o preço unitário (mensalidade ÷ quantidade) e a mensalidade (quantidade × preço, 2 casas). Na aprovação, a assinatura do contrato nasce com um item na quantidade e no preço da linha.
   - **A cobrança da assinatura do orçamento e da migrada não muda** (mesmo valor, mesmo título, mesma descrição, sem linhas): o reajuste (REC-01d) e a troca de plano (REC-01e) continuam valendo sobre a mensalidade. Mudar a quantidade dessas assinaturas é troca de plano (aditivo), como hoje.
   - Na **assinatura do aplicativo**, a pessoa com `subscriptions.edit` informa a quantidade de um mês **à mão** ("Informar quantidade"), com a mesma regra do uso do aplicativo (inclusive o limite de variação).
2. **Dado** `POST /integration/subscriptions/{externalId}/usage` com `competence` (`AAAA-MM`) e `items[]` (`itemCode` + `quantity`), **então** a quantidade de cada item na competência é gravada; reenvio antes do título substitui; `itemCode` fora da assinatura: 422.
   - `quantity` inteira de 0 a 1.000.000; `items` de 1 a 20, sem `itemCode` repetido (422). Item da assinatura que não veio no envio fica com a última quantidade.
   - `Idempotency-Key` obrigatório; escopo `subscriptions.edit`; aplicativo vem do token. Só vale assinatura de contrato **deste** aplicativo: a de outro aplicativo, a inexistente e o `externalId` de formato inválido respondem o **mesmo 404**.
   - O código da assinatura é único por contrato (INT-07b). Se o aplicativo usou o mesmo código em mais de um contrato, o envio precisa de `contractExternalId` (422 nesse campo); com ele, a busca fica só naquele contrato.
   - Competência: do mês do início da assinatura (e do piso de cobrança) até 3 meses à frente do mês corrente; fora disso, 422 em `competence`.
   - Assinatura encerrada ou cancelada: 409 `subscription_not_active`.
   - Resposta 200: a competência com a situação (`reported`, `pending_confirmation`, `confirmed`), os itens com quantidade e preço unitário e o valor do mês.
   - `GET /integration/subscriptions/{externalId}` (`subscriptions.view`): a assinatura (itens e quantidades contratadas) e o uso das últimas 12 competências, com `billed` em cada uma.
2b. **Dado** a competência, **então** é sempre o **mês calendário**; a assinatura do aplicativo não tem aniversário por cliente; o título continua único por assinatura e mês (índice da REC-01b), com uma linha por item.
   - A partir desta story, o `PUT /contracts` cria **uma** assinatura por `subscriptions[]`, com um item por `items[]` (antes: uma linha de assinatura por item). A migration junta as assinaturas antigas do mesmo código no mesmo contrato numa só (a mais antiga recebe os itens e a soma; as outras ficam `Ended`, marcadas com `merged_into_id`, sem apagar nada e fora da cobrança, do painel e da API).
   - Linhas do título em `finance.subscription_invoice_lines` (item, descrição, quantidade, preço unitário, valor); a soma é o valor do título.
3. **Dado** o título da competência já gerado, **então** 409 `usage_period_billed` (no aplicativo e à mão).
4. **Dado** a rotina da REC-01b, **quando** gera o título, **então** usa a quantidade informada; sem uso, a última (por item: a do uso mais recente até a competência; sem nenhum, a contratada).
   - A rotina passa a cobrar também a assinatura do aplicativo (a INT-07b a deixava de fora). **Sem retroativo:** a assinatura do aplicativo já gravada começa a cobrar no mês seguinte ao da implantação (piso de cobrança); a nova com início no passado começa na primeira competência com vencimento a pelo menos 3 dias da criação.
   - Mês com valor zero (todas as quantidades zeradas) vira cortesia, sem título nem boleto.
   - **Corrida:** o uso e a geração do título tomam a mesma trava consultiva da assinatura (`SubscriptionLocks`, REC-01e). O uso confere o título dentro da trava (409 se já existe); a rotina relê o valor dentro da trava e, se mudou, não grava (a rodada seguinte gera com o valor novo).
5. **Dado** variação acima do limite configurado (padrão 30%), **então** o título **não** é gerado sozinho: entra na pauta "Confirmar quantidade da assinatura" para quem tem `subscriptions.approve`.
   - Variação = |valor do mês − valor anterior| ÷ valor anterior, sobre o valor (Σ quantidade × preço), comparando com o valor que valeria sem o envio (a última quantidade). Valor anterior zero e valor novo maior que zero também pede confirmação.
   - Parâmetro `subscriptions.usage_variation_pct` (0 a 1.000; 0 = toda mudança pede confirmação), em Configurações › Parâmetros, padrão 30.
   - A competência pendente (e as seguintes) não geram título até a confirmação. "Confirmar quantidade" exige `subscriptions.approve`, 2FA recente e `Idempotency-Key`; `subscriptions.approve` nunca é concedida a aplicativo (ADR 0058 §6). Reenvio do aplicativo depois da confirmação volta a valer a regra (pode voltar a pedir confirmação).
6. **Dado** o painel de receita recorrente (REC-01f), **então** MRR e a série refletem a quantidade, com a variação por expansão e contração (o uso vira degrau de preço na competência).
7. **Dado** o orçamento e o PDF, **então** mostram quantidade × preço unitário (bloco "Assinatura" do PDF: "3 × R$ 49,90 = R$ 149,70 por mês"; na tela, a linha do plano com quantidade e preço unitário e o total como mensalidade). A aba Assinatura do contrato mostra os itens.

- **Escopos e permissões:** `subscriptions.edit` (uso pela API e à mão), `subscriptions.view` (GET e a aba), `subscriptions.approve` (confirmar variação; nunca concedida a aplicativo). Nenhuma ação nova no `ModuleCatalog`.
- **Auditoria:** `subscription_usages` e `subscription_usage_lines` são `IAuditable` (uso informado, alterado à mão e confirmado, com o aplicativo na trilha); `subscription_items` também.
- **Ajuda:** `Ajuda/comercial-contrato-assinatura.md`, `Ajuda/comercial-orcamento-assinatura.md` e `Ajuda/configuracoes-parametros.md` atualizadas.
- **Não faz:** cobrança por faixa; aniversário por cliente; pró-rata no meio do mês; cartão.

## Decisões tomadas sem o PO (opção conservadora) — pendentes de confirmação do PO
1. **Uso só na assinatura do aplicativo.** A assinatura do orçamento e a migrada não recebem uso (nem à mão): a quantidade delas muda por troca de plano, que já tem aprovação e aditivo. Mantém a regressão exata da cobrança.
2. **Limite de variação sobre o valor total do mês**, não por item. Anterior zero conta como acima do limite.
3. **Janela da competência:** até 3 meses à frente; antes do início ou do piso de cobrança é recusada.
4. **Cobrança da assinatura do aplicativo passa a ser automática** (a INT-07b deixava de fora). O aplicativo que manda título pelo `PUT /receivables` para a mesma mensalidade cobraria em dobro: o guia do integrador avisa. Sem retroativo (piso no mês seguinte à implantação para as já gravadas).
5. **Junção das assinaturas antigas da INT-07b** (uma linha por item) numa só por código e contrato, sem apagar linhas: as demais ficam `Ended` com `merged_into_id`.
6. **Quantidade zero em todos os itens** vira cortesia (sem título de R$ 0,00).
7. **Confirmar quantidade** pede 2FA recente, como confirmar reajuste (efeito financeiro). Não há "recusar": para cobrar outra quantidade, a pessoa informa a certa à mão (e confirma, se passar do limite).
8. **Código repetido em mais de um contrato** do mesmo aplicativo: exige `contractExternalId` (campo opcional, aditivo).
9. **Linhas do título** ficam em tabela própria do Finance (`subscription_invoice_lines`); o título (`receivables`) continua com um valor e uma descrição, sem mudar o contas a receber.

## Contrato da API (`partner-finance-v1`, aditivo)
- Rotas novas: `POST /api/v1/integration/subscriptions/{externalId}/usage` (`subscriptions.edit`, `Idempotency-Key`) e `GET /api/v1/integration/subscriptions/{externalId}` (`subscriptions.view`).
- Erros novos: `usage_period_billed`, `subscription_not_active`.
- O `PUT /contracts` não muda de formato; a resposta continua com `subscriptions[].items[]` (`quantity` = a contratada).
- O `openapi-integration-v1.json`, o `partner-finance-v1.json` e a impressão do CHANGELOG são regenerados pelo workflow `openapi.yml` (`sh scripts/openapi-from-ci.sh <branch>`).

## O que muda (ERP)
- `Commercial.Domain`: `SubscriptionItem`, `SubscriptionUsage`, `SubscriptionUsageLine`, `SubscriptionUsageRules`; `ContractSubscription.MergedIntoId` e `RaiseBillingFloor`.
- `Commercial.Application`: `SubscriptionUsageService` (API, à mão, confirmar, lista), `SubscriptionUsagePricing` (degraus de uso para a cobrança e o painel), `PartnerContractService` (uma assinatura por código), leitor da cobrança, painel, pauta, orçamento e PDF.
- `Commercial.Contracts`: `BillableSubscription.BaseLines`/`HeldCompetences`/`LinesFor`/`IsHeld`, `SubscriptionChargeLine` (aditivos).
- `Finance`: `SubscriptionInvoiceLine` e a cobrança com linhas, pausa na competência pendente e cortesia no valor zero.
- Migration aditiva `SubscriptionItemsUsageRec01g`.
- Front: itens e uso na aba Assinatura do contrato, quantidade no orçamento, parâmetro do limite.

## Testes
- Unidade: `SubscriptionUsageRulesTests` (variação, competência, última quantidade, degraus, pausa).
- Integração (CI): `SubscriptionUsageTests` — regressão do título da assinatura antiga; uso por app (404 de outro app, `Idempotency-Key`, substitui antes do título, 409 depois, 422 do `itemCode`); variação acima do limite sem título e com pauta; confirmação; uma linha por item; corrida uso × geração.
- Front (Vitest): rótulos e regras do painel de uso.
