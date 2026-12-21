---
titulo: Aprovações de supervisor
rota: /app/loja/aprovacoes
aba:
padrao: true
modulo: sales
---

## Para que serve
Acompanhar tudo o que precisou do **PIN de um supervisor** no caixa: desconto acima do limite da loja, troca de preço, remoção de item e cancelamento de venda. Cada aprovação guarda quem pediu (o operador), quem aprovou (o supervisor), o motivo e os valores antes e depois.

## Como usar
- Escolha o período e, se quiser, a loja e o tipo.
- Os quadros mostram a quantidade e o valor (a diferença entre antes e depois) **por operador**, **por supervisor** e **por tipo**. Operador com muitos cancelamentos ou supervisor que aprova quase tudo merecem uma conversa.
- A tabela mostra cada aprovação. Toque no **número da venda** para abrir a venda com a trilha completa; o traço no lugar do número quer dizer que a venda ainda não chegou do caixa, ou foi descartada antes de concluir. "Usada" diz se a venda com a ação aprovada já chegou ao servidor.
- O filtro **Tipo** separa desconto, troca de preço, cancelamento de item (inclui diminuir a quantidade), cancelamento de venda, devolução, reemissão do vale-troca, descarte de venda (a venda inteira descartada antes de pagar, com mais que o último item; a linha mostra o total que deixou de ser vendido e não tem link, porque a venda descartada não vira venda) e encerramento de turno (o supervisor encerrou no caixa o turno que outro operador deixou aberto; o link leva ao turno em Loja → Caixas; nessa linha, os valores são o total contado e o fundo que ficou na gaveta).
- Toque em **Exportar** para baixar a planilha (CSV, abre no Excel).
- Quem vê o custo das vendas encontra no fim a lista **Vendas abaixo do custo**: linhas vendidas, já com o desconto, por menos que o custo da baixa do estoque.

## Perguntas frequentes
**O supervisor pode aprovar a própria venda?** Não. O caixa recusa com "Outra pessoa precisa aprovar.", e o servidor confere de novo.

**O Proprietário fica sabendo dos cancelamentos?** Sim. Todo cancelamento de venda paga gera um aviso para o Proprietário com a venda, o valor, o operador, o supervisor e o motivo.

**Onde mudo o limite de desconto?** Em Loja → Lojas e caixas, no campo "Limite de desconto sem supervisor (%)". Até esse limite o operador dá o desconto sozinho (sempre com motivo).

**Onde vejo o alerta de cancelamentos por caixa?** No Início, no card **Caixas abertos**: o caixa ganha o aviso "Cancelamentos acima de X%" quando o valor das vendas canceladas no turno passa do percentual da loja (padrão 3%, em Loja → Lojas e caixas). Aqui, use o quadro "Por tipo" e o filtro por loja para ver quem aprovou.
