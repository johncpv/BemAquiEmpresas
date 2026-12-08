# ATD-06a — WhatsApp do ERP pelo Conecta: lado do BemAqui Empresas (transporte da WPP-01, fecha o P-29)

| Campo | Valor |
|---|---|
| ID | ATD-06a |
| Título | O ERP ganha o `IWhatsAppSender` com o adaptador **"via Conecta"**: a mensagem nasce no ERP (fila, idempotência, opt-in e janela da WPP-01), sai o aviso assinado `whatsapp_message.requested` sem dado pessoal, o Conecta lê a mensagem numa rota com o escopo `conecta.send_whatsapp` (paginada e auditada), devolve a situação e informa os "SAIR" e "VOLTAR" com a categoria; tetos diários por conexão e por destinatário; tela Configurações → Integrações → WhatsApp "Pelo Conecta" no lugar do parceiro BSP |
| Tamanho | M |
| Status | Parcial (verificada em 08/12/2026): quase toda no ERP; faltam o CA 11 e a parte "Testar envio" do CA 6 |
| Requisitos | [ADR 0052](../adr/0052-integracoes-conecta-e-marketplaces.md) §2 e Decisões do PO item 4 · [ADR 0053](../adr/0053-aplicativos-conectados.md) · [INT-02](INT-02-webhooks-de-saida.md) · [INT-04](INT-04-ajustes-avisos-e-conexao.md) (CA 7, 8, 12) · [WPP-01](WPP-01-notificacoes-whatsapp.md) · ADR 0041 · P-29 · decisões do PO de 27/11/2026 (4) |
| Dependências | INT-04 (escopo `conecta.send_whatsapp` e aviso `whatsapp_message.requested`); para mandar a **clientes**, a WPP-01 (opt-in no portal, POR-01a; régua, FIN-09; etapas, POR-01b) |
| Bloqueia | ATD-06b; WPP-01 (passa a usar este transporte) |
| Repositórios | **ERP** |
| Ordem | Em paralelo com o ERP da ATD-03b, depois da INT-04 |

## User story
Como **Proprietário**, quero **que os avisos de cobrança e de etapa do projeto saiam pelo WhatsApp oficial que a empresa já usa no Conecta**, para **não contratar outro parceiro (BSP) e ver a mensagem na caixa de entrada do atendimento**.

## Contexto
- A WPP-01 (Ready, não implementada) previa BSP contratado pelo tenant (P-29). Não existe `IWhatsAppSender` no código. ADR 0052 §2: o WPP-01 sai pelo Conecta, sem BSP.
- O aviso da INT-02 não leva dado pessoal e o ERP não tem credencial para chamar o Conecta: o ERP avisa "há mensagem" e o Conecta lê o destino numa rota protegida por escopo (a revisão de 27/11/2026 recusou "rota da própria conexão" porque ela expõe telefone).

