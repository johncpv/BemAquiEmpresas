# MKT-00l0 — Características por origem de título: uma tabela no lugar das listas espalhadas

| Campo | Valor |
|---|---|
| ID | MKT-00l0 |
| Título | As regras que dependem da origem de um título a receber (entra na régua de cobrança? conta como atraso? reconhece receita pelo título? pode ser cancelado à mão? aparece em qual filtro? com qual rótulo?) saem das listas espalhadas pelo Financeiro e pelo front e passam a morar numa tabela única, com teste exaustivo, **sem mudar o resultado de nenhuma origem existente** |
| Tamanho | P |
| Status | Done (implementada em 08/12/2026) |
| Requisitos | [Revisão independente](../integracoes/marketplaces/05-revisao.md) §2.2 e §4 (arquitetura 11) · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §5 (Tarifas e título) · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §4 e §10 · ADR 0019 §14 (origem de título) · stories VND-01, VND-02a, CX-03, REC-01b, FIN-00 |
| Dependências | MKT-000 (preparação). Nenhuma outra: é só Financeiro e front, sem o módulo de canais |
| Bloqueia | MKT-00l (a origem nova entra como **uma linha** da tabela) |
| Repositórios | ERP |
| Ordem / Marco | Entrega M2 — Pedidos e resultado previsto (antes da MKT-00l) |

> **Texto de tela.** Nenhum texto de tela muda. Os rótulos de origem que hoje aparecem no PDF do título, nas listas e nos filtros continuam os mesmos, letra por letra.

## User story
Como **quem mantém o Financeiro**, quero **que tudo o que depende da origem de um título esteja num lugar só e que o teste acuse a origem que ficou sem resposta**, para **a origem nova do pedido do canal (e a próxima) não virar receita em dobro nem inadimplência falsa por alguém ter esquecido uma das listas**.

## Contexto (conferido no código em 03/12/2026)
A origem é o enum `DocumentOrigin`, com 15 valores, de `Manual` a `Subscription` (`src/BuildingBlocks/BemAqui.SharedKernel/DocumentOrigin.cs:10-59`). No título a receber, ela é decidida em mais de dez lugares, cada um com a sua lista:

| # | O que decide | Onde | Lista de hoje |
|---|---|---|---|
| 1 | "Título de venda": nasce e muda pelas vendas | `Finance.Domain/Receivable.cs:105` (`IsFromSales`) | `Sale`, `CardSettlement` |
| 2 | Quais origens o gravador de título de venda aceita | `Finance.Application/SaleReceivableWriter.cs:27` | `Sale`, `CardSettlement` (as outras são recusadas) |
| 3 | Receita reconhecida pelo título (DRE) | `TitleRevenueRecognition.cs:62-64` | fora: `Opening`, `Sale`, `CardSettlement`, `SalesOrder`, `Subscription` |
| 4 | Implantação fora do DRE | `Finance.Domain/Dre.cs:289` e `:292`; `DreService.cs:139`; `DreService.Changes.cs:69` | fora: `Opening` |
| 5 | Régua de cobrança | `Finance.Domain/CollectionRules.cs:44` (`OriginCovered`) e, repetida em consulta, `Collection/CollectionPlanner.cs:41` | dentro: `Manual`, `Contract`, `Subscription` |
| 6 | Atraso, atraso por projeto e aviso de vencidos | `AgingService.cs:43`, `AgingService.Projects.cs:14`, `AgingService.Notice.cs:19` | fora: só `CardSettlement` |
| 7 | Cancelar à mão | `ReceivableService.Commands.cs:182-191` (e `:204`, `:220` para contrato e implantação) | recusado: `Sale`, `CardSettlement`, `SalesOrder`; `Contract` só com o contrato cancelado |
| 8 | Mudar o valor à mão | `ReceivableService.Commands.cs:96` | recusado: `Contract` |
| 9 | Filtro "Origem" da lista e visão padrão | `ReceivableService.cs:92-104` | "vendas" = `Sale`, `CardSettlement`, `SalesOrder`; "cartoes" = `CardSettlement`; visão padrão esconde `CardSettlement` |
| 10 | Baixa de vários títulos por um depósito | `Reconciliation/ReconciliationService.Cards.cs:34` e `:79` | só `CardSettlement` |
| 11 | Pontualidade do cliente | `PaymentStatsService.cs:40`, `:74` e `:92` | fora: `Opening` |
| 12 | Rótulo no PDF do título | `Documents/TitlePdf.cs:65-80` | 12 rótulos; `Sale`, `CardSettlement` e `SalesOrder` **caem no nome do enum, em inglês** (`:79`) |
| 13 | Exportação ("É de implantação?") | `Exports/FinanceExports.cs:379` | `Opening` |
| 14 | Mapas do front | `src/Web/src/pages/finance/receivables/receivables.ts:73-76` (opções e filtro "Origem") e `src/Web/src/pages/finance/payables/payables.ts:32-37` (`ORIGIN_LABELS`, `ORIGIN_LINKS`) | escritos à mão, sem conferência com o enum |

