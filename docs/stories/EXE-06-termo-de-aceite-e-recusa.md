# EXE-06 — Termo de aceite e recusa do cliente

| Campo | Valor |
|---|---|
| ID | EXE-06 |
| Título | Termo de aceite em PDF (etapas, checklist, entregáveis e observações) enviado por e-mail ao contato do cliente pela fila; "Registrar recusa" com motivo, que volta o projeto à etapa escolhida reaproveitando o reabrir da EXE-03c |
| Tamanho | M |
| Status | Done (29/11/2026) |
| Requisitos | [Proposta](../produto/execucao-pos-contrato.md) §4.2 e §7.2 · EXE-01a (aceite, `RegisterAcceptanceAsync`, `AcceptanceRevertedConsumer`) · EXE-03b/c (concluir e `ReopenStageAsync`) · EXE-05a (travas por etapa) · PRD-05 (padrão da reprovação de qualidade) · COM-03 (PDF e envio pela fila) · R-SEC-5 |
| Dependências | EXE-03c |
| Bloqueia | — |

## User story
Como **responsável pelo projeto de serviço**, quero **mandar ao cliente um termo de aceite formal e, se ele recusar, registrar a recusa e voltar à etapa que precisa ser refeita**, para **ter prova do que foi entregue e corrigir o rumo sem bagunçar o financeiro.**

## Critérios de aceite

**Termo de aceite em PDF**
1. **Dado** um projeto de serviço `Delivered` sem aceite vigente, **quando** clico "Termo de aceite" e "Baixar PDF" (com observações opcionais, até 2.000 caracteres), **então** o sistema gera o termo com QuestPDF no padrão dos PDFs de contrato e projeto (moldura do tenant): número e nome do projeto, contrato, cliente (nome e documento), data da entrega, **etapas** (letra, nome, situação, data da conclusão), **checklist** de cada etapa (Feito, Não se aplica, Pendente), **entregáveis** (itens do projeto: descrição e quantidade, sem preço), observações e os campos de assinatura **em branco** (nome, cargo, data). O PDF é gravado como arquivo do sistema do projeto (`ProjectAcceptanceTerm`) e listado no diálogo.
2. **[Segurança]** **Dado** o termo, **quando** gerado, **então** não leva custo, preço, horas, responsável das etapas nem dado pessoal de aceite anterior; o projeto é lido pelo `TenantDbContext` do request (id de outro tenant ou de projeto de fabricação: 404/409, nada gerado). A geração exige `projects.view` e fica na auditoria de exportação.

**Envio por e-mail**
3. **Dado** `projects.approve`, **quando** escolho um **contato do cliente do contrato** (só os cadastrados com e-mail; sem endereço livre e sem cópia) e confirmo "Enviar termo", **então** o termo é gerado de novo com as observações, entra na fila (`IEmailSender` → Hangfire com o `tenantId`) com o PDF anexo, "Responder para" de quem enviou, e conta no limite diário de envios de documentos do tenant e do usuário (`EmailDispatchLimiter`).
4. **[Segurança]** **Dado** um `contactId` que não é do cliente do contrato (ou sem e-mail), **quando** envio, **então** 422 `contactId` e nada é enfileirado (IDOR). O envio só existe para projeto entregue sem aceite.
5. **Dado** o diálogo, **quando** abre, **então** mostra os termos gerados e, para quem pode enviar, os envios (destinatário e situação da fila), do mais novo ao mais antigo.

**Registrar recusa**
6. **Dado** `projects.register_acceptance` **e** `projects.approve`, um projeto de serviço `Delivered` sem aceite vigente e com etapas, **quando** clico "Registrar recusa", informo o motivo (obrigatório, até 500), a data (entre a entrega e hoje) e escolho a **etapa de retorno** (uma etapa concluída de Execução ou de Entrega; sugerida: a última de Execução concluída), **então** numa transação só: grava a recusa (`commercial.project_refusals`, n por projeto) e reabre a etapa escolhida pelo mesmo núcleo do `ReopenStageAsync` (EXE-03c): a escolhida vai a `InProgress`, as seguintes a `Waiting`, a entrega é desfeita (projeto volta a `InProgress`) e os eventos saem em ordem inversa (`ProjectDeliveryReverted`, `ProjectStageReopened`).
7. **[Segurança]** **Dado** a recusa, **quando** chamada, **então** exige `Idempotency-Key`, versão do projeto e `expectedStatus`; aceite vigente, projeto encerrado, sem etapas ou etapa de retorno inválida: 409/422 com a mensagem; etapa de outro projeto: 404.
8. **Dado** as travas da EXE-03c/05a, **quando** alguma etapa que volta tem parcela recebida ou cobrada (ou nota), **então** 409 `stage_locked` com a lista e nada muda. A entrega com parcela ligada **à entrega ou à fabricação concluída** continua travando (`delivery_locked`); a parcela ligada **ao aceite** não trava a recusa, porque sem aceite vigente ela nunca foi liberada.
9. **Dado** o diálogo, **quando** escolho a etapa, **então** vejo o efeito pela prévia do servidor (etapas que voltam, entrega desfeita, parcelas que voltam a aguardar) e, bloqueado, o motivo com "Fazer aditivo".
10. **Dado** a recusa gravada, **quando** abro a linha do tempo, **então** vejo "Recusa do cliente: {motivo}. Volta para a etapa {letra} {nome}"; o responsável da etapa de retorno é avisado (notificação), como na reprovação de qualidade.

