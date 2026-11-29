# REC-01d — Reajuste anual da assinatura: índice do Banco Central, proposta 30 dias antes e confirmação

| Campo | Valor |
|---|---|
| ID | REC-01d |
| Título | Índice (IPCA, IGP-M, % fixo, sem reajuste) buscado nas séries públicas do Banco Central (SGS) com valor editável; proposta 30 dias antes do aniversário; confirmação por quem tem `subscriptions.approve` com 2FA recente; aviso por e-mail ao cliente; novo valor vale a partir da 1ª competência ainda não titulada após o aviso; registrado como aditivo no histórico do contrato |
| Tamanho | M |
| Status | Done (29/11/2026) |
| Requisitos | Backlog REC-01 (reajuste) · decisões do PO de 27/11/2026 · COM-07 · REC-01b · R-COM-1 · R-SEC-5 |
| Dependências | REC-01b (valor vigente por competência), COM-07 (aditivo e PDF), FND-16 (`TenantJob`), e-mail por fila (COM-03) |
| Bloqueia | REC-01f (próximos reajustes no painel) |
| Ordem de execução | 4 de 6 da REC-01 |

## User story
Como **responsável pelos contratos**, quero **receber a proposta de reajuste pronta 30 dias antes do aniversário**, para **confirmar com um clique e o cliente ser avisado, sem planilha nem esquecimento.**

## Critérios de aceite

**Índice**
1. **Dado** o tenant com assinatura de índice IPCA ou IGP-M, **quando** o job mensal (`TenantJob` com `tenantId`) roda, **então** busca na API pública do Banco Central (SGS: IPCA série 433, IGP-M série 189, variação mensal) os meses que faltam e guarda em `commercial.index_values` (`index`, `reference_month`, `monthly_pct numeric(9,6)`, `source` Bcb/Manual, `fetched_at`). Só chamada de saída HTTPS ao domínio fixo do BCB (allowlist), com timeout, sem dado do tenant na requisição; falha ou índice ainda não divulgado **não** bloqueia nada: a proposta fica "índice a informar" e o usuário digita o percentual (valor editável, `source = Manual`, quem e quando auditados).
2. **Dado** os 12 meses anteriores ao mês da proposta, **então** o acumulado = produto de (1 + variação mensal) − 1, arredondado a 2 casas (percentual) e **limitado a não negativo** quando a cláusula for "sem deflação" (parâmetro do contrato, padrão ligado; decisão do maintainer, confirmar com o PO). Falta de algum mês: não calcula, pede o valor.

**Proposta**
3. **Dado** assinatura `Active` com aniversário (`adjustment_base_date` + 12 meses, repetindo) e índice diferente de "sem reajuste", **quando** faltam 30 dias (parâmetro `subscriptions.adjustment_lead_days`, padrão 30), **então** cria **uma** proposta `Pending` (único por `(subscription_id, anniversary)`, idempotente) com percentual, valor atual, novo valor (arredondado a 2 casas) e a data de vigência, e avisa quem tem `subscriptions.approve` (notificação e e-mail interno, sem valor no corpo, só o link).
4. **Dado** a proposta, **quando** o aprovador edita o percentual, **então** pede o motivo quando difere do índice; percentual acima de 2× o índice, ou acima de 30%, exige digitar "CONFIRMAR" e o motivo (trava de erro de digitação); negativo só com índice negativo calculado e a cláusula permitindo.
5. **Dado** "% fixo", **então** a proposta usa o percentual do contrato (REC-01a) sem consultar o BCB.

**Confirmação e aviso**
6. **[Segurança]** **Dado** a proposta `Pending`, **quando** alguém confirma, **então** exige `subscriptions.approve`, 2FA recente (`RequireRecentTwoFactor`), `Idempotency-Key` e `expectedVersion` (outra confirmação ou edição em paralelo: 409); recusar ("Dispensar este ano") exige o mesmo e um motivo; quem criou o contrato pode confirmar (sem regra de autoaprovação extra; decisão do maintainer, confirmar com o PO).
7. **Dado** a confirmação, **quando** grava, **então** na mesma transação: a proposta vai a `Confirmed`, nasce o aditivo do tipo "Reajuste" no histórico do contrato (COM-07: antes → depois, índice, percentual, quem confirmou), a assinatura recebe o novo valor com vigência e é enfileirado o aviso ao cliente (`SubscriptionAdjusted`, outbox).
8. **Dado** a vigência, **então** vale a partir da **primeira competência cujo título ainda não foi gerado** e cujo vencimento seja pelo menos `notice_days` (padrão 30) depois da data do aviso; confirmar depois do prazo empurra a vigência para a competência seguinte, e a tela diz isso antes de confirmar. Título já gerado nunca muda (REC-01b CA 6).
9. **Dado** o aviso, **então** o e-mail ao cliente (contato de cobrança) informa plano, valor anterior, novo valor, índice e percentual, mês da vigência e como contestar; sem CPF/CNPJ completo, sem anexo com dado de outro cliente; o envio é pela fila, com limite diário e histórico; falha de envio mantém a proposta confirmada e mostra "Aviso não enviado: Reenviar".
10. **Dado** proposta não confirmada até o aniversário, **então** vira `Overdue` com alerta no painel e no topo do contrato; nada muda de valor sozinho (o sistema sugere, mas não decide: efeito financeiro exige confirmação).

