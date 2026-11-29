# REC-01e — Troca de plano (aditivo), suspensão, cancelamento com multa de fidelidade e encerramento

| Campo | Valor |
|---|---|
| ID | REC-01e |
| Título | Troca de plano ou de valor como aditivo (COM-07) com vigência na próxima competência (ou pró-rata por escolha); suspensão manual e por inadimplência (opcional por contrato); cancelamento com aviso prévio e multa de fidelidade calculada (2FA recente) que gera título próprio; encerramento ao fim do prazo; efeito sobre títulos já gerados e conclusão do contrato |
| Tamanho | M |
| Status | Draft (revisão combinada de 28/11/2026) |
| Requisitos | Backlog REC-01 (aditivo, suspensão, cancelamento, encerramento) · COM-07 · REC-01b · FIN-01 · R-COML-8 · R-SEC-5 |
| Dependências | REC-01b, COM-07, BNK-01b (`ConfirmDialog`, cancelamento de boleto), BNK-02 |
| Bloqueia | REC-01f (cancelados e churn no painel) |
| Ordem de execução | 5 de 6 da REC-01 |

## User story
Como **responsável pelo contrato**, quero **trocar o plano, suspender, cancelar com a multa certa e encerrar a assinatura**, para **a cobrança acompanhar o que foi combinado com o cliente.**

## Critérios de aceite

**Troca de plano e de valor (aditivo)**
1. **Dado** assinatura `Active`/`Suspended`, **quando** `subscriptions.edit` abre "Trocar plano" (outro item recorrente ou valor), **então** o aditivo (COM-07, tipo "Assinatura", prévia "antes → depois") mostra mensalidade, vencimento, fidelidade e a vigência; a aprovação exige `subscriptions.approve` (2FA de login pelo padrão das ações com `.approve`), `Idempotency-Key` e versão.
2. **Dado** o aditivo aprovado, **então** vale a partir da **primeira competência ainda sem título**; a escolha "Cobrar a diferença proporcional da competência já titulada" (padrão desligada; decisão do maintainer, confirmar com o PO) gera um título complementar `kind = Regular` com a diferença, nunca altera título existente nem com baixa; fidelidade nova conta a partir da vigência só se o aditivo disser.

**Suspensão**
3. **Dado** `subscriptions.edit`, **quando** suspendo com motivo, **então** a assinatura vai a `Suspended`, o job para de gerar títulos das competências suspensas (não cobradas depois, sem retroativo: decisão do maintainer, confirmar com o PO), e **títulos já gerados seguem** abertos (a tela oferece cancelá-los pelo fluxo da FIN-01); "Retomar" volta a `Active` e a primeira competência a gerar é a seguinte ao dia da retomada.
4. **Dado** o contrato com "Suspender por inadimplência" ligado (padrão desligado) e N dias (padrão 15, 5 a 90), **quando** o job diário vê título de assinatura em atraso há mais de N dias via `Finance.Contracts` (`IOverdueReader`), **então** sugere a suspensão no painel com "Suspender" e **não** suspende sozinho (decisão do maintainer: nunca automática, confirmar com o PO); aviso ao cliente só pela régua da FIN-09.

