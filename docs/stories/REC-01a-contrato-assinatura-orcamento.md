# REC-01a — Item recorrente no orçamento, contrato com assinatura, PDF e aprovação sem projeto

| Campo | Valor |
|---|---|
| ID | REC-01a |
| Título | Plano = item de Serviço marcado recorrente (`IItems`); condições da assinatura no item do orçamento (mensalidade, dia de vencimento, início por data ou evento, fidelidade, meses de carência, 1º mês cheio ou proporcional, índice de reajuste, multa de rescisão, aviso prévio); aprovação que gera contrato + assinatura (`Scheduled`/`Active`), sem projeto quando só há itens recorrentes; ativação por evento (entrega, aceite, etapa); PDF do orçamento e do contrato com plano e mensalidade; conclusão do contrato olhando a assinatura |
| Tamanho | M |
| Status | Done (28/11/2026) |
| Requisitos | [Proposta](../produto/execucao-pos-contrato.md) §4.3 e §7.1 · [Custo e preço](../produto/produto-custo-preco.md) §8 (assinatura) · PRD COML-1, COML-6, PRJ-6 · COM-01a/b, COM-04a/b · PRC-00 · EXE-05a · R-SEC-5 · decisões do PO de 27/11/2026 (backlog, "Pós-go-live") |
| Dependências | PRC-00 (busca de item, `IItems`), EXE-05a (`TriggerEvent.StageCompleted`, `IProjectMilestoneReached.StageCode`), COM-04a/b (contrato e snapshot), COM-01b (editor de condições) |
| Bloqueia | REC-01b a REC-01f; EXE-07 (parte da assinatura) |
| Ordem de execução | 1 de 6 da REC-01 |

## User story
Como **vendedor de serviço**, quero **vender um plano mensal no orçamento e, ao aprovar, ter o contrato e a assinatura prontos**, para **a mensalidade começar na data certa sem eu abrir projeto nem lembrar de cobrar.**

## Contexto e referências
- Decisões do PO (27/11/2026): contrato só de mensalidade **não cria projeto**; plano = item de **Serviço** marcado recorrente, escolhido pela busca da PRC-00; 1º mês: cheio (padrão) ou proporcional, por contrato; reajuste por índice do contrato (IPCA, IGP-M, % fixo ou sem reajuste).
- `quote_items.kind` hoje: `Equipment/Product/Service`. A assinatura **não** vira um quarto `kind`: é um item `Service` cujo `item_id` aponta para um item recorrente; as condições ficam em tabela própria (um orçamento pode ter vários planos e marcos de setup juntos).
- Contratos são snapshot imutável na aprovação (`contracts.snapshot`); as condições da assinatura congelam junto (mudança depois só por aditivo: REC-01e e REC-01d).
- Módulo novo no `ModuleCatalog`: **`subscriptions`** (Assinaturas), nas cinco camadas dentro de `Commercial` (decisão do maintainer: não criar projeto de módulo próprio; o Finance cobra, o Commercial é dono da assinatura).

## Critérios de aceite

