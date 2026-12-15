# INT-09a — Fechamento de competência (entrada): linhas por contrato, conferência e recusa com motivo por contrato

| Campo | Valor |
|---|---|
| ID | INT-09a |
| Título | `POST/GET /api/v1/integration/period-closings` do contrato `partner-finance-v1`: o aplicativo manda o resultado do mês por contrato; o ERP confere na chegada e guarda "Aguardando aceite", sem tocar no DRE |
| Tamanho | M |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) · [plano](../integracoes/api-financeira/00-plano.md) §4.2, §4.3 (Fechamento de competência), §5.2, §5.3 e §14 · [INT-07b](INT-07b-contrato-externo.md) (contrato externo) · [INT-13](INT-13-mapa-de-contas-do-aplicativo.md) (mapa de contas) |
| Dependências | INT-07b (Done), INT-13 (Done) |
| Bloqueia | INT-09b (aceite, trava e DRE), INT-15 (saúde da integração) |
| Repositórios | ERP |
| Ordem | 14 (marco M4) |

## User story
Como **financeiro**, quero **receber o resultado do mês por contrato já conferido**, para **não aceitar número que não fecha**.

## Critérios de aceite (do backlog)
1. Dado `POST /integration/period-closings` válido, então o fechamento fica "Aguardando aceite" e **nada** entra no DRE.
2. Dado contrato desconhecido ou inativo, chave sem mapa ou soma diferente dos totais, então 422 `closing_rejected` com a lista por contrato; nada grava como fechamento válido, e a recusa aparece na saúde.
3. Dado competência futura, em andamento ou com a anterior ainda aberta, então 422 `previous_period_open` ou `validation`.
4. Dado competência já fechada, então 409 `period_closed`.
5. Dado linha `ajuste`, então exige `adjustsCompetence` anterior e aceita valor negativo.
5b. Dado `totals.customerAdvances` (saldo inicial, recargas, consumo e saldo final, no total e por contrato), então o ERP confere a conta e compara com o saldo acumulado dos lotes `adiantamento_cliente`; diferença recusa o contrato com `advances_mismatch`.
6. Dado `cashCheck`, então a diferença para a soma dos lotes do mês aparece como aviso "Em trânsito: R$ X", sem recusar.
7. Dado a tela Financeiro → Fechamentos do aplicativo, então vejo por competência a situação, os totais por tipo, as linhas por contrato e as conferências do plano §5.3; estados de carregando, vazio e erro.
8. Dado 2.000 linhas, então a validação responde em menos de 5 s (teste `LoadTest`).

- **Escopos e permissões:** `finance.create`; tela com `finance.view`.
- **Auditoria:** fechamento recebido e recusado, com os motivos.
- **Ajuda:** `Ajuda/financeiro-fechamentos.md`.
- **Não faz:** aceitar, travar, lançar no DRE (INT-09b).

## Decisões de implementação (as que o backlog deixa abertas)
Nenhuma muda um CA. Seguem o desenho da INT-07a/07b (isolamento por aplicativo, `PartnerCodes`, trava por `pg_advisory_xact_lock`, 404 igual) e a resolução do mapa da INT-13.

