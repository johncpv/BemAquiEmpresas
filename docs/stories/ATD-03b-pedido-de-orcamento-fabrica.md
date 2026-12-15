# ATD-03b — Pedido de orçamento para fábrica pelo Conecta

| Campo | Valor |
|---|---|
| ID | ATD-03b |
| Título | Na fábrica, o atendente abre pelo Conecta um **pedido de orçamento**: orçamento em rascunho no Comercial do BemAqui Empresas com o cliente e o texto do que ele pediu, número `ORC-…`, origem "Conecta" e aviso ao Comercial; rota nova `POST /api/v1/integration/quote-requests` com o escopo `quotes.create` (criado na INT-04) |
| Tamanho | M |
| Status | Done (verificada em 08/12/2026): ERP (125183df, PR #310) e Conecta (3628439b) na main |
| Requisitos | [ADR 0052](../adr/0052-integracoes-conecta-e-marketplaces.md) §3 · [ADR 0053](../adr/0053-aplicativos-conectados.md) §5 e §13 · [Plano](../integracoes/00-plano-integracoes.md) §3.3 e §7 item 2 · [INT-03](INT-03-api-integracao-v1.md) · [INT-04](INT-04-ajustes-avisos-e-conexao.md) (CA 7, 8, 14) · COM-01a |
| Dependências | INT-04 (escopo e reautorização); ATD-01, ATD-02, **ATD-03a** (cadastro do cliente e padrões de cartão na conversa); módulo `quotes` liberado (perfil `factory`) |
| Bloqueia | — |
| Repositórios | **ERP** (rota, colunas de origem, limite, aviso ao Comercial) e **Conecta** (formulário na conversa) |
| Ordem | ERP em paralelo com a ATD-06a; Conecta depois da ATD-03a |

## User story
Como **atendente de uma fábrica que usa o Conecta**, quero **registrar no BemAqui Empresas o pedido de orçamento que o cliente fez no WhatsApp**, para **o Comercial receber o pedido com o cliente certo e o texto do que ele quer, sem redigitar nada**.

## Contexto
- ADR 0052 §3: o projeto segue sendo o pedido do sob encomenda; pelo Conecta a fábrica abre **pedido de orçamento**, rascunho no Comercial; peça de prateleira usa o pedido de venda (ATD-03a).
- O escopo `quotes.create` e a reautorização única ficam na INT-04 (CA 7 e 8); esta story faz a rota e o uso.
- O orçamento do ERP nasce `Draft` por `QuoteCreateInput(PartyId, ContactId, SiteAddressId)` e tem `Notes`; preço, custo e margem são do Comercial.

## Critérios de aceite

### ERP
1. **[Segurança]** **Dado** `quotes.create` efetivo, **quando** o aplicativo chama `POST /api/v1/integration/quote-requests` com `Idempotency-Key` e `{customerId, externalId, request}`, **então** o ERP cria pelo serviço do Comercial um orçamento **`Draft`** para o cliente (papel Cliente; outro tenant ou inexistente, 404) com `Notes` = "Pedido de orçamento pelo Conecta:" + o texto (até 2.000 caracteres, **texto puro**: controle removido, sem HTML, exibido escapado em toda tela e PDF), sem itens, preço ou custo; origem, aplicativo, autor e atendente vêm do token e do `BemAqui-On-Behalf-Of`; responde 201 `{id, number, status: "Draft", createdAt}`; mesma chave ou `externalId` com outro corpo → 409 (`idempotency_key_reused`, `external_id_conflict`), por aplicativo + empresa (INT-04 CA 6).
2. **[Segurança]** **Dado** pedidos de orçamento pelo aplicativo, **quando** passam de **3 por cliente em 24 h**, de `Integrations:QuoteRequestDailyCapPerApp` (padrão 50) por aplicativo no dia ou de `Integrations:QuoteRequestDailyCap` (padrão 150) por empresa no dia, **então** 429 `rate_limited` com `Retry-After`, além da política `app-api`.
3. **Dado** o orçamento criado, **quando** grava, **então** quem tem `quotes.edit` recebe "Novo pedido de orçamento pelo Conecta: {cliente}" com o link; a lista mostra o chip "Pelo Conecta" com a `<Dica>` "Aberto pelo atendimento no Conecta; complete itens e preço"; o texto continua **editável** pelo Comercial.
4. **Dado** sem módulo `quotes`, sem `quotes.create` efetivo ou sem `conecta`, **quando** chamado, **então** 403 `module_not_released` ou `insufficient_scope`; o `integration-v1` cresce de forma aditiva (teste de contrato).

### Conecta
5. **Dado** o contato identificado (ATD-02) **com identidade confirmada** (telefone ou código; cadastro feito na conversa também vale, porque o orçamento é dele), **quando** o atendente clica "Pedido de orçamento", **então** o formulário traz o cliente e um texto sugerido marcado **"Resumo das últimas mensagens: confira antes de enviar"** (editável, contador até 2.000); nada sai sem "Enviar ao Comercial"; chave e `externalId` (`atd-orc-<id>`) gravados antes da chamada.
6. **Dado** a concessão sem `quotes.create`, **quando** a conversa abre, **então** o botão aparece **desabilitado** com a `<Dica>` "O BemAqui Empresas ainda não liberou pedidos de orçamento para o Conecta. O Proprietário libera em Configurações → Integrações → Conecta → Autorizar de novo.".
7. **Dado** 201, **quando** chega, **então** a conversa mostra "Pedido de orçamento ORC-… enviado ao Comercial em dd/mm" (nota interna e cartão), com o próximo passo "Avisar o cliente" (prévia: "Recebemos seu pedido de orçamento ORC-…; o Comercial vai te enviar a proposta.").
8. **Dado** cliente sem cadastro, **quando** abre o pedido de orçamento, **então** vem antes o cadastro mínimo da ATD-03a CA 2 (sem endereço).

## Regras de negócio e técnicas
- **Rota nova (ERP):** `POST /api/v1/integration/quote-requests` (`quotes.create`), `MapIntegrationGroup`, `RequireModule("quotes")`, `RequirePermission("quotes.create")`, `Idempotency-Key` obrigatória, `no-store`; erros `validation`, `not_found`, `idempotency_key_required`, `idempotency_key_reused`, `idempotency_in_progress`, `external_id_conflict`, `rate_limited`, `insufficient_scope`, `module_not_released`.
- **Unicidade:** `(origin, source_app_id, external_id)` em `commercial.quotes` (colunas novas, migration aditiva), dono = aplicativo + empresa.
- **Sem aviso de saída** `quote.*` na v1.

## O que muda em cada repositório
**ERP:** rota no `Commercial.Endpoints` sobre o serviço de orçamento; colunas de origem; limite; notificação; chip; sanitização do texto; OpenAPI `integration-v1`; ajudas `Ajuda/comercial-orcamentos.md` e `Ajuda/comercial-orcamento.md` (chip e origem).
**Conecta:** botão e formulário na conversa (web e app, folha com prévia no app), `ErpQuoteRequestLink` (conversa, contato, atendente, `erp_quote_id`, número, chave, `externalId`).

## Telas e estados
- **Conecta:** formulário com carregando, erro e "Enviando…"; botão desabilitado com Dica (CA 6); sucesso com o próximo passo.
- **ERP:** chip "Pelo Conecta"; notificação.
- **Verbos:** "Enviar ao Comercial" → "Enviado ao Comercial"; "Avisar o cliente" → "Cliente avisado".

## Plano de testes
- **ERP, integração (Testcontainers):** criação com trilha do aplicativo e do atendente; idempotência; limites; 403 sem escopo e sem módulo; IDOR; texto com HTML e controle sai escapado; teste de contrato.
- **Conecta:** formulário, botão desabilitado sem escopo, repetição sem duplicar.

## Tarefas
- [x] ERP: rota, colunas, limite, notificação, chip, sanitização, OpenAPI, ajudas.
- [x] Conecta: botão, formulário, cartão e mensagem ao cliente (web e app), manual e runbook.
- [ ] ERP primeiro (PR, CI, deploy), depois o Conecta (com o maintainer; nada foi publicado).

## Dev Notes
- **ERP:** `src/Modules/Commercial/BemAqui.Commercial.Application/QuoteService.cs`, `QuoteDtos.cs` (`QuoteCreateInput`), `QuoteService.Header.cs` (`Notes`), `src/Modules/Commercial/BemAqui.Commercial.Domain/Quote.cs` (`QuoteStatus.Draft`), `src/Modules/Sales/BemAqui.Sales.Endpoints/IntegrationOrderEndpoints.cs` (molde).
- **Conecta:** os mesmos da ATD-03a.

### Implementação (29/11/2026)
- **ERP, domínio:** `Quote` ganha `Origin` (`Backoffice`, `Conecta`, `Api`; padrão `Backoffice`), `SourceAppId`, `SourceAppName`, `ExternalId` e `ExternalHash` (todos `[AuditOnCreateOnly]`). `QuoteRequestRules` (Domain) faz o texto puro (`Sanitize`: tira tags, `<` e `>`, controle, invisíveis de formatação e separadores; normaliza quebras), as observações com o prefixo e a espera do limite.
- **ERP, migration aditiva `QuoteRequests`:** cinco colunas em `commercial.quotes` (`origin` com padrão `'Backoffice'`), `notes` de 2.000 para 2.200 (aumentar é aditivo), índice único `ux_quotes_origin_app_external` (`origin, source_app_id, external_id`, filtrado por `external_id IS NOT NULL`) e `ix_quotes_app_created` para os limites.
- **ERP, aplicação:** `QuoteRequestService` (Commercial.Application) valida, repete pelo id externo (mesmo hash → 200 com o mesmo orçamento; outro → 409 `external_id_conflict`), confere o cliente pelo `IParties` (404 igual para inexistente, apagado, de outro tenant ou sem o papel Cliente), aplica os limites contando em `commercial.quotes` (3 por cliente em 24 h somando os aplicativos; `Integrations:QuoteRequestDailyCapPerApp`, padrão 50, por aplicativo e `Integrations:QuoteRequestDailyCap`, padrão 150, por empresa no dia de Brasília; os apagados contam) e cria pelo `QuoteService.CreateAsync` (mesma gravação do número, contato e obra sugeridos, termos padrão). O autor (`created_by`) é quem autorizou; o aplicativo e o atendente ficam na origem da auditoria (`AuditOrigin`, INT-04 CA 14). Aviso `quotes.request` a quem tem `quotes.edit`, uma vez por orçamento e pessoa (`NotifyOnceAsync`).
- **ERP, rota:** `IntegrationQuoteEndpoints` (Commercial.Endpoints) no `MapIntegrationGroup` (token de aplicativo, `no-store`, política `app-api`), `RequirePermission("quotes.create")` (o módulo `quotes` vem da permissão: `module_not_released`; sem o escopo, `insufficient_scope`), `RequireIdempotencyKey()` (escopo por aplicativo, `app:{client_id}`, em `shared.idempotency_records` no banco do tenant). Corpo com `JsonUnmappedMemberHandling.Disallow`. Resposta só `{id, number, status, createdAt}`. 429 pelo `IntegrationApi.RateLimited` com `Retry-After`. Validação sai 422 `validation`, como as outras rotas de escrita de integração.
- **ERP, telas:** `OriginChip` (chip "Pelo Conecta" com a `<Dica>`) na lista e no cabeçalho do orçamento; `QuoteSummary` e `QuoteDetail` ganham `origin` (aditivo). Observações seguem editáveis (limite do cabeçalho e do PDF agora 2.200). Ajudas `comercial-orcamentos.md` e `comercial-orcamento.md`.
- **Conecta:** `ErpQuoteRequestLink` (migration aditiva `AddErpQuoteRequestsAtd03b`), `ErpQuoteRequestService`, `ErpQuoteRequestRules`, `ErpQuoteRequestsController`; web `ErpQuoteSection.vue`; app `ErpQuoteSheet.tsx`; manual (8.z1) e runbook (seção 18).

### Revisão de segurança (29/11/2026)
- **M1 (LGPD), ERP:** a exportação do titular traz o bloco "Pedidos de orçamento enviados pelo aplicativo" (texto das observações dos orçamentos com `Origin != Backoffice` do `PartyId`). Na anonimização (grupo contato do terceiro, "telefone, e-mail e observações"), o que vem depois do prefixo "Pedido de orçamento pelo Conecta:" (ou "…pelo aplicativo:") vira o marcador em todos os orçamentos do `PartyId`, revisões e cópias incluídas; o prefixo e o resto do orçamento ficam. O snapshot do contrato **não copia** observações que começam com o prefixo (`QuoteRequestRules.WithoutRequestText`): a opção mais segura, porque o snapshot não é anonimizado; a ajuda explica que, para levar observações ao contrato, o Comercial apaga a linha do prefixo e o texto do cliente. Na aba Dados do orçamento de origem Conecta (ou aplicativo), a `<Dica>` "Não registre documento nem dado sensível aqui" nas observações.
- **M2:** cota diária por aplicativo `Integrations:QuoteRequestDailyCapPerApp` (padrão 50) e, como segunda barreira, o teto da empresa `Integrations:QuoteRequestDailyCap` (padrão 150). Teto estourado avisa o Proprietário (`quotes.request_limit`, `NotifyOnce` por dia, teto e aplicativo), fora da transação desfeita.
- **M3:** a criação roda numa transação com `pg_advisory_xact_lock` por (tenant, cliente) e por (tenant, dia), nessa ordem; a repetição pelo id externo e os limites são conferidos depois das travas. O `QuoteService.CreateAsync` entra na transação aberta. Substitui a decisão (3) da v1.0 ("podem passar 1 do limite").
- **B1:** o texto puro mantém pares de substitutos válidos (emoji), tira os soltos e os invisíveis U+3164, U+115F, U+1160, U+FFA0 e U+2800, e normaliza em NFC. Tempo esgotado de expressão regular sai 422 `validation`.
- **B2:** `externalId` só com `[A-Za-z0-9._:-]` (até 80); fora disso, 422.
- **B3:** o nome do atendente na origem da auditoria é o que o aplicativo declara no `BemAqui-On-Behalf-Of`; o ERP não confere esse nome (o aplicativo responde por ele; o autor confiável é quem autorizou a conexão).
- **B4:** `shared.idempotency_records` fica no banco de cada tenant (`BemAquiDbContext`/`TenantDbContext`), então a chave já é separada por empresa; nada a mudar.
- **B5:** a idempotência (chave e id externo) é **por aplicativo**: reconectar não perde e o banco do tenant separa as empresas. Comentários e texto da story corrigidos.
- **Pendência (auditoria):** a anonimização não reescreve o histórico de `audit_log`. As gravações feitas durante a anonimização entram só com o nome do campo (modo `Anonymized`), mas a entrada de criação do orçamento e as edições anteriores das observações continuam com o texto antes/depois. Tratar numa story própria da LGPD (expurgo ou máscara das observações no histórico da auditoria).
- **Conecta:** C1 (no `Created` o `RequestText` vira o trecho do cartão, até 80; o texto inteiro só no `Pending` e no `Rejected`, até a retenção de 30 dias), C2 (número do ERP validado com `^[A-Z]{2,5}-[0-9]{4}-[0-9]{1,8}$`, fora disso `invalid_response`), C3 (texto acima de 8.000 recusado antes de normalizar; `RequestSizeLimit` de 64 KB no controller) e B6 (link "Ver no BemAqui Empresas" do pedido de venda da ATD-03a para `/app/loja/pedidos/{id}`).

## Fora do escopo
- `quotes.view`, avisos `quote.*`, anexos (fotos, plantas), orçamento pela IA, preço ou itens pelo Conecta.

## Pontos em aberto
Decididos (PO, 27/11/2026): anexos fora da v1; acompanhar o orçamento pelo Conecta depois do piloto; IA abrindo orçamento só depois do piloto da ATD-04, com envio por atendente. Pendente (revisão de segurança, 29/11/2026): o histórico do `audit_log` guarda o texto antes/depois das observações e não é reescrito na anonimização do titular.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 27/11/2026 | 0.1 | Story separada da ATD-03 por mudar o ERP. | Claude (planejamento) |
| 27/11/2026 | 0.2 | Revisões de 27/11/2026: arquitetura, segurança, UX; decisões do PO. Escopo e reautorização movidos para a INT-04; tamanho M; depende da ATD-03a; texto escapado e editável; botão desabilitado com Dica; texto sugerido marcado para conferir; dono = aplicativo + empresa. | Claude (planejamento) |
| 29/11/2026 | 0.3 | **Revisão antes de implementar.** **Arquitetura:** o Commercial só usa o contrato `IParties` para o cliente e o `IUserDirectory`/`INotificationService` dos BuildingBlocks; nenhuma tabela de outro módulo; o Conecta fala só pela API pública (`integration-v1`), sem banco nem rede privada do ERP. Regra do hub mantida: o ERP funciona igual sem o Conecta (orçamento comum segue `Backoffice`, a rota é só mais uma entrada) e o Conecta sem o escopo (botão desabilitado com a Dica) ou sem o ERP (seção some). **Segurança:** escopo `quotes.create` ∩ permissão atual de quem autorizou (INT-01 CA 16); módulo pela permissão; tenant pelo host + `tid` do token; `Idempotency-Key` e id externo escopados por aplicativo (no banco do tenant); IDOR com o mesmo 404; corpo com campo desconhecido recusado (origem nunca do corpo); texto puro no servidor e escapado em toda tela (React) e no PDF (QuestPDF `Text`); resposta mínima sem dado do cliente; logs dos dois lados sem o texto, o telefone ou o nome (só ids e o código). **LGPD:** o texto do cliente fica nas observações do orçamento (finalidade: proposta; o orçamento é documento comercial mantido na anonimização do titular, como hoje, e as observações livres não são apagadas: ponto para a revisão de segurança) e, no Conecta, 30 dias no `ErpQuoteRequestLink` (apagado antes quando o contato pede para ser esquecido). **UX:** ERP com chip + Dica, aviso que leva ao orçamento e ajudas; Conecta com carregando, erro com ação, "Enviando…", sucesso com o próximo passo "Avisar o cliente" e prévia. | Claude (dev) |
| 29/11/2026 | 1.0 | **Implementada** (ERP e Conecta, sem push). Decisões tomadas sem o PO (as mais seguras): (1) `notes` sobe de 2.000 para 2.200 (aditivo) para caber o prefixo + 2.000 do cliente; cabeçalho e PDF aceitam 2.200. (2) Validação sai 422 `validation` (padrão das rotas de escrita de integração), não 400; o Conecta trata pelo `code`. (3) Os limites contam os pedidos de todos os aplicativos e também os apagados (apagar não libera vaga); dois pedidos simultâneos podem passar 1 do limite (sem trava; o teto segue valendo). (4) Nova revisão ou cópia de um pedido do Conecta nasce `Backoffice` (o chip fica só no original; o id externo não é copiado). (5) Link do aviso e do "Ver no BemAqui Empresas": `/app/orcamentos/{id}`. (6) No Conecta, liberação do supervisor sem código não conta como identidade confirmada; a IA não abre pedido de orçamento (fora do escopo); o texto sugerido usa só mensagens de texto do cliente (sem internas, sensíveis e mídia). | Claude (dev) |
| 29/11/2026 | 1.1 | **Revisão de segurança corrigida** (ERP e Conecta). M1 LGPD: texto do aplicativo na exportação do titular, anonimizado em todos os orçamentos do terceiro (revisões e cópias), fora do snapshot do contrato e com a Dica nas observações; histórico do `audit_log` fica como pendência. M2: cota por aplicativo (50) antes do teto da empresa (150) e aviso ao Proprietário. M3: travas `pg_advisory_xact_lock` por (tenant, cliente) e (tenant, dia) na transação da criação. B1 (emoji, invisíveis, NFC, timeout → 422), B2 (`externalId` restrito), B3 (atendente declarado pelo aplicativo), B4 (idempotência no banco do tenant), B5 (idempotência por aplicativo). Conecta: C1 (só o trecho de 80 no `Created`), C2 (número do ERP validado), C3 (texto bruto e corpo limitados) e B6 (link `/app/loja/pedidos/{id}`). | Claude (dev) |
| 08/12/2026 | — | Status conferido contra o código dos dois repositórios: Done. | Claude (auditoria) |
