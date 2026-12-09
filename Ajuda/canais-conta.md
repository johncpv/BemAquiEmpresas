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
- **Onde lançar cada tarifa** diz em qual conta do plano de contas cada tarifa do canal vai ser lançada quando o repasse chegar (comissão, tarifa fixa, frete pago pelo vendedor, antecipação, imposto retido, devoluções, ajustes e outras tarifas). A conta sugerida aparece ao lado, mas só vale depois de você escolher e salvar. Linha sem conta fica em âmbar ("Escolha a conta para lançar a comissão"). Só aceita conta ativa, que aceita lançamento e que não é de receita bruta nem do grupo Fora da DRE.
- **A confirmar com a contadora** aparece até alguém marcar as contas como conferidas em **Marcar como confirmado** (todas as linhas precisam de conta). Quem confirmou e quando ficam na linha e no **Histórico**. Mudar a conta de uma linha tira a confirmação dela.
- **Dias para o repasse depois da entrega**: quando o canal não informa a data do repasse, o sistema usa a entrega prevista mais estes dias. Vazio, a data fica "a confirmar".
- **Centro de custo** dos títulos contra o canal desta conta (opcional).
- **Imposto estimado sobre a venda (%)**: enquanto o pedido não tem nota emitida pelo sistema, o Resultado do canal calcula o imposto como a receita do pedido vezes este percentual, com o chip **Imposto estimado**. Vazio, o pedido mostra "Sem imposto: falta a nota". Vai de 0 ao teto da plataforma, com duas casas, e exige poder editar os Canais de venda. Quem mudou e quando ficam no **Histórico**. Confira o percentual com a sua contadora.
- Mudar onde lançar as tarifas exige poder editar os Canais de venda **e** o Financeiro. No celular, esta parte fica só para leitura. Sem permissão de ver o Financeiro, os nomes das contas não aparecem.
- Sem a permissão de editar, ou com o canal não liberado, a tela fica em leitura.
- Quem alterou e quando fica na aba **Histórico**.

## Perguntas frequentes
**O que é "Acesso vencido"?** A permissão que o canal deu ao sistema acabou: o canal recusou a conta, a validade terminou ou a empresa ficou suspensa ou com o módulo desligado. Pedidos e estoque ficam parados até a conta ser reautorizada. Clique em **Reautorizar**.

**O sistema renova a permissão sozinho?** Sim. Enquanto o canal aceitar, o sistema renova antes de vencer, sem você fazer nada. Uma falha passageira do canal não muda a conta: o sistema tenta de novo mais tarde.

**"O canal está temporariamente indisponível no BemAqui."** O aplicativo do BemAqui no canal foi pausado pela equipe da plataforma. Não é um problema da sua conta e você não precisa fazer nada; tudo volta quando a plataforma retomar.

**"Esta conta foi conectada em outro ambiente."** A conta veio de uma cópia do banco de outro ambiente. Ela fica pausada até ser reautorizada aqui; **Retomar** não serve nesse caso.

**Recebi "Outra pessoa alterou esta conta".** Duas pessoas mexeram ao mesmo tempo. Recarregue a página, confira os dados atuais e refaça a mudança.

**Por que a tarifa vai para uma conta de despesa e não diminui a venda?** A venda entra pelo valor cheio; a tarifa é o custo de vender no canal. Assim a margem do canal aparece certa. Confirme a conta com a sua contadora.

**Por que não consigo escolher a loja ou o local?** Só aparecem lojas e locais ativos da sua empresa. Cadastre ou reative em Loja e em Estoque.
