# INT-07b — Contrato externo com projeto de serviço, sem orçamento

| Campo | Valor |
|---|---|
| ID | INT-07b |
| Título | `PUT/GET /api/v1/integration/contracts/{externalId}` do contrato `partner-finance-v1`: cada contrato do cliente no sistema do parceiro vira um Contrato e um Projeto de serviço no ERP, sem orçamento, orçado nem marco |
| Tamanho | M |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §6, §7, §8 e §22 · [plano](../integracoes/api-financeira/00-plano.md) §4.2 e §4.3 (Contrato) · [INT-07a](INT-07a-cliente-pagador-pela-api.md) (cliente e revisão de segurança) · [EXE-07](EXE-07-resultado-do-contrato.md) (resultado do contrato) · REC-01a (assinatura) |
| Dependências | INT-07a (Done) |
| Bloqueia | INT-08a (título a receber), INT-09a (fechamento de competência) e REC-01g (assinatura por quantidade) |
| Repositórios | ERP |
| Ordem | 7 (marco M2) |

## User story
Como **dono**, quero **que cada contrato do meu cliente no sistema do parceiro vire um contrato com projeto no ERP**, para **ver o resultado por contrato**.

## Critérios de aceite (do backlog)
0. **Dado** o `externalId` do contrato, **então** ele é **estável pelo pagador**: um contrato por cliente pagador; quando o aplicativo reenvia com outro `agreement` (referência, início e fim), o contrato é o mesmo, o acordo novo vale dali em diante e o anterior fica no histórico. Nenhum contrato nem projeto novo nasce.
1. **Dado** `PUT /integration/contracts/{externalId}` com cliente conhecido, **então** cria Contrato (numeração do tenant, origem "Aplicativo {nome}") e Projeto de serviço, sem orçamento, sem orçado e sem marco.
2. **Dado** o contrato criado, **quando** abro o Comercial, **então** ele aparece com o chip "Contrato externo"; o link "Ver no {aplicativo}" não existe; relatórios que partem do orçamento não o contam.
3. **Dado** o bloco `subscriptions`, **então** cria a assinatura do contrato com um ou mais itens recorrentes (`itemCode`, preço unitário, quantidade) e dia de vencimento, por **mês calendário**; `itemCode` desconhecido: 422.
4. **Dado** `status: ended`, **quando** não há título em aberto nem fechamento pendente, **então** o contrato conclui; senão 409 com o motivo.
5. **Dado** cliente desconhecido, **então** 422 `validation` apontando `partyExternalId`.
6. **Dado** o contrato, **quando** abro a aba Resultado (EXE-07), **então** ela mostra receita, custo e margem, vindos dos títulos e dos fechamentos.
7. **Dado** contrato externo, **quando** alguém tenta editá-lo no ERP, **então** título, vigência e cliente são só leitura, com a `<Dica>` "Este contrato vem do {aplicativo}".

- **Escopos e permissões:** ação específica nova `projects.register_external` (seed patch: nenhum, nasce só com o Proprietário); `projects.view` para o `GET`.
- **Auditoria:** criação, alteração e conclusão, com a origem (a trilha leva "Integração {aplicativo} (autorizada por {pessoa})"); leitura pelo `GET` também.
- **Ajuda:** `Ajuda/comercial-contratos.md` e `Ajuda/comercial-contrato-resultado.md` atualizadas.
- **Não faz:** orçamento, marcos, etapas, horas; aditivo.

## Decisões de implementação (as que o backlog deixa abertas)
Nenhuma muda um CA; cada uma fecha um ponto de segurança ou de formato que a história cita sem detalhar. Seguem o desenho da INT-07a e as correções da revisão de segurança dela.

