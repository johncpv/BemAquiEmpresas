# Runbook do ERP: conexão com o Conecta

Lado do ERP da integração com o Conecta (ATD-01 a ATD-07, INT-04, INT-05). O lado do Conecta está no repositório dele, em `docs/RUNBOOK_INTEGRACAO_BEMAQUI_EMPRESAS.md`. Nenhum segredo vai neste arquivo, em chat ou em log.

## 1. Configuração (seção `Integrations:Conecta`)

| Chave | O que é |
|---|---|
| `Integrations__Conecta__StartUrl` | início da conexão no Conecta (para onde o "Conectar" leva) |
| `Integrations__Conecta__RedirectUris` | endereços de retorno do OAuth aceitos |
| `Integrations__Conecta__ClientSecretHash` | SHA-256 do `client_secret` do Conecta (o valor fica só no Conecta). Desde a INT-05, o ambiente registrado pela tela acrescenta os hashes aceitos |
| `Integrations__Conecta__WebhookUrl` | recebedor de avisos do Conecta (`https://api.atende.bemaquiapp.com.br/api/v1/erp-integration/events`) |
| `Integrations__Conecta__WebhookAllowedHosts` | hosts aceitos para o endereço de avisos |

Sem a configuração, a tela Configurações → Integrações → Conecta diz "A conexão com o Conecta ainda não foi configurada neste ambiente".

## 2. Telas e ações do Proprietário

- **Conectar:** Configurações → Integrações → Conecta → "Conectar" com o código de pareamento gerado no Conecta, e 2FA na autorização.
- **Avançado:** "Enviar teste" (aviso de teste assinado) e "Trocar segredo". Na troca, os avisos saem com dois `v1` (segredo novo e antigo) até o Conecta renovar o acesso e receber o novo; nenhum aviso se perde.
- **Eventos enviados:** situação de cada aviso (Entregue, Falhou, com o HTTP) e reenvio.
- **Desconectar:** só na tela do Conecta. Pedidos já criados continuam no ERP; o Conecta recebe `app.disconnected` e o acesso antigo passa a dar 401.
- **WhatsApp pelo Conecta (ATD-06a):** Configurações → Integrações → WhatsApp: ligar ou desligar o envio, cota diária e situação de cada mensagem.

## 3. Opt-out (ATD-07)

- O Conecta informa o SAIR ao ERP (`POST /api/v1/integration/whatsapp-opt-outs`) **só com a conexão ativa**; sem conexão a chamada dá 401 e nada fica pendente no ERP.
- Categoria `transactional` ou `all` cancela as mensagens pendentes do WhatsApp do ERP para o número; `marketing` não muda nada no ERP.
- A marca "pediu para sair" feita no ERP vai ao Conecta pelo aviso `whatsapp_opt_out.changed`; sem conexão, vale só no ERP.

## 4. Problemas

| Sintoma | Causa provável | Ação |
|---|---|---|
| Avisos "Falhou" em série | Conecta fora do ar ou endereço de avisos errado | Conferir `WebhookUrl` e `WebhookAllowedHosts`; "Enviar teste"; os avisos são reenviados sozinhos |
| Conecta diz "Avisos não verificados" | Assinatura recusada (segredo trocado e acesso não renovado, ou relógio fora da janela) | "Enviar teste"; se continuar, "Trocar segredo" e pedir ao admin do Conecta para conectar de novo |
| Conexão "Suspensa" | Quem autorizou perdeu a permissão ou foi desativado | Outro Proprietário: "Autorizar de novo" |
| Conexão "Revogada" por reuso de credencial | Backup restaurado de um lado ou credencial vazada | Conectar de novo com código novo; se suspeita de vazamento, seguir o runbook do Conecta §3 e §4 |
| Pedido do Conecta parado em Rascunho | O cliente ou o atendente não confirmou | Normal; a confirmação só vem pelo botão "Sim, confirmo" ou pelo atendente |

## 5. Piloto da F2

Roteiro, preparação, como voltar atrás e o modelo do relatório: [piloto-f2-roteiro.md](piloto-f2-roteiro.md). No piloto, só o tenant `bemaqui` do SaaS; nunca o `konebras`.
