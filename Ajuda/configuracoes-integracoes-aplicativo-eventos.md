---
titulo: Eventos enviados ao aplicativo
rota: /app/configuracoes/integracoes/aplicativos/$clientId
aba: eventos-enviados
padrao: false
modulo: partner_apps
---

## Para que serve
Mostrar os avisos que o ERP manda ao aplicativo quando algo muda (um pedido, um boleto, uma nota). O aplicativo usa o aviso para agir sem ninguém da equipe lembrar. A lista mostra o tipo, a situação, a hora, as tentativas e o erro.

## Como usar
- Filtre pelo **Tipo**, pela **Situação** e pelo **Período**.
- Clique no tipo para abrir o painel do aviso: o conteúdo enviado e cada tentativa.
- **Reenviar** (só quem pode editar aplicativos): o aviso entregue ou parado sai de novo, com o mesmo id e o mesmo conteúdo.
- Com algum aviso parado, a faixa de saúde oferece **Reenviar os parados**.
- **Enviar teste** (só quem pode editar aplicativos): sai um aviso de teste pela mesma fila; o resultado aparece na lista em alguns segundos.
- **Trocar segredo** (só o Proprietário, com o código da verificação em duas etapas): o ERP gera um segredo novo para assinar os avisos. Ninguém vê o segredo, nem nesta tela: o aplicativo recebe sozinho na próxima renovação do acesso. O anterior vale por mais 24 horas, a não ser que você marque **Invalidar o anterior agora** (suspeita de vazamento).
- Aplicativo que não recebe avisos do ERP mostra "Este aplicativo não recebe avisos do ERP."; sem conexão, a aba pede para conectar o aplicativo primeiro.

## Situações
- **Na fila**: esperando o envio.
- **Entregue**: o aplicativo respondeu que recebeu.
- **Tentando de novo**: o aplicativo não respondeu ou recusou. O sistema tenta de novo mais tarde.
- **Parado**: falhou várias vezes. Use **Reenviar**.
- **Retido**: a conexão está suspensa. O aviso espera e não sai.
- **Ignorado**: o aviso não saiu porque a conexão acabou ou o aplicativo perdeu a permissão de ver aquele dado.

## Perguntas frequentes
**Por que a aba está vazia?** Os avisos aparecem quando o ERP avisa o aplicativo. Sem conexão, ou com o aplicativo sem endereço de avisos, não há o que mostrar.

**Trocar o segredo interrompe os avisos?** Não. Os avisos seguem saindo; o aplicativo confere a assinatura com o segredo novo ou, por 24 horas, com o anterior.

**Reenviar duplica o aviso?** Não. O aviso sai com o mesmo id, e o aplicativo deve ignorar um id que já recebeu.
