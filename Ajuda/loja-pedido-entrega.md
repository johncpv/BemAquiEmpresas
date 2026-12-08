---
titulo: Pedido: entrega
rota: /app/loja/pedidos/$id
aba: entrega
padrao: false
modulo: sales
---

## Para que serve
Acompanhar o pedido depois do pagamento até chegar ao cliente: separar os itens, informar o envio e confirmar a entrega. Aqui ficam a forma de entrega, o código de rastreio, as datas e, se houver, o motivo de seguir sem nota fiscal.

## Como usar
- Pedido pago e ainda não separado mostra **Nada separado ainda. Separe o pedido para começar.** com o botão **Separar**.
- **Separar** abre a lista de separação: produto, quantidade e local. Use **Imprimir lista** para levar ao estoque e, com tudo reunido, toque em **Separado**. Separar **não mexe no estoque**: a baixa já aconteceu quando o pedido foi pago e virou venda.
- A lista impressa traz só o número do pedido, os produtos, as quantidades e o local. Não traz CPF, telefone nem endereço do cliente.
- Se faltou saldo na baixa da venda, a linha mostra **Falta** e o **Separado** fica bloqueado com o motivo. O pedido pago tem prioridade na próxima entrada: dê entrada no estoque e separe depois.
- Separado, toque em **Informar envio** e escolha a forma (entrega própria, transportadora ou correio). O **código de rastreio** é opcional. Se o cliente veio buscar, use **Entregar no balcão**: o pedido vai direto para Entregue.
- Enviado, toque em **Confirmar entrega** quando o cliente receber.
- Nesta versão o pedido segue sem nota fiscal. Se quiser, escreva o motivo: ele fica nesta aba e na trilha.

## Exemplo
O pedido PV-2026-0007 foi pago no Pix às 10h. Às 11h a equipe toca em **Separar**, imprime a lista, reúne as 2 peças e confirma **Separado**. Às 15h a transportadora busca: **Informar envio** com a forma "Transportadora" e o código de rastreio. No dia seguinte o cliente avisa que recebeu: **Confirmar entrega**.

```
Pago ──Separar──> Separado ──Informar envio──> Enviado ──Confirmar entrega──> Entregue
                     └──────────Entregar no balcão──────────────────────────────┘
```

## Perguntas frequentes
**Separei e o estoque não mudou. Está certo?** Sim. O estoque saiu quando o pedido virou venda. Separar só registra que os itens foram reunidos.

**O cliente desistiu depois de separado.** Quem aprova em Vendas usa **Cancelar pedido e estornar venda**, marca "Já devolvi o valor ao cliente" e a venda é estornada (o estoque volta). Depois de enviado ou entregue não dá para cancelar: é devolução.

**Os aplicativos conectados recebem o código de rastreio?** Não. O aviso de pedido enviado leva só o número, a situação e o valor. Quem tem permissão de ver pedidos lê o rastreio no próprio pedido.

**Dois colegas tocaram em Separar ao mesmo tempo.** Só um vale; o outro vê "Este pedido está separado e não pode ser separado." Recarregue a tela.