## Critérios de aceite
1. **Dado** a story, **quando** entra, **então** nasce `IWhatsAppSender` (BuildingBlocks, como o `IEmailSender`) com `EnqueueAsync(destino, modeloDoSistema, variáveis, dedupKey, relacionado)` e `shared.whatsapp_logs` (`to` `[PersonalData]`, modelo, `related_type`, `related_id`, `dedup_key` único, `status`, `provider_message_id`, tentativas, erro, `scheduled_for`, `not_after`, `opt_in_at`, `opt_in_text_version`); o adaptador é `ConectaWhatsAppSender`; o de BSP deixa de existir (adendo à ADR 0041).
2. **[Segurança]** **Dado** uma mensagem pronta para sair (dentro da janela da WPP-01), **quando** o ERP a libera, **então** grava na mesma transação o aviso `whatsapp_message.requested` com `data = {id, template, not_after}`, **sem telefone, nome ou variáveis**, para a inscrição da conexão ativa do Conecta **que tem `conecta.send_whatsapp` efetivo** e o envio ligado (CA 6); sem isso, `Failed` "Conecta desconectado ou sem permissão para WhatsApp" e alerta `whatsapp:{tenant}` (FND-12).
3. **[Segurança]** **Dado** `GET /api/v1/integration/whatsapp-messages/{id}` (escopo **`conecta.send_whatsapp`**, módulo `conecta`, `app-api`, `no-store`), **quando** o Conecta lê, **então** recebe `{id, to (E.164), template, language, variables{first_name, company_name, link}, not_after, opt_in{at, text_version}}` só se a mensagem é do Conecta desta empresa, está `Pending` e o opt-in ainda vale **no momento da leitura**; senão 404 ou 410 `message_not_sendable`; `link` é sempre do host do portal do tenant e **nunca leva credencial** (sem token na URL); cada leitura vai à auditoria com o termo em hash.
4. **Dado** `GET /api/v1/integration/whatsapp-messages?status=pending&page=&pageSize=` (mesmo escopo), **quando** o Conecta varre, **então** recebe **só ids e `not_after`**, paginado (até 100), auditado.
5. **Dado** `POST /api/v1/integration/whatsapp-messages/{id}/status` (mesmo escopo, `Idempotency-Key`) com `sent` (`provider_message_id`), `delivered`, `read` ou `failed` (motivo), **quando** chega, **então** o `whatsapp_logs` só anda para a frente; `failed` entra nas tentativas da WPP-01 (3 com espera crescente, depois `Failed` e alerta).
6. **[Segurança]** **Dado** Configurações → Integrações → **WhatsApp**, **quando** o Proprietário abre, **então** vê "WhatsApp oficial pelo Conecta" com a situação e o que falta ("Conecte o Conecta", "Autorize de novo para o Conecta mandar WhatsApp" quando falta o escopo, "Ative o WhatsApp oficial no Conecta"), o custo ("As mensagens são cobradas pela Meta na conta do WhatsApp que a {empresa} usa no Conecta.") e liga **"Enviar avisos pelo WhatsApp do Conecta"** com `settings.edit` e **2FA de novo**; números de teste e "Testar envio" da WPP-01 passam por aqui.
7. **[Segurança]** **Dado** os tetos `Integrations:WhatsAppDailyCap` por conexão (padrão 500/dia) e por destinatário (padrão 3/dia), **quando** são atingidos, **então** a mensagem fica `Held` "Limite do dia" para o dia seguinte e os Proprietários recebem alerta (envio anormal pode ser abuso).
8. **Dado** uma mensagem `Pending` sem `sent` em 15 min, **quando** o varredor roda, **então** o aviso é reenviado uma vez; passado `not_after`, `Failed` "O Conecta não confirmou o envio".
9. **[Segurança]** **Dado** `POST /api/v1/integration/whatsapp-opt-outs` com `{to (E.164), keyword, category ("transactional", "marketing" ou "all"), action ("stop" ou "resume"), occurred_at}` e `Idempotency-Key`, **quando** o Conecta informa um SAIR (decisão do PO 4, revista em 28/11/2026: SAIR por categoria, VOLTAR geral), **então**, com `stop` e `transactional` ou `all` (o ERP só manda mensagem `transactional`; o registro de opt-out do Conecta é o da [ATD-07](ATD-07-opt-out-e-bloqueios-unificados-no-conecta.md)), o ERP derruba o opt-in de **todos** os contatos com aquele telefone (`whatsapp_opt_out_at`, "Pediu para sair pelo WhatsApp"), cancela as mensagens `Pending` para ele e não guarda o texto; com `marketing` só registra e ignora (o ERP não manda marketing); com `resume` (VOLTAR) limpa a marca de saída e registra "Pediu para voltar pelo WhatsApp", **sem recriar o opt-in**, que continua sendo só do próprio contato no portal (WPP-01 CA 5); esta rota exige só token válido e o módulo `conecta` (rota da própria conexão: só recebe dado, não expõe nada), para o SAIR valer mesmo sem o escopo do WhatsApp; registrado na auditoria. **Só existe com conexão ativa:** sem conexão com o Conecta (nunca conectou, desconectou ou revogou), a rota responde 401/403 como qualquer chamada sem token, o ERP segue funcionando (o opt-in do portal e o `whatsapp_opt_out_at` valem sozinhos) e **nada fica pendente** para o Conecta.
10. **Dado** o código de identidade por telefone (INT-04 CA 12), **quando** o canal é "phone", **então** sai por este transporte com o modelo do sistema "Código de verificação" (categoria autenticação), fora do opt-in de avisos (é pedido pela própria pessoa) e com o teto do CA 7.

