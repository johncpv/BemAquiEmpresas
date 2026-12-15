# EXE-07 — Resultado do contrato

| Campo | Valor |
|---|---|
| ID | EXE-07 |
| Título | Aba "Resultado" no contrato, com projeto e assinatura juntos: receita contratada (marcos + aditivos + mensalidades emitidas), faturada, recebida, a receber e vencida, custo do projeto (realizado e projetado), margem prevista × atual e MRR do contrato; filtro por tipo (Fabricação/Serviço) no "Resultado por projeto" do painel do proprietário |
| Tamanho | M |
| Status | Done (30/11/2026) |
| Requisitos | [Proposta](../produto/execucao-pos-contrato.md) §7.4 · Backlog EXE-07 · DSH-02 (`ProjectMarginCalculator`, um cálculo só) · DSH-01b (Resultado por projeto) · REC-01f CA 9 (`IRecurringRevenueReader`) · COM-04b (parcelas do contrato) · REC-01b/01c (títulos da assinatura) · R-SEC-5 |
| Dependências | EXE-04a (custo das horas no projeto), REC-01a, REC-01f |
| Bloqueia | — |

## User story
Como **proprietário** (ou gestor com acesso ao custo e ao financeiro), quero **ver num lugar só quanto um contrato vale, quanto já faturei e recebi, quanto custou e qual a margem**, somando o projeto e a assinatura, para **saber se o contrato dá dinheiro sem montar planilha.**

## Critérios de aceite

**Aba Resultado**
1. **Dado** um contrato e `projects.view` + `finance.view`, **quando** abro a aba **"Resultado"**, **então** vejo, por origem (**Marcos** e **Assinatura**) e no total: **contratada** (marcos = valor vigente do contrato, com aditivos aprovados; assinatura = soma dos títulos de assinatura emitidos e não cancelados, mensalidade, proporcional, multa e diferença), **faturada** (títulos emitidos, fora `Planned` e `Cancelled`; marco "recebido antes da implantação" conta como faturado e recebido), **recebida** (soma das baixas), **a receber** (faturada − recebida) e **vencida** (saldo dos títulos vencidos antes de hoje).
2. **Dado** o mesmo título nos dois lados (título do contrato migrado para a assinatura, REC-01c), **então** ele conta uma vez só (pelo id do título, na origem Marcos).
3. **Dado** `projects.view_cost`, **então** vejo também o **custo** (o do projeto do contrato, pelo mesmo cálculo da aba Custos do projeto, DSH-02: orçado, realizado e projetado, e as naturezas com valor) e a **margem prevista × atual**: prevista = contratada − custo orçado; atual = contratada − custo projetado (realizado + o que falta); valor e %, sobre a contratada; desvio em pontos percentuais. Projeto sem orçamento de custo: prevista "Sem orçamento de custo" (null). **Sem** `projects.view_cost`: a API não manda nenhum número de custo nem de margem (`cost` nulo) e a tela mostra o aviso "Custo e margem exigem a permissão de ver custo".
4. **Dado** contrato só de assinatura (sem projeto), **então** o custo é 0 com o aviso "Contrato sem projeto: não há custo direto lançado" e a margem atual = contratada (decisão 2).
5. **Dado** `subscriptions.view` e contrato com assinatura, **então** vejo o **MRR do contrato** na competência atual pelo `IRecurringRevenueReader.ContractMrrAsync` (o mesmo cálculo do painel da REC-01f) e o ARR (× 12). Sem a permissão (ou sem assinatura), `mrr` nulo e o cartão some.
6. **Dado** os números, **então** o total = Marcos + Assinatura em cada coluna (fecha), e o painel mostra a data/hora do cálculo.
7. **Dado** a tela, **então** tem estados de carregando (esqueleto), erro ("Não foi possível calcular o resultado." + "Tentar de novo") e vazio (contrato sem nenhum título ainda: "Nenhum título emitido ainda" com o próximo passo "Ver marcos", e os números contratados aparecem); margem atual abaixo da prevista leva à aba Custos do projeto ("Ver custos do projeto"); vencido > 0 leva ao contas a receber filtrado pelo cliente ("Cobrar vencidos"); `tabular-nums`; no celular os cartões empilham e a tabela vira lista.
8. **Dado** usuário sem `finance.view`, **então** a aba não aparece e a API responde 403 `forbidden`; módulo `finance` não liberado, 403 `module_not_released`.

**Filtro por tipo no Resultado por projeto**
9. **Dado** o tenant com o recurso `projects.service_execution` (perfil Serviços), **quando** abro Visão geral → "Resultado por projeto", **então** há o filtro **Tipo** (Todos, Fabricação, Serviço; valores `fabricacao`/`servico`, os mesmos da lista de projetos) que filtra a lista e os totais e entra na chave do cache do painel; valor fora da lista, 422. Tenant sem o recurso: o filtro não aparece (e o parâmetro é ignorado na tela).

