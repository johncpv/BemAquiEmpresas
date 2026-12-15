# REC-01f — Painel de receita recorrente: MRR, contratos, atraso, renovações e reajustes

| Campo | Valor |
|---|---|
| ID | REC-01f |
| Título | Painel "Receita recorrente": MRR, ARR, assinaturas ativas, novas, canceladas (churn), em atraso, próximas renovações e reajustes, por plano e por cliente, série dos últimos 12 meses; números só com `subscriptions.view`; mesmas regras de contagem do `Resultado` do contrato (EXE-07) |
| Tamanho | M |
| Status | Done (30/11/2026) |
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
- [x] `RecurringRevenue` (função única), `MrrSnapshotJob`, endpoints, OpenAPI e Orval.
- [x] Tela, gráfico (Recharts com tokens de cor), exportação com auditoria, ajuda.

## Dev Notes
- Cores só por tokens; sem cor literal. Gráfico segue a skill de visualização do projeto (legenda, eixo, tabela alternativa).

## Fora do escopo
- Previsão de churn por IA; coorte por plano; LTV; receita reconhecida por regime contábil (o DRE da REC-01b já cobre).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 28/11/2026 | 0.1 | Story escrita a partir da REC-01 do backlog. | Claude |
| 28/11/2026 | 0.2 | **Revisão (arquitetura, segurança, UX, benchmark).** *Arquitetura:* projeção diária por tenant com `tenantId`, idempotente; leitura só por contratos públicos; função única de MRR compartilhada com a EXE-07. *Segurança:* `subscriptions.view`; exportação sem dado pessoal e auditada; IDOR. *UX:* alerta leva direto à ação, tabela alternativa ao gráfico, celular em cartões. *Benchmark:* Vindi e Iugu trazem MRR, churn e receita por plano; Asaas mostra assinaturas ativas e inadimplência; Conta Azul e Omie têm relatório de contratos ativos e faturamento recorrente; o piso fica atendido (MRR, churn, atraso, por plano e cliente); renovações e reajustes à frente são o diferencial. **Decisões do maintainer (confirmar com o PO):** MRR conta só `Active` (suspensas à parte); churn por valor, não por quantidade; histórico reconstruído de 12 meses. | Claude |
| 30/11/2026 | 0.3 | **Revisão antes de codar.** *Arquitetura:* o painel é do próprio Commercial (lê as suas tabelas `contract_subscriptions`, `subscription_adjustments` e `subscription_changes` num carregador de três consultas); fora do módulo só por contrato público: `IOverdueReader` (Finance) para o atraso e `IParties.FindManyAsync` para o nome, uma chamada por lista; nenhuma tabela de outro módulo. O `ISubscriptionReader` citado no CA 5 é o contrato que o Finance usa para cobrar e não traz histórico: o painel não passa por ele (o histórico mora no Commercial). Nova leitura pública `IRecurringRevenueReader` (última fotografia e MRR do contrato) para o painel do proprietário e a EXE-07 (CA 9). *Segurança:* rota no grupo `RequireModule("subscriptions")` com `subscriptions.view` (403 `forbidden`; desligado, `module_not_released`); atraso e inadimplência só com `finance.view` (sem ela, nulos e a coluna some); IDOR: tudo do tenant da requisição, `partyId` de outro tenant devolve vazio; exportação sem CPF/CNPJ nem e-mail, CSV seguro (`SafeCsv`) e auditada com os filtros. *Desempenho:* sem N+1 (três consultas fixas, degraus e suspensões carregados de uma vez, sem `IN` com 10 mil ids); cálculo em memória da série de 12 meses; tabela paginada no servidor; teste de carga com 10 mil assinaturas abaixo de 1 s. *UX:* carregando (esqueleto), vazio com "Criar o primeiro plano", erro com "Tentar de novo"; `<Dica>` em MRR, ARR, churn e inadimplência; gráficos Recharts só com tokens e `tabular-nums`, tabela alternativa (no celular, aberta por padrão), cartões empilham e a tabela vira cartões; cada item das próximas leva à ação; clicar no cliente filtra. *Benchmark:* ChartMogul e Baremetrics separam MRR em novo, expansão, contração, churn e reativação, com ARR, ARPA (ticket médio) e churn de receita; o painel do Asaas mostra assinaturas ativas, recebido e inadimplência. O piso fica atendido (MRR, novo, expansão, contração, churn, ARR, inadimplência e ticket médio) e "Próximas renovações e reajustes" com a ação é o diferencial. | Claude |
| 30/11/2026 | 1.0 | **Implementada.** `RecurringRevenue` (Domain, função única, pura) com o preço da competência pelo mesmo `BillableSubscription.AmountFor` da cobrança; `RecurringRevenueLoader`, `RecurringRevenueService` (`GET /api/v1/subscriptions/revenue` e `/export`), `MrrSnapshotService` + `MrrSnapshotJob` (06:30, por tenant com `tenantId`, `ON CONFLICT (snapshot_date)`), migration `MrrSnapshotsRec01f`. Tela `/app/assinaturas` (Assinaturas volta ao menu, ainda escondida até a primeira assinatura), ajuda `comercial-receita-recorrente.md`. **Decisões tomadas sem o PO (as mais seguras, a confirmar):** (1) **por competência** (decisão do PO de 30/11): a assinatura conta com a mensalidade do mês a que ela se refere, depois do início e da carência e até a última competência cobrada; a cancelada no aviso prévio continua no MRR até o fim e sai como churn no mês seguinte (o CA 1 dizia "só `Active`": vale para a suspensa, que sai do MRR na primeira competência com vencimento depois da suspensão, a mesma regra do piso da retomada); (2) churn por valor = MRR perdido ÷ MRR do fim do mês anterior; suspensão é movimento próprio ("suspensas") e a retomada é "reativação"; suspensa que depois foi cancelada sem voltar conta como churn no mês em que parou; (3) colunas da `mrr_snapshots`: `new/expansion/contraction/churn/paused/reactivation_mrr` no lugar de `new/lost/adjust/change_mrr` (o benchmark separa expansão de contração; reajuste e troca entram nas duas pelo sinal); (4) atraso só com `finance.view` (o CA 6 pedia "valores só para quem pode ver"); (5) cancelada junto com o contrato (COM-04b) sem data de fim: sai no mês do cancelamento, ou fica fora da receita sem data nenhuma; (6) filtro de plano pelo plano da competência; (7) o cartão "MRR" do painel do proprietário (`GET /api/v1/dashboard/cards/mrr`, `subscriptions.view`) lê a fotografia diária: só aparece depois da primeira fotografia do tenant (job das 06:30), por isso a Konebras nunca o vê; (8) menu: o módulo se chama "Assinaturas" no catálogo e leva à tela "Receita recorrente" (renomear o módulo mudaria os grupos). | Claude |
| 30/11/2026 | 1.1 | **Revisão de segurança (correções).** *A1:* `MrrSnapshotJobs.cs` entrou na `BulkWriteAllowlist` (INSERT … ON CONFLICT (snapshot_date) em `commercial.mrr_snapshots`, projeção derivada e idempotente por data). *M1:* `/export` com rate limit próprio (`revenue-export`, 10 por minuto por usuário e tenant; não havia política de exportação para reutilizar), teto de 50.000 linhas (acima disso, 422 "refine o filtro") e o CSV codificado num buffer só, no tamanho exato (`SafeCsv.Bytes` sem o array intermediário nem a cópia do BOM). *M2:* a lista de assinaturas do painel fica em cache de 60 s por tenant (`IMemoryCache`, chave com o id do tenant, `Commercial:RecurringRevenueCache:Seconds`); **invalidação só pelo prazo** (decisão: o painel é de leitura e pode ficar até 60 s atrás de uma mudança; não há gancho de invalidação nas escritas). A checagem de `finance.view` e a leitura do atraso ficam fora do cache. *B2:* filtro `plan` limitado a 120 caracteres (acima, 422), porque vai para a auditoria da exportação. *B1:* o nome do cliente segue o padrão da lista de contratos (`TradeName ?? LegalName`, sem CPF/CNPJ); sem mudança de código. | Claude |