**Fora (decisão do PO de 27/11/2026)**
11. O aceite **por link com código por e-mail** (POR-02) fica para quando o Portal estiver no plano do tenant. Nesta story, o aceite continua pelo "Registrar aceite do cliente" (EXE-01a), com o termo assinado anexado.

## Permissões, eventos e tabelas
- **Permissões:** nenhuma ação nova. `projects.view` (ver e gerar o termo), `projects.approve` (enviar), `projects.register_acceptance` + `projects.approve` (recusa).
- **Eventos:** os da EXE-03c (`ProjectDeliveryReverted`, `ProjectStageReopened`); nenhum novo.
- **Tabelas:** `commercial.project_refusals` (migration aditiva). Arquivos do termo em `shared.attachments` (dono `ProjectAcceptanceTerm`, id do projeto). Template de e-mail `project-acceptance-term`.

## Telas e estados
- "Mais ações" do projeto de serviço entregue sem aceite: "Termo de aceite" e "Registrar recusa".
- Diálogo do termo: observações (contador), contato (lista do cliente), mensagem; "Baixar PDF" e "Enviar termo"; lista de termos e envios; carregando, vazio ("Nenhum termo gerado ainda") e erro com "Tentar de novo"; sem contato com e-mail, o envio fica desabilitado com o motivo e o link para o cadastro do cliente.
- Diálogo da recusa: etapa de retorno (sugerida), data, motivo (contador) e o bloco de efeito; confirmação "Registrar recusa" → "Recusa registrada"; próximo passo: a etapa reaberta.
- Projeto sem etapas: "Registrar recusa" desabilitado com "Use um modelo de etapas para escolher a etapa de retorno."
- **Ajuda:** seções "Termo de aceite" e "Recusa do cliente" em `projetos-projeto-servico.md`; `<Dica>` em "Etapa de retorno" e no aviso do e-mail.

## Plano de testes
- **Unidade:** opções e sugestão da etapa de retorno; montagem do modelo do PDF (sem preço, checklist com situação).
- **Integração (Testcontainers):** termo gerado e enfileirado com anexo e template; contato de outro cliente → 422; projeto de outro tenant → 404; recusa volta à etapa, desfaz a entrega e grava a recusa; recusa com parcela de aceite permitida, com parcela de entrega bloqueada; parcela de etapa cobrada bloqueia; aceite vigente → 409; idempotência; sem `projects.approve` → 403.
- **Front (Vitest):** botões por estado e permissão; diálogo de recusa com a sugestão.

## Tarefas
- [x] Story, revisão de arquitetura, segurança e UX (Change Log).
- [x] Domínio `ProjectRefusal`, configuração EF, migration aditiva, auditoria.
- [x] `ReopenStageAsync` com núcleo reaproveitável; `ProjectRefusalService` (prévia e registro).
- [x] `ProjectAcceptanceTermService`: PDF QuestPDF, arquivo do sistema, envio pela fila; template de e-mail.
- [x] Endpoints, OpenAPI e cliente Orval; linha do tempo.
- [x] Front: diálogos, "Mais ações", ajuda e `<Dica>`; Vitest.
- [x] Testes de integração e unidade.

## Dev Notes
- `ProjectStageService.Reopen.cs` (`PlanAsync`, `BlockAsync`, `DeliveryLockedAsync`, `ReopenEvents`); `ProjectExecutionService` (`StageLockedAsync`, `AcceptanceLockAsync`); `QuoteDocumentService.Send.cs` (fila, limite, contatos); `ProjectSummaryDocumentService`/`ProjectSummaryPdfDocument` (moldura); Production `QualityService.Reject.cs` (padrão: registro da reprovação, etapa de retorno sugerida, aviso ao responsável).
- Nenhum acesso a tabela de outro módulo: contatos pelo `IParties`, e-mail pelo `IEmailSender`, aviso pelo contrato de notificações.