- **A coluna da origem tem 16 caracteres** nas duas tabelas (`ReceivableConfigurations.cs:23`, `PayableConfigurations.cs:24`: `HasMaxLength(16)`). O maior nome de hoje tem 15 (`PayrollForecast`, `IncomingInvoice`); `MarketplaceOrder`, que a MKT-00l acrescenta, tem **exatamente 16**: cabe sem folga, e o próximo nome mais longo quebra na gravação.
- **Há índices filtrados pelo texto da origem** (`ReceivableConfigurations.cs:45`, `:49` e `:51`: `origin = 'SalesOrder'`, `'Contract'`, `'Subscription'`). Não mudam aqui.
- A revisão (arquitetura 11) apontou o risco: a MKT-00l previa "um ponto único ou equivalente" dentro de uma história M que já tinha 23 critérios. Esta história tira esse trabalho de lá.

## Glossário
- **Característica:** uma resposta fixa por origem ("entra na régua?", "conta como atraso?").
- **Tabela de características:** `ReceivableOriginTraits`, em `Finance.Domain`: uma linha por valor de `DocumentOrigin`, com todas as características. É código, não tabela de banco.
- **Teste exaustivo:** teste que percorre todos os valores do enum e reprova se algum não tem linha, ou se alguma linha não responde a todas as características.

## Critérios de aceite

### Regressão: nenhuma origem muda de resultado
1. **Dado** as 15 origens de hoje, **quando** o teste de equivalência roda, **então**, para cada origem e cada característica, a tabela responde **o mesmo** que o código de antes desta história respondia (a tabela "de antes" fica escrita no teste, copiada das listas das linhas 1 a 13 do Contexto); qualquer diferença reprova (teste: unidade, uma teoria por característica × 15 origens).
2. **Dado** os testes existentes do Financeiro, **quando** rodam sem alteração de expectativa, **então** passam: `SaleReceivablesTests`, `CardSettlementTests`, `DreTests`, `AgingTests`, os da régua de cobrança, os de cancelamento de título e `OpenApiDocumentTests` (o OpenAPI não muda) (teste: as classes citadas, sem edição).
3. **Dado** o PDF do título de origem `Sale`, `CardSettlement` e `SalesOrder`, **quando** é gerado, **então** o rótulo continua o de hoje (o nome do enum), porque esta história não muda comportamento; a correção do rótulo fica registrada em Pontos em aberto (teste: unidade do rótulo das 15 origens).

