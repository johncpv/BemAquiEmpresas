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
  - **Só no espelho: {motivo}**: o pedido veio do canal, mas ainda não virou pedido de venda. O motivo diz o que falta, por exemplo um anúncio sem vínculo com produto. Resolva o motivo e use **Tentar de novo**.
  - **Anterior à importação**: o pedido foi criado no canal antes de a chave ser ligada. Fica só para consulta, para o estoque não ser baixado duas vezes.
  - **Não foi possível importar**: o sistema tentou várias vezes e não conseguiu. Aparece um alerta na Saúde da integração. Use **Tentar de novo**.
- **Buscar pedido** traz um pedido pelo número que ele tem no canal, quando ele não chegou sozinho. Só relê com a conta escolhida.
- Escolha a **Conta** (quando houver mais de uma) e filtre pela **Situação da importação**.
- No celular, as linhas viram cartões, com a situação no topo.
- O comprador aparece mascarado. Os dados pessoais do comprador não são guardados aqui.

## Perguntas frequentes
**O pedido do canal pode ser recusado?** Não. Ele já foi vendido no canal. Quando algo impede o pedido de venda (sem vínculo, carrinho, envio pelo canal), ele fica **Só no espelho** com o motivo, e nada some.

**Vendeu sem saldo ou abaixo do mínimo. E agora?** O pedido de venda é criado mesmo assim, com o alerta ao lado. Dê entrada no estoque ou revise o preço do anúncio.

**Nenhum pedido do canal ainda.** Ligue **Importar pedidos** na conta para começar. Os pedidos novos chegam sozinhos a partir daí.

**Apareceu "Não foi possível carregar os pedidos do canal".** Tente de novo; se continuar, veja a Saúde da integração.