## Fora do escopo
- Aceite por link com código (POR-02, quando o Portal estiver no plano). Recusa em projeto de fabricação (a Konebras não muda). Termo personalizável pelo tenant.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 29/11/2026 | 0.1 | Story escrita a partir do backlog (bloco "Pós-go-live: melhorias") e da proposta §7.2. | Claude |
| 29/11/2026 | 0.2 | **Revisão própria antes de codar.** **Arquitetura:** tudo no Commercial; contatos pelo `IParties`, e-mail pelo `IEmailSender` (log + `EmailQueued` no outbox na transação do envio; o `SendEmailJob` roda no Hangfire com o `tenantId`), aviso pelo `INotificationService`; nenhuma tabela de outro módulo. A recusa **não duplica** o reabrir: o `ReopenStageAsync` virou casca do núcleo `ReopenCoreAsync` (plano, travas, mudanças e eventos), usado também pela recusa; a única diferença é o parâmetro da trava da entrega. Padrão da reprovação de qualidade (PRD-05) seguido no que cabe: registro próprio da recusa numerado por projeto, etapa de retorno sugerida e escolhida, aviso ao responsável; sem NC nem tentativa (não há inspeção). **Segurança:** o PDF é montado só com o projeto lido pelo `TenantDbContext` do request (404 fora do tenant) e o modelo do PDF nem tem campos de custo, preço, horas, responsável ou quem aceitou; o anexo do termo é arquivo do sistema com dono próprio (`ProjectAcceptanceTerm`), leitura com `projects.view` e upload recusado (`CanAttach`); o e-mail recebe só o **id** de um contato do cliente do contrato com e-mail válido (422 fora disso, IDOR), sem cópia e sem endereço livre, e conta no limite diário de envios de documentos (trava do tenant); a lista de envios (com o endereço) só para quem pode enviar; a recusa exige `projects.register_acceptance` na rota **e** `projects.approve` no serviço, `Idempotency-Key`, versão e situação vista; etapa de outro projeto, 404. **UX:** ações em "Mais ações" só no entregue sem aceite; diálogos com carregando, vazio ("Nenhum termo gerado ainda"), erro com "Tentar de novo", contadores, `<Dica>` em "Etapa de retorno" e "Contato do cliente", bloco de efeito nas parcelas pela prévia do servidor e "Fazer aditivo" quando bloqueado; sem contato com e-mail, o envio fica bloqueado com o link para o cadastro; no celular os diálogos são os mesmos `ConfirmDialog` responsivos; próximo passo depois da recusa: a etapa reaberta (o botão do cabeçalho já leva a ela). | Claude |
| 29/11/2026 | 1.0 | **Implementada.** Recusa: `ProjectStageService.RefuseAsync` (`POST /api/v1/projects/{id}/refusal`, `projects.register_acceptance` na rota + `projects.approve` no serviço, `Idempotency-Key`, versão, `expectedStatus`, data e motivo até 500), `GET …/refusals` (opções, sugerida, histórico) e `GET …/refusal-preview`; o reabrir da EXE-03c virou núcleo `ReopenCoreAsync`/`PreviewCoreAsync` reaproveitado; tabela `commercial.project_refusals` (migration `ProjectRefusals`, aditiva, auditada); linha do tempo e aviso (`projects.refused`) ao responsável da etapa e ao do projeto. Termo: `AcceptanceTermService` (`GET/POST …/acceptance-term`, `GET …/acceptance-term/send-draft`, `POST …/acceptance-term/send`), PDF `AcceptanceTermPdfDocument` no modelo único, dono de anexo `ProjectAcceptanceTerm` (só sistema), template `project-acceptance-term` somado ao limite diário de documentos. Front: "Termo de aceite" e "Registrar recusa" em "Mais ações", `AcceptanceDialogs.tsx`; ajuda `projetos-projeto-servico.md`; docs 03 e 04. Na Konebras (fabricação) nada muda: rotas atrás do recurso `projects.service_execution` e 409 `not_a_service_project`. **Decisões sem o PO (a opção mais segura que não inutiliza a funcionalidade):** (1) na recusa, a parcela ligada **ao aceite** não trava a entrega (sem aceite vigente ela nunca foi liberada); as ligadas à entrega e à fabricação continuam travando (`delivery_locked`), como no reabrir; sem isso, a recusa ficaria impossível no caso comum (parcela no aceite); (2) recusa só com etapas do modelo (sem etapas: 409 `refusal_needs_stages` e botão desabilitado com o motivo); (3) etapa de retorno = concluída de Execução ou de Entrega; sugerida, a última de Execução; (4) data da recusa entre a entrega e hoje, sem retroativo com motivo; (5) recusa exige as duas permissões (registrar aceite e aprovar); (6) termo: gerar e baixar com `projects.view` (como o PDF do orçamento), enviar com `projects.approve`; só no projeto entregue sem aceite; (7) e-mail só por id de contato do cliente do contrato com e-mail, sem cópia nem endereço livre, e somado ao limite de envios de documentos (o de cobrança também conta); (8) cada envio gera um termo novo com as observações (o arquivo enviado fica guardado); (9) a lista de envios (com endereço) só para quem pode enviar; (10) sem evento de integração novo: o reabrir já publica os eventos que o Finance consome; (11) aceite por link (POR-02) fora, como decidido pelo PO em 27/11/2026. **Testes:** `ProjectStageTests` (inclui 3 novos de recusa e termo), `RefusalRulesTests`, `ServiceStageReopenRulesTests`, `CommercialRulesTests`, `OpenApiDocumentTests` e `EndpointAuthorizationTests`: 76/76; Vitest da pasta `service`: 44/44; lint e tsc ok. | Claude |