### A tabela única
4. **Dado** `ReceivableOriginTraits`, **quando** é lida, **então** cada origem tem: `Collects` (régua), `CountsAsOverdue` (atraso e aviso de vencidos), `RevenueByTitle` (receita pelo título), `InDre` (falso só na implantação), `InPunctuality`, `ManualCancel` (permitido, recusado com código e mensagem, ou condicionado ao documento de origem), `ManualAmountEdit`, `SalesWriter` (o gravador de venda aceita), `DepositSettlesMany` (baixa de vários por um depósito), `ListFilters` (em quais valores do filtro "Origem" aparece e se fica fora da visão padrão) e `Label` (teste: unidade).
5. **Dado** os lugares das linhas 1 a 13 do Contexto, **quando** a história termina, **então** cada um lê a característica da tabela e **nenhum** compara `Origin` com um valor do enum para decidir regra; as consultas EF usam listas derivadas da tabela (`OriginsWhere(t => t.CountsAsOverdue)`), traduzidas para `IN`, e a régua deixa de ter a lista repetida em `CollectionPlanner` (teste: arquitetura, varredura que reprova `DocumentOrigin.<valor>` em comparação dentro de `Finance.Application` e `Finance.Domain`, fora da tabela e da lista de exceções do CA 6).
6. **Dado** os usos que **não são característica** (criar o título com a sua origem, achar o título de um documento pelo par origem e id, filtros de índice único), **quando** a varredura roda, **então** eles estão numa lista de exceções nomeada, com o motivo, e a lista não cresce sem revisão (teste: arquitetura, a exceção nova reprova até entrar na lista).
7. **Dado** um valor novo acrescentado ao enum sem linha na tabela, **quando** os testes rodam, **então** o teste exaustivo reprova com a mensagem "A origem {nome} não tem características: preencha a linha em `ReceivableOriginTraits`"; a tabela não tem valor padrão que esconda o esquecimento (teste: unidade, com um enum de teste que tem um valor a mais).

### Coluna e front
8. **Dado** as colunas `origin` de `receivables` e `payables`, **quando** a migration roda, **então** passam de 16 para 32 caracteres, sem reescrever dado e sem tocar os índices filtrados; um teste garante que todo nome de `DocumentOrigin` cabe na coluna (teste: migration sobre cópia; unidade do tamanho).
9. **Dado** a lista de títulos a receber, **quando** a API responde, **então** o filtro "Origem" e a regra da visão padrão vêm da tabela e respondem igual a hoje para "vendas", "cartoes" e sem filtro (teste: integração da lista nos três casos, comparando ids).
10. **Dado** os mapas do front (`receivables.ts` e `payables.ts`), **quando** o Vitest roda, **então** um teste confere os mapas com os valores de origem do cliente gerado: valor do enum sem rótulo, quando a tela mostra rótulo, reprova; as opções do filtro "Origem" continuam "Vendas" e "Cartões" (teste: Vitest).

### Segurança e alcance
11. **[Segurança]** **Dado** as recusas de cancelamento e de edição à mão, **quando** passam a ler a tabela, **então** os códigos e as mensagens são os de hoje (`receivable_from_sales`, `receivable_from_sales_order`, a proteção do contrato) e a ordem das conferências não muda: nenhuma origem fica **mais** permissiva (teste: integração de cada recusa, por origem).
12. **Dado** esta história, **quando** termina, **então** nenhuma origem foi criada, nenhuma tela mudou, nenhum job e nenhum evento novos existem, e o módulo `marketplaces` não é citado no Financeiro (teste: arquitetura; revisão do diff).

## Regras de negócio e técnicas
- **Refatoração sem mudança de comportamento.** O que parece errado hoje (rótulo em inglês no PDF; `Sale` e `SalesOrder` contando como atraso) é preservado e listado em Pontos em aberto.
- **A tabela não tem padrão.** Origem sem linha é erro de teste, e não "falso para tudo".
- **A tabela mora no `Finance.Domain`** e não é contrato: nenhum outro módulo a lê. O `SharedKernel` continua só com o enum.
- **Consulta continua no banco:** as listas derivadas viram `IN (...)`; nada passa a filtrar em memória.
- **Só o título a receber.** A lista de origens editáveis do título a pagar (`PayableService.Commands.cs:12`) e os rótulos dele (`:375-382`) ficam como estão; entram depois, se uma origem nova de título a pagar aparecer.
- **Migration não destrutiva** (alargar coluna de texto).

## O que muda
- **Financeiro (domínio):** `ReceivableOriginTraits` e as listas derivadas.
- **Financeiro (aplicação):** os lugares das linhas 1 a 13 do Contexto passam a ler a tabela.
- **Migration:** `origin` com 32 caracteres em `receivables` e `payables`.
- **Front:** teste dos mapas de origem; nenhum componente muda.
- **Testes:** equivalência, exaustivo, varredura de arquitetura.