**Plano e orçamento**
1. **Dado** um item de Serviço, **quando** `inventory.edit` marca "Cobrança recorrente (assinatura)", **então** `items.is_recurring = true` e `IItems` expõe o campo; item com movimento de estoque ou de tipo diferente de Serviço não pode ser marcado (422 em PT-BR); desmarcar não afeta assinaturas já criadas (snapshot).
2. **Dado** o orçamento em rascunho, **quando** busco o item (PRC-00) e escolho um recorrente, **então** a linha vira "Assinatura": quantidade fixa 1, valor = **mensalidade** (da tabela de preço do cliente ou da padrão quando o plano tem produto no Catálogo; senão digitada; com a PRC-03, sugerida pela ficha) e abre o bloco "Condições da assinatura" com valores padrão preenchidos (próximo passo propositivo): dia de vencimento = 10 (parâmetro do tenant), início = "na aprovação", fidelidade = 12 meses, carência = 0, 1º mês = "cheio", reajuste = "IPCA", aviso prévio = 30 dias.
3. **Dado** as condições, **quando** salvo, **então** valido: mensalidade > 0; dia de 1 a 28 (dias 29 a 31 recusados para evitar mês curto; decisão do maintainer, confirmar com o PO); fidelidade 0 a 60; carência 0 a fidelidade; início por data ≥ hoje ou por evento (`Delivered`, `TechnicalAcceptance`, `StageCompleted` + letra da etapa do modelo escolhido, mesmas regras e rótulos da EXE-05a); evento só se o orçamento tem projeto (itens de marco); multa de rescisão % (0 a 100) obrigatória quando fidelidade > 0, sugerida a 30% e marcada "A confirmar com o jurídico".
4. **Dado** um orçamento com marcos (setup) **e** assinatura, **quando** edito, **então** os dois blocos convivem: a soma dos marcos fecha 100% do valor **não recorrente** e a mensalidade não entra nessa soma; o total do orçamento mostra "à vista/marcos" e "mensalidade" em linhas separadas, sem somá-los.
5. **Dado** vários planos no mesmo orçamento, **quando** aprovo, **então** cada plano vira uma assinatura própria, cobrada por título próprio (decisão do maintainer, confirmar com o PO).

**Aprovação, contrato e projeto**
6. **Dado** um orçamento **só com itens recorrentes**, **quando** aprovo (`quotes.approve`, regras atuais de 2FA e aprovação), **então** gera contrato (`contracts`, mesmo `number` ORC/CTR, sem `project_id`), uma `contract_subscriptions` por plano e **nenhum** projeto, orçado, marco ou título de marco.
7. **Dado** um orçamento **misto**, **quando** aprovo, **então** o contrato gera o projeto e os marcos como hoje (COM-04/05, EXE-05a) e as assinaturas junto; a assinatura com início por evento fica `Scheduled` até o evento.
8. **Dado** assinatura com início "na aprovação" ou por data, **quando** a data chega (job diário, REC-01b) ou já passou, **então** vai a `Active`; **dado** início por evento, **quando** chega `IProjectMilestoneReached` (ou `ProjectStageCompleted`) do projeto do contrato com o gatilho certo, **então** vai a `Active` com `started_on` = data do evento, uma vez só (evento repetido ou fora de ordem não muda `started_on`; consumidor idempotente por `(subscription_id, trigger)`).
9. **[Arquitetura]** Cada consumidor roda no tenant do evento (`tenantId` no outbox), pelo contrato público `Commercial.Contracts`; nenhum módulo lê tabela de outro. Evento novo: `SubscriptionActivated` `{ subscriptionId, contractId, partyId, startedOn }` (sem nome nem e-mail).
10. **Dado** o contrato só de assinatura, **quando** consulto, **então** ele mostra "Sem projeto" e a assinatura; a conclusão do contrato (`Completed`) passa a ser: sem projeto aberto **e** todas as assinaturas `Ended` ou `Cancelled`; contrato com projeto e assinatura só conclui quando os dois acabam (regressão: contrato só de fabricação conclui como hoje; Konebras sem mudança).

**Documento**
11. **Dado** um orçamento ou contrato com assinatura, **quando** gero o PDF, **então** ele traz o bloco "Assinatura" (plano, mensalidade, vencimento, início, fidelidade, carência, 1º mês, reajuste, multa e aviso prévio em linguagem clara) junto com os marcos; sem assinatura, o PDF não muda byte a byte (teste).