**Acesso e regressão**
11. **[Segurança]** Ver propostas exige `subscriptions.view`; IDOR por contrato; as rotas entram na varredura de acesso; recurso desligado: 403 `module_not_released`; sem assinatura, nada muda (Konebras).

## Permissões, eventos e tabelas
- **Permissões:** `subscriptions.view`, `subscriptions.approve`; nenhuma ação nova. **Eventos:** `SubscriptionAdjusted` (`{ subscriptionId, contractId, oldAmount, newAmount, effectiveCompetence }`, sem dado pessoal).
- **Tabelas (migration `SubscriptionAdjustmentRec01d`):** `commercial.index_values`; `commercial.subscription_adjustments` (`id`, `subscription_id`, `anniversary`, `index`, `computed_pct`, `applied_pct`, `reason`, `old_amount`, `new_amount`, `effective_competence`, `status` Pending/Confirmed/Dismissed/Overdue, `notified_at`, versão); parâmetro de cláusula "sem deflação" em `contract_subscriptions`.

## Telas e estados
- Aba "Reajustes" na assinatura e cartão no painel: "Reajuste de {plano}: IPCA 4,3% — R$ 500,00 → R$ 521,50 a partir de jan/2027. Confirmar reajuste". Estados: carregando, vazio ("Nenhum reajuste pendente"), erro do índice ("O Banco Central não respondeu: informe o percentual"). Celular: cartão com botões grandes. Próximo passo ao confirmar: "Aviso enviado ao cliente".
- **Ajuda:** `Ajuda/comercial-assinatura-reajuste.md`; `<Dica>` em índice, aniversário e vigência.

## Plano de testes
- **Unidade:** acumulado de 12 meses (composto), arredondamento, "sem deflação", vigência com prazo do aviso.
- **Integração (Testcontainers; BCB falso):** índice indisponível não trava; proposta idempotente (job duas vezes, paralelo); confirmação com 409; 2FA; IDOR; aditivo gravado; título gerado não muda; aviso sem dado pessoal; regressão.

## Tarefas
- [x] `IIndexProvider` (BCB com allowlist e fake de teste), job mensal e job diário de propostas.
- [x] `SubscriptionAdjustmentService`, aditivo "Reajuste" (COM-07), aviso ao cliente.
- [x] Front, ajuda, OpenAPI e Orval; `04-fluxos-estados`.

## Dev Notes
- Códigos das séries SGS (433 e 189) vão em constante com teste de contrato contra um JSON de exemplo; não depende de rede no CI. Job por tenant mesmo sendo dado público (cumpre a regra do `tenantId` e evita tabela global).
- **Atenção (revisão da REC-01b):** a cobrança mensal gera todas as competências desde o `StartedOn` (`SubscriptionSchedule.DueUntil`). Antes de suspender, reativar ou migrar, o `BillableSubscription` precisa de um piso de cobrança: o campo `BillFrom` ("retomada em") já existe no contrato, nulo e sem uso. A story que primeiro precisar dele o preenche no `ISubscriptionReader` e o faz valer no `DueUntil` (nenhuma competência antes do piso), para que a suspensão, a reativação e a migração não gerem meses retroativos.
- **Atenção (revisão da REC-01b):** a troca de plano não pode cobrar a mesma competência em duas assinaturas do mesmo contrato e item (a antiga e a nova). O índice `ux_subscription_invoices_billed_competence` vale dentro de uma assinatura; entre assinaturas, a regra fica com a story (por exemplo, piso da nova = competência seguinte à última cobrada da antiga, ou a competência migrada marcada como `Migrated`).

