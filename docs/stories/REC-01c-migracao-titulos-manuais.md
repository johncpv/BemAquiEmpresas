# REC-01c — Migração dos títulos parcelados à mão para a assinatura, sem cobrar em dobro

| Campo | Valor |
|---|---|
| ID | REC-01c |
| Título | Assistente "Transformar em assinatura" para contrato existente com títulos manuais (ex.: CR-2026-00004 em diante do contrato CTR-2026-0001): vincula os títulos às competências, prévia do que será gerado e do que **não** será, `billing_start_competence`, nunca cancela nem altera título existente; trava de dupla cobrança por competência |
| Tamanho | M |
| Status | Done (29/11/2026) |
| Requisitos | Backlog REC-01 (migração) · decisões do PO de 27/11/2026 · FIN-01 · REC-01b · R-SEC-5 |
| Dependências | REC-01b |
| Bloqueia | uso real do BemAqui (BlockWay) com cobrança automática; REC-01f (os migrados entram no MRR) |
| Ordem de execução | 3 de 6 da REC-01 (decisão do maintainer: logo depois da 01b, antes do reajuste, porque é o que liga o uso real) |

## User story
Como **financeiro**, quero **converter um contrato que hoje tem parcelas lançadas à mão em assinatura**, para **o ERP passar a cobrar sozinho sem gerar de novo o que já foi lançado.**

## Contexto e referências
- O contrato do BemAqui com a BlockWay foi lançado com títulos parcelados à mão (`origin` Manual ou Contract, mesmo `installment_group_id`). Esses títulos são dados reais: baixados, com boleto ou abertos. Eles **não podem** ser cancelados, alterados nem duplicados pela migração.
- A assinatura de origem `Migration` (campo `source` da REC-01a) não nasce de orçamento: o assistente cria as condições (plano, mensalidade, dia, fidelidade, índice) a partir de escolhas do usuário.

## Critérios de aceite
1. **Dado** `subscriptions.edit` e `finance.view`, **quando** abro um contrato **sem** assinatura e clico "Transformar em assinatura", **então** o assistente propõe os campos já preenchidos pelo contrato (cliente, valor e dia do vencimento mais comum nos títulos, conta de receita) e pede o plano (busca de item recorrente, PRC-00), início e fidelidade.
2. **Dado** os títulos do contrato (e do cliente, em outro passo, sem contrato), **quando** o assistente lista, **então** sugere o vínculo de cada título a uma competência pelo mês do vencimento e pelo valor, mostrando **todos** os títulos (abertos, pagos, com boleto) e deixa o usuário confirmar ou corrigir cada vínculo; nada é vinculado sem confirmação (a sugestão nunca decide sozinha).
3. **Dado** vínculos confirmados, **quando** salvo, **então** cria a assinatura (`source = Migration`) e uma linha `subscription_invoices` `kind = Migrated`, `status = Migrated` por título vinculado, apontando o `receivable_id` existente; o título **não** muda de número, valor, vencimento, boleto nem origem (auditoria registra o vínculo).
4. **[Arquitetura]** **Dado** competências já cobertas, **então** a REC-01b **nunca** gera título para competência com qualquer `subscription_invoices` (inclusive `Migrated`); o `billing_start_competence` da assinatura é a primeira competência **sem** título, e a trava é o mesmo índice único `(subscription_id, competence, kind)` mais uma checagem de competência coberta por outro `kind` (teste de dupla cobrança).
5. **Dado** título vinculado a competência futura ainda aberto (ex.: parcelas de dezembro já lançadas), **então** o assistente oferece só duas opções: "Manter e cobrar pelo título existente" (padrão e mais seguro) ou "Manter e não enviar nada" (o financeiro segue manual para essa competência). **Cancelar título para o ERP gerar de novo não existe nesta story** (decisão do maintainer, confirmar com o PO: quem quiser cancela pelo fluxo normal de cancelamento da FIN-01 e depois gera a competência por "Gerar competência agora").
6. **Dado** a prévia, **quando** confirmo, **então** o assistente mostra "O ERP vai gerar a partir de {mês/ano}, a cada mês, no dia {x}, R$ {valor}; vai respeitar: {lista de competências já tituladas}" e exige confirmação com o mesmo verbo ("Criar assinatura") — nunca ativa sem a prévia vista no mesmo diálogo.
7. **[Segurança]** O assistente exige `subscriptions.approve` (criar assinatura sem orçamento é decisão de aprovador), 2FA recente (`RequireRecentTwoFactor`) e `Idempotency-Key`; contrato e títulos têm de ser do mesmo cliente e do tenant (outro cliente ou tenant: 404, IDOR); título `Cancelled`, de outra origem (`Opening`) ou já ligado a outra assinatura é recusado (422 em PT-BR); dois usuários migrando o mesmo contrato ao mesmo tempo: um 409.
8. **Dado** assinatura migrada, **quando** ela se torna `Active`, **então** o job da REC-01b passa a gerar a partir de `billing_start_competence`; "Gerar competência agora" (`finance.edit`) existe para um mês específico, com a mesma trava de cobertura.
9. **Dado** a migração concluída, **então** o contrato deixa de aceitar novo parcelamento manual de mensalidade (aviso e atalho para a assinatura); o Konebras e contratos sem assinatura não mudam (regressão).

