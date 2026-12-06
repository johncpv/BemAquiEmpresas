# INT-09b — Fechamento de competência: aceite, trava, lançamentos no DRE e no resultado do contrato, ajustes e avisos

| Campo | Valor |
|---|---|
| ID | INT-09b |
| Título | Aceitar ou recusar o fechamento do aplicativo na tela; o aceite lança o resultado na competência (DRE e resultado do contrato), baixa os adiantamentos, trava a competência para o aplicativo e avisa o aplicativo |
| Tamanho | M |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) · [plano](../integracoes/api-financeira/00-plano.md) §4.4, §4.5, §5.2 e §14 · [INT-09a](INT-09a-fechamento-de-competencia-entrada.md) (entrada) · [INT-14a](INT-14a-lote-de-liquidacao-diario.md) (lotes) · [FIN-11](FIN-11-dre-fluxo-centro-custo.md) (DRE por centro de custo) · EXE-07 (resultado do contrato) |
| Dependências | INT-09a (Done), INT-14a (Done), FIN-11 (Done) |
| Bloqueia | INT-15 (saúde da integração), FIS-07 (NFS-e consolidada; bloqueada por P-31 e P-32) |
| Repositórios | ERP |
| Ordem | 15 (marco M4) |

## User story
Como **dono**, quero **aceitar o fechamento do mês e ver o resultado por contrato**, para **saber o lucro de cada cliente com o mês travado**.

## Critérios de aceite (do backlog)
1. Dado fechamento "Aguardando aceite", quando alguém com `finance.approve` clica **Aceitar fechamento** e confirma os totais, então as linhas viram lançamentos de resultado na competência, a competência trava para o aplicativo e sai `period_closing.accepted`.
1b. Dado o consumo de adiantamentos do fechamento aceito, então o adiantamento de cada contrato é baixado pelo consumo, contra a receita do mês: o passivo diminui, a receita não entra duas vezes e a linha "Adiantamentos de clientes" do DRE mostra o saldo final.
2. Dado "Recusar" com motivo, então nada entra no DRE, sai `period_closing.rejected` e o aplicativo pode mandar outro com `externalId` novo.
3. Dado o parâmetro "Aceitar sozinho quando não há divergência" ligado (só o Proprietário, com 2FA), então o aceite acontece na chegada e fica marcado "Aceito automaticamente".
4. Dado competência travada, quando o aplicativo envia título, lote (novo ou reenviado) com data ou fechamento nela, então 409 `period_closed`; lançamento manual do tenant **não** é afetado.
5. Dado o DRE, então as linhas do fechamento aparecem nas contas do mapa, com drill-down até o fechamento e o contrato.
6. Dado o resultado do contrato (EXE-07), então receita, deduções, custo de repasse e taxa do fechamento entram por contrato, com a origem "Fechamento {competência}" e sem título a pagar por trás.
7. Dado linha `ajuste` de competência anterior, então entra na competência do fechamento atual, com a origem visível.
8. Dado aceite em paralelo por duas pessoas, então um vence e o outro recebe 409 `concurrency_conflict`.
9. Dado "Reabrir competência", então **não existe**: a correção é por ajuste.

- **Escopos e permissões:** `finance.approve` para aceitar e recusar (nunca concedida a aplicativo); parâmetro de aceite automático só o Proprietário com 2FA.
- **Auditoria:** aceite, recusa, parâmetro trocado (antes e depois) e cada lançamento.
- **Ajuda:** `Ajuda/financeiro-fechamentos.md` atualizada; ajuda do DRE e da aba Resultado.
- **Não faz:** fechar o financeiro manual do tenant; reabrir competência; nota (FIS-07).

## Decisões do PO (06/12/2026)
- **(a) Saldo de abertura dos adiantamentos (falha fechada).** Se o aplicativo traz saldo inicial de adiantamentos de cliente anterior à integração, o fechamento é **recusado** até o Financeiro informar esse saldo de abertura no ERP. Implementação: na primeira vez que um contrato traz adiantamentos (nenhum fechamento aceito dele com adiantamentos antes), o `opening` informado precisa ser igual a **saldo de abertura registrado + recargas dos lotes antes do mês**. Diferente e sem saldo registrado: o contrato é recusado com `advances_opening_missing`; com saldo registrado, `advances_mismatch` (campo `opening`). O Financeiro informa o saldo em Financeiro → Fechamentos do aplicativo → "Informar saldo de abertura" (`PUT /api/v1/finance/partner-closings/advance-openings`, `finance.approve`). Depois que um fechamento aceito usou o saldo, ele não muda mais (409 `advances_opening_locked`): a correção é por ajuste.
- **(b) Contrato cancelado ou concluído depois do envio — Decisão (pendente de confirmação do PO).** No aceite, se algum contrato do fechamento foi cancelado, concluído ou deixou de existir para o aplicativo depois do envio, o aceite responde 409 `closing_contracts_inactive` com a lista (`contractExternalId`, número, situação `cancelled`, `completed` ou `removed`) e só segue com a confirmação explícita (`confirmInactiveContracts: true`). Sem ela, nada entra no resultado do contrato cancelado. A confirmação fica gravada no fechamento (`inactive_contracts_confirmed`). O aceite automático nunca acontece com contrato inativo.

