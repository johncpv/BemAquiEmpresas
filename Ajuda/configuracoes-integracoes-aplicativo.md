---
titulo: Aplicativo
rota: /app/configuracoes/integracoes/aplicativos/$clientId
aba:
padrao: true
modulo: partner_apps
---

## Para que serve
Conectar um aplicativo parceiro ao ERP, ver o que ele poderá fazer em nome da empresa e desconectar quando quiser. A página mostra a situação da conexão, quem conectou, até quando a autorização vale e o último uso.

## Como usar
- **Conectar**: clique em **Conectar**. O ERP leva você ao aplicativo, onde você confirma, e volta para a tela **Autorizar**. Lá você confere o que o aplicativo poderá fazer e confirma com o código do aplicativo autenticador. Alguns aplicativos pedem antes um **código de pareamento**, que quem administra o aplicativo gera nele.
- **O que o aplicativo pode pedir**: a lista do que ele poderá fazer, já limitada ao que a empresa tem e ao que você pode fazer no ERP. O que ficar de fora aparece em **Não será concedido**. Você confirma a lista final na hora de autorizar.
- **Desconectar**: o aplicativo para de ler e enviar dados na hora. O que já foi criado continua no ERP.
- **Autorizar de novo**: aparece quando a autorização venceu, quando quem autorizou perdeu o acesso ao ERP ou quando o aplicativo pode ganhar algo novo. A conexão nova substitui a anterior.
- Ao voltar do aplicativo, a página mostra "Conectado" e o próximo passo: ver os eventos enviados a ele. Se a conexão ainda estiver terminando, a página mostra "Finalizando a conexão…" e confere de novo sozinha.
- **Para desenvolvedores** (recolhido): o número da conexão, os escopos e até quando a autorização vale.

## Perguntas frequentes
**Quem pode conectar e desconectar?** Só o Proprietário. Os outros usuários veem a página, mas os botões ficam desabilitados.

**O BemAqui retirou o aplicativo da empresa.** A conexão foi encerrada e o aplicativo some da lista. Se ele voltar, a página mostra "Não conectado" e é preciso **Conectar** de novo: a conexão antiga não volta.

**Por que não consigo conectar?** O aplicativo pode ainda não estar pronto neste ambiente, ou o BemAqui pode tê-lo pausado. A página diz qual dos dois e o que fazer.

## No ambiente de teste
Numa empresa de teste, a página e a autorização avisam "Conexão de teste: este aplicativo ainda não foi homologado." A conexão funciona só com a credencial de teste do aplicativo, e os avisos enviados a ele levam a marca de teste.
