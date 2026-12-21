---
titulo: Item
rota: /app/estoque/itens/$id
aba: dados
padrao: true
modulo: inventory
---

## Para que serve
Ver e alterar os dados de um item: identificação, dados fiscais, estoque mínimo, lote, série e garantia.

## Como usar
- Altere o que precisar e clique em **Salvar item**.
- **Como é suprido** diz se o item é **Comprado** (a falta dele vira solicitação de compra) ou **Fabricado** (a falta vai para Produção, Fabricados em falta, para o PCP). Em item novo, o tipo sugere o valor (Produto acabado sugere Fabricado) e você confirma ao salvar. Serviço não tem o campo. Mudar não altera o custo nem o tipo. Atenção: o estoque mínimo de um item Fabricado ainda gera solicitação de compra, até a próxima melhoria.
- **Código de barras** (para quem vê o Catálogo de produtos): aparece no topo, ao lado do custo médio, para consulta. Ele é do produto do Catálogo ligado a este item; **Editar no produto** abre o produto, onde se cadastram os códigos (o da unidade e os das embalagens), o PLU e o preço. Mercadoria ou produto acabado ainda sem produto no Catálogo mostra **Cadastrar produto**.
- O custo médio aparece só para leitura: ele é calculado pelos movimentos de estoque.
- Para quem vê Compras, **Última compra** mostra o preço e o fornecedor do último pedido aprovado do item, com o link para o pedido.
- **Duplicar item** abre um item novo com estes dados, sem o código.
- **Inativar item** tira o item dos seletores. Ele continua nos documentos que já o usam.

## Perguntas frequentes
**O que acontece quando marco um item como Fabricado?** A próxima recomposição tira o item da solicitação de compra automática em aberto, e quem compra recebe o aviso "O item X passou a Fabricado e saiu da solicitação SC-…". A linha que já foi editada à mão ou cotada continua lá: o aviso pede que o comprador decida se compra ou cancela a linha. A falta passa a aparecer em Produção, Fabricados em falta.

**Não achei o que procuro na lista. Preciso sair da tela?** Não. Use **+ Nova unidade** ou **+ Nova categoria** ao lado do campo, na aba Dados, (ou **Cadastrar …** no fim da busca): o cadastro abre num painel ao lado, com o mesmo formulário da tela de cadastro. Ao salvar, o painel fecha e o novo já fica escolhido; o que você já digitou continua aqui. O botão só aparece para quem pode cadastrar naquele módulo.

**Por que não consigo trocar a unidade de estoque?** Item que já teve movimento não troca a unidade, para não misturar quantidades. O mesmo vale para desligar o lote ou a série.

**Posso deixar um item sem NCM?** Só se ele estiver inativo, ou se for material de consumo ou serviço. Para reativar, preencha o NCM.

**Por que não consigo excluir?** Item com movimento, saldo, estrutura de produto ou documento só pode ser inativado.
