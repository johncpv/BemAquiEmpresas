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
- **Receber pedidos**, **Atualizar estoque** e **Atualizar preço** aparecem desligados e só mudam em etapas seguintes, depois de uma conferência.
- **Avisos por e-mail** liga ou desliga o e-mail de **Vendido sem saldo** e de **Prazo de despacho vencendo** (os dois nascem ligados). O sino não depende disto. A mudança fica no **Histórico**.
- **Pausar** para o trabalho da conta. A confirmação diz o efeito: enquanto estiver pausada, o sistema não traz pedidos nem mexe no estoque e no preço do canal. **Retomar** faz a conta voltar, e o que aconteceu no canal nesse tempo é importado.
- Sem a permissão de editar, ou com o canal não liberado, a tela fica em leitura.
- Quem alterou e quando fica na aba **Histórico**.

## Perguntas frequentes
**O que é "Acesso vencido"?** A permissão que o canal deu ao sistema acabou. Pedidos e estoque ficam parados até a conta ser reautorizada.

**Recebi "Outra pessoa alterou esta conta".** Duas pessoas mexeram ao mesmo tempo. Recarregue a página, confira os dados atuais e refaça a mudança.

**Por que não consigo escolher a loja ou o local?** Só aparecem lojas e locais ativos da sua empresa. Cadastre ou reative em Loja e em Estoque.
