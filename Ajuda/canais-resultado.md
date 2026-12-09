---
titulo: Canais de venda — Resultado do canal
rota: /app/canais/resultado
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra quanto sobrou das vendas nos canais, por conta, por produto e por pedido. A conta é sempre a mesma:

**receita − custo − tarifas do canal (comissão, tarifa fixa, frete…) − imposto = sobrou**

A receita, o custo e a margem vêm da venda (são os mesmos números da retaguarda de vendas). Aqui só se tiram as tarifas do canal e o imposto. É uma visão gerencial: não muda o DRE nem lança nada no Financeiro.

Exemplo: um pedido de R$ 300,00 (dois produtos de R$ 140,00 e R$ 20,00 de frete) com custo de R$ 80,00, comissão e frete do canal de R$ 60,00 e imposto estimado de 6%:

```
receita            R$ 300,00
− custo            R$  80,00
− tarifas do canal R$  60,00
− imposto (6%)     R$  18,00
= sobrou           R$ 142,00  (47,3%)
```

## Como usar
- Escolha o **período** (este mês já vem marcado; há atalhos para o mês passado e os últimos 30 dias; no máximo 92 dias) e, se quiser, a **conta**. O pedido entra pela data em que virou venda. Devolução concluída diminui a receita na data dela; o custo do item que voltou ao estoque sai do custo (na perda, o custo não volta). Na visão por produto, a devolução fica no produto devolvido.
- No topo aparecem até três **alertas**, do maior para o menor (por exemplo, "12 produtos vendem com sobra abaixo de 5% neste canal" ou "Vendido abaixo do mínimo: 4 pedidos"). Clique no alerta para abrir a visão já filtrada.
- Os cartões mostram receita, custo, tarifas do canal, imposto e quanto sobrou, em R$ e em %. A % é a sobra dividida pela receita, com uma casa; "—" quando não há receita.
- A conta (custo, tarifas, imposto e sobra) fecha só com os pedidos que têm custo e tarifas informadas: a **Receita na conta**. O resto aparece à parte, por exemplo "dos quais R$ 150,00 sem custo, fora da conta". A receita total continua igual à do DRE.
- **Tarifas a confirmar**: o canal ainda não informou as tarifas do pedido. Ele fica fora da sobra até elas chegarem; tarifa não informada não conta como zero.
- O gráfico mostra a receita e a sobra de cada semana. **Ver como tabela** mostra os mesmos números numa tabela.
- **Por conta**, **Por produto** e **Por pedido** trocam a visão. A soma dos produtos é igual à soma dos pedidos, e a dos pedidos é igual à das contas.
- **Previsto / Realizado / Os dois** escolhe de onde vêm as tarifas. No computador, o padrão é **Os dois**; no celular, aparece o realizado quando houver e o previsto, com o chip, quando não.
- **Exportar** baixa a visão escolhida, com os mesmos filtros. Sem a permissão de custo e margem, as colunas de custo, tarifas, imposto e sobra não saem no arquivo.

### Previsto × realizado
- **Previsto** usa as tarifas que o canal informou no pedido. Vale desde que o pedido chega.
- **Realizado** usa as tarifas finais, quando o repasse do canal é importado. Quando os dois existem, a tela mostra os dois lado a lado.
- **"62% já confirmado pelo repasse"** diz quanto da receita do período já tem as tarifas finais.
- **Repasse ainda não conferido**: o pedido foi entregue e o repasse ainda não chegou. "Usando as tarifas esperadas. Será ajustado quando o repasse chegar." **Ver repasses** chega com a importação dos repasses.

### Imposto
O imposto nunca aparece como zero calado. Ele tem três estados:
- **Da nota**: a soma dos tributos da nota autorizada do pedido. Nota cancelada ou de homologação não conta. Quando a nota é a que o lojista enviou, a origem é "nota enviada pelo lojista".
- **Imposto estimado**: o pedido ainda não tem nota do sistema, e a conta do canal tem o **Imposto estimado sobre a venda (%)**. O imposto é a receita do pedido, já sem as devoluções, vezes o percentual. A dica diz quando e quem informou o percentual. **Atenção:** o estimado é recalculado a cada consulta; mudar o percentual muda também o imposto estimado dos pedidos já feitos que ainda não têm nota.
- Da nota, entram os tributos sem o IPI e o ICMS-ST, que são cobrados por fora do preço (a confirmar com a sua contadora). Nota informada por fora sem tributos não zera o imposto: o pedido continua no estimado ou em "Sem imposto: falta a nota".
- **Sem imposto: falta a nota**: não há nota nem percentual. O imposto fica fora da conta e a sobra leva "Antes do imposto". **Informar o imposto estimado** abre os parâmetros da conta do canal.

### Sem custo
Venda com produto de estoque sem custo **não tem margem**: o pedido aparece com **Sem custo** e **Ver o produto**, e fica fora da sobra. Os totais dizem "N pedidos sem custo fora da conta". Nunca se conta o custo como zero.

### Rateio por produto
O canal informa as tarifas do pedido inteiro. Na visão **Por produto**, elas são divididas entre os itens pelo valor de cada linha, e o resto de centavos fica na maior linha. O imposto e o frete repassado seguem a mesma regra. É uma divisão gerencial: não gera lançamento.

## Perguntas frequentes
**Por que não vejo custo, tarifas nem sobra?** Esses valores exigem a permissão de custo e margem (Vendas). Sem ela, a tela mostra só pedidos, unidades e receita, com "Os valores de resultado exigem permissão de custo e margem".

**Apareceu "O repasse exige o Financeiro".** A sua empresa não tem o Financeiro liberado. O resultado usa as tarifas esperadas e não fica realizado.

**A receita bate com o DRE?** Sim: a receita de todas as contas no período é a mesma que o DRE recebe das vendas do canal. As tarifas entram no DRE pelo repasse, não por aqui.

**Pedido cancelado entra?** Pedido cancelado antes de virar venda não entra.

**Apareceu "Não foi possível calcular o resultado".** Use **Tentar de novo**. Se continuar, veja a Saúde da integração.
