# INT-08a — Título a receber pela API: aberto, com boleto com Pix e régua do ERP, alteração e cancelamento

| Campo | Valor |
|---|---|
| ID | INT-08a |
| Título | Título a receber pela API: aberto, com boleto com Pix e régua do ERP, alteração e cancelamento |
| Tamanho | M |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) · [plano](../integracoes/api-financeira/00-plano.md) §4.2, §4.3 e §5.3 · [INT-07a](INT-07a-cliente-pagador-pela-api.md) · [INT-07b](INT-07b-contrato-externo.md) · [INT-13](INT-13-mapa-de-contas-do-aplicativo.md) · [INT-09b](INT-09b-fechamento-aceite-trava-dre.md) · [INT-15](INT-15-saude-da-integracao.md) · BNK-01b · FIN-09 |
| Dependências | INT-07b e INT-13 (na main) |
| Bloqueia | INT-08b (título já liquidado), INT-10 (avisos de título) |
| Repositórios | ERP |
| Ordem | 8 (Feature B3) |

## User story
Como **financeiro**, quero que **a fatura fechada no sistema do parceiro vire um título cobrado pelo ERP**, para **ter cobrança, baixa e inadimplência num lugar só**.

## Critérios de aceite
1. Dado `PUT /api/v1/integration/receivables/{externalId}` com `collection: erp`, então nasce o título (`CR-…`) com cliente, contrato, projeto do contrato, conta e centro de custo do mapa (caminho Título), origem **Aplicativo** e o aplicativo; o boleto com Pix é pedido (BNK-01b) e o título entra na régua (FIN-09) quando o boleto está emitido. `collection: none` grava só o título, fora da régua.
1b. Dado `composition` com `receita_propria` e `repasse_terceiros`, então a soma é o valor do título (senão 422 `totals_mismatch`, nada gravado); cada parte vai para a conta do mapa; a de terceiros precisa ser do grupo **Fora da DRE** (senão 422 `account_mapping_missing`); só a `receita_propria` conta como receita (DRE) e é a base da nota futura (FIS-07). Sem composição, tudo é `receita_propria`.
1c. Dado `GET /api/v1/integration/receivables/{externalId}`, então devolve situação (`open`, `partially_paid`, `paid`, `cancelled`), valor, vencimento, vencido, valor pago e data, composição vigente, situação da cobrança, boleto (situação, valor, vencimento, linha digitável, Pix copia e cola e link do PDF) e a nota ligada (sempre nula até a FIS-07). Sem id do ERP nem conta do plano.
2. Dado o tenant sem integração bancária (ou cliente sem documento/endereço), então o título nasce e a cobrança fica `pending_setup` ("Pendente de configuração") com a mensagem do que falta, sem erro para o aplicativo. O reenvio do mesmo título tenta a cobrança de novo.
3. Dado título aberto sem pagamento, quando o aplicativo reenvia com outro vencimento, valor, composição ou descrição, então o título muda (nova revisão das partes); com boleto aberto, o boleto é cancelado no banco e o novo sai quando o banco confirma (`reissuing` até lá). Cliente, contrato, categoria, competência, emissão e cobrança não mudam (409 `receivable_not_editable` com `fields`). Título pago, com baixa parcial, com pagamento do banco aguardando conferência ou cancelado: 409 `receivable_not_editable`.
4. Dado `POST …/{externalId}/cancel` com motivo (até 200 caracteres, sem dado pessoal), quando não há pagamento, então o título é cancelado ("Cancelado pelo aplicativo: …") e o boleto aberto é cancelado no banco; com pagamento: 409 `receivable_not_cancellable`. Cancelar de novo devolve 200 com o título.
5. Dado título de aplicativo, quando uma pessoa o abre no ERP, então valor, vencimento, conta, centro de custo e projeto são só leitura (com a dica "Este título vem do aplicativo"); a API também recusa (409 `receivable_from_partner_app`). Baixar, estornar e cancelar seguem as regras de hoje.
6. Dado a mesma `Idempotency-Key`, então a resposta é a mesma e nada duplica; em paralelo, um 409 `idempotency_in_progress`. Dois envios do mesmo `externalId` com chaves diferentes ficam em fila (trava por título) e o segundo vira alteração ou `unchanged`.
7. Dado competência já fechada para o aplicativo (fechamento aceito, INT-09b), então criar, alterar ou cancelar título dessa competência responde 409 `period_closed`.
8. Dado o título, então entra no fluxo de caixa projetado pelo vencimento (como todo título) e no DRE pela regra do mapa: cada parte `receita_propria` em conta de resultado, na competência do título; o repasse nunca é receita.