## Permissões, eventos e tabelas
- **Permissões:** `subscriptions.approve`, `subscriptions.edit`, `finance.view`; nenhuma ação nova. **Eventos:** `SubscriptionMigrated` (`{ subscriptionId, contractId, coveredCompetences }`).
- **Tabelas:** nenhuma nova (usa `contract_subscriptions.source` e `subscription_invoices.kind/status = Migrated`); coluna `billing_start_competence` em `contract_subscriptions` (migration `SubscriptionMigrationRec01c`).

## Telas e estados
- Assistente em 4 passos (plano, vínculo dos títulos, prévia, confirmar), um passo por tela no celular. Estados: carregando, vazio ("Este contrato não tem títulos lançados: crie a assinatura pelo orçamento"), erro por título. Próximo passo: "Ver assinatura" e "Gerar competência agora".
- **Ajuda:** `Ajuda/comercial-contrato-migrar-assinatura.md`; `<Dica>` em "competência" e "cobrar pelo título existente".

## Plano de testes
- **Unidade:** sugestão de vínculo (mês e valor); `billing_start_competence`.
- **Integração (Testcontainers):** a REC-01b **não** duplica competência migrada; título existente intacto (hash do registro antes e depois); IDOR; 2FA; concorrência (409); regressão.
- **Cenário de caso real (dados fictícios):** contrato com 3 títulos pagos, 2 abertos e 1 com boleto; migração e job rodando em seguida geram só a competência seguinte.

## Tarefas
- [x] `SubscriptionMigrationService`, endpoint e prévia do servidor; coluna `billing_start_competence`.
- [x] Trava de competência coberta na REC-01b; assistente no front; ajuda.

## Dev Notes
- A prévia é calculada no servidor (a mesma função que o job usa), para o diálogo e o job nunca divergirem.
- **Atenção (revisão da REC-01b):** a cobrança mensal gera todas as competências desde o `StartedOn` (`SubscriptionSchedule.DueUntil`). Antes de suspender, reativar ou migrar, o `BillableSubscription` precisa de um piso de cobrança: o campo `BillFrom` ("retomada em") já existe no contrato, nulo e sem uso. A story que primeiro precisar dele o preenche no `ISubscriptionReader` e o faz valer no `DueUntil` (nenhuma competência antes do piso), para que a suspensão, a reativação e a migração não gerem meses retroativos.
- **Atenção (revisão da REC-01b):** a troca de plano não pode cobrar a mesma competência em duas assinaturas do mesmo contrato e item (a antiga e a nova). O índice `ux_subscription_invoices_billed_competence` vale dentro de uma assinatura; entre assinaturas, a regra fica com a story (por exemplo, piso da nova = competência seguinte à última cobrada da antiga, ou a competência migrada marcada como `Migrated`).

