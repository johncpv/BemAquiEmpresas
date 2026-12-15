# ADR 0052 — Integrações: Conecta, marketplaces e a base comum

- **Status:** Aceita (PO, 26/11/2026)
- **Plano:** [docs/integracoes/00-plano-integracoes.md](../integracoes/00-plano-integracoes.md)
- **Relaciona:** ADR 0003 (ações), 0007 (segredos), 0008 (delegação), 0031 (webhooks de entrada), 0041 e 0042 (WhatsApp), 0046 (perfis e exceção manual), PP-21 (hub e gateway), P-29 (BSP)

## Contexto

O ERP não aceita acesso de outro sistema: só sessão de pessoa, PIN de aparelho e token de TV. Também não avisa sistemas externos (o outbox é interno) e não tem pedido de venda em aberto (VND-01 registra a venda concluída). O Conecta (nome comercial do BemAqui Atende, do mesmo grupo) já tem o WhatsApp oficial da Meta, CRM e agentes de IA, mas não tem catálogo nem pedido. Os concorrentes (Bling, Tiny, Omie) integram marketplaces; o Nibo tem API pública e MCP.

## Decisão

1. **Base comum, construída uma vez,** que serve ao Conecta, aos marketplaces e à futura API pública:
   - **Pedido de venda (VND-02)** no módulo `Sales`, com estados, reserva de estoque, cobrança Pix/boleto e NF-e.
   - **Aplicativos conectados (INT-01):** OAuth 2.0 com *authorization code* e PKCE. Escopos são os `modulo.acao` do catálogo. O aplicativo recebe a interseção entre os escopos pedidos, as permissões de quem autorizou e os módulos liberados (ADR 0008). O ERP guarda só o hash dos tokens, o *refresh* gira a cada uso, a conexão é revogável e a auditoria registra "Integração X (autorizada por Fulano)". O consentimento pede 2FA.
   - **Webhooks de saída (INT-02):** inscrição por evento, HMAC-SHA256 sobre `{timestamp}.{corpo}`, nova tentativa pelo Hangfire, registro de entregas e segredo com rotação de 24 h.
2. **Conecta:** a conexão começa no ERP (Configurações → Integrações → Conecta), e o Conecta só confirma a conta. É um aplicativo primeira parte, pré-cadastrado. O ERP recomenda sempre o Conecta como WhatsApp oficial: o `IWhatsAppSender` do WPP-01 ganha o adaptador "via Conecta", e o P-29 fica resolvido sem BSP separado.
3. **Fábrica:** o projeto segue sendo o pedido do sob encomenda. Pelo Conecta, a fábrica abre **pedido de orçamento** (rascunho no Comercial). Peça de prateleira usa o pedido de venda comum, desligado no perfil `factory` e ligado por empresa.
4. **Pagamento:** Pix e boleto com Pix do Inter primeiro; cartão depois (PP-21).
5. **Marketplaces:** adaptador por canal (`IMarketplaceConnector`), entrada pelo `/webhooks/{provedor}/{tenantKey}` sempre consultando o canal de novo, token do lojista cifrado num `SecretKind` novo, e repasse e tarifas no financeiro (margem por canal). A ordem é Mercado Livre (direto), Shopee, Amazon, Magalu e TikTok Shop (este sob demanda). Os pedidos de aprovação de Shopee e Amazon começam junto com a F1. O hub fica só para a cauda.
6. **Liberação:** a integração com o Conecta e cada marketplace são **módulos novos do `ModuleCatalog`, fora dos perfis**, ligados por empresa no painel de plataforma por exceção manual (ADR 0046). A política de planos fica para depois.
7. **Prioridade:** antes das pendências do PDV que aguardam loja parceira (IMP-02, SPK-01, INFRA-02).

## Consequências

- **Rotas não anônimas, por exceção:** surgem rotas autenticadas por token de aplicativo, e não de pessoa. O `EndpointAuthorizationTests` precisa reconhecer esse tipo de autenticação. As três camadas de acesso continuam obrigatórias para o aplicativo.
- **Mudanças no repositório do Conecta** (credencial de integração cifrada por empresa, recebimento de eventos, painel, ferramentas da IA) seguem o fluxo combinado com o mantenedor do Conecta: branch, merge na main e depois deploy.
- **API pública e MCP (F4)** reaproveitam o INT-01 a INT-03, com cadastro de aplicativo de terceiros.
- **Risco externo:** prazos de aprovação de Shopee e Amazon, e regras de dado pessoal da Amazon (token restrito).