- **Escopos e permissões:** `finance.create` (criar), `finance.edit` (alterar título existente e cancelar; a rota do `PUT` aceita qualquer das duas e o serviço decide), `finance.view` (GET e PDF). Nenhuma ação nova no catálogo.
- **Auditoria:** `PartnerReceivable` e `PartnerReceivablePart` auditáveis (criação, alteração, cancelamento); o título (`Receivable`) e o boleto (`BillingSlip`, emissão da cobrança) já eram; leitura do PDF auditada (`slip-pdf`).
- **Ajuda:** `Ajuda/financeiro-receber-titulo.md` (seção "Título de aplicativo") e `Ajuda/financeiro-receber.md` (origem "Aplicativo").
- **Migration:** `PartnerReceivablesInt08a`, aditiva: tabelas `finance.partner_receivables` e `finance.partner_receivable_parts` e a coluna `finance.partner_period_closings.titles_revenue`; `partner_receivables.reduced_at` (revisão de segurança, M2).

## Decisões tomadas sem o PO (opção conservadora)

| # | Dúvida | Decisão | Alternativa descartada |
|---|---|---|---|
| D1 | `collection` obrigatório? | Sim: `erp` ou `none`. O aplicativo diz quem cobra; sem padrão implícito | `erp` como padrão (boleto emitido sem o parceiro pedir) |
| D2 | Título já liquidado (`settlement`) | Não aceito nesta versão (campo desconhecido é recusado); fica na INT-08b | Aceitar e baixar na hora |
| D3 | O que muda pela API | Vencimento, valor, composição e descrição. Cliente, contrato, categoria, competência, emissão e cobrança: 409 com os campos; para mudar, cancelar e mandar outro `externalId` | Aceitar qualquer mudança enquanto aberto |
| D4 | Conta do repasse | Precisa ser do grupo Fora da DRE no mapa; senão 422 `account_mapping_missing` (nunca vira receita por erro de mapa) | Aceitar e avisar |
| D5 | Competência do DRE | A enviada (`AAAA-MM`) ou o mês da emissão; o DRE lê as partes vigentes por competência, e o título do aplicativo sai da receita por título (sem contar em dobro) | Competência = mês do vencimento |
| D6 | Limite de cancelamento | O cancelamento do aplicativo não passa pela alçada de cancelamento por valor (é o dono da fatura que cancela); fica auditado com a origem | Exigir aprovação de pessoa acima do limite |
| D7 | Cancelamento com boleto | O título cancela na hora; o boleto vai para o job de cancelamento no banco (BNK-01b CA 17) | Esperar o banco para cancelar o título |
| D8 | Cancelar o que já está cancelado | 200 com o título (idempotente) | 409 |
| D9 | Nota ligada | Sempre `null` até a FIS-07 | Omitir o campo (mudaria o contrato depois) |
| D10 | Condições do boleto | Padrões da empresa (multa, juros, e-mail), desconto 0, vencimento sugerido pela regra do BNK-01b | Aplicativo mandar multa e juros |
| D11 | Cobrança pendente | Códigos `bank_integration_missing`, `payer_incomplete`, `billing_refused`, com mensagem sem dado pessoal; reenviar o mesmo título tenta de novo | Job periódico tentando sozinho |
| D12 | Boleto cancelado por pessoa | Não é reemitido sozinho para a mesma revisão (id do pedido por título e revisão); a próxima alteração do aplicativo pede outro | Reemitir sempre |
| D13 | Régua | `collection: none` fica fora da régua ("Cobrança feita pelo aplicativo"); `erp` entra só com boleto emitido | Régua em todo título de aplicativo |
| D14 | Ajuda | `Ajuda/financeiro-contas-a-receber.md` não existe; atualizadas `financeiro-receber-titulo.md` e `financeiro-receber.md` | Criar arquivo novo |
| D15 | Fechamento × títulos | Foto na chegada do fechamento (coluna `titles_revenue`): receita própria dos títulos da competência em conta de resultado, nas categorias de receita do fechamento; > 0 é aviso (pode contar em dobro), não recusa. Na saúde (INT-15), a diferença é esse valor | Recusar o fechamento |
| D16 | Contrato de outro cliente | O contrato precisa ser do mesmo cliente do título (422 `contract_not_found`); `PartnerContractRef` ganhou `PartyId` | Aceitar e usar o cliente do contrato |
| D17 | Edição no ERP | Só a descrição muda no título de aplicativo; o resto é só leitura na tela e recusado na API (409 `receivable_from_partner_app`) | Liberar conta e centro para o financeiro |
| D18 | Títulos recusados (INT-15) | Já contados pelo filtro do grupo `/integration` (prefixo `/api/v1/integration/receivables`) | Contador próprio |
| D19 | Alçada no cancelamento e na redução pelo aplicativo | **Decisão (pendente de confirmação do PO):** a alçada por valor no cancelamento e na redução pelo aplicativo fica para decisão do PO; por enquanto vale o aviso (notificação a quem tem `finance.edit` e alerta diário na saúde da integração). Sem "Aguardando aprovação" | Título do aplicativo acima do limite esperando aprovação de pessoa |

