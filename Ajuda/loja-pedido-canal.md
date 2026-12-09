---
titulo: Pedido: canal
rota: /app/loja/pedidos/$id
aba: canal
padrao: false
modulo: marketplaces
---

## Para que serve
Mostra o resumo do que veio do canal de venda para este pedido: a conta, o número do pedido no canal, a situação lá, o frete e o total. Só aparece em pedido importado de um canal.

## Como usar
- A situação da importação aparece no topo, com ícone e texto.
- As pendências abertas (por exemplo, **Vendido sem saldo** ou **Vendido abaixo do mínimo**) aparecem embaixo, com o detalhe.
- **Cancelado no canal**: o pedido foi cancelado ou devolvido no canal depois de importado. O sistema não cancela sozinho; cancele este pedido de venda para liberar a reserva (ou estornar, se já pago).
- **Diferente do pedido de venda**: o canal mandou de novo um pedido que já existia aqui com outros itens ou valores. Confira as linhas e ajuste o pedido de venda.
- Com cupom do canal, o desconto aparece no pedido de venda e o total é o mesmo do canal.
- O comprador aparece mascarado. Os dados pessoais do comprador não são guardados aqui.
- **Ver os pedidos do canal** abre a lista de pedidos da conta.

## Perguntas frequentes
**Por que não vejo o nome nem o endereço do comprador?** Os dados pessoais do comprador ficam no canal. Aqui aparece só o apelido mascarado.

**Não vejo a aba Canal.** Ela só aparece em pedido importado de um canal de venda e para quem pode ver os Canais de venda.

**Apareceu "Não foi possível carregar o pedido do canal".** Tente de novo; se continuar, veja a Saúde da integração.
