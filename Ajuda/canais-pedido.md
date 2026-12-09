---
titulo: Canais de venda — Pedidos do canal
rota: /app/canais/pedidos
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra os pedidos que chegaram do canal de venda e o que aconteceu com cada um aqui. O **Pedido do canal** é o pedido como veio do marketplace; com tudo certo, ele vira um pedido de venda pago, com o estoque reservado na hora.

## Como usar
- A lista só recebe pedidos com **Importar pedidos** ligada na conta (Canais de venda → Contas → a conta → Parâmetros). A chave nasce desligada.
- Cada linha mostra o número do pedido no canal, a data, a situação lá (por exemplo, "Pago", com **Pago no canal**), o valor e a situação da importação, sempre com ícone e texto:
  - **Importado**: virou pedido de venda. Use **Abrir o pedido**.
  - **Importado, cancelado no canal**: o pedido foi cancelado ou devolvido no canal depois de virar pedido de venda. O sistema não cancela sozinho, porque isso mexe no estoque e no financeiro: use **Cancelar o pedido de venda**, confira e confirme.
  - **Só no espelho: Recusado: {motivo}**: a resposta do canal não fecha (por exemplo, total zero ou valor acima do limite). Fica só o número, a situação e o valor, sem itens nem comprador. Não adianta tentar de novo: resolva no canal.
  - **Só no espelho: Recusado pelo pedido de venda: {motivo}**: o pedido de venda não aceitou o pedido (por exemplo, produto inativo). Resolva o motivo e use **Tentar de novo**.
  - **Só no espelho: {motivo}**: o pedido veio do canal, mas ainda não virou pedido de venda. O motivo diz o que falta, por exemplo um anúncio sem vínculo com produto. Resolva o motivo e use **Tentar de novo**.
  - **Anterior à importação**: o pedido foi criado no canal antes de a chave ser ligada. Fica só para consulta, para o estoque não ser baixado duas vezes.
  - **Não foi possível importar**: o sistema tentou várias vezes e não conseguiu. Aparece um alerta na Saúde da integração. Use **Tentar de novo**.
- Os pedidos chegam sozinhos pelos avisos do canal e por uma varredura a cada 30 minutos, que pega o que se perdeu no caminho.
- **Buscar pedido** traz um pedido pelo número que ele tem no canal, quando ele não chegou sozinho. Só relê com a conta escolhida.
- Escolha a **Conta** (quando houver mais de uma) e filtre pela **Situação da importação**.
- No celular, as linhas viram cartões, com a situação no topo.
- O comprador aparece mascarado. Os dados pessoais do comprador não são guardados aqui. Sem o id do comprador, nem o apelido é guardado; se o cadastro provisório do comprador estiver inativo, o pedido entra com um cadastro provisório novo.

## Perguntas frequentes
**O pedido do canal pode ser recusado?** Não. Ele já foi vendido no canal. Quando algo impede o pedido de venda (sem vínculo, carrinho, envio pelo canal), ele fica **Só no espelho** com o motivo, e nada some.

**O pedido veio com cupom do canal. O valor bate?** Sim. O desconto do cupom (itens + frete − total) entra como desconto do pedido de venda, e o total fica igual ao do canal.

**Vendeu sem saldo ou abaixo do mínimo. E agora?** O pedido de venda é criado mesmo assim, com o alerta ao lado. Dê entrada no estoque ou revise o preço do anúncio.

**Nenhum pedido do canal ainda.** Ligue **Importar pedidos** na conta para começar. Os pedidos novos chegam sozinhos a partir daí.

**Apareceu "Não foi possível carregar os pedidos do canal".** Tente de novo; se continuar, veja a Saúde da integração.