**Segurança e acesso**
12. **[Segurança]** Permissões novas no `ModuleCatalog` por seed: `subscriptions.view`, `subscriptions.edit`, `subscriptions.approve`, `subscriptions.cancel` (a última, ação específica, usada nas REC-01d/e). Aprovar o orçamento continua `quotes.approve`; ninguém concede o que não tem; Proprietário tem tudo.
13. **[Segurança]** Toda rota de assinatura confere o contrato **e** o tenant: assinatura de outro contrato/tenant na rota = 404 (IDOR); sem `subscriptions.view` não vê valores; recurso desligado: 403 `module_not_released`. Teste de varredura (`EndpointAuthorizationTests`) cobre as rotas novas sem teste novo de padrão.
14. **Dado** o perfil `factory` (Konebras) sem nenhum item recorrente, **então** nada muda na tela, no PDF, nos eventos e nos números (regressão); o módulo `subscriptions` fica oculto no menu até existir a primeira assinatura.

## Permissões, eventos e tabelas
- **Permissões:** acima. **Eventos (`Commercial.Contracts`):** `SubscriptionActivated`.
- **Tabelas (schema `commercial`, migration `SubscriptionsRec01a`):** `quote_subscriptions` (`quote_item_id` único, mensalidade, `due_day`, `start_mode` Approval/Date/Event, `start_date`, `trigger_event`, `trigger_stage_code`, `fidelity_months`, `free_months`, `first_month_mode` Full/Prorated, `adjustment_index` Ipca/IgpM/Fixed/None, `adjustment_fixed_pct`, `early_cancel_fee_pct`, `notice_days`); `contract_subscriptions` (as mesmas condições congeladas + `contract_id`, `party_id`, `item_id`, `plan_name`, `monthly_amount numeric(18,2)`, `status` Scheduled/Active/Suspended/Cancelled/Ended, `started_on`, `adjustment_base_date`, `source` Quote/Migration, versão otimista); `items.is_recurring` (Inventory). Auditoria ligada (`IAuditable`), soft delete só em rascunho.

## Telas e estados
- Orçamento: bloco "Condições da assinatura" (cartão no celular, uma coluna); chip "Assinatura"; resumo "Mensalidade R$ x, vence dia 10, início na aprovação". Contrato: aba "Assinatura" (leitura) com situação (chip `Agendada`, `Ativa`, `Suspensa`, `Cancelada`, `Encerrada`) e a regra de início ("Começa quando o projeto for aceito").
- Estados: carregando (esqueleto), vazio ("Nenhum plano neste orçamento. Adicionar plano"), erro de validação por campo em PT-BR. Próximo passo após aprovar: "Ver assinatura" e, se faltar contato de cobrança do cliente (CAD-01a), alerta "Cadastre o e-mail de cobrança de {cliente} para enviar os boletos" que leva direto ao cadastro (UX-02, quando existir).
- Verbos: "Salvar condições", "Aprovar orçamento", "Assinatura criada". **Ajuda:** `Ajuda/comercial-orcamento-assinatura.md` e `Ajuda/comercial-contrato-assinatura.md` com `<Dica>` em carência, 1º mês proporcional e multa.

## Plano de testes
- **Unidade:** validações das condições; máquina `Scheduled → Active`; regra de conclusão do contrato.
- **Integração (Testcontainers):** aprovação só recorrente (sem projeto), mista, início por evento idempotente e fora de ordem; IDOR; 403 sem recurso; PDF sem assinatura inalterado; regressão `factory`/Konebras.
- **Front (Vitest):** bloco de condições, totais separados, estados vazio/erro.

## Tarefas
- [x] `items.is_recurring` + `IItems`; migration `SubscriptionsRec01a`; seed `subscriptions.*` no `ModuleCatalog`.
- [x] `SubscriptionTerms` (domínio, validações) e `QuoteSubscriptionService`; aprovação do orçamento (só recorrente, mista); consumidores de evento de início.
- [x] Condição de conclusão do contrato; PDFs (`QuotePdfModel`, `ContractPdfModel`); OpenAPI e Orval.
- [x] Front, ajuda, `03-modelo-dados`, `04-fluxos-estados` (máquina da assinatura); ADR da assinatura (número livre na hora de escrever).