- **Onde mora.** Módulo Finance (plano §6). Tabelas novas (`finance`, aditivas): `partner_period_closings` (um por aplicativo + `externalId`, `IAuditable`), `partner_period_closing_contracts` (totais por contrato, com o contrato do ERP resolvido na chegada), `partner_period_closing_lines` (a linha com a conta e o centro de custo do mapa **na chegada**: mudar o mapa depois não reclassifica, INT-13 CA 7) e `partner_closing_refusals` (tentativa recusada, `IAuditable`, com os motivos em jsonb). Dinheiro em `decimal(18,2)`.
- **Contratos pelo Commercial.** `IPartnerContractDirectory` (`Commercial.Contracts`, o mesmo da INT-14a) recebe o aplicativo explícito (tirado da concessão do token) e devolve, para os `externalId` pedidos, só os contratos que **este** aplicativo ligou, com a situação e a vigência; cada consumidor aplica a sua regra (o lote, a data do lote; o fechamento, a competência). O contrato de outro aplicativo é "desconhecido" (`contract_not_found`). Nenhum módulo lê tabela do outro.
- **Corpo.** `externalId` (código do aplicativo, sem CPF/CNPJ, `PartnerCodes`), `competence` (`AAAA-MM`), `lines[]` (`contractExternalId` obrigatório, `type`, `amount` com 2 casas, `category` opcional no formato do mapa, `memo` até 80 caracteres sem dado pessoal, `adjustsCompetence` só no `ajuste`), `totals` (`byType` com a soma por tipo, `contracts`, `lines`, `result` e `customerAdvances` opcional com `byContract[]`) e `cashCheck` opcional (`received`, `passedThrough`, `fees`). Campo desconhecido é recusado. Até 2.000 linhas e 500 combinações de tipo e categoria.
- **Formato x conferência.** Formato (competência em andamento ou futura, valor com mais de 2 casas, `ajuste` sem `adjustsCompetence` anterior, valor negativo fora do `ajuste`) responde 422 `validation` na hora; `memo` com CPF, CNPJ, telefone, e-mail ou chave Pix, 422 `personal_data_not_allowed`. O que é conferência de negócio (plano §5.3) vira **motivo** de `closing_rejected`: `reasons` (gerais: `totals_mismatch` com informado e calculado, `account_mapping_missing` com as chaves, `advances_mismatch` do total) e `contracts[]` (por contrato: `contract_not_found`, `contract_not_active`, `advances_mismatch`). A recusa grava a tentativa (tela e saúde, INT-15) e as chaves sem mapa como pendentes (INT-13 CA 3). Teto de 1.000 tentativas guardadas por aplicativo (depois disso a recusa responde igual, sem gravar).
- **Contrato ativo.** Ativo no ERP, ou encerrado **durante ou depois** da competência (o último mês da relação ainda fecha). Cancelado no ERP, ou encerrado antes do início da competência: `contract_not_active`.
- **Ordem das competências (CA 3 e 4, plano §14).** O primeiro fechamento do aplicativo pode ser de qualquer mês encerrado. Depois, a competência anterior precisa estar **aceita** (422 `previous_period_open`). Competência aceita, ou anterior a uma aceita: 409 `period_closed`. Outro fechamento da mesma competência aguardando aceite: 409 `closing_pending` (código novo; o aplicativo espera o aceite ou a recusa). Recusado por pessoa (INT-09b) não conta: o aplicativo manda outro com `externalId` novo.
- **Idempotência.** `Idempotency-Key` obrigatório. Uma tentativa por `externalId` (plano §4.2): o mesmo corpo (hash SHA-256 normalizado) responde 200 `outcome: unchanged` com o mesmo fechamento; outro corpo, 409 `external_id_conflict`. Os envios do mesmo aplicativo são serializados por `pg_advisory_xact_lock` (aplicativo), para a ordem valer em envios simultâneos.
- **Conferência com os lotes (CA 5b e 6).** O fechamento consulta `IPartnerSettlementTotals` (Finance), implementado por `SettlementLedgerTotals` sobre os lotes da INT-14a (só linhas vigentes, do próprio aplicativo, somadas no banco): somas do mês (`recebimento`, `repasse_terceiros`, `taxa_gateway`) e recargas `adiantamento_cliente` acumuladas por contrato. `customerAdvances` exige `byContract` (CA 5b: no total e por contrato). A conta dos adiantamentos (inicial + recargas − consumo = final, no total, por contrato e a soma dos contratos igual ao total) é sempre conferida; sem lote do aplicativo no período, a comparação com o acumulado dos lotes e a do caixa aparecem como "Sem lotes para conferir", sem recusar. Com os lotes, o saldo do ERP é recargas até o fim do mês − consumo dos fechamentos aceitos − consumo deste; diferença recusa o contrato com `advances_mismatch`. O caixa gera os avisos `cash_in_transit` ("Em trânsito: R$ X"), `cash_passed_through_difference` e `cash_fees_difference`.
- **Competência sem movimento.** Fechamento sem linhas (totais zerados) é aceito e gravado "Aguardando aceite" com zero (decisão conservadora: a ordem das competências segue sem o aplicativo inventar linha).
- **Concorrência com o contrato (revisão M1).** O fechamento trava cada contrato citado com a chave do contrato externo (`PartnerContractLocks`, a mesma do `PUT /contracts`), e a conclusão automática, a reabertura e o cancelamento do contrato pegam a mesma trava antes de ler a situação: o fechamento nunca confere um contrato mudando.
- **Fechamento × títulos (plano §5.3).** Os títulos do aplicativo chegam com a INT-08a: a conferência aparece como "Sem dado para conferir".
- **Encerrar contrato com fechamento pendente (INT-07b CA 4, "Fica para depois").** O `PUT /contracts/{externalId}` com `status: ended` responde 409 `contract_has_pending_closing` quando algum fechamento "Aguardando aceite" tem linha do contrato (`IPartnerClosings`, `Finance.Contracts`).
- **Resposta (POST e GET), só o que o aplicativo já sabe:** `externalId`, `competence`, `status` (`awaiting_acceptance`, `accepted`, `rejected`), `receivedAt`, `totals`, `customerAdvances` e `cashCheck` (quando enviados, com as somas dos lotes), `contracts[]` (`contractExternalId`, `number` legível do ERP, soma por tipo, resultado e linhas), `warnings[]` e, no POST, `outcome` (`created` ou `unchanged`). **Nunca** id, conta, centro de custo nem nome do ERP. Tentativa recusada não tem `GET` (404).
- **Tela.** Financeiro → Fechamentos do aplicativo (`/app/financeiro/fechamentos`), no menu só com o módulo `partner_apps` liberado; rota com `finance.view`. Lista por competência (situação, totais por tipo, resultado, avisos) e "Recusados na chegada" com o motivo por contrato; detalhe (`/app/financeiro/fechamentos/{id}`) com as conferências, avisos, adiantamentos e as linhas por contrato com a conta e o centro de custo. Só leitura: aceitar e recusar são da INT-09b.
- **Avisos de saída:** nenhum (os `period_closing.accepted` e `.rejected` são da INT-09b).