## Adendo de 28/11/2026: SAIR por categoria

Decisão do PO que **revisa o "SAIR global"** da decisão 4 de 27/11/2026. O SAIR respeita a regra da Meta e **desliga a categoria do que o cliente está recebendo**: (a) avisos do pedido, ou (b) marketing do Conecta (campanhas, reengajamento, retomada e automações que não são de evento do ERP). A categoria é a da última mensagem automática enviada àquele telefone naquele tenant nos últimos 7 dias; sem mensagem recente ou em caso ambíguo, desliga tudo (opção segura pela Meta e pela LGPD); o botão "Parar promoções" da Meta desliga só (b). **VOLTAR volta geral**, mas não cria o aceite dos avisos (a pergunta separada da ATD-05a continua exigida). O tratamento é **único**: no Conecta estende-se o `Contact.IsBlocked` e a lista de bloqueio existentes, com `ContactSuppression` por categoria e uma porta única de envio automático, em vez de criar um mecanismo paralelo. Detalhes na ATD-05a (CA 11 a 15); o mantenedor do Conecta (Thiago) revisa.

## Adendo de 28/11/2026 (2ª rodada): registro único de opt-out e hub de soluções

Decisões do PO que complementam o adendo anterior:
1. **A janela do SAIR é configuração por tela** (por tenant: janela de 1 a 30 dias, padrão 7; ambiguidade de 0 a 60 minutos, padrão 10), com o impacto explicado, a prévia do efeito e auditoria; deixa de ser parâmetro de código.
2. **Reengajamento e retomada contam como marketing.** Palavra-chave e IA dentro das 24 h ficam fora do SAIR, e a própria mensagem SAIR/PARAR/CANCELAR/STOP **nunca** dispara IA nem automação por palavra-chave. O código de verificação fica fora do SAIR.
3. **`ContactSuppression` é o registro único** de "não quer receber mensagem automática" (origem: SAIR do cliente, Meta, ERP ou manual do atendente; categoria `transactional`, `marketing` ou `all`; data; quem gravou; prova). `IAutomatedSendGuard` é o único caminho de envio automático. O `Contact.IsBlocked` continua, com o sentido de "não atender/bloquear contato", e espelha uma linha "manual, tudo"; uma migration leva os bloqueados de hoje. O Conecta mostra isso: "Não recebe" no contato (origem, data, prova, reativar com motivo e auditoria), tela "Opt-out e bloqueios" (filtros e exportação) e a contagem "X contatos não receberão (opt-out)" na campanha. Tudo na [ATD-07](../stories/ATD-07-opt-out-e-bloqueios-unificados-no-conecta.md), que entra antes da ATD-05a.
4. **Opt-out da Meta:** o Conecta não trata hoje o erro de envio de quem parou o marketing nem o botão de opt-out (o webhook guarda só o texto do erro, sem o código). O código do erro (candidato: 131050) e o evento de webhook ficam **não confirmados** e são confirmados na documentação da Meta no desenvolvimento da ATD-07.
5. **Hub de soluções vendidas separadamente (regra de produto):** o Conecta é vendido sozinho muitas vezes e o ERP também. A supressão, o SAIR, as telas e a porta única funcionam **sem o ERP**; a propagação (`whatsapp-opt-outs`) e o recebimento do opt-out do ERP só existem com **conexão ativa**, sem fila eterna e sem pendência sem conexão, e a reconciliação roda ao reconectar. O mesmo vale do lado do ERP.
6. **Padrão reaproveitável de registro de consentimento** (cada solução com a sua tabela): registro único com origem, categoria, data, quem gravou e prova, que nunca apaga; porta única de envio que exige a categoria; flags legados espelham o registro; propagação opcional só com conexão ativa; telas padrão (Não recebe, Opt-out e bloqueios, contagem antes do disparo, reativação com motivo); configuração por tela com prévia e auditoria. Descrito na ATD-07 ("Padrão do hub").

### Adendo de 08/12/2026: opt-out da Meta confirmado

O item 4 das decisões do PO sobre opt-out (código do erro e evento de webhook "não confirmados") está resolvido. O código de erro **131050** (o usuário parou de receber mensagens de marketing) e o campo de webhook **`user_preferences`** foram **confirmados na documentação da Meta** e implementados no Conecta (PR #5, commits 06b489d4 e ca1698a4; constante `MetaOptOutErrorCodes`). Ficam como no desenho: opt-out de marketing da Meta grava `ContactSuppression` com origem `meta` e só é revertido pelo VOLTAR do cliente.