## Dev Notes
- Reaproveitar `MilestoneTriggerPolicy` e os rótulos por tipo da EXE-05a para o início por evento; consumidor no mesmo estilo do `ContractSignedConsumer`. `ContractPdfModel` e o snapshot ficam em `Commercial.Application`.

## Fora do escopo
- Geração de título, boleto e e-mail (REC-01b); migração (REC-01c); reajuste (REC-01d); aditivo, suspensão, cancelamento (REC-01e); painel (REC-01f); NFS-e mensal (etapa seguinte, depende da NFS-e da prefeitura no Emissor); cartão de crédito e Pix recorrente.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 28/11/2026 | 0.1 | Story escrita a partir do item REC-01 do backlog e das decisões do PO de 27/11/2026; REC-01 dividida em seis (a a f). | Claude |
| 28/11/2026 | 0.2 | **Revisão (arquitetura, segurança, UX, benchmark).** *Arquitetura:* Commercial é dono da assinatura; Finance só cobra, pelo contrato `Commercial.Contracts` (REC-01b); evento sem dado pessoal; consumidores idempotentes por tenant. *Segurança:* `subscriptions.*` no padrão `modulo.acao` (`cancel` específica para segregação); IDOR por contrato; sem `view` não vê valor. *UX:* condições já preenchidas, totais separados, alerta que leva ao cadastro. *Benchmark (Conta Azul, Omie, Nibo, Vindi, Asaas, Iugu):* o piso tem plano, vencimento fixo, período de teste/carência, pró-rata no 1º ciclo, reajuste e multa; entram aqui carência e pró-rata; cartão/retentativa ficam de fora (só boleto/Pix do Inter). **Decisões do maintainer (confirmar com o PO):** dia de vencimento de 1 a 28; um título por plano; multa sugerida de 30% "a confirmar com o jurídico"; módulo `subscriptions` dentro de Commercial. | Claude |
| 28/11/2026 | 1.0 | **Implementada.** Migrations `SubscriptionsRec01a` (tenant: `quote_subscriptions`, `contract_subscriptions`, `items.is_recurring`; só acréscimo) e `SubscriptionsModuleInPlans` (catálogo: módulo em todos os planos, liberado nos tenants Fábrica/Serviços). ADR 0056. **Decisões tomadas sem o PO (opção mais segura):** (1) mensalidade sugerida pela tabela padrão do Catálogo, porque não existe tabela de preço por cliente; (2) início "na aprovação" = data em que se aprova no sistema (não a data de assinatura informada), para não gerar cobrança retroativa; (3) contrato só de planos não publica `ContractSigned` (nada para o Finance gerar); (4) cancelar o contrato cancela a assinatura que não acabou, sem multa nem título (multa é da REC-01e); (5) módulo `subscriptions` nos perfis Fábrica e Serviços, sempre fora do menu nesta story (`menu: false`; o painel é da REC-01f) e "aguardando configuração" até a primeira assinatura; (6) dia padrão de vencimento no parâmetro `subscriptions.default_due_day` (`commercial.parameters`, 10 sem valor), sem tela nesta story; (7) a mensalidade da linha aparece para quem tem `quotes.view` (é o preço da linha); as condições e as assinaturas do contrato exigem `subscriptions.view`, e sem ela os planos saem do snapshot e do PDF do contrato; (8) salvar condições exige também `quotes.edit`; (9) linha cujo item deixou de ser recorrente perde as condições no rascunho; (10) alerta "Cadastre o e-mail de cobrança" pelo contato de cobrança do cadastro (`IParties.BillingContactAsync`). **Fica para depois:** conclusão automática do contrato só de assinatura (o gatilho de `Ended`/`Cancelled` é da REC-01e; a regra já está no domínio e no consumidor de conclusão); a edição das etapas do projeto não confere assinaturas com início "ao concluir a etapa" (área da EXE-03c). | Claude |