**Segurança e acesso**
10. **[Segurança]** Três camadas: rota no módulo `projects` com `projects.view` **e** no módulo `finance` com `finance.view` (o mesmo par das parcelas); custo e margem só com `projects.view_cost` (conferido no serviço, sem custo no DTO sem ela); MRR só com `subscriptions.view`. IDOR: contrato de outro tenant ou inexistente → 404 `contract_not_found` (lido pelo `TenantDbContext` do request). Sem dado pessoal: a resposta não traz documento, e-mail nem nome de quem aceitou; só números, o número e o nome do projeto. Leitura, sem escrita: sem auditoria nova (não exporta).
11. **[Arquitetura]** O Commercial lê só as suas tabelas e contratos públicos: parcelas pelo `IReceivables.ForContractAsync` (Finance), títulos da assinatura pelo novo `ISubscriptionTitles.TitlesAsync(subscriptionIds)` (Finance; uma consulta para todas as assinaturas do contrato), custo pelo `IProjectMargins` (cálculo único DSH-02), MRR pelo `IRecurringRevenueReader`. A soma fica numa função pura `ContractResultCalculator` (Domain), testada uma vez. Número fixo de consultas por contrato (sem N+1).

**Regressão Konebras**
12. **Dado** a Konebras (fábrica, sem assinatura), **então** a aba "Resultado" do contrato aparece para quem já vê parcelas (com `finance.view`) com só a origem Marcos, sem MRR, e nada mais muda no contrato; o "Resultado por projeto" não ganha o filtro Tipo e devolve os mesmos números de antes (teste de regressão: sem `kind`, mesma lista).

## Permissões, eventos e tabelas
- **Permissões:** nenhuma ação nova. `projects.view` + `finance.view` (rota), `projects.view_cost` (custo e margem), `subscriptions.view` (MRR).
- **Eventos:** nenhum. **Tabelas:** nenhuma; **sem migration**.
- **Contrato público novo:** `ISubscriptionTitles` (Finance.Contracts) com `SubscriptionTitle` (id do título, assinatura, competência, tipo, situação, vencimento, valor, pago).

## Telas e estados
- Contrato → aba **"Resultado"** (entre "Itens e marcos" e "Assinatura"), só com `finance.view`.
- Cartões: Contratada, Faturada, Recebida, A receber (vencido em vermelho); com custo: Custo projetado, Margem prevista × atual (chip "abaixo da prevista" em âmbar); com assinatura: MRR e ARR. Tabela por origem (Marcos, Assinatura, Total).
- Visão geral → Resultado por projeto: filtro "Tipo" (só perfil Serviços).
- **Ajuda:** `Ajuda/comercial-contrato-resultado.md` (rota do contrato, aba `resultado`); `<Dica>` em Contratada, Faturada, Margem prevista, Margem atual e MRR; seção "Filtro por tipo" na ajuda do Resultado por projeto.

## Plano de testes
- **Unidade (`ContractResultRulesTests`):** soma por origem, título repetido conta uma vez, planejado e cancelado fora da faturada, recebido antes da implantação, vencido, margens (sem orçamento → null, sem projeto → custo 0), total fecha.
- **Integração (Testcontainers, `ContractResultTests`):** contrato com projeto e parcelas pagas parcialmente: contratada, faturada, recebida e custo do projeto batem; sem `projects.view_cost` não vem custo; sem `finance.view` 403; contrato de outro tenant 404; filtro `kind` no Resultado por projeto (serviço só traz o de serviço; sem `kind` igual ao antes; valor inválido 422).
- **Front (Vitest):** aba só com `finance.view`; cartões de custo só com `projects.view_cost`; vazio e MRR.
- Sem teste de padrão novo (`EndpointAuthorizationTests` varre a rota).

## Benchmark de mercado (piso)
- **Omie** e **Conta Azul**: resultado por projeto/centro de custo (receita × despesa) e relatório de contratos ativos com faturamento recorrente. **TOTVS/Sankhya**: rentabilidade do contrato (receita realizada × custo apropriado). **Vindi/Iugu/Asaas**: por assinatura, recebido, em aberto e inadimplência; MRR por cliente.
- **Piso atendido:** contratado × faturado × recebido × em aberto × vencido, custo e margem por contrato, MRR do contrato. **Diferencial:** projeto e assinatura juntos no mesmo contrato, margem prevista × atual (projetada com os custos reais e o que falta) e alertas que levam à ação.

