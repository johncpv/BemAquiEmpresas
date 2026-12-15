# Como ligar o Conecta e o WhatsApp ao BemAqui

Roteiro de integração. Versão de 14/12/2026. Serve a qualquer empresa cliente.

## O que você ganha

- **Conecta:** o atendimento pelo WhatsApp consulta produtos, estoque, clientes, pedidos, cobranças e notas do BemAqui, e abre pedidos e orçamentos, sem ninguém copiar chave nenhuma. O Conecta nunca pode mais do que a pessoa que autorizou.
- **WhatsApp:** o BemAqui manda avisos pelo WhatsApp oficial que a empresa já usa no Conecta. Hoje sai o código de verificação do atendimento; os lembretes de cobrança e de etapa chegam com o portal do cliente.

## Antes de começar

| O que | Quem |
|---|---|
| Conta no Conecta, com usuário administrador | A empresa |
| Módulo Conecta liberado para a empresa. Ele **não aparece** no menu de quem não o tem (a liberação é por exceção, pedida ao suporte do BemAqui) | Suporte do BemAqui |
| Este ambiente do BemAqui registrado no Conecta (o aviso "A integração não está configurada" indica que falta) | Suporte do BemAqui |
| Usuário do grupo **Proprietário**, com a verificação em duas etapas ativa | Quem vai configurar |
| **Para o WhatsApp:** número do WhatsApp oficial da empresa ativado **no Conecta** (cadastro do número pela Meta). As mensagens são cobradas pela Meta, na conta do WhatsApp do Conecta. Exigências da Meta (como verificação do negócio): **a confirmar** | A empresa, no Conecta |

## Passos: conectar o Conecta

1. No Conecta, um administrador gera o **código de pareamento** em Configurações → Integrações → BemAqui Empresas (8 letras e números, como ABCD-2345).
2. No BemAqui, abra **Configurações → Integrações → Conecta**, digite o código e clique em **Conectar**.
3. O BemAqui leva você ao Conecta, onde um administrador confirma. Você volta para a tela **Autorizar o Conecta**.
4. Confira o que o Conecta poderá fazer e confirme com o código do aplicativo autenticador.
5. Aparece "Conectado à conta … do Conecta". Próximo passo: abrir uma conversa no Conecta, onde o painel do cliente mostra pedidos e cobranças.

## Passos: ligar o WhatsApp

1. Conecta conectado (acima).
2. Em **Configurações → Integrações → Conecta**, use **Autorizar de novo** se a página pedir (para o Conecta poder mandar WhatsApp).
3. **Ative o WhatsApp oficial no Conecta** (no cadastro do número). Passo a passo dentro do Conecta: **a confirmar**.
4. Em **Configurações → Integrações → WhatsApp**, ligue **Enviar avisos pelo WhatsApp do Conecta** e digite o código do autenticador.

Limites: no máximo 500 mensagens por dia pela conexão e 3 por dia para o mesmo telefone. O cliente que responde SAIR deixa de receber; VOLTAR limpa a marca, mas os avisos só voltam quando ele aceitar de novo no portal.

## Se algo der errado

| O que aparece | O que fazer |
|---|---|
| "A integração não está configurada" | Este ambiente ainda não foi registrado no Conecta. Peça ao suporte do BemAqui |
| Não existe a página do Conecta no menu | O módulo não está liberado para a empresa. Peça ao suporte do BemAqui |
| Conexão **Suspensa** | Quem autorizou perdeu o acesso, ou a autorização passou de 12 meses. Use **Autorizar de novo** |
| **Desconectada por segurança** | O Conecta usou uma credencial antiga, o que pode indicar vazamento. Conecte de novo |
| "O Conecta não está recebendo os avisos desde…" | Use **Reenviar os parados**. Os detalhes estão em Eventos enviados |
| Mensagem parada no limite do dia | Sai no dia seguinte; os Proprietários são avisados. Volume fora do normal pode ser abuso |

## Renovação

A autorização vale **12 meses**. O sistema avisa 30 dias antes; autorize de novo pelo mesmo caminho do **Conectar** (o código de pareamento é opcional aqui). Os pedidos criados pelo Conecta continuam dele depois de reconectar.

## Desligar

- **Conecta:** **Desconectar**, só na página Conecta. Vale na hora, e os pedidos já criados continuam no BemAqui.
- **WhatsApp:** desligue **Enviar avisos pelo WhatsApp do Conecta** (pede o código). Sem o Conecta, o BemAqui continua funcionando; só não sai mensagem pelo WhatsApp.

## Lista para acompanhar

| # | Passo | Feito em | Por quem |
|---|---|---|---|
| 1 | Módulo Conecta liberado e ambiente registrado (suporte do BemAqui) | | |
| 2 | Código de pareamento gerado no Conecta | | |
| 3 | Conectado e autorizado no BemAqui | | |
| 4 | WhatsApp oficial ativado no Conecta | | |
| 5 | Avisos pelo WhatsApp ligados no BemAqui | | |
| 6 | Lembrete da renovação (12 meses) marcado | | |