## Fora do escopo
- Reajuste em lote de várias assinaturas; índices além de IPCA e IGP-M (INPC, IPCA-E entram depois, sob demanda); reajuste automático sem confirmação.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 28/11/2026 | 0.1 | Story escrita a partir da REC-01 do backlog. | Claude |
| 28/11/2026 | 0.2 | **Revisão (arquitetura, segurança, UX, benchmark).** *Arquitetura:* chamada externa isolada atrás de `IIndexProvider` com allowlist, timeout e falha não bloqueante; job por tenant com `tenantId`; proposta idempotente por aniversário; evento sem dado pessoal. *Segurança:* `subscriptions.approve` + 2FA recente + `Idempotency-Key` + versão; trava para percentual absurdo; IDOR; e-mail ao cliente sem CPF/CNPJ completo. *UX:* proposta pronta com o cálculo à vista, alerta de prazo antes de confirmar, nada muda sozinho. *Benchmark:* Omie reajusta contratos por índice em lote e Conta Azul permite reajuste por contrato; Vindi, Asaas e Iugu alteram o valor da assinatura manualmente; o piso (reajuste por índice com histórico) é atendido e o aviso ao cliente passa do piso. **Decisões do maintainer (confirmar com o PO):** "sem deflação" ligado por padrão; vigência com no mínimo 30 dias após o aviso; limite de 30% ou 2× o índice com confirmação digitada; aniversário contado da data-base do contrato (primeira competência cobrada). | Claude |
| 29/11/2026 | 1.0 | **Implementada.** Backend: `SubscriptionAdjustment` e `IndexValue` (migration aditiva `SubscriptionAdjustmentRec01d`: `commercial.index_values`, `commercial.subscription_adjustments`, `contract_subscriptions.adjustment_no_deflation` padrão `true`, `contract_amendments.kind` padrão `Change`); `IIndexProvider` com `BcbIndexProvider` (HTTPS só para `api.bcb.gov.br`, sem redirect, sem log do HttpClient, 10 s, 64 KB, cache de 6 h, falha = nulo) e fake nos testes; `SubscriptionAdjustmentService` (job diário 05:40 e mensal dia 12 às 05:20, por tenant), confirmação/dispensa/reenvio; aditivo `kind = Adjustment` já aprovado; `SubscriptionAdjusted` no outbox; e-mail `subscription-adjusted` pela fila no limite diário de envios; pauta e card do painel (`subscriptions.adjustments_pending`). Cobrança: `BillableSubscription.PriceSteps`/`AmountFor(competência)` e `ISubscriptionBillingCalendar` no Finance (primeira competência sem cobrança e fora da janela do job), então o título já gerado não muda, a vigência nunca cai num mês já titulado e a idempotência por competência (REC-01b) continua a mesma. Front: seção "Reajustes" na aba Assinatura, painel de confirmação com a vigência e o prazo, alerta de vencido no topo do contrato; ajuda `comercial-assinatura-reajuste.md`. **Decisões sem o PO (opção mais segura):** (1) aniversário que já passou não gera proposta nova (sem reajuste retroativo; só o aniversário ainda por vir, dentro da antecedência); (2) a vigência nunca antecede o mês do aniversário, além da regra dos 30 dias; (3) o valor do aditivo (`value_delta`) fica 0: o reajuste muda a mensalidade, não o valor do contrato; (4) o "e-mail interno" ao aprovador ficou só como notificação no sino (com o link e sem valor), porque não há template interno de e-mail para isso; (5) não há tela para editar "sem deflação" nem `subscriptions.adjustment_lead_days`: valem os padrões (ligado e 30 dias); (6) `source = Manual` em `index_values` fica reservado: o percentual digitado vive na proposta (motivo e quem/quando auditados), não vira variação mensal; (7) percentual com no máximo 2 casas, de −50% a 100%; (8) reenviar o aviso não pede 2FA (não muda valor). **Fora:** troca de plano (REC-01e) — a regra entre assinaturas da revisão da REC-01b continua com ela. | Claude |
| 29/11/2026 | 1.1 | **Revisão de segurança (PR #303).** *M1:* `BcbIndexProvider` lê o corpo por stream e desiste ao passar de 64 KB lidos (sem depender do Content-Length); o handler não descomprime (`AutomaticDecompression = None`) e segue sem redirect. *M2:* `BcbSgs.Parse` aceita só sinal e ponto (`AllowLeadingSign | AllowDecimalPoint`, cultura invariante), faixa mensal de ±20% e mês repetido com valor diferente invalida a resposta inteira (falha segura: "índice a informar"). *M3:* a confirmação trava contrato e assinatura, relê a vigência e o valor atual depois da trava e devolve 409 `adjustment_effective_changed` ("confirme de novo") se a vigência mudou, se o mês já tem cobrança (`ISubscriptionBillingCalendar.HasChargeAsync`) ou se difere da que a tela mostrou (`expectedEffectiveCompetence`, opcional no corpo). *M4:* a nova proposta de aniversário dispensa as abertas (pendentes ou vencidas) da mesma assinatura com o motivo "Substituída pelo reajuste de <ano>"; com outro reajuste confirmado que a cobrança ainda não alcançou, 409 `adjustment_other_pending` (nunca compõe dois). *B1:* os recorrentes só enfileiram com o módulo `subscriptions` liberado e o job confere de novo ao rodar. *B3:* o aviso ao cliente responde para o e-mail de contato da empresa; sem ele, para quem confirmou. *B4:* o PDF do contrato mostra a descrição do aditivo, então o motivo interno saiu dela (fica só na proposta, auditada). *B5:* registrado nas Dev Notes da REC-01e que a troca de plano invalida os degraus de reajuste. | Claude |
