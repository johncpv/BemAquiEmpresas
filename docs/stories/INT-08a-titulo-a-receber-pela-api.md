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

- **Escopos e permissões:** `finance.create` (criar e alterar), `finance.edit` (cancelar), `finance.view` (GET e PDF). Nenhuma ação nova no catálogo.
- **Auditoria:** `PartnerReceivable` e `PartnerReceivablePart` auditáveis (criação, alteração, cancelamento); o título (`Receivable`) e o boleto (`BillingSlip`, emissão da cobrança) já eram; leitura do PDF auditada (`slip-pdf`).
- **Ajuda:** `Ajuda/financeiro-receber-titulo.md` (seção "Título de aplicativo") e `Ajuda/financeiro-receber.md` (origem "Aplicativo").
- **Migration:** `PartnerReceivablesInt08a`, aditiva: tabelas `finance.partner_receivables` e `finance.partner_receivable_parts` e a coluna `finance.partner_period_closings.titles_revenue`.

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

## Não faz (com motivo)
- Título já liquidado (INT-08b); nota (FIS-07); cartão.
- Avisos `receivable.*` ao aplicativo (INT-10).
- `receivableExternalIds` do lote de liquidação (INT-14a) continuam recusando com `receivable_not_found`: ligar o lote ao título é da INT-08b.

## Contrato da API (`partner-finance-v1`, aditivo)
- `PUT /api/v1/integration/receivables/{externalId}` (`finance.create`, `Idempotency-Key`, até 64 KB): `partyExternalId`, `contractExternalId?`, `category?`, `description?` (até 80), `competence?` (`AAAA-MM`), `issueDate`, `dueDate`, `amount`, `composition?[]` (`nature`, `amount`), `collection` (`erp`|`none`) → 201 (`result: created`) ou 200 (`updated`/`unchanged`) com o título.
- `POST /api/v1/integration/receivables/{externalId}/cancel` (`finance.edit`, `Idempotency-Key`): `{ reason }` → 200 com o título.
- `GET /api/v1/integration/receivables/{externalId}` e `GET …/pdf` (`finance.view`). Título de outro aplicativo: 404 igual ao inexistente.

## Testes
- Unidade: `PartnerReceivableUnitTests` (validação, composição, campos travados, hash, id do pedido do boleto, situação da cobrança).
- Integração (`PartnerReceivableTests`, Testcontainers): criação e composição (partes, contas, DRE, sem conta em dobro); cobrança pendente, boleto pedido no reenvio, alteração com boleto cancelado e reemitido pelo consumidor, cancelamento; pago (409); idempotência e paralelo; competência fechada; isolamento entre aplicativos (404); edição pelo ERP recusada.
- Front (Vitest): `receivables.test.ts` (origem "Aplicativo" e campos travados).
