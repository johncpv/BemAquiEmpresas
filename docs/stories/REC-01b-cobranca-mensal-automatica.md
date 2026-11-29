# REC-01b — Cobrança mensal automática: título da competência, boleto com Pix do Inter e e-mail

| Campo | Valor |
|---|---|
| ID | REC-01b |
| Título | Rotina diária por tenant (Hangfire com `tenantId`) que gera o título a receber de cada competência com antecedência configurável, emite o boleto com Pix (BNK-01b) e envia por e-mail; `finance.subscription_invoices` único por `(subscription_id, competence, kind)`; 1º mês cheio ou proporcional; carência; régua de cobrança (FIN-09), fluxo de caixa (projeção das competências futuras) e DRE em conta própria "Receita de assinaturas" |
| Tamanho | M |
| Status | Done (29/11/2026) |
| Requisitos | PRD FIN-3, FIN-7, FIN-9, FIN-10 · R-FIN-7 · R-COM-1 · BNK-01b/02 · FIN-05 · FIN-09 · decisões do PO de 27/11/2026 (título + boleto Pix + e-mail todo mês; NFS-e depois) · R-SEC-5 |
| Dependências | REC-01a (`ISubscriptionReader`), BNK-01b (emissão, e-mail, limite diário, `IBankBillingProvider`), BNK-02 (baixa), FIN-01 (títulos), FIN-05 (fluxo de caixa), FIN-09 (régua), FND-16 (`TenantJob`) |
| Bloqueia | REC-01c, REC-01d, REC-01e, REC-01f |
| Ordem de execução | 2 de 6 da REC-01 |

## User story
Como **financeiro**, quero que **todo mês o ERP gere o título da assinatura, emita o boleto com Pix e envie ao cliente**, para **ninguém digitar parcela nem esquecer de cobrar.**

## Contexto e referências
- Modelo já existente para copiar: `recurring_expenses` (FIN-02): título único por `(recurring_expense_id, competence)` com `lead_days` (padrão 10). A assinatura segue o mesmo desenho, do lado da receita.
- `receivables.origin` ganha `Subscription`; `origin_id` = `subscription_invoices.id`; o índice `(origin, origin_id)` único já existe (FIN-01).
- **Aprovação do Inter pendente:** a cobrança real só funciona depois da aprovação do Inter (escopos pedidos em 27/11, até 30 dias úteis). O código e os testes rodam com o **Inter falso** (`FakeBankBillingProvider` da BNK-01b) e o produtivo fica atrás de `bank_production_allowed`. Sem Inter liberado, o título é gerado e fica `BillingPending` (ver CA 8).

## Critérios de aceite

**Geração do título**
1. **Dado** uma assinatura `Active`, **quando** o job diário (06:00 America/Sao_Paulo, um por tenant, `TenantJob` recebendo `tenantId`) roda, **então** para cada competência com vencimento em até `lead_days` (parâmetro `finance.subscription_lead_days`, padrão 10, 1 a 45) sem registro, cria **numa transação** a linha em `finance.subscription_invoices` e o título (`receivables`, origem `Subscription`, descrição "Mensalidade {plano} {mm/aaaa}", conta de receita de assinaturas, `issue_date` = hoje, `due_date` = dia fixo da competência, valor da assinatura **na data**); competência = mês a que a mensalidade se refere (cobrança adiantada no dia fixo daquele mês).
2. **[Arquitetura]** Idempotência: índice único `(subscription_id, competence, kind)`; o job usa `INSERT … ON CONFLICT DO NOTHING` antes de criar o título, e o título carrega `client_request_id` derivado de `subscription_invoices.id`. Dois jobs em paralelo no mesmo tenant geram **um** título por competência; reexecutar o dia não duplica; dois tenants rodando juntos não se misturam (testes de integração com Testcontainers: paralelo, repetição, dois tenants). O `Subscription` vem do `Commercial.Contracts` (`ISubscriptionReader.ListDueAsync(until)`), sem leitura de tabela do Commercial.
3. **Dado** o **1º mês** com modo "cheio" (padrão), **então** cobra a mensalidade inteira da competência do início; com "proporcional", cobra `mensalidade × dias de uso ÷ dias do mês` (do dia de início ao último dia do mês, arredondado a 2 casas, meio para cima), `kind = Prorated`, descrição indica "proporcional a n dias". Se o vencimento calculado ficar a menos de 3 dias do início, o vencimento do 1º título vai para início + 3 dias (decisão do maintainer, confirmar com o PO).
4. **Dado** meses de carência (REC-01a), **quando** a competência cai na carência, **então** grava `subscription_invoices` com `kind = Waived` e **sem** título nem boleto; a tela mostra "Cortesia". A fidelidade conta desde a competência do início, incluindo a carência.
5. **Dado** assinatura `Scheduled`, `Suspended`, `Cancelled` ou `Ended`, **então** não gera título (competências futuras de cancelada ficam sem gerar; as já geradas seguem a regra da REC-01e). Assinatura que ativa depois de passada a data da 1ª competência gera o título do mês de início uma vez, sem retroativo de meses anteriores ao início.
6. **Dado** valor da assinatura alterado por reajuste ou aditivo (REC-01d/e), **então** títulos já gerados **não mudam**; vale o valor vigente na competência.

