# INT-07a — Cliente pagador (PJ ou PF) pela API, por `externalId`

| Campo | Valor |
|---|---|
| ID | INT-07a |
| Título | `PUT/GET /api/v1/integration/parties/{externalId}` do contrato `partner-finance-v1`: o aplicativo parceiro cria ou liga o cliente pagador (PJ ou PF) por um id dele, sem guardar id do ERP |
| Tamanho | P |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §7, §8 e §22 · [plano](../integracoes/api-financeira/00-plano.md) §4.2, §4.3 (Cliente) e §7 · [INT-04](INT-04-ajustes-avisos-e-conexao.md) CA 11 (contato informado por aplicativo) · PRD §5.2 (Terceiros) · ADR 0018 (dado pessoal) |
| Dependências | INT-06a-2 (contrato, escopos e `externalId` por aplicativo), INT-06b, INT-11 e INT-12a (Done) |
| Bloqueia | INT-07b (contrato externo) e INT-08a (título a receber) |
| Repositórios | ERP |
| Ordem | 6 (marco M2) |

## User story
Como **aplicativo parceiro**, quero **enviar meus clientes por um id meu**, para **referenciá-los em contratos e títulos sem guardar ids do ERP**.

## Critérios de aceite (do backlog)
1. **Dado** `PUT /integration/parties/{externalId}` com CNPJ ou CPF novo, **então** cria o terceiro com papel cliente e responde `created`.
2. **Dado** documento que já existe no tenant, **então** **liga** o `externalId` ao cadastro existente (`matched`) e **não grava contato nenhum**: o contato e a inscrição municipal enviados são ignorados, sem erro (decisão de 05/12/2026, revisão de segurança; só no `created` o contato é gravado).
3. **Dado** documento inválido, **então** 422 `validation`.
4. **Dado** o mesmo `externalId` com outro documento, **então** 409 `field_change_requires_backoffice`.
5. **Dado** `GET` do mesmo `externalId`, **então** devolve o cliente; `externalId` de outro aplicativo responde 404.
6. **Dado** contato gravado por aplicativo, **então** fica marcado "informado por aplicativo" (regra da INT-04).
7. **[LGPD]** **Dado** cliente PF, **quando** o aplicativo lê pelo `GET`, **então** o CPF sai mascarado; nenhum aviso leva nome, documento ou contato.
8. **[LGPD]** **Dado** o contrato da rota, **então** só existe papel **cliente pagador**: não há campo de chave Pix, dado bancário nem papel de prestador; o guia e o termo de parceiro proíbem enviar prestador terceiro como cliente, e a plataforma pode suspender o aplicativo (INT-11).

- **Escopos e permissões:** `parties.create` (novo), `parties.edit` (completar), `parties.view` (GET).
- **Auditoria:** criação e alteração com a origem do aplicativo.
- **Ajuda:** sem tela nova.
- **Não faz:** prestador terceiro (promotor, entregador), em nenhuma forma; fornecedor; mudar documento.

## Decisões de implementação (as que o backlog deixa abertas)
Nenhuma muda um CA; cada uma fecha um ponto de segurança ou de formato que a história cita sem detalhar.

- **Ligação própria.** Tabela nova `parties.party_external_refs` (`app_id`, `external_id`, `party_id`, origem `Created`/`Matched`, conexão, data), **única por aplicativo + `externalId`**. `app_id` é `connected_apps.id`, o mesmo que dá o dono do pedido, então reconectar não perde a ligação (ADR 0058 §8). Ela **não guarda nome, documento nem contato**: o dado pessoal fica só no cadastro (anonimização do terceiro vale para a ligação). A ligação é `IAuditable`.
- **Escopo por operação.** A rota aceita quem tem `parties.create` **ou** `parties.edit`; dentro dela, cadastro novo exige `parties.create`, e ligar a cadastro existente ou completar contato exige `parties.edit` (senão 403 `insufficient_scope` com o escopo que falta). O `GET` exige `parties.view`.
- **`PUT` repetido** no mesmo `externalId` (já ligado) responde 200 `updated`: confere o documento (CA 4) e só completa contato vazio. **O nome não muda pela API** ("o nome é alterado no ERP").
- **Resposta (PUT e GET), sem nada do ERP além do que o aplicativo já sabe:** `externalId`, `kind`, `name`, `document`, `canBill`, `canInvoice` e, só no PUT, `status` (`created`, `matched` ou `updated`). **Nunca** o id do ERP, e-mail, telefone, endereço, nem o que o cadastro já tinha. CPF mascarado (`***.456.789-**`) e nome de pessoa física abreviado (primeiro nome e iniciais, como na busca por documento da INT-03); CNPJ e razão social vão inteiros (dado da empresa que o aplicativo mesmo enviou).
- **"Liga ao cadastro existente" sem abrir a base:**
  - cada ligação **nova** por documento gasta uma consulta do mesmo limite das buscas de cliente (por minuto, teto diário do aplicativo parceiro e do tenant, 429 `rate_limited`), é auditada com o documento em hash e conta para o alerta de anomalia da INT-03;
  - só liga cadastro **ativo, não anonimizado, com papel cliente** e, sendo **pessoa física, só com o papel cliente** (PF com papel de prestador, transportador ou fornecedor nunca é ligada). Qualquer outro caso responde o mesmo 409 `party_exists`, sem id e sem dizer o motivo;
  - no `matched` o contato enviado (e-mail, telefone, endereço, inscrição municipal) é **ignorado, sem erro** e nada do cadastro volta na resposta: o aplicativo não descobre, não sobrescreve nem planta contato num cliente que já existe no ERP. Só no `created` o contato é gravado (marcado "informado por aplicativo", INT-04 CA 11); o `PUT` repetido de um cliente que o próprio aplicativo criou só completa campo vazio. Dado inválido é recusado igual para qualquer cadastro.
