# ADR 0041: WhatsApp: provedor e consentimento

- Status: Aceito (21/10/2026). O PO (John) aprovou a decisão D17 da revisão pré-Fases 4 a 8 (`docs/revisoes/2026-10-21-revisao-pre-fases4-8.md`) e os pontos 17 a 21 da tabela 3.5.
- Contexto: a WPP-01 manda avisos de cobrança (régua da FIN-09) e de etapa do projeto por WhatsApp. A story deixava em aberto o provedor (API oficial, intermediário não oficial, automação de WhatsApp Web), quem registra o consentimento (a proposta deixava o usuário interno marcar "aceita" por consentimento verbal), o que vai no texto (a proposta tinha valor e link do boleto) e o horário. Um número de telefone reciclado pela operadora faria a cobrança de um cliente chegar a um desconhecido.
- Complementa as ADRs 0007 (segredo `WhatsAppCredentials`, adendo de 21/10/2026), 0031 (recepção de webhooks), 0037 (LGPD), 0040 (portal) e 0042 (Configurações → Integrações → WhatsApp).

## Decisão

### 1. Provedor
- **API oficial do WhatsApp Business (Meta), por um parceiro (BSP)**, escolhido pelo tenant; **custo do tenant** (conta e cobrança do BSP no nome dele). Sem automação de WhatsApp Web nem intermediário não oficial.
- Atrás do **`IWhatsAppSender`** (BuildingBlocks, como o `IEmailSender`), um adaptador por BSP só com `HttpClient`, URL base fixa por BSP (contra SSRF), log do `HttpClient` desligado.
- Credenciais por tenant cifradas (`SecretKind.WhatsAppCredentials`, só de escrita), em **Configurações → Integrações → WhatsApp** (ADR 0042), com `settings.edit` e "Testar conexão".
- Webhook de situação pelo provedor `whatsapp` da ADR 0031 (assinatura `X-Hub-Signature-256` validada, deduplicação pelo id da mensagem), que declara o **GET de verificação** da Meta (`hub.mode=subscribe`, `hub.verify_token` guardado como hash, resposta com o `hub.challenge`; ADR 0031 §1). Conteúdo de mensagem recebida do cliente **não é guardado**; só o descadastro.

### 2. Consentimento
- **Opt-in pelo próprio contato**, no portal (POR-01a, "Preferências de aviso") ou por resposta ao convite do portal; o usuário interno **não marca** o consentimento por ele. Registro de origem, data, IP ou id da mensagem e versão do texto aceito.
- **Trocar o número do contato derruba o opt-in** (o número novo precisa de opt-in novo); o mesmo vale para contato excluído ou terceiro inativado.
- Opt-out a qualquer momento ("SAIR" pelo WhatsApp ou no portal), válido na hora e registrado.
- Telefone `[PersonalData]`, mascarado para quem não tem `parties.edit`, com expurgo do log de envio pela ADR 0037.

### 3. Conteúdo
- A mensagem leva **só o aviso e o link do portal** ("{Empresa}: há um aviso sobre o seu projeto {nome curto}. Veja no portal: {link}"). **Sem valor, CPF, CNPJ completo nem link de boleto**; o detalhe só aparece depois do login no portal.
- Texto só de **modelo aprovado no BSP**, com variáveis de lista fixa; nada de texto livre do usuário ou do cliente. Textos aprovados pela Konebras, com prévia da mensagem na tela.

### 4. Envio
- Só em **dias úteis, das 8 h às 18 h** (`America/Sao_Paulo`, calendário do tenant); fora disso, a mensagem espera a próxima janela.
- Fila própria `whatsapp`, com poucos workers; 3 tentativas com backoff, depois `Failed` com o motivo, lista de falhas reenviáveis e alerta de integração (FND-12). Argumentos do job só com ids e `tenantId`.
- Idempotente por título ou projeto, etapa da régua e dia (`dedup_key`).
- **A FIN-09 (régua por e-mail) vem antes**; o WhatsApp é só mais um canal da régua e dos avisos de etapa.

## Consequências
- **WPP-01** implementa o adaptador, a tela de Configurações → Integrações → WhatsApp, os modelos, o consentimento pelo portal, a janela de envio e o webhook; depende da FIN-09 e da POR-01a.
- A WPP-01 bloqueia a GOL-01a (última story da Fase 8).
- `docs/03-modelo-dados.md` registra `shared.whatsapp_settings`, `whatsapp_templates`, `whatsapp_logs` e os campos de opt-in de `party_contacts` (+ `whatsapp_opt_in_phone`, para derrubar o opt-in na troca do número).

## Alternativas consideradas
- **Automação de WhatsApp Web ou API não oficial:** rejeitada; viola os termos da Meta, o número pode ser banido e as credenciais ficam num navegador.
- **Opt-in marcado pelo usuário interno** (consentimento verbal): rejeitada; não prova o consentimento do titular nem que o número é dele.
- **Valor e link do boleto na mensagem:** rejeitada; a mensagem pode chegar a outra pessoa (número reciclado, celular compartilhado).

## Adendo de 29/11/2026 (ATD-06a; ADR 0052 §2)

- **Transporte pelo Conecta, sem BSP.** O envio usa o WhatsApp oficial que a empresa já tem no Conecta. O ERP ganha o `IWhatsAppSender` (BuildingBlocks, como o `IEmailSender`) com um único adaptador, `ConectaWhatsAppSender`; o adaptador de BSP deixa de existir, e com ele o `SecretKind.WhatsAppCredentials` e o provedor `whatsapp` da FND-16. O custo continua do tenant: a Meta cobra na conta do WhatsApp usada no Conecta.
- **Quem decide é o ERP.** Opt-in (portal, WPP-01), janela, `dedup_key` e conteúdo mínimo continuam no ERP (`shared.whatsapp_logs`); o Conecta só transporta. O ERP grava o aviso `whatsapp_message.requested` (`data = {id, template, not_after}`, sem telefone, nome ou variáveis) e o Conecta lê a mensagem em `GET /integration/whatsapp-messages/{id}` com o escopo `conecta.send_whatsapp`; a leitura confere de novo o opt-in e vai para a auditoria com o telefone em hash. O link é sempre do host do tenant e nunca leva credencial.
- **SAIR por categoria, VOLTAR geral** (decisões do PO de 28/11/2026): `POST /integration/whatsapp-opt-outs` (só o token da conexão, para valer sem o escopo do WhatsApp). `transactional` ou `all` marcam o telefone (`shared.whatsapp_opt_outs`) e cancelam o que não saiu; `marketing` só registra; `resume` limpa a marca **sem recriar o opt-in** (opt-in anterior ao SAIR não vale mais). O texto do cliente não é guardado.
- **Tetos e varredor:** `Integrations:WhatsAppDailyCap` (500 por conexão e 3 por destinatário por dia; passou, `Held` até o dia seguinte e aviso aos Proprietários); sem `sent` em 15 min, o aviso sai de novo uma vez; passado o `not_after`, `Failed`.
- **Código de verificação** (INT-04 CA 12): pelo telefone, sai por este transporte com o modelo de autenticação, fora do opt-in de avisos e com os mesmos tetos.