**Cancelamento**
5. **Dado** `subscriptions.cancel`, **quando** informo data do pedido, motivo e (opcional) anexo, **então** o sistema calcula e mostra **antes de confirmar**: última competência cobrada (a que termina depois do aviso prévio: pedido + `notice_days`), meses de fidelidade restantes após ela e a **multa** = `mensalidade vigente × meses restantes × early_cancel_fee_pct`, arredondada a 2 casas; cancelamento dentro da fidelidade sem multa configurada (0%) mostra "Sem multa".
6. **[Segurança]** **Dado** o diálogo, **quando** confirmo, **então** exige `subscriptions.cancel`, 2FA recente (`RequireRecentTwoFactor`), `Idempotency-Key`, versão, motivo e a confirmação digitada ("CANCELAR"); **dispensar ou reduzir a multa** exige `subscriptions.approve` (outra pessoa se quem cancela não tem) com motivo, auditado como "Multa dispensada".
7. **Dado** a confirmação, **então**, na mesma transação: a assinatura vai a `Cancelled` com `ends_on` = fim da última competência cobrada; competências após o fim **não** geram título; títulos de competências posteriores já gerados **e abertos, sem boleto pago**, são cancelados pelo fluxo da FIN-01 (com cancelamento do boleto no Inter, BNK-01b), a lista é mostrada na prévia e o usuário confirma; título com baixa nunca é cancelado (fica e a tela avisa); e, havendo multa, gera **um título** `kind = Fee` (descrição "Multa por rescisão antecipada", vencimento em 10 dias, conta de receita de assinaturas, boleto e e-mail como na REC-01b, sem juros sobre o valor da multa além do padrão de Cobrança).
8. **[Arquitetura]** O cancelamento e a geração do título de multa são idempotentes (único `(subscription_id, competence, kind=Fee)`); evento `SubscriptionCancelled` no outbox (`{ subscriptionId, contractId, endsOn, feeAmount }`, sem dado pessoal) e o título pelo `Finance.Contracts`; nada dentro da transação chama o Inter.
9. **Dado** "Desfazer cancelamento", **quando** feito até a data do fim e sem a multa paga ou com a multa ainda sem baixa, **então** `subscriptions.approve` + 2FA restauram a assinatura `Active` e cancelam o título da multa; depois do fim, só criando assinatura nova.

**Encerramento e contrato**
10. **Dado** assinatura `Active` com prazo final definido no contrato (ou `ends_on`), **quando** a última competência é cobrada, **então** vai a `Ended`; sem prazo (renovação automática, padrão), segue até cancelamento. A fidelidade é a carência de rescisão, não o fim.
11. **Dado** `Cancelled` ou `Ended` em todas as assinaturas e sem projeto aberto, **então** o contrato conclui (`Completed`, REC-01a CA 10); cancelar o contrato inteiro (COM-04b) cancela as assinaturas pelas mesmas regras (com a prévia e a multa) em uma só confirmação.

**Acesso**
12. **[Segurança]** IDOR por contrato e tenant; varredura de acesso; recurso desligado 403 `module_not_released`; Konebras sem assinatura sem mudança.

## Permissões, eventos e tabelas
- **Permissões:** `subscriptions.edit` (suspender, retomar, propor troca), `subscriptions.approve` (aprovar aditivo, dispensar multa, desfazer), `subscriptions.cancel` (cancelar). **Eventos:** `SubscriptionSuspended`, `SubscriptionResumed`, `SubscriptionCancelled`, `SubscriptionEnded`, `SubscriptionPlanChanged` (sem dado pessoal).
- **Tabelas (migration `SubscriptionLifecycleRec01e`):** `commercial.subscription_changes` (append-only: tipo, de/para, vigência, motivo, quem, aprovação); em `contract_subscriptions`: `ends_on`, `suspended_at`, `cancel_reason`, `cancel_requested_on`, `fee_amount`, `fee_waived_by`, `suspend_on_overdue`, `suspend_after_days`, `auto_renew`.

## Telas e estados
- Ações na assinatura: "Trocar plano", "Suspender", "Retomar", "Cancelar assinatura" com o diálogo de prévia (`ConfirmDialog`: impacto em lista, digitação e verbo igual: "Cancelada"). Celular: ações em menu de folha inferior. Estados: carregando, vazio, erro com o que fazer ("Título 2026-12 tem baixa e não foi cancelado; fale com o financeiro").
- **Ajuda:** `Ajuda/comercial-assinatura-ciclo-de-vida.md`; `<Dica>` em aviso prévio, fidelidade e multa.