## Não faz (com motivo)
- Alçada por valor no cancelamento e na redução pelo aplicativo (D19, pendente do PO).
- Título já liquidado (INT-08b); nota (FIS-07); cartão.
- Avisos `receivable.*` ao aplicativo (INT-10).
- `receivableExternalIds` do lote de liquidação (INT-14a) continuam recusando com `receivable_not_found`: a INT-08b (D9) manteve a recusa e deixou a ligação do lote ao título para story própria.

## Contrato da API (`partner-finance-v1`, aditivo)
- `PUT /api/v1/integration/receivables/{externalId}` (`finance.create` para criar, `finance.edit` para alterar, `Idempotency-Key`, até 64 KB): `partyExternalId`, `contractExternalId?`, `category?`, `description?` (até 80), `competence?` (`AAAA-MM`), `issueDate`, `dueDate`, `amount`, `composition?[]` (`nature`, `amount`), `collection` (`erp`|`none`) → 201 (`result: created`) ou 200 (`updated`/`unchanged`) com o título.
- `POST /api/v1/integration/receivables/{externalId}/cancel` (`finance.edit`, `Idempotency-Key`): `{ reason }` → 200 com o título.
- `GET /api/v1/integration/receivables/{externalId}` e `GET …/pdf` (`finance.view`). Título de outro aplicativo: 404 igual ao inexistente.

## Testes
- Unidade: `PartnerReceivableUnitTests` (validação, composição, campos travados, hash, id do pedido do boleto, situação da cobrança).
- Integração (`PartnerReceivableTests`, Testcontainers): criação e composição (partes, contas, DRE, sem conta em dobro); cobrança pendente, boleto pedido no reenvio, alteração com boleto cancelado e reemitido pelo consumidor, cancelamento; pago (409); idempotência e paralelo; competência fechada; isolamento entre aplicativos (404); edição pelo ERP recusada.
- Front (Vitest): `receivables.test.ts` (origem "Aplicativo" e campos travados).

