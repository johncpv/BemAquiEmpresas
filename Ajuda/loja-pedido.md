---
titulo: Pedido de venda
rota: /app/loja/pedidos/$id
aba:
padrao: true
modulo: sales
---

## Para que serve
Levar o pedido do rascunho até o pagamento: confirmar (reserva o estoque), cobrar por boleto com Pix do Inter ou registrar o pagamento feito de outro jeito, e cancelar quando o cliente desiste.

## Como usar
- O botão em destaque no topo é sempre o **próximo passo**: **Confirmar pedido**, **Gerar cobrança** ou **Registrar pagamento**. No celular, ele fica fixo no rodapé.
- **Confirmar pedido** reserva todos os itens de uma vez: se faltar algum, nada é reservado e a tela diz quanto há de cada um.
- **Gerar cobrança** abre o diálogo já preenchido com o total, o vencimento e o e-mail do cliente. Se faltar CPF/CNPJ ou endereço de cobrança, use **Completar cadastro**.
- **Registrar pagamento** é para o valor recebido em dinheiro, na maquininha ou por Pix fora do boleto. Se havia boleto, o sistema confere no banco antes; se o boleto já foi pago, o pedido fica pago pela baixa do banco.
- Quando o pedido é pago, ele vira venda: o link **Ver venda** leva até ela.
- A faixa colorida no topo avisa problemas, como "Pago depois de cancelado" ou "Desconto para aprovar", com o que fazer.
- **Preço mínimo:** item vendido abaixo do mínimo da Precificação (já com o desconto) mostra **Abaixo do mínimo** e a faixa **Preço mínimo**. Quem não aprova toca em **Pedir aprovação** e segue editando; quem aprova em Vendas toca em **Aprovar preço**. Depois da aprovação, o vendedor confirma sozinho. O valor do mínimo só aparece para quem vê a Precificação ou o custo das vendas; os demais veem só o aviso. Mudar só a observação, o cliente ou o local não apaga a aprovação; mudar preço, quantidade ou desconto apaga, e o preço da tabela que caiu antes da confirmação também pede a aprovação de novo.

## Perguntas frequentes
**Apareceu "Este pedido mudou desde que você abriu".** Outra pessoa (ou o banco) mexeu no pedido ao mesmo tempo. Toque em **Recarregar** e veja como ele ficou antes de tentar de novo.

**Cancelei um pedido pago. E o dinheiro?** Para cancelar um pedido pago, quem aprova em Vendas marca "Já devolvi o valor ao cliente". A venda é estornada (o estoque volta) e, no boleto, a devolução fica registrada no Financeiro.

**Por que não consigo aprovar o preço que eu mesmo coloquei?** Quem gravou um preço abaixo do mínimo ou pediu a aprovação, desde a última aprovação, não aprova: outra pessoa com aprovação em Vendas aprova. Só quando não existe outro aprovador o sistema deixa passar, com a marca "Autoaprovado" e aviso ao Proprietário.

**Aprovei e o pedido voltou a pedir aprovação.** Mudar itens ou descontos depois da aprovação apaga a aprovação: o preço aprovado tem de ser o que vai ser confirmado.

**Pedido do Conecta abaixo do mínimo.** O aplicativo nunca confirma abaixo do mínimo: o pedido fica em rascunho até alguém que aprova em Vendas conferir e confirmar aqui.