- **Ligação própria.** Tabela nova `commercial.contract_external_refs` (`app_id`, `external_id`, `contract_id`, `party_id`, conexão, início, fim, categoria), **única por aplicativo + `externalId`** e também **por aplicativo + cliente** (um contrato por cliente pagador, CA 0). `app_id` é `connected_apps.id`, o mesmo que dá o dono do pedido; reconectar não perde a ligação. Ela não guarda nome, documento nem contato. Os acordos ficam em `commercial.contract_external_agreements` (só inclusão, numerados; o vigente é o sem `superseded_at`, garantido por índice parcial).
- **Contrato sem orçamento.** `commercial.contracts.quote_id` e `revenue_account_id` passam a aceitar nulo (migration aditiva); `contracts.external_origin` ("Aplicativo {nome}", nulo no contrato do orçamento) é o que marca o contrato externo na lista, no detalhe e nas travas. O contrato nasce `Active`, com valor 0 (a receita vem dos títulos, INT-08a) e **sem** `ContractSigned`: nenhum marco, parcela, OS nem orçado. O projeto nasce `InProgress`, tipo Serviço (`execution_kind_source = External`), com o título do contrato como nome.
- **Isolamento por aplicativo, sem pergunta de oráculo.** O `connected_app` vem do token e nunca do corpo. `GET` e `PUT` de `externalId` de outro aplicativo: `GET` 404 igual ao inexistente; `PUT` cria a ligação do próprio aplicativo. `externalId` de formato inválido no `GET`: 404. O cliente é resolvido por `IPartnerPartyLinks` (Parties), que só devolve cliente que **este** aplicativo ligou e que ainda é ligável (ativo, não excluído, não anonimizado, papel cliente, PF só cliente): cliente de outro aplicativo, inativo ou anonimizado responde o mesmo 422 `validation` em `partyExternalId` (CA 5).
- **Escopo.** `PUT` exige `projects.register_external` (nova, só o Proprietário a recebe; o aplicativo parceiro só a usa se o Proprietário a concedeu na conexão); `GET`, `projects.view`. Fora de `partner-finance-v1` (Conecta, primeira parte): 403 `insufficient_scope`. A varredura da INT-06a-2 CA 16 passa a exigir `projects.view` e `projects.register_external`.
- **`externalId` não é dado pessoal.** Mesma regra da INT-07a para o `externalId` do contrato, da assinatura, a referência do acordo e a categoria: até 80 (categoria 60) caracteres de letras, números, `-`, `_`, `:` e `.`; CPF ou CNPJ válido é recusado com 422 (`PartnerCodes`, em BuildingBlocks).
- **Transação e trava.** Criação ou alteração, ligação, acordo e assinaturas numa transação só, serializada por `pg_advisory_xact_lock` de aplicativo + `externalId`; dois `PUT` simultâneos não duplicam contrato nem projeto. Violação de índice único vira 409 (`external_id_conflict`, ou `contract_exists_for_party` quando outro `externalId` do mesmo cliente tenta nascer). `Idempotency-Key` obrigatório (400 `idempotency_key_required`).
- **`PUT` repetido** no mesmo `externalId` responde 200 `updated` (`outcome`): atualiza `title`, `endsOn`, `category` e o acordo; **cliente e início não mudam pela API** (409 `field_change_requires_backoffice`). Acordo novo: o vigente é fechado (`superseded_at`) e o novo entra; o mesmo acordo reenviado não grava nada. Contrato encerrado: reenviar `ended` igual é idempotente; qualquer outra coisa 409 `contract_not_active` (não reabre pela API). Contrato cancelado no ERP: 409 `contract_not_active`.
- **Assinatura (`subscriptions[]`).** Cada assinatura tem `externalId` (código do aplicativo), `billingDay` (1 a 28, mês calendário), `startsOn` (padrão: o do contrato, nunca antes dele) e `items[]` (`itemCode`, `unitPrice` com até 2 casas, `quantity` inteira). Vira **uma linha de `contract_subscriptions` por item** (mensalidade = preço × quantidade; `external_id`, `external_unit_price` e `external_quantity` guardados para a REC-01g), sem fidelidade, carência, multa nem reajuste, início por data (ativa na hora se a data chegou, com `SubscriptionActivated`). Limites: 10 assinaturas por contrato, 20 itens por assinatura. `itemCode` inexistente, inativo ou não recorrente: o **mesmo** 422 (`subscriptions[i].items[j].itemCode`), sem dizer qual. Assinatura já gravada **não muda** por este `PUT` (reenviar igual não faz nada; diferente: 409 `field_change_requires_backoffice`; a quantidade do mês é do `usage`, REC-01g).
- **Sem cobrança automática do ERP.** `SubscriptionReader` (cobrança mensal da REC-01b) ignora as assinaturas com `external_id`: o título a receber desses contratos vem do aplicativo (INT-08a, `collection: erp`) e do uso (REC-01g). Evita cobrar em duplicidade; a REC-01g troca este filtro.
- **`status: ended` (CA 4).** Sem título em aberto no projeto (qualquer situação além de Paga e Cancelada) o contrato vai a `Completed`, o projeto a `Closed` e as assinaturas a `Ended`, sem multa nem título; senão 409 `contract_has_open_receivables` com a quantidade. **Fechamento pendente** entrou com a INT-09a: fechamento "Aguardando aceite" com linha do contrato responde 409 `contract_has_pending_closing`. O contrato nasce `active`; `ended` na criação é 422.
- **No ERP (CA 2 e 7).** O contrato externo aparece na lista e no detalhe com o chip "Contrato externo" e a origem "Aplicativo {nome}"; sem orçamento de origem, sem "Ver no {aplicativo}" (o ERP não guarda URL do parceiro). Título do projeto, vigência e cliente são só leitura (o servidor recusa mudar o nome do projeto: 409 `external_contract_read_only`), com `<Dica>` "Este contrato vem do {aplicativo}". Aditivo é recusado (409 `contract_external`). O projeto **não** sai pela API do Conecta (`/customers/{id}/projects`).
- **Resposta (PUT e GET), sem nada do ERP além do que o aplicativo já sabe:** `externalId`, `partyExternalId`, `number` (número legível do tenant), `title`, `status` (`active`, `ended` ou `cancelled`), `startsOn`, `endsOn`, `category`, `agreement` (o vigente), `agreementHistory` (até 20) e `subscriptions[]`; só no `PUT`, `outcome` (`created` ou `updated`). **Nunca** o id do contrato nem do projeto, valores internos ou nomes do cliente.
- **Avisos:** a história não publica aviso de contrato.