- **`externalId` de outro aplicativo** (e `externalId` de formato inválido) responde 404 no `GET`, igual ao inexistente. No `PUT`, o `externalId` é sempre o do próprio aplicativo: outro aplicativo que mande o mesmo texto cria a ligação dele.
- **Cadastro ligado que o ERP inativou, excluiu ou anonimizou:** `GET` 404; `PUT` 409 `party_unavailable` (código novo, aditivo).
- **Avisos:** a história não publica aviso nenhum (os avisos `receivable.*` entram na INT-10 e só levam ids, `external_id`, número, situação, valor e datas, regra da ADR 0058 §14). Um teste prova que nenhum evento nem a auditoria de leitura guarda nome, documento ou contato.
- **Contrato:** rotas no grupo `integration` com o contrato `partner-finance-v1` (`MapIntegrationGroup(contract)`); o Conecta (`integration-v1`) e a primeira parte recebem 403 `insufficient_scope`. A varredura da INT-06a-2 CA 16 (todo escopo permitido ao parceiro é exigido por alguma rota) passa a valer; os escopos de módulos que ainda não têm rota ficam numa lista explícita no teste, e cada história futura a esvazia.
- Idempotência: `Idempotency-Key` obrigatório (400 `idempotency_key_required` sem ele); a mesma chave com o mesmo corpo devolve a resposta original.

## O que muda (ERP)
- `Parties.Domain`: `PartyExternalRef`; `Parties.Infrastructure`: configuração, auditoria e migration aditiva (`parties.party_external_refs`).
- `Parties.Application`: `PartnerPartyService` e `PartiesContract.FillAsync(…, keepExisting)`; `PartyContactFill` ganha `MunicipalRegistration` (opcional, aditivo).
- `Parties.Endpoints`: `PartnerPartyEndpoints` (`PUT`/`GET /api/v1/integration/parties/{externalId}`).
- `BuildingBlocks`: `MapIntegrationGroup(contract)` e o código `party_unavailable` em `IntegrationErrorCodes`.
- `openapi-integration-v1.json`, `src/Web/openapi.json` e a referência de rotas da tela do Conecta (regenerados; aditivos).

## Testes
- Unidade: formato do `externalId` e das regras de entrada (`PartnerPartyServiceRulesTests`).
- Integração (CI): `PartnerPartyTests` — CA 1 a 8, isolamento entre dois aplicativos (404), escopo por operação, "matched" sem sobrescrever contato nem devolver contato, PF com papel de prestador, limite de consultas, ausência de dado pessoal em avisos e auditoria.
- Varredura `partner-finance-v1` (`PartnerAppTests`): passa a valer com as rotas; lista explícita dos escopos sem rota ainda.

## Correções da revisão de segurança (05/12/2026)
- Criação ou ligação e vínculo numa **transação só**, serializada por aplicativo + `externalId` (`pg_advisory_xact_lock`): dois `PUT` simultâneos não deixam cadastro órfão.
- **`externalId` não pode ser dado pessoal:** CPF ou CNPJ válido (com ou sem pontuação) é recusado com 422 `validation`. O guia do parceiro e o termo dizem que o `externalId` é um código do aplicativo, nunca CPF, nome, e-mail ou telefone.
- **Anonimização da pessoa física** apaga as ligações (`parties.party_external_refs`), que entram no plano como "Ligações com aplicativos"; o aplicativo passa a ver 404.
- A regra de "ligável" (ativo, não excluído, não anonimizado, papel cliente, PF só cliente) vale ao ligar, no `GET` (404) e no `PUT` repetido (409 `party_unavailable`).
- Cadastro excluído conta como existente e não ligável antes da checagem de escopo (sem oráculo).