**Boleto e e-mail**
7. **Dado** título gerado, **quando** `finance.subscription_auto_billing` está ligada (padrão ligada) e o cliente tem contato que recebe cobrança (CAD-01a), **então** o `SubscriptionInvoiceIssued` (outbox) aciona a emissão do bolepix pelo caso de uso da BNK-01b (mesmos juros, multa e desconto de Configurações → Cobrança) e o envio por e-mail pela fila (boleto em PDF, linha digitável e Pix copia-e-cola), respeitando o limite diário de e-mails; reenvio e segunda via como na BNK-01b.
8. **Dado** falha de emissão (Inter fora, sem aprovação do Inter, certificado vencido, cliente sem e-mail de cobrança), **então** o título **permanece** gerado e correto, a linha vai a `BillingPending` com o motivo, a emissão é reenfileirada com recuo (3 tentativas em 24 h) e, esgotadas, aparece alerta "N assinaturas sem boleto" no Financeiro que leva à lista com "Tentar de novo" e "Enviar sem boleto" (esta só com confirmação, nunca automática). Nada é enviado ao cliente sem o boleto, salvo a escolha explícita.
9. **[Segurança]** O e-mail leva só o necessário: razão social, plano, competência, valor, vencimento, boleto e Pix; **sem** CPF/CNPJ completo no assunto ou no corpo, sem link público sem assinatura; destinatário = contato de cobrança do cadastro (nunca o digitado em tela livre); assunto e corpo vêm de modelo com placeholders de lista fixa, escapados; logs e a auditoria não gravam o corpo do e-mail nem o endereço em claro (`[PersonalData]`).

**Régua, fluxo de caixa e DRE**
10. **Dado** título de assinatura, **então** entra na régua da FIN-09 como qualquer título com boleto (o `is_onboarding` não se aplica); a pausa por cliente e por título vale; título pago pela BNK-02 sai da régua.
11. **Dado** o fluxo de caixa projetado (FIN-05), **então** mostra, além dos títulos abertos, as competências futuras das assinaturas `Active` até 12 meses como linha "Assinaturas previstas" (valor vigente, sem criar título), excluindo as competências já tituladas; cliente com atraso médio desloca como os demais recebíveis.
12. **Dado** o DRE, **então** a receita da assinatura usa a conta própria "Receita de assinaturas" (seed no plano de contas, parâmetro `finance.subscription_revenue_account_id`, trocável com `finance.edit`); reconhecimento por competência: o DRE mostra a mensalidade no mês da competência (decisão do maintainer, confirmar com a contadora).

