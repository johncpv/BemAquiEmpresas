# ADR 0057 — Preço mínimo no feed offline do PDV

- **Status:** Proposta (30/11/2026), **a confirmar pelo PO**
- **Stories:** [PRC-04](../stories/PRC-04-preco-minimo-e-alcada.md) (revisão de segurança, achado M2)
- **Relaciona:** ADR 0055 (motor de preço e política), ADR 0003 (ações), PDV-04 (supervisor por PIN)

## Contexto

O preço mínimo é derivado do custo: com a margem mínima da política conhecida, quem vê o mínimo consegue estimar o custo do item (mínimo × (1 − margem mínima)). A revisão de segurança da PRC-04 (M2) restringiu o valor do mínimo no orçamento e no pedido: só sai para quem tem `pricing.view`, `quotes.view_cost` ou `sales.view_cost`. Os demais recebem só o booleano `belowMinimum`.

O caixa do PDV trabalha sem rede e precisa decidir na hora se chama o supervisor. Para isso, o feed offline (`pos.catalog_items`) leva o mínimo por produto em centavos (`minimumCents`), e o aparelho guarda esse valor localmente.

## Decisão

1. O `minimumCents` continua no feed do PDV. Qualquer aparelho pareado da loja e quem abrir o armazenamento local do navegador do caixa conseguem ler o valor.
2. O feed nunca leva o custo nem a margem: o operador vê o mínimo, não a conta.
3. O servidor não confia no valor do aparelho. A conferência do replay relê o mínimo ao vivo (`IMinimumPrices`), e venda abaixo dele sem supervisor vira a pendência `BelowMinimum`, de prioridade alta e com aviso a quem resolve as pendências (revisão M3/M4).

## Risco aceito (a confirmar pelo PO)

O mínimo de cada produto vendável no caixa fica exposto a quem opera o caixa. Opções, se o PO não aceitar:
- (a) mandar só um booleano por faixa (o aparelho pede supervisor a todo desconto em produto com mínimo);
- (b) mandar o mínimo cifrado com uma chave que só a sessão de supervisor abre;
- (c) mantê-lo como está, que é a opção atual.

## Consequências

- O caixa decide sem rede, e o servidor reconfere tudo.
- Recalcular o feed quando a política, a categoria ou a ficha mudam fica para a PRC-05. Até lá, o aparelho pode ter um mínimo antigo, mas a conferência do servidor usa o atual.
