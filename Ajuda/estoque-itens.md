---
titulo: Itens
rota: /app/estoque/itens
aba: itens
padrao: true
modulo: inventory
---

## Para que serve
Cadastrar tudo o que a empresa compra, fabrica, consome ou vende: matérias-primas, componentes, produtos acabados, material de consumo e serviços. Estoque, compras, produção e nota fiscal usam o mesmo cadastro.

## Como usar
- Busque pelo código ou por parte do nome. A busca ignora acentos. Com o Catálogo de produtos, dá também para **bipar ou digitar o código de barras inteiro** na busca: a lista mostra o item daquele produto.
- A coluna **Código de barras** (para quem vê o Catálogo de produtos) mostra o código que o caixa bipa. Quando o produto tem mais de um (a unidade e a caixa fechada, por exemplo), aparece o da unidade e "e mais 1". O traço quer dizer que o item ainda não tem produto no Catálogo ou que o produto está sem código.
- Filtre por tipo, categoria, **Como é suprido** (Comprado ou Fabricado) ou situação. Os filtros ficam no endereço da página, então dá para compartilhar a lista filtrada.
- Marque até 500 itens e use **Marcar como fabricado** ou **Marcar como comprado** (com Editar em Estoque). O diálogo mostra quantos itens mudam e, ao marcar Fabricado, quantas linhas da solicitação de compra automática saem e de quais solicitações; só grava depois de confirmar.
- Clique no item para abrir os dados. Use **Novo item** para cadastrar.
- Pela busca da barra do topo (Ctrl K), digite duas letras do código ou do nome para ir direto a um item.

## Imprimir e exportar
- **Exportar → Excel (.xlsx)**, na barra da lista, baixa todos os itens do filtro: código, descrição, código de barras, tipo, categoria, unidade, NCM, controle (lote, série), estoque mínimo e situação.

## Exemplo: a folha do portão passa a ser fabricada
A fábrica decide fazer a "Folha do portão" (FOL-001) em vez de comprar. Avise Compras antes.

```
Itens → marcar FOL-001 → Marcar como fabricado
└── Prévia: 1 item muda · Saem das solicitações: SC-2026-0007
    └── Confirmar → sino de quem compra: aviso da mudança

BOM liberada da OS-2026-00041
├── CHP-001 Chapa de aço      Comprado   → solicitação de compra SC-2026-0008
└── FOL-001 Folha do portão   Fabricado  → Produção, Fabricados em falta → Gerar OS dos conjuntos
```

## Perguntas frequentes
**Por que um item não aparece na lista?** Ele pode estar inativo. Ligue o filtro **Inativos**.

**Posso ter dois itens com o mesmo código?** Não. O código é único, para não haver confusão no estoque e nas notas.

**Onde cadastro ou troco o código de barras?** No produto, em Catálogo de produtos: o código de barras, o PLU da balança e o preço de venda são do produto, e o item guarda o estoque e os dados fiscais. Abra o item e use **Editar no produto**, ao lado do código, no topo da tela.

**O caixa acha o produto pelo código do item (ex.: MB00611)?** Sim. No caixa, o operador digita o código interno inteiro e dá Enter; digitando só um pedaço (ex.: 00611), o caixa sugere os produtos e o operador escolhe.

**Onde vejo o saldo do item?** O saldo entra com o módulo de movimentos de estoque.

**Os produtos do Dolibarr já estão aqui?** Sim, depois da importação. Eles aparecem com a etiqueta "Importado do Dolibarr" e a referência de origem. O custo médio e o saldo não vêm do Dolibarr: o saldo inicial é digitado no estoque.

**Por que o item importado está inativo?** Matéria-prima, componente e produto acabado sem NCM entram inativos. Abra o item, preencha o NCM de 8 dígitos, salve e clique em **Reativar**.

**Como faço um item fabricado sair da solicitação de compra?** Marque o item e use **Marcar como fabricado**. A prévia mostra de quais solicitações de compra em aberto ele sai; quem compra recebe o aviso. A falta dele passa a aparecer em Produção, Fabricados em falta.