11. **[Segurança]** **Dado** o cliente que tira o opt-in no portal ou é marcado "Pediu para sair" no ERP, **quando** há conexão ativa com o Conecta, **então** o ERP grava o aviso assinado `whatsapp_opt_out.changed` com `data = {id, action}` (`stop` ou `resume`), **sem telefone**, e o Conecta o lê numa rota com o mesmo escopo e módulo do CA 9 e registra a linha `erp` + `transactional` na ATD-07 (CA 17); **sem conexão ativa não se emite o aviso** (não há inscrição) e nada fica em fila; ao reconectar, o ERP responde à reconciliação com os opt-outs vigentes. O evento entra no catálogo da INT-02 por adendo da INT-04, aditivo.

## Regras de negócio e técnicas
- **Quem decide:** o ERP decide se e quando manda (opt-in, janela de dias úteis 8 h às 18 h, `dedup_key`, conteúdo mínimo da WPP-01 D17); o Conecta só transporta.
- **Hub de soluções vendidas separadamente:** o ERP funciona sem o Conecta (o opt-in da WPP-01 é do portal e não depende dele); a ligação com o Conecta é opcional e nunca bloqueia o ERP. O padrão de registro de consentimento é o descrito na ATD-07 ("Padrão do hub").
- **Rotas novas (`integration-v1`, aditivas):** as dos CA 3, 4, 5, 9 e 11; código novo `message_not_sendable`.
- **Ambientes:** WPP-01 CA 13 (só números de teste no `konebras` antes da virada e no `demo`).

## O que muda (ERP)
`IWhatsAppSender`, `ConectaWhatsAppSender`, `shared.whatsapp_logs` (migration aditiva), tradutor do aviso, rotas, tetos, varredor, tela com 2FA, ajuda `Ajuda/configuracoes-integracoes-whatsapp.md`; adendo à ADR 0041 (transporte pelo Conecta, sem BSP); WPP-01 atualizada (CA 1 a 4 e 14 trocados por este transporte; `SecretKind.WhatsAppCredentials` e o provedor `whatsapp` da FND-16 deixam de ser necessários); P-29 fechado em `docs/06-pendencias-riscos.md`; OpenAPI `integration-v1`.

## Plano de testes
- **Unidade:** aviso sem dado pessoal; transições só para a frente; link sem credencial.
- **Integração (Testcontainers, recebedor falso):** enfileirar → aviso → leitura → `sent` → `delivered`; leitura sem o escopo (403), de outra empresa (404), depois do opt-out (410); listagem paginada só com ids; tetos com alerta; varredor e `not_after`; 2FA ao ligar; SAIR `transactional` sem o escopo do WhatsApp cancela pendentes; `marketing` não derruba o opt-in; `resume` não o recria; código de identidade por telefone; execução dupla; dois tenants; canário de telefone no log.

## Tarefas
- [x] Adendo à ADR 0041; contrato, adaptador, tabela, aviso, rotas, tetos, varredor, tela, ajuda, OpenAPI.
- [x] Atualizar a WPP-01 e fechar o P-29.

## Dev Notes
- `src/BuildingBlocks/BemAqui.BuildingBlocks/Webhooks/` (catálogo e publicador), `IEmailSender` (molde), `Jobs/TenantJob.cs`, `Observability/IntegrationHealth.cs`, `ConnectedAppScopes.cs`; a WPP-01 para as regras de negócio.

## Fora do escopo
- O envio no Conecta (ATD-06b); régua, etapas, opt-in no portal e histórico (WPP-01); mensagens com valor ou boleto.

## Pontos em aberto
Decididos (PO, 27/11/2026): escopo próprio (`conecta.send_whatsapp`, INT-04) em vez de rota da conexão; 2FA para ligar; opt-in da WPP-01 continua no portal. Nada pendente além do nome do escopo (INT-04). Decidido pelo PO em 28/11/2026 (2ª rodada): o ERP funciona sem o Conecta e o opt-out só trafega com conexão ativa.

## Situação em 08/12/2026

Conferida no código dos dois repositórios (ERP f798ee20; Conecta 47d10ca2). O que falta:

- **CA 11, ERP:** emitir o aviso assinado `whatsapp_opt_out.changed` (`data = {id, action}`) quando o cliente tira o opt-in no portal ou é marcado "Pediu para sair", e responder à reconciliação dos opt-outs vigentes. O evento não está no `OutboundWebhookCatalog`.
- **CA 11, Conecta:** ler o aviso e gravar `ContactSuppression` com origem `erp` e categoria `transactional` (é o CA 17 da ATD-07, sentido ERP para Conecta).
- **CA 6, ERP:** "números de teste" e "Testar envio" da tela de WhatsApp ficaram para a WPP-01 (não implementada).
- Sem teste dedicado: o teto por conexão (500/dia) do CA 7; só o teto por destinatário é testado.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 27/11/2026 | 0.1 | Escrita como ATD-06 (ERP e Conecta juntos). | Claude (planejamento) |
| 27/11/2026 | 0.2 | Revisões de 27/11/2026: arquitetura, segurança, UX; decisões do PO. ATD-06 dividida em 06a (ERP) e 06b (Conecta); leitura com o escopo `conecta.send_whatsapp`; listagem paginada só com ids; carimbo do opt-in; link sem credencial; tetos por conexão e destinatário; SAIR global com cancelamento dos pendentes; código de identidade por telefone. | Claude (planejamento) |
| 28/11/2026 | 0.3 | Decisão do PO de 28/11/2026: SAIR por categoria; VOLTAR geral; unificar com o opt-out existente do Conecta. O mantenedor (Thiago) revisa. A rota de opt-out recebe `category` e `action`; `marketing` não derruba o opt-in do ERP; VOLTAR não recria o opt-in. | Claude (planejamento) |
| 28/11/2026 | 0.4 | Decisões do PO de 28/11/2026 (2ª rodada): janela configurável por tela; registro único de supressão com IsBlocked espelhado; telas de opt-out no Conecta; Conecta funciona sem o ERP. O opt-out só trafega com conexão ativa, nada fica pendente sem ela; novo aviso `whatsapp_opt_out.changed` (opt-out do ERP chega ao Conecta como origem `erp`). | Claude (planejamento) |
| 29/11/2026 | 1.0 | Implementada (lado do ERP). CA 1 a 10 atendidos; **CA 11 bloqueado** pela WPP-01 (o opt-out no portal e o "Pediu para sair" marcado no ERP ainda não existem; sem eles não há o que avisar, e o `whatsapp_opt_out.changed` e a reconciliação entram com ela). Também ficam para a WPP-01: os modelos de aviso (cobrança e etapa), os números de teste e o "Testar envio" (CA 6), a janela de dias úteis (o transporte já respeita `scheduled_for`) e o host do portal no link. Decisões tomadas sem o PO, pela opção mais segura: (1) a marca de saída fica por telefone em `shared.whatsapp_opt_outs`, valendo para todos os contatos com ele; a WPP-01 a liga aos contatos; (2) opt-in só vale se for mais novo que o último SAIR, então o VOLTAR nunca o recria; (3) o SAIR `transactional`/`all` cancela tudo o que não saiu para o telefone, inclusive um código de verificação pendente; (4) ligar o envio exige o Conecta pronto (422 `whatsapp_not_ready`) e ligar ou desligar pede 2FA de novo; (5) envio desligado falha com "Envio de avisos pelo WhatsApp do Conecta desligado", sem alerta aos super admins (é escolha do Proprietário); (6) o link é só um caminho do host primário do tenant, sem query, fragmento nem credencial; (7) o código de verificação conta nos tetos; no teto, desligado ou sem conexão, a rota do código responde 422 `channel_unavailable` e nada é gravado; (8) `failed` vale de `Pending` ou `Sent`, com espera de 5 e 30 min, e o motivo do Conecta é gravado sem dígitos (nunca um telefone); (9) situação repetida ou atrasada responde 200 com a situação atual; (10) `occurred_at` no futuro vira agora, e SAIR/VOLTAR mais velho que o último registrado não muda nada; (11) só o aplicativo que recebeu o aviso lê a mensagem (`app_id`, não a conexão: reconectar não perde as pendentes); (12) "Ative o WhatsApp oficial no Conecta" aparece como passo informativo, porque o ERP não tem como saber; (13) a tela usa `GET/PUT /api/v1/whatsapp-settings` no módulo `conecta`; (14) LGPD: `WhatsAppPersonalDataProvider` exporta e anonimiza as mensagens do cliente (telefone e variáveis), e a marca de saída fica (apagá-la voltaria a mandar). | Claude (dev) |
| 08/12/2026 | — | Status conferido contra o código dos dois repositórios: Parcial. | Claude (auditoria) |