## Decisões de implementação (as que o backlog deixa abertas)
Conservadoras; as marcadas "pendente de confirmação do PO" podem mudar sem mexer em CA.

- **Onde mora.** Módulo Finance. `PartnerClosingDecisionService` (aceite, recusa, aceite automático, saldo de abertura e `IPartnerPeriodLocks`). Tabelas novas (aditivas, `IAuditable`): `partner_closing_entries` (os lançamentos do aceite) e `partner_advance_openings` (saldo de abertura por aplicativo e contrato, único). Colunas novas em `partner_period_closings`: `decided_at`, `decided_by`, `rejection_reason` (até 500), `auto_accepted`, `inactive_contracts_confirmed`. Migration `PartnerClosingAcceptanceInt09b`.
- **Lançamentos (CA 1, 5, 6 e 7).** No aceite, as linhas guardadas na chegada (conta e centro de custo do mapa **naquele momento**) são somadas por contrato, tipo, conta, centro e competência de origem do ajuste; somas zero não entram. Efeito no resultado: `receita` e `ajuste` com o sinal enviado; `deducao_imposto`, `custo_repasse` e `taxa` diminuem. Tudo na competência do fechamento, em `decimal(18,2)`. O DRE é calculado na leitura (FIN-08) e passa a ler esses lançamentos nas contas do mapa, com o centro de custo (FIN-11). Não há título a pagar nem lançamento de caixa por trás.
- **Sem dupla contagem com os lotes (INT-14a).** O lote do aplicativo lança só em contas "Fora da DRE" (trânsito, adiantamentos); o resultado vem **só** do fechamento aceito.
- **Adiantamentos (CA 1b).** O consumo de cada contrato vira um lançamento de baixa (negativo, sem conta de resultado; o centro é o da recarga mais recente do contrato). A linha "Adiantamentos de clientes" do DRE soma: o que já vinha do ERP (sinal sem nota) + saldo de abertura informado + recargas `adiantamento_cliente` dos lotes vigentes − consumo dos fechamentos aceitos. A receita do consumo já está na linha `receita` do fechamento e não entra de novo.
- **Trava (CA 4).** Competência aceita trava o aplicativo nela e nas anteriores (`IPartnerPeriodLocks.IsClosedAsync`). Fechamento novo nela: 409 `period_closed` (INT-09a). Lote (novo, reenviado igual ou substituto) com data nela: 409 `period_closed`; o lote pega a trava do aplicativo em modo **compartilhado** e o aceite em modo **exclusivo** (`pg_advisory_xact_lock`), então um lote nunca entra numa competência que acabou de travar. Lançamento manual do tenant não consulta a trava. Os títulos do aplicativo chegam com a INT-08a: ela usa o mesmo `IPartnerPeriodLocks`.
- **Concorrência (CA 8).** Aceite, recusa, chegada de fechamento e saldo de abertura pegam a trava exclusiva do aplicativo e releem a situação. O segundo recebe 409 `concurrency_conflict` com quem decidiu ("já foi aceito por Fulana" ou "pelo aceite automático"). Aceite × novo envio da mesma competência: o envio responde `closing_pending` ou `period_closed`, nunca dois fechamentos no mês.
- **Confirmação dos totais.** O corpo do aceite leva o `result` que a pessoa viu; diferente do gravado responde 422 (`result`): a tela recarrega e mostra o número certo.
- **Recusa (CA 2).** Motivo obrigatório, até 500 caracteres e sem dado pessoal (`PartnerFreeText`: ele vai para o aplicativo). O motivo não viaja no evento do outbox (ADR 0037 §2): o tradutor do aviso lê do fechamento.
- **Segregação.** Aceitar, recusar e informar saldo exigem `finance.approve` e uma pessoa: o token de aplicativo nunca decide (mesmo que a rota escape do filtro, o serviço recusa).
- **Aceite automático (CA 3) — Decisão (pendente de confirmação do PO).** Parâmetro do tenant (`finance.partner_closing_auto_accept`), vale para todos os aplicativos. Liga e desliga só o Proprietário, com o código do 2FA (como a autoaprovação da FIN-10a); os outros Proprietários são avisados. Só aceita na chegada sem **nenhum** aviso das conferências (caixa em trânsito, conferência sem lote, adiantamentos sem lote) e com todos os contratos ativos; qualquer divergência deixa para uma pessoa.
- **Avisos ao aplicativo.** `period_closing.accepted` (`external_id`, `competence`, `status`, `result`, `automatic`) e `period_closing.rejected` (`external_id`, `competence`, `status`, `reason`), escopo `finance.view`, só para o aplicativo que enviou (`OwnerAppId`); o `resource` é `/api/v1/integration/period-closings/{externalId}` (escapado). Nunca id, conta, centro ou nome do ERP.
- **Próximo passo.** Ao chegar um fechamento que fica aguardando, quem tem `finance.approve` recebe a notificação com o link do fechamento. Depois do aceite, a tela oferece "Ver no DRE" e "Ver resultado do contrato".
- **Resultado do contrato (CA 6).** A aba Resultado (EXE-07) ganha "Fechamentos do aplicativo": por competência, receita, deduções, custo de repasse, taxa, ajustes e resultado, com as competências de origem dos ajustes. Custo de repasse, taxa e resultado só com `projects.view_cost` — Decisão (pendente de confirmação do PO), igual ao custo da obra.
- **Conferência efetiva para o aceite automático (revisão de segurança M1).** Só aceita sozinho com o caixa enviado e conferido com os lotes do mês, adiantamentos (quando vierem) conferidos com os lotes, nenhum aviso e nenhuma linha de ajuste. Omitir `cashCheck` deixa o fechamento para uma pessoa.
- **Saldo de abertura com fechamento pendente (revisão B1).** Com fechamento aguardando aceite que usou o saldo do contrato, mudar o saldo responde 409 `advances_opening_pending` ("Recuse ou aceite esse fechamento antes de mudar o saldo").
- **Contrato concluído (revisão B3).** No aceite, vale a regra da entrada: concluído durante ou depois da competência continua ativo para ela; só cancelado, concluído antes da competência ou desligado do aplicativo pede a confirmação.
- **Centro de custo do saldo de abertura no DRE (revisão B4).** O saldo de abertura usa o centro do consumo do contrato (ou o da recarga mais recente); sem nenhum dos dois, "Sem centro de custo".
- **Custo por contrato no Financeiro — Decisão (pendente de confirmação do PO) (revisão B2).** Quem tem `finance.view` vê custo de repasse e taxa por contrato no detalhe do fechamento e no drill-down do DRE; a máscara por `projects.view_cost` vale só na aba Resultado do contrato.
- **Reabrir (CA 9).** Não existe rota nem botão; a correção é por linha `ajuste` no próximo fechamento.