## Revisão de segurança (06/12/2026)

| Item | O que foi feito |
|---|---|
| **M1** `ReissuePending` sem saída | `BillingSlipReactions.RequestCancelAsync` devolve se pediu o cancelamento; o título só fica em reemissão quando pediu. Novo evento `BillingSlipCancelRefused` (publicado no `BillingSlipProcessor.CancelRefusedAsync`); o `PartnerReceivableSlipConsumer` trata a recusa e a expiração (`BillingSlipCancelled` com `Expired`): zera `ReissuePending` e grava `CollectionPending = billing_refused`. O `EnsureCollectionAsync` só espera a reemissão enquanto o boleto do título está com cancelamento pendente; recusado, grava `billing_refused`; já sem boleto, emite o novo. O `GET` mostra `pending_setup` e não devolve linha digitável, Pix nem PDF do boleto de valor ou vencimento antigo (`PartnerReceivableRules.SlipOutdated`). Na régua (`CollectionEligibility`), título `erp` em reemissão, ou com a reemissão recusada e boleto antigo, fica fora ("Boleto do aplicativo em reemissão"). Testes: unidade (`CollectionOf`, `SlipOutdated`) e integração (recusa com a integração desligada, expiração pelo consumidor, régua). |
| **M2** Alteração e cancelamento | O `PUT` passa a exigir `finance.create` **ou** `finance.edit` na rota; o serviço exige `finance.create` para criar e `finance.edit` para alterar título existente (403 `forbidden`); o reenvio igual não exige `finance.edit`. Cada cancelamento e cada redução de valor pelo aplicativo avisa quem tem `finance.edit` (tipo `finance.partner_receivable_change`, link para o título); acima de 5 na mesma hora (por aplicativo), um resumo da hora com o link para a lista. Na Saúde da integração (INT-15), alerta `receivables_changed` quando os cancelamentos e reduções do dia chegam a 10 ou a 20% dos títulos abertos do aplicativo (padrão em `PartnerHealthRules`). Alçada: D19 (pendente do PO). Testes: integração (aplicativo só com `finance.create` cria e reenvia igual, alterar dá 403; avisos de redução e de cancelamento) e unidade (limite do dia). |
| **M3** Datas | `issueDate` até hoje e no máximo 12 meses para trás; `competence` até o mês corrente e a no máximo 1 mês do mês da emissão; fora disso, 422 com mensagem em PT-BR. Testes de unidade. |
| **B1** Transação abortada | `BillingSlipService.CreateAsync`, dentro da transação de quem chamou, cria o ponto de salvamento `billing_slip_create` antes da inserção e volta a ele na violação de ActiveIndex/RequestIndex ou de concorrência (a transação do consumidor segue usável, sem 25P02). |
| **B2** Concorrência depois do commit | O `UpsertAsync` captura `DbUpdateConcurrencyException` do `EnsureCollectionAsync` depois do commit e responde com a visão atual (o título já está gravado), sem 500. |
| **B3** Contrato sem cliente | `PartnerContractRef.PartyId` nulo é tratado como `contract_not_found`. |
| **B4** Descrição editada no ERP | A edição da descrição de título de origem Aplicativo aplica `PartnerFreeText.Validate` (422 `personal_data_not_allowed`). Teste de integração. |
| **B5** % recebido do projeto | Não corrigido (pendência abaixo). |

### Pendências da revisão
- **B5:** o % recebido do projeto inclui o repasse a terceiros do título do aplicativo (o recebido conta o título inteiro). Corrigir junto com a leitura do projeto por partes (receita própria).
- **Limite do alerta configurável (M2):** o alerta da saúde usa o padrão (10 por dia ou 20% dos títulos abertos) fixo em `PartnerHealthRules`; deixar configurável por aplicativo na aba Saúde (como o prazo do lote) fica para uma próxima story.
