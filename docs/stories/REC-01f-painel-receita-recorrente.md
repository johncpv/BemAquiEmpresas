# REC-01f — Painel de receita recorrente: MRR, contratos, atraso, renovações e reajustes

| Campo | Valor |
|---|---|
| ID | REC-01f |
| Título | Painel "Receita recorrente": MRR, ARR, assinaturas ativas, novas, canceladas (churn), em atraso, próximas renovações e reajustes, por plano e por cliente, série dos últimos 12 meses; números só com `subscriptions.view`; mesmas regras de contagem do `Resultado` do contrato (EXE-07) |
| Tamanho | M |
| Status | Draft (revisão combinada de 28/11/2026) |
| Requisitos | Backlog REC-01 (painel) · PRD DSH · REC-01b, REC-01d, REC-01e · EXE-07 · R-SEC-5 |
| Dependências | REC-01b, REC-01d (próximos reajustes), REC-01e (cancelamentos) |
| Bloqueia | EXE-07 (aba "Resultado" do contrato mostra o MRR do contrato) |
| Ordem de execução | 6 de 6 da REC-01 |

## User story
Como **proprietário**, quero **ver a receita recorrente, quem entrou, quem saiu e o que está em risco**, para **decidir sobre preço, cobrança e retenção sem montar planilha.**

## Critérios de aceite
1. **Dado** `subscriptions.view`, **quando** abro Comercial → "Receita recorrente", **então** vejo os cartões: **MRR** (soma da mensalidade vigente das assinaturas `Active`; `Suspended` fora do MRR e mostradas à parte; `Scheduled` e carência contam como "a começar"), **ARR** (MRR × 12), assinaturas ativas, **novas no mês** (ativadas), **canceladas no mês** (MRR perdido e % de churn = MRR cancelado ÷ MRR do início do mês), **em atraso** (assinaturas com título vencido e valor) e **ticket médio**.
2. **Dado** a série, **então** o gráfico de 12 meses mostra MRR e a composição (novo, perdido, reajuste, troca de plano) com valores do histórico `subscription_changes`/`subscription_invoices` (reconstruído, não recalculado do estado atual), com `tabular-nums`, tema claro e escuro e alternativa em tabela (acessível).
3. **Dado** "Próximas renovações e reajustes", **então** lista, para os próximos 60 dias, as propostas de reajuste (REC-01d) pendentes, assinaturas com fim de fidelidade e as `Overdue`; cada linha leva direto à ação ("Confirmar reajuste", "Abrir assinatura"); alerta leva direto à ação.
4. **Dado** os filtros por plano, cliente e período, **então** os números fecham com a soma das linhas da tabela abaixo (plano, cliente, mensalidade, início, fidelidade, situação, próxima competência); exportar CSV exige `subscriptions.view` e grava auditoria da exportação.
5. **[Arquitetura]** O painel lê só contratos públicos (`ISubscriptionReader` do Commercial e `IOverdueReader` do Finance) e uma projeção diária materializada (`commercial.mrr_snapshots`, gravada pelo job por tenant com `tenantId`, idempotente por `(snapshot_date)`); sem acesso a tabela de outro módulo; consultas com índice e paginação (teste de carga: 10 mil assinaturas, resposta abaixo de 1 s).
6. **[Segurança]** **Dado** usuário sem `subscriptions.view`, **então** 403 `forbidden` e o cartão some do painel do proprietário; valores de clientes só para quem pode ver; **dado** uma exportação, **então** só contém nome do cliente e valores (sem CPF/CNPJ completo nem e-mail); IDOR por tenant; recurso desligado 403 `module_not_released`.
7. **Dado** a Konebras ou tenant sem assinaturas, **então** o painel não aparece e nada muda (regressão); tenant com assinaturas e dados vazios mostra o estado vazio com ação ("Criar o primeiro plano").
8. **Dado** celular, **então** os cartões empilham, a tabela vira cartões e o gráfico mostra a tabela por padrão; estados de carregando (esqueleto), vazio e erro com o que fazer.
9. **Dado** o MRR de um contrato (EXE-07), **então** a aba "Resultado" usa o mesmo cálculo desta story (função única `RecurringRevenue` no Commercial, testada uma vez).

## Permissões, eventos e tabelas
- **Permissões:** `subscriptions.view`; nenhuma ação nova. **Eventos:** nenhum.
- **Tabelas (migration `MrrSnapshotsRec01f`):** `commercial.mrr_snapshots` (`snapshot_date`, `mrr`, `active_count`, `new_mrr`, `lost_mrr`, `adjust_mrr`, `change_mrr`).

## Telas e estados
- Comercial → "Receita recorrente" (e cartão "MRR" no painel do proprietário, DSH). Verbos: "Confirmar reajuste", "Abrir assinatura", "Exportar CSV". **Ajuda:** `Ajuda/comercial-receita-recorrente.md`; `<Dica>` em MRR, ARR e churn.

## Plano de testes
- **Unidade:** MRR, churn e composição com casos de borda (suspensa, carência, cancelada no mês, troca de plano).
- **Integração (Testcontainers):** snapshot idempotente (job duas vezes, dois tenants); números fecham com a tabela; acesso sem permissão; exportação sem dado pessoal; regressão.
- **Carga (`[Trait(LoadTest.Trait, LoadTest.Value)]`):** 10 mil assinaturas.
- **Front (Vitest):** cartões, estados, alternativa em tabela.

## Tarefas
- [ ] `RecurringRevenue` (função única), `MrrSnapshotJob`, endpoints, OpenAPI e Orval.
- [ ] Tela, gráfico (Recharts com tokens de cor), exportação com auditoria, ajuda.

## Dev Notes
- Cores só por tokens; sem cor literal. Gráfico segue a skill de visualização do projeto (legenda, eixo, tabela alternativa).

## Fora do escopo
- Previsão de churn por IA; coorte por plano; LTV; receita reconhecida por regime contábil (o DRE da REC-01b já cobre).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 28/11/2026 | 0.1 | Story escrita a partir da REC-01 do backlog. | Claude |
| 28/11/2026 | 0.2 | **Revisão (arquitetura, segurança, UX, benchmark).** *Arquitetura:* projeção diária por tenant com `tenantId`, idempotente; leitura só por contratos públicos; função única de MRR compartilhada com a EXE-07. *Segurança:* `subscriptions.view`; exportação sem dado pessoal e auditada; IDOR. *UX:* alerta leva direto à ação, tabela alternativa ao gráfico, celular em cartões. *Benchmark:* Vindi e Iugu trazem MRR, churn e receita por plano; Asaas mostra assinaturas ativas e inadimplência; Conta Azul e Omie têm relatório de contratos ativos e faturamento recorrente; o piso fica atendido (MRR, churn, atraso, por plano e cliente); renovações e reajustes à frente são o diferencial. **Decisões do maintainer (confirmar com o PO):** MRR conta só `Active` (suspensas à parte); churn por valor, não por quantidade; histórico reconstruído de 12 meses. | Claude |
