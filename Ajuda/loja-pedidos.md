---
titulo: Pedidos de venda
rota: /app/loja/pedidos
aba:
padrao: true
modulo: sales
---

## Para que serve
Acompanhar os pedidos do rascunho à entrega: os feitos por telefone ou no balcão e, quando conectados, os do Conecta e dos marketplaces. A lista mostra o que cada pedido precisa a seguir, para nenhum ficar esquecido.

## Como usar
- Os pedidos ficam agrupados pelo **próximo passo**: **Para confirmar** (rascunho), **Para cobrar** (estoque reservado, sem cobrança), **Aguardando pagamento** (boleto emitido), **Para separar** (pagos, já viraram venda), **Para emitir nota** (separados, com a NF-e a emitir), **Para enviar** (faturados: nota autorizada) e **Enviados** (falta confirmar a entrega). O número ao lado de cada grupo é quanto tem nele.
- Filtre pela origem (balcão ou telefone, Conecta, marketplace, outro sistema), pelo período e por **Parados há mais de N dias** para achar o que ficou para trás.
- Pedido com o prazo de pagamento perto de acabar ganha a faixa lateral âmbar; o que tem problema mostra o chip ("Desconto para aprovar", "Pago depois de cancelado").
- Pedido pago, separado ou enviado parado há 2 dias ou mais ganha a faixa âmbar ("parado há N dias"); a partir de 4 dias, vermelha.
- **Pedido pago fora:** o pedido que chegou pago (ou aguardando o pagamento) de um canal de venda mostra o selo do canal com o número de lá. Quando a empresa tem pedido desse tipo, aparecem o filtro **Canal** e o selo no topo do cartão; sem nenhum, o filtro não aparece.
- Toque em **Novo pedido** para registrar um pedido. Toque no número para abrir o pedido e fazer o próximo passo.
- No celular, cada pedido aparece como cartão, com o número, o cliente, o total e o próximo passo.

## Perguntas frequentes
**Qual a diferença entre pedido e venda?** O pedido segura o estoque e pode ser cobrado, mas não mexe no caixa nem na receita. Quando é pago, vira uma venda (em Loja → Vendas), que baixa o estoque e entra no financeiro.

**Por que um pedido foi cancelado sozinho?** O prazo de pagamento venceu: sem cobrança, a reserva vale 48 horas (2 horas para pedido de aplicativo); com boleto, até o dia útil seguinte ao vencimento. Você recebe um aviso com **Recriar pedido**.

**O que é "Pago no canal"?** O comprador pagou no canal de venda, não no ERP. O pedido vira venda com a forma **Pago fora**, sem boleto e sem cobrança daqui; o próximo passo é **Separar**.

**Não vejo a tela.** O módulo Vendas precisa estar liberado na versão da empresa e no seu grupo de acesso. Na fábrica, ele é ligado por pedido ao suporte.