## O que muda (ERP)
- `Commercial.Domain`: `ContractExternalRef`, `ContractExternalAgreement`; `Contract.QuoteId`/`RevenueAccountId` anuláveis e `ExternalOrigin`; `ContractSubscription.ExternalId`/`ExternalUnitPrice`/`ExternalQuantity` e `EndWithContract`; `ExecutionKindSource.External`.
- `Commercial.Application`: `PartnerContractService`; ajustes de quem lia `QuoteId` (detalhe, linha do tempo, PDF, aditivo).
- `Commercial.Endpoints`: `PartnerContractEndpoints` (`PUT`/`GET /api/v1/integration/contracts/{externalId}`).
- `Parties.Contracts`: `IPartnerPartyLinks` (implementado pelo `PartnerPartyService`).
- `BuildingBlocks`: ação `projects.register_external`, escopo em `PartnerFinanceV1Scopes`, `PartnerCodes`, códigos de erro aditivos.
- Migration aditiva (`PartnerContractExternalRefs`); `openapi-integration-v1.json`, `src/Web/openapi.json` e o cliente TS (aditivos).
- Front: chip "Contrato externo", origem e `<Dica>` no contrato e no projeto; ajuda.

## Testes
- Unidade: regras de entrada (`PartnerContractRulesTests`).
- Integração (CI): `PartnerContractTests` — CA 0 a 5 e 7, isolamento entre dois aplicativos (404), escopo (`projects.register_external` ausente: 403), `externalId` CPF/CNPJ, cliente de outro aplicativo (422), `itemCode` desconhecido, `ended` com e sem título em aberto, mesmo cliente com outro `externalId` (409), concorrência.
- Varredura `partner-finance-v1` (`PartnerAppTests`) e a tabela de escopos do `IntegrationApiTests` incluem as rotas.
- Front (Vitest): chip e leitura somente do contrato externo.

## Fica para depois
- Título pelo aplicativo (INT-08a). (A trava de fechamento pendente no `ended` entrou com a INT-09a.)
- Quantidade do mês por `usage` e cobrança da assinatura externa (REC-01g).
- Achados baixos da revisão de segurança: (3) o índice único cliente+app vale também para contrato encerrado, então o cliente que volta não abre contrato novo (decisão pendente); (4) a validação "nasce active" antes do lock pode dar 422 indevido em corrida; (5) o Down da migration exige apagar os contratos externos antes; (6) cliente inativado no ERP impede o app de encerrar o contrato; (7) `projects.register_external` aparece no editor de grupos humanos sem efeito.
- Campo no DTO da assinatura para esconder as ações no front por assinatura (hoje a tela usa o `externalOrigin` do contrato); `IssueExtraAsync` (Finance) não vê a assinatura externa, o bloqueio fica no ciclo de vida do Commercial.