## O que muda (ERP)
- `Finance.Domain`: `PartnerPeriodClosing`, `PartnerPeriodClosingContract`, `PartnerPeriodClosingLine`, `PartnerClosingRefusal`.
- `Finance.Application`: `PartnerClosingRules` (puras; dado pessoal pelo `PartnerFreeText`), `PartnerClosingService`, `IPartnerSettlementTotals` + `SettlementLedgerTotals`, DTOs.
- `Finance.Contracts`: `IPartnerClosings`. `Commercial.Contracts`: `IPartnerContractDirectory` (com situação e vigência) e `PartnerContractLocks`.
- `Finance.Endpoints`: `PartnerClosingEndpoints` (`POST/GET /api/v1/integration/period-closings`, `GET /api/v1/finance/partner-closings[/{id}]`).
- `Commercial.Application`: `PartnerContractService` recusa `ended` com fechamento pendente.
- `BuildingBlocks`: códigos de erro aditivos.
- Migration aditiva (`PartnerPeriodClosingsInt09a`); `openapi-integration-v1.json`, `src/Web/openapi.json` e o cliente TS (aditivos).
- Front: telas de lista e detalhe, aba no menu do Financeiro, ajuda (`financeiro-fechamentos.md`, `financeiro-fechamento.md`).

## Testes
- Unidade: `PartnerClosingRulesTests` (formato, competência, ajuste, dado pessoal, totais, adiantamentos, contrato ativo, ordem das competências, hash, avisos).
- Integração (CI): `PartnerClosingTests` — CA 1 a 7, isolamento entre aplicativos (404 e contrato desconhecido), escopo (`finance.create` ausente: 403), `Idempotency-Key`, reenvio igual e diferente, encerrar contrato com fechamento pendente; CA 8 com `LoadTest`.
- Varreduras: tabela de escopos do `IntegrationApiTests`, `PartnerAppTests` (`finance.view` e `finance.create` passam a ter rota), `DataOwnershipTests` (trava).
- Front (Vitest): `partner-closings.test.ts`.

## Fica para depois
- Aceite, recusa por pessoa, trava da competência para título e lote, lançamentos no DRE e no resultado do contrato (INT-09b).
- Conferência fechamento × títulos (depende da INT-08a).
- Saúde da integração com as recusas (INT-15).