## Telas e estados
- Nenhuma tela nova nem alterada. A lista de Contas a receber, o PDF do título e as exportações respondem como hoje. A ajuda não muda.

## Plano de testes
- **Unidade:** equivalência (característica × 15 origens), exaustivo com valor a mais, rótulos, tamanho da coluna.
- **Arquitetura:** varredura de comparação de origem fora da tabela, com a lista de exceções.
- **Integração (Testcontainers):** lista de títulos nos três filtros; cada recusa de cancelamento e de edição; migration sobre cópia.
- **Regressão:** as classes do CA 2, sem edição.
- **Vitest:** mapas do front contra o cliente gerado.

## Fora do escopo
- A origem `MarketplaceOrder` e o título contra o canal: **MKT-00l**.
- Corrigir os comportamentos listados em Pontos em aberto.
- Características do título a pagar.
- Trocar o enum por tabela de banco ou tornar a característica configurável por empresa.

## Pontos em aberto
- **Tabela única (revisão, arquitetura 11).** **Decidido:** vira história própria, P, que bloqueia a MKT-00l.
- **(novo) Rótulo em inglês no PDF** para `Sale`, `CardSettlement` e `SalesOrder` (`TitlePdf.cs:79`). Premissa: preservado aqui; corrigir numa história do Financeiro.
- **(novo) `Sale` e `SalesOrder` contam como atraso** (só `CardSettlement` sai: `AgingService.cs:43`). Premissa: preservado; a decisão é do PO e da contadora.
- **(novo) Tamanho da coluna.** Premissa: 32 caracteres. Alternativa: manter 16 e só o teste de tamanho (a origem nova cabe, sem folga).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): história criada pela decisão de arquitetura 11 (revisão §2.2), tirando da MKT-00l o ponto único por origem; Contexto conferido no código, com arquivo e linha. | Claude |
| 08/12/2026 | 1.0 | **Implementada.** `ReceivableOriginTraits` em `Finance.Domain`: uma linha por origem (16, com a `PartnerApp` da INT-08a, que entrou depois do Contexto), sem padrão, com `Collects`, `CountsAsOverdue`, `RevenueByTitle`, `InDre`, `InPunctuality`, `ManualCancel` (código e mensagem na recusa), `ManualEdit` (livre, valor pelo contrato, só pelo aplicativo), `ManualDueDateChange`, `SalesWriter`, `DepositSettlesMany`, `ListFilters`, `Label` e `OpeningBalance` ("É de implantação?" e cancelamento sem limite com a implantação aberta). Os lugares das linhas 1 a 13 leem a tabela; as consultas usam listas derivadas (`OriginsWhere`) com `Contains` (no banco); a lista repetida do `CollectionPlanner` saiu. Migration `ReceivableOriginColumnMkt00l0`: `origin` de 16 para 32 em `receivables` e `payables` (só `ALTER COLUMN ... TYPE varchar(32)`). Testes: `ReceivableOriginTraitsUnitTests` (equivalência com a tabela "de antes" escrita no teste, característica × origem; exaustivo com enum de teste; rótulos; tamanho), `ReceivableOriginRulesTests` (varredura com a lista de exceções nomeada e contagem exata; Financeiro sem citar o módulo de canais), `ReceivablesTests.Origins` (lista em "vendas", "cartoes" e sem filtro comparando ids; recusas de cancelar, editar valor e vencimento por origem; coluna com 32) e Vitest `finance/origins.test.ts`. **Premissas:** coluna com 32; rótulo em inglês do PDF para `Sale`, `CardSettlement` e `SalesOrder` preservado; `Sale` e `SalesOrder` contando como atraso preservado; `TitlePdf.OriginLabel` (usado também no PDF do título a pagar) lê o rótulo da tabela, com o mesmo texto; as regras da `PartnerApp` (edição só pelo aplicativo, vencimento recusado) entraram na tabela. Fora: características do título a pagar (na lista de exceções, com o motivo). | Claude |