## Fora do escopo
- Cancelamento de títulos pelo assistente; migração em lote de vários contratos; importação de planilha.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 28/11/2026 | 0.1 | Story escrita a partir da REC-01 do backlog (item de migração). | Claude |
| 28/11/2026 | 0.2 | **Revisão (arquitetura, segurança, UX, benchmark).** *Arquitetura:* a trava de dupla cobrança é do banco (índice único) mais checagem de cobertura, e a prévia usa a mesma função do job. *Segurança:* `subscriptions.approve` e 2FA recente, IDOR por cliente e tenant, nada de cancelar título. *UX:* vínculo sugerido e sempre confirmado, prévia com o que **não** será gerado. *Benchmark:* Conta Azul e Omie convertem lançamentos existentes só por recriação manual do contrato; Vindi e Asaas importam assinaturas com a próxima cobrança, sem mexer no histórico; o assistente vai além do piso ao mostrar a cobertura. **Decisões do maintainer (confirmar com o PO):** sem cancelar título na migração; padrão "cobrar pelo título existente" nas competências futuras já lançadas; ordem 3 de 6. | Claude |
| 29/11/2026 | 1.0 | **Implementada.** Commercial: `SubscriptionMigrationService` (proposta, prévia, criar com `subscriptions.approve` + 2FA recente + `Idempotency-Key` e contrato travado com `FOR UPDATE`, desfazer); `ContractSubscription.Migrated` e `billing_start_competence` (migration `SubscriptionMigrationRec01c`, só aditiva). Finance: `ISubscriptionMigrationLedger` (títulos, conferência, linhas `Migrated`, desfazer), `SubscriptionMigrationRules` (sugestão por mês e valor, piso), `BillFrom` no `SubscriptionSchedule.DueUntil` (job e previsão do fluxo de caixa), "Gerar competência agora" (`POST /finance/subscription-invoices/generate`, `finance.edit`), índices únicos `ux_subscription_invoices_covered_competence` (competência coberta por qualquer tipo menos Fee) e `ux_subscription_invoices_migrated_receivable`, coluna `collect_manually` (fora da régua). Front: aba Assinatura com o assistente em 4 passos, a migrada com "Gerar competência agora" e "Desfazer migração"; ajuda `comercial-contrato-migrar-assinatura`. **Decisões sem o PO (a opção mais segura):** (1) o piso nunca cai em competência com vencimento passado: mês passado sem título não vira título vencido sozinho — a prévia lista como "não será gerada" e quem quiser cobra por "Gerar competência agora"; (2) "Gerar competência agora" vai do início até o mês seguinte; (3) "Desfazer migração" só antes da primeira cobrança do ERP: cancela a assinatura e marca os vínculos `Unlinked` (histórico), sem tocar em título; (4) a criação exige o "a partir de" da prévia vista (`confirmedBillingStart`), senão 409 `confirmation_required` com a prévia; (5) a assinatura migrada nasce com início por data, sem carência e 1º mês cheio; início até hoje = `Active`, futuro = agendada; (6) a conta de receita das mensalidades geradas segue a de Cobranças de assinaturas (REC-01b), não a do contrato; (7) CA 9 sem bloqueio no servidor: título manual não tem vínculo com contrato, então o aviso e o atalho ficam na aba do contrato (bloquear o "Novo título" do cliente quebraria lançamentos que não são mensalidade); (8) a aba Assinatura aparece no contrato ativo sem assinatura só para quem aprova Assinaturas e vê o Financeiro no perfil Serviços (ou com Assinaturas já em uso): na fábrica (Konebras) nada muda; (9) "Manter e não enviar nada" tira o título da régua (FIN-09); "cobrar pelo título existente" mantém tudo como está. | Claude |