**Acesso**
13. **[Segurança]** Tela "Cobranças de assinaturas" (`finance.view`) e ações "Tentar de novo" e "Enviar sem boleto" (`finance.edit`); parâmetros de antecedência e auto-cobrança exigem `finance.edit`; troca da conta de receita exige `finance.approve`. Recurso desligado: 403 `module_not_released`; Konebras sem assinatura não vê a tela nem a linha do fluxo (regressão).

## Permissões, eventos e tabelas
- **Permissões:** usa as existentes do Finance; nenhuma ação nova. **Eventos:** `SubscriptionInvoiceIssued` (`{ invoiceId, subscriptionId, receivableId }`, `Finance.Contracts`, sem dado pessoal).
- **Tabelas (schema `finance`, migration `SubscriptionInvoicesRec01b`):** `subscription_invoices` (id Guid v7, `subscription_id` sem FK entre módulos, `competence date`, `kind` Regular/Prorated/Waived/Fee/Migrated, `amount numeric(18,2)`, `receivable_id`, `status` Generated/BillingPending/Billed/Waived/Migrated, `billing_error`, `attempts`, `due_date`); `receivables.origin` ganha `Subscription`; parâmetros `finance.subscription_*`; seed da conta de receita. Índice único `(subscription_id, competence, kind)`.

## Telas e estados
- "Financeiro → Cobranças de assinaturas": lista por competência com chips (Gerado, Boleto enviado, Sem boleto, Paga, Cortesia, Em atraso), filtro por cliente e mês; celular em cartões. Estados: carregando, vazio ("Nenhuma assinatura ativa. Criar pelo orçamento"), erro com "o que houve e como resolver" (ex.: "O Inter ainda não liberou a cobrança: o título está salvo e o boleto sai quando a conta for liberada").
- Verbos: "Tentar de novo", "Enviar sem boleto" (confirmação com o mesmo verbo, "Enviado"). **Ajuda:** `Ajuda/financeiro-cobrancas-assinaturas.md`; `<Dica>` em competência, proporcional e cortesia.

## Plano de testes
- **Unidade:** cálculo do proporcional (meses de 28 a 31 dias, bissexto), vencimento do 1º título, carência, fidelidade.
- **Integração (Testcontainers, Inter falso):** idempotência (job repetido, **paralelo** com dois jobs, **dois tenants**), falha do Inter mantém o título, reenvio, e-mail sem dado pessoal, régua, fluxo de caixa sem duplicar competência, DRE na conta certa, regressão Konebras.
- **Carga:** 5 mil assinaturas em um dia (`[Trait(LoadTest.Trait, LoadTest.Value)]`).

## Tarefas
- [x] `SubscriptionBillingJob` (`TenantJob`), `SubscriptionInvoiceService`, migration, `ISubscriptionReader` consumido.
- [x] Consumidor de `SubscriptionInvoiceIssued` chamando a emissão e o e-mail da BNK-01b; alertas e reenvio.
- [x] Régua, fluxo de caixa e DRE; seed da conta; parâmetros.
- [x] Tela, ajuda, OpenAPI e Orval; `03-modelo-dados`, `04-fluxos-estados`.

## Dev Notes
- Copiar o padrão do job de `recurring_expenses` (FIN-02) e do `TenantJob` (FND-16). Não chamar o Inter dentro da transação do título. A emissão real depende da aprovação do Inter: validar no sandbox quando liberado (pré-condição externa, como na BNK-02).

