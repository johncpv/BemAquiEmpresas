---
titulo: Canais de venda — Repasse
rota: /app/canais/repasses/$id
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra um repasse do canal por inteiro: esperado × repassado × diferença, pedido a pedido. É só leitura: nada é baixado nem lançado aqui.

```
esperado    R$ 480,00   (o líquido dos títulos contra o canal)
repassado   R$ 479,50   (o que o canal moveu, sem o saque)
diferença  −R$ 0,50
```

## Como usar
- **Situação** em chip com texto: Repasse ainda não conferido, Sem diferença, Com diferença ou Confirmado.
- O selo **arquivo enviado por {pessoa}** quando o repasse veio de um arquivo enviado pela tela. O selo não sai; a confirmação desse repasse sempre vai exigir a linha do extrato e outra pessoa.
- **Pedidos:** cada pedido com esperado, repassado e diferença (com sinal), o motivo ("Valor diferente", "Dentro da tolerância", "Título já baixado à mão") e as liberações do canal (o termo do canal para cada movimentação). Abra o pedido pelo número.
- **Movimentações sem pedido:** o que o canal moveu e não aponta para um pedido do sistema (ajuste, tarifa avulsa, saque).
- **Despesas:** tipo de tarifa → conta de "Onde lançar cada tarifa" → valor. Sem conta escolhida, aparece "Escolha a conta para lançar {tipo}", com o link para a conta do canal. Só para quem vê o Financeiro.
- **Extrato:** a linha do extrato da conta "Onde o dinheiro cai" com o valor do saque, até alguns dias depois do repasse, ou "Nenhuma linha do extrato encontrada".
- **Relatório do canal:** o arquivo enviado fica disponível até o prazo de guarda do dado do comprador (contado da importação) e só para quem vê o dado do comprador; cada download fica registrado.

## Perguntas frequentes
**O repasse está com diferença. O que faço?** Confira o pedido no painel do canal e, se for o caso, conteste lá. A confirmação (baixa dos títulos e lançamento das tarifas) chega na próxima etapa.

**Por que não vejo o bloco Despesas nem o extrato?** Eles exigem a permissão de ver o Financeiro.

**Por que o relatório do canal não aparece para baixar?** Ele só aparece para quem vê o dado do comprador e some no prazo de guarda, contado da importação.

**Um relatório corrigido muda o repasse?** Sim, enquanto o repasse não foi confirmado. O selo "arquivo enviado por" fica, e quem enviou cada arquivo fica registrado.
