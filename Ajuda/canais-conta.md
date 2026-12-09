---
titulo: Conta do canal
rota: /app/canais/contas/$id
aba: parametros
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra uma conta do canal de venda: o nome, a situação, o vendedor e os parâmetros que valem para ela no sistema.

## Como usar
- No topo ficam o nome ("Canal — apelido"), a situação, o código do vendedor e a data da conexão.
- **Apelido no sistema** muda só o nome que aparece nas telas; vazio volta ao nome que vem do canal.
- **Loja** liga a conta a uma loja do PDV. **Local de estoque** diz de onde sai o estoque dessa conta: o local principal já vem sugerido.
- **Importar pedidos** é a primeira das três chaves e nasce desligada. Ligada, cada pedido pago no canal vira um pedido de venda aqui e segura o estoque; os pedidos criados no canal antes de ligar ficam só para consulta ("Anterior à importação"), para o estoque não ser baixado duas vezes. Ligada a chave, use **Ver os pedidos do canal**. Não dá para desligar com **Atualizar estoque** ligada.
- **Atualizar estoque** e **Atualizar preço** aparecem desligados e só mudam em etapas seguintes, depois de uma conferência.
- **Avisos por e-mail** liga ou desliga o e-mail de **Vendido sem saldo** e de **Prazo de despacho vencendo** (os dois nascem ligados). O sino não depende disto. A mudança fica no **Histórico**.
- **Pausar** para o trabalho da conta. A confirmação diz o efeito: enquanto estiver pausada, o sistema não traz pedidos nem mexe no estoque e no preço do canal. **Retomar** faz a conta voltar, e o que aconteceu no canal nesse tempo é importado.
- **Reautorizar** leva você de novo ao canal para renovar a permissão da mesma conta, com o código do 2FA. Aparece em destaque quando a conta está em **Acesso vencido**, quando falta pouco para o acesso vencer ("O acesso à conta vence em N dias") e quando a conta foi conectada em outro ambiente. Volte com a **mesma** conta de vendedor: com outra conta, nada muda e o sistema avisa. As chaves e os parâmetros continuam os mesmos.
- **Desconectar** encerra a conta no sistema, com o código do 2FA. Para confirmar, digite o nome da conta. Os pedidos novos não serão importados e os anúncios deixam de receber estoque e preço; pedidos e vínculos ficam guardados. O sistema pede ao canal que cancele a permissão; se o canal não responder, a conta é desconectada mesmo assim. Os Proprietários recebem um e-mail.
- Sem a permissão de editar, ou com o canal não liberado, a tela fica em leitura.
- Quem alterou e quando fica na aba **Histórico**.

## Perguntas frequentes
**O que é "Acesso vencido"?** A permissão que o canal deu ao sistema acabou: o canal recusou a conta, a validade terminou ou a empresa ficou suspensa ou com o módulo desligado. Pedidos e estoque ficam parados até a conta ser reautorizada. Clique em **Reautorizar**.

**O sistema renova a permissão sozinho?** Sim. Enquanto o canal aceitar, o sistema renova antes de vencer, sem você fazer nada. Uma falha passageira do canal não muda a conta: o sistema tenta de novo mais tarde.

**"O canal está temporariamente indisponível no BemAqui."** O aplicativo do BemAqui no canal foi pausado pela equipe da plataforma. Não é um problema da sua conta e você não precisa fazer nada; tudo volta quando a plataforma retomar.

**"Esta conta foi conectada em outro ambiente."** A conta veio de uma cópia do banco de outro ambiente. Ela fica pausada até ser reautorizada aqui; **Retomar** não serve nesse caso.

**Recebi "Outra pessoa alterou esta conta".** Duas pessoas mexeram ao mesmo tempo. Recarregue a página, confira os dados atuais e refaça a mudança.

**Por que não consigo escolher a loja ou o local?** Só aparecem lojas e locais ativos da sua empresa. Cadastre ou reative em Loja e em Estoque.