## Fora do escopo
- NFS-e mensal (etapa seguinte); cartão e Pix recorrente; migração dos títulos manuais (REC-01c); reajuste (REC-01d); suspensão e cancelamento (REC-01e).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 28/11/2026 | 0.1 | Story escrita a partir da REC-01 do backlog. | Claude |
| 28/11/2026 | 0.2 | **Revisão (arquitetura, segurança, UX, benchmark).** *Arquitetura:* Hangfire sempre com `tenantId`; idempotência por índice único mais `ON CONFLICT`, testada em paralelo e com dois tenants; Finance lê a assinatura só por `ISubscriptionReader`; Inter fora da transação; emissão por outbox. *Segurança:* e-mail sem CPF/CNPJ completo, destinatário só do cadastro, corpo fora de log; `finance.approve` para trocar a conta de receita. *UX:* falha de boleto nunca perde o título e leva à ação; "Enviar sem boleto" só com confirmação. *Benchmark:* Conta Azul, Omie e Nibo geram a venda/cobrança mensal e enviam boleto; Asaas, Vindi e Iugu têm ciclo automático, pró-rata e notificação; o piso fica atendido (geração automática, pró-rata, carência, aviso, segunda via, histórico). Cartão e retentativa de cartão não entram (só Inter). **Decisões do maintainer (confirmar com o PO):** vencimento do 1º título ≥ início + 3 dias; antecedência padrão de 10 dias; competência reconhecida no mês; sem boleto não envia e-mail sozinho. | Claude |
| 29/11/2026 | 1.0 | **Implementada.** Commercial: `ISubscriptionReader.ListDueAsync` (só ativas, só os campos da cobrança) e a ativação por data (`SubscriptionStartJob`, 05:50, ADR 0056 §5). Finance: `subscription_invoices` (migration `SubscriptionInvoicesRec01b`, só aditiva), job diário às 06:00 por tenant com `INSERT … ON CONFLICT DO NOTHING` e o título na mesma transação, `SubscriptionInvoiceIssued` no outbox, consumidor que enfileira o job da emissão (o outbox roda o handler numa transação e a BNK-01b abre a sua), que emite pela BNK-01b (`BillingSlipService.IssueAsync`, multa e juros de Configurações → Cobrança, `SendOnIssue`) e marca `Billed` no `BillingSlipIssued`, reenvio com recuo (2 h e 10 h, 3 tentativas), aviso a `finance.edit`, "Tentar de novo" e "Enviar sem boleto" (template `subscription-invoice-notice`, no limite diário), régua (`OriginCovered`), "Assinaturas previstas" no fluxo (base e ajustado), DRE na competência, tela "Financeiro → Cobranças de assinaturas" com parâmetros, alerta em A receber e ajuda. Testes de unidade (proporcional 28 a 31 dias e bissexto, 1º vencimento, carência, antecedência) e de integração com o Inter falso (repetição, paralelo, dois tenants, sem Inter, com Inter, envio sem boleto, fluxo, DRE, acesso, tenant sem assinatura). **Decisões tomadas sem o PO (opção mais segura):** (1) sem Inter liberado ou sem e-mail de cobrança, nem o boleto é pedido: a cobrança vai a `BillingPending` com o motivo e nada vai ao cliente; (2) a conta "Receita de assinaturas" não entra no seed: nasce na 1ª cobrança, em "Receitas" (`seed_key` `rec-assinaturas`), e os parâmetros `finance.subscription_*` só ganham linha ao salvar — a Konebras, sem assinatura, não muda; (3) o `client_request_id` do título é o próprio `origin_id` (= `subscription_invoices.id`, índice único parcial em `receivables`); o do boleto é o id da cobrança na 1ª tentativa; (4) o e-mail com boleto reaproveita o `billing-slip-issued` da BNK-01b (empresa, número, valor, vencimento, linha digitável e PDF com o QR do Pix), sem plano e competência no corpo; (5) a régua de tentativas é 2 h e 10 h depois da 1ª (3 em 12 h); boleto ainda `Requested` é reconsultado de hora em hora por até 24 h; (6) boleto vencido da competência atrasada sai com vencimento hoje + 3 dias; (7) o título da assinatura não leva `contract_id` (evita cair nas regras das parcelas de contrato); (8) a aba aparece só com o módulo `subscriptions` liberado e configurado (1ª assinatura) e a rota exige o módulo liberado (403 `module_not_released`); (9) troca da conta de receita na API com `finance.approve`; a tela só mostra a conta; (10) o DRE pela nota (`InvoiceRevenueRecognition`) não muda: as mensalidades entram lá com a NFS-e (etapa seguinte). Teste de carga de 5 mil assinaturas escrito com o trait de carga (roda só na rodada completa do CI). | Claude |