## Fora do escopo
- Custo lançado direto no contrato sem projeto (exigiria `contract_id` no título a pagar; decisão 2). Série mês a mês do contrato (já existe por projeto no DSH-01b). Exportação. Receita por nota fiscal (o "faturado" aqui é por título, como o DRE gerencial antes das notas).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 30/11/2026 | 0.1 | Story escrita a partir do backlog (EXE-07) e da proposta §7.4. | Claude |
| 30/11/2026 | 0.2 | **Revisão antes de codar (arquitetura, segurança, UX, desempenho).** *Arquitetura:* sem tabela nova; os títulos da assinatura moram no Finance (`subscription_invoices` + `receivables` sem `contract_id`), então entra o contrato público `ISubscriptionTitles` (uma consulta para todas as assinaturas do contrato, sem N+1); custo pelo `IProjectMargins` (não duplica o DSH-02); MRR pelo `IRecurringRevenueReader` (REC-01f CA 9); soma em função pura no Domain. *Segurança:* rota com `projects.view` + `finance.view` (faturado e recebido são dado financeiro), custo e margem só com `projects.view_cost` (o DTO de custo vem nulo, não zerado, para não vazar "0"), MRR só com `subscriptions.view`; 404 fora do tenant; sem dado pessoal; sem exportação. *UX:* cartões + tabela por origem, estados, alertas que levam à ação, `<Dica>` nos termos que confundem, celular em pilha. *Desempenho:* consultas fixas por contrato (contrato, projeto, aditivos, marcos, parcelas, assinaturas, títulos, margem do projeto, MRR), sem cache (é uma tela de um contrato). *Benchmark* registrado acima. **Decisões tomadas sem o PO (a opção mais segura, a confirmar):** (1) rota exige `finance.view` além de `projects.view` (sem ela a aba some), em vez de mostrar receita a quem não vê o financeiro; (2) "custos lançados no contrato" = os custos do projeto do contrato (títulos a pagar com projeto, horas, baixas e notas): o título a pagar não tem `contract_id` e criar o vínculo seria migration e mudança no Finance sem caso real; contrato só de assinatura mostra custo 0 com o aviso; (3) **faturada = títulos emitidos** (fora `Planned` e `Cancelled`), não nota fiscal, a mesma régua do DRE gerencial "provisório"; (4) **margem atual = contratada − custo projetado** (a mesma "projetada com os custos reais" do painel do proprietário e da aba Custos), não sobre o recebido; prevista = contratada − orçado; (5) mensalidades contratadas = **títulos emitidos** da assinatura (inclui multa e diferença; cortesia sem título fica fora), como pede o backlog, e não a projeção da fidelidade; (6) título migrado conta uma vez só (pela origem Marcos); (7) MRR na competência do mês corrente (hoje em `America/Sao_Paulo`); (8) filtro Tipo só para o perfil Serviços, valores `fabricacao`/`servico` como na lista de projetos; inválido → 422. | Claude |
| 30/11/2026 | 1.0 | **Implementada.** `ContractResultCalculator` (Domain, pura), `ContractResultService` (`GET /api/v1/contracts/{id}/result`, `projects.view` + `finance.view`; custo com `projects.view_cost`; MRR com `subscriptions.view`), `ISubscriptionTitles` (Finance, no `SubscriptionChargesService`), filtro `kind` no `ProjectResultsService` (DSH-01b) com a chave do cache. Front: aba "Resultado" (`ContractResultTab.tsx`), filtro Tipo no Resultado por projeto; ajuda `comercial-contrato-resultado.md` e seção "Tipo" no `painel-resultado-por-projeto.md`; doc 03. Sem migration. **Testes:** `ContractResultRulesTests` (2), `ContractResultTests` (integração: somas, título migrado uma vez, custo e margem, sem custo sem `projects.view_cost`, 403 sem `finance.view`, 404 de outro tenant, regressão Konebras no tenant B), `OwnerPanelTests` (filtro `kind` e regressão sem ele), `OpenApiDocumentTests` e `EndpointAuthorizationTests`: 23/23; `HelpFilesTests` e `CompositionRulesTests`: 10/10; Vitest (contratos, painel e ajuda): 48/48; lint, tsc e build ok. | Claude |
| 30/11/2026 | 1.1 | **Revisão de segurança.** *M1:* sem `subscriptions.view`, `subscriptionRevenue` vem nulo e `subscriptions` traz só a contagem (mesma regra do `ContractService.GetAsync`, que tira a assinatura do snapshot); o `total` continua somando tudo, porque a rota já exige `finance.view`. O front esconde a linha Assinatura, mantém o Total e mostra "Assinatura: sem acesso"; ajuda atualizada. Teste de integração no `ContractResultTests` e Vitest. *B1:* `ISubscriptionTitles.TitlesAsync` passa a exigir o `partyId` e filtra `SubscriptionInvoice.PartyId` além dos ids: id de assinatura de outro cliente volta vazio. *B2:* `.Take(5_000)` nos ids distintos e nos títulos do `TitlesAsync` e no `ReceivablesContract.ForContractAsync`, no padrão do `ForProjectsAsync`. *B3:* sem ação. | Claude |