## Plano de testes
- **Unidade:** cálculo de última competência cobrada e multa (limites de mês, fidelidade, 0%, arredondamento); máquina de estados.
- **Integração (Testcontainers):** cancelamento cancela só títulos sem baixa e o boleto (Inter falso); multa gera um título só (repetição e paralelo); 2FA e dispensa da multa; desfazer; conclusão do contrato; IDOR; regressão.

## Tarefas
- [ ] `SubscriptionLifecycleService`, `FeeCalculator`, aditivo "Assinatura" (COM-07), `IOverdueReader` em `Finance.Contracts`.
- [ ] Front, ajuda, OpenAPI e Orval; `04-fluxos-estados` (máquina completa da assinatura).

## Dev Notes
- Reaproveitar o `ConfirmDialog` e o fluxo de cancelamento de título e boleto da BNK-01b e da FIN-01; a multa usa o mesmo caminho de geração de título da REC-01b com `kind = Fee`.
- **Atenção (revisão da REC-01b):** a cobrança mensal gera todas as competências desde o `StartedOn` (`SubscriptionSchedule.DueUntil`). Antes de suspender, reativar ou migrar, o `BillableSubscription` precisa de um piso de cobrança: o campo `BillFrom` ("retomada em") já existe no contrato, nulo e sem uso. A story que primeiro precisar dele o preenche no `ISubscriptionReader` e o faz valer no `DueUntil` (nenhuma competência antes do piso), para que a suspensão, a reativação e a migração não gerem meses retroativos.
- **Atenção (revisão da REC-01b):** a troca de plano não pode cobrar a mesma competência em duas assinaturas do mesmo contrato e item (a antiga e a nova). O índice `ux_subscription_invoices_billed_competence` vale dentro de uma assinatura; entre assinaturas, a regra fica com a story (por exemplo, piso da nova = competência seguinte à última cobrada da antiga, ou a competência migrada marcada como `Migrated`).
- **Atenção (revisão de segurança da REC-01d):** a troca de plano invalida os degraus de reajuste. Os reajustes confirmados viram degraus de preço por competência (`BillableSubscription.PriceSteps`, a partir do `NewAmount` de cada `SubscriptionAdjustment` confirmado) e o valor atual do próximo reajuste é o do último confirmado. Ao trocar de plano, a story precisa decidir o que vale para a nova assinatura (degraus da antiga não se aplicam ao preço novo; propostas abertas da antiga são dispensadas; data-base do reajuste da nova) para não cobrar o plano novo com o reajuste calculado sobre o antigo.

## Fora do escopo
- Retentativa automática, cartão, rescisão por justa causa com regras próprias; reativação com histórico de assinatura nova (cria-se contrato novo); NFS-e da multa.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 28/11/2026 | 0.1 | Story escrita a partir da REC-01 do backlog. | Claude |
| 28/11/2026 | 0.2 | **Revisão (arquitetura, segurança, UX, benchmark).** *Arquitetura:* multa e cancelamento idempotentes; Finance consultado por contrato público (`IOverdueReader`), eventos sem dado pessoal; nada de rede dentro da transação. *Segurança:* cancelar exige `subscriptions.cancel` + 2FA recente + digitação; dispensar multa exige outra permissão (`approve`); título com baixa nunca é cancelado; IDOR. *UX:* prévia com o valor da multa e dos títulos afetados antes de confirmar; suspensão por atraso só sugerida. *Benchmark:* Vindi e Iugu têm cancelamento imediato ou no fim do ciclo e troca de plano com pró-rata; Asaas e Conta Azul cancelam e suspendem a recorrência; Omie e Nibo encerram contrato por data. O piso (troca de plano, suspensão, cancelamento no fim do ciclo, histórico) é atendido; a multa de fidelidade calculada vai além. **Decisões do maintainer (confirmar com o PO):** troca vale na próxima competência sem pró-rata (opção de diferença); suspensão sem cobrança retroativa; suspensão por atraso nunca automática; multa = mensalidade × meses restantes × %; vencimento da multa em 10 dias. | Claude |