## O que muda (ERP)
- `Finance.Domain`: `PartnerPeriodClosing.Accept/Reject`, `PartnerClosingEntry`, `PartnerAdvanceOpening`.
- `Finance.Application`: `PartnerClosingAcceptanceRules` (puras), `PartnerClosingDecisionService`, `PartnerClosingWebhooks`; `PartnerClosingService` (saldo de abertura, aceite automático na chegada, detalhe com a decisão); `DreService` (lançamentos, drill-down, "Mudou desde", adiantamentos); `SettlementBatchService` (trava).
- `Finance.Contracts`: `IPartnerPeriodLocks`, `IPartnerClosings.ContractResultsAsync`, eventos `PartnerPeriodClosingAccepted` e `PartnerPeriodClosingRejected` (registrados no `HostEvents`).
- `Commercial.Application`: `ContractResultService` (seção dos fechamentos).
- `BuildingBlocks`: `OutboundWebhookCatalog` (dois tipos; recurso pelo `externalId`), código `advances_opening_missing`.
- Endpoints (tela): `POST /finance/partner-closings/{id}/accept`, `POST /{id}/reject`, `PUT /auto-accept`, `GET/PUT /advance-openings`.
- Front: aceitar e recusar no detalhe, aceite automático e saldo de abertura na lista, seção no Resultado do contrato, rótulo no drill-down do DRE; ajuda.

## Testes
- Unidade: `PartnerClosingAcceptanceRulesTests` (efeito, lançamentos, contratos inativos, aceite automático, motivo, saldo de abertura, recurso do aviso).
- Integração (CI): `PartnerClosingTests.Acceptance` — aceite com lançamentos, DRE e drill-down, resultado do contrato, trava, outbox; segregação (aplicativo, `finance.view`), outro tenant 404; recusa; aceite duplo e aceite × novo envio; contrato cancelado com confirmação e ajuste; saldo de abertura (falha fechada, 404 igual por aplicativo, trava do saldo); aceite automático. `SettlementBatchTests`: lote em competência aceita (inclusive reenvio igual).
- Varreduras: `EndpointAuthorizationTests`, `OutboundWebhookRulesTests` (recurso do `integration-v1`), `PersonalDataInventoryTests` (evento sem texto livre), `DataOwnershipTests`.

## Fica para depois
- Trava da competência para títulos do aplicativo (INT-08a, com `IPartnerPeriodLocks`).
- Saúde da integração com aceites, recusas e pendências (INT-15).
- NFS-e consolidada a partir do fechamento (FIS-07, bloqueada).
