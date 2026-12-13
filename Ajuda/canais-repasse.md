---
titulo: Canais de venda — Repasses
rota: /app/canais/repasses
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra, sem montar planilha, o que o canal repassou em cada semana contra o que você esperava, pedido a pedido.

Importar e conferir é só leitura: **nada é baixado nem lançado aqui**. O título contra o canal continua em aberto, o DRE e o saldo da conta não mudam. Quando o repasse de um pedido é importado, o pedido passa a **Realizado** no Resultado do canal, com as tarifas finais.

Exemplo: um pedido de R$ 300,00 com R$ 60,00 de tarifas do canal tem um título de R$ 240,00 contra o canal. O repasse chega assim:

```
pedido 2000001   esperado R$ 240,00   repassado R$ 239,50   diferença −R$ 0,50
saque            R$ 239,50 para "Onde o dinheiro cai"
```

Com a tolerância por pedido em R$ 0,00, o repasse fica **Com diferença**. Com a tolerância em R$ 1,00, fica **Sem diferença**, e o pedido continua mostrando "Diferença −R$ 0,50 (dentro da tolerância)".

## Antes de começar
Na conta do canal, aba **Parâmetros**, defina **Onde o dinheiro cai** (a conta financeira em que o canal deposita) e, se quiser, a **Tolerância por pedido**. Mudar esses parâmetros exige editar os canais e o Financeiro.

Sem "Onde o dinheiro cai", ou sem o Financeiro liberado, a tela mostra só a aba **Previsão** e o aviso "Diga onde o dinheiro deste canal cai para conferir os repasses".

## Como usar
- **Previsão:** os títulos contra o canal ainda em aberto, pela data em que o canal deve repassar.
- **Repasses:** a visão padrão é **por semana** (segunda a domingo, pela data do repasse): uma linha por semana e conta, com esperado, repassado, diferença, quantos repasses estão sem diferença e o texto "62% já confirmado pelo repasse" (a parte dos títulos previstos para a semana que já apareceu num repasse). Abra a semana para ver os repasses dela, ou troque para **Por repasse**.
- **Diferença** é repassado menos esperado, sempre com sinal e valor.
- No **detalhe do repasse**: esperado × repassado × diferença, as liberações por pedido com o motivo da diferença, as movimentações sem pedido, o bloco **Despesas** (tipo de tarifa → conta de "Onde lançar cada tarifa" → valor; quem não vê o Financeiro não vê este bloco) e a linha do extrato da conta "Onde o dinheiro cai" com o valor do saque, ou "Nenhuma linha do extrato encontrada".

### Como o repasse entra
- **Pelo sistema:** todo dia, para as contas conectadas, o sistema lê o repasse do dia anterior com o acesso da conta. **Ler os repasses agora** pede a leitura dos últimos 7 dias.
- **Por arquivo:** **Enviar o arquivo do canal** com o relatório de liberações baixado no painel do canal (até 5 MB, no computador; no celular aparece "Disponível no computador"). O repasse leva o selo **arquivo enviado por {pessoa}**, que não sai nem troca.
- Arquivo de outra conta, ilegível ou de outro relatório é recusado e **nada é gravado**. O mesmo arquivo de novo mostra "Este repasse já foi importado". O relatório corrigido pelo canal substitui o repasse ainda não confirmado.

### Situações
- **Repasse ainda não conferido:** tem pedido que ainda não virou título.
- **Sem diferença:** todos os pedidos batem (ou estão dentro da tolerância).
- **Com diferença:** algum pedido passa da tolerância ou há movimentação sem pedido no sistema.
- **Confirmado:** a baixa foi feita (próxima etapa).

### Estorno no repasse
Estorno ou contestação no repasse abre a pendência **Estorno no repasse** no pedido. A venda não é estornada sozinha e o título não muda.

## Perguntas frequentes
**O arquivo enviado fica guardado?** O arquivo tem dado do comprador. Ele é apagado no prazo de guarda do dado do comprador, contado da importação, confirmado ou não; as liberações ficam. Baixar o arquivo exige a permissão de ver o dado do comprador, e cada leitura fica registrada.

**Importar o repasse baixa o título?** Não. Importar e conferir é só leitura. Depois de uma importação sem diferença, o próximo passo é confirmar os repasses sem diferença (baixa dos títulos e lançamento das tarifas), que chega na próxima etapa.

**Apareceu "Este repasse já foi importado".** O mesmo arquivo já entrou antes. Abra o repasse pelo link da mensagem.

**Por que só vejo a aba Previsão?** Falta definir "Onde o dinheiro cai" na conta do canal, ou o Financeiro não está liberado.
