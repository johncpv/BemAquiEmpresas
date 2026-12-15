---
titulo: Canais de venda — Repasses
rota: /app/canais/repasses
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra, sem montar planilha, o que o canal repassou em cada semana contra o que você esperava, pedido a pedido.

Importar e conferir é só leitura: **nada é baixado nem lançado até alguém confirmar**. Antes da confirmação o título contra o canal continua em aberto, o DRE e o saldo da conta não mudam. Quando o repasse de um pedido é importado, o pedido passa a **Realizado** no Resultado do canal, com as tarifas finais.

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
- **Pelo sistema:** todo dia, para as contas conectadas, o sistema lê o repasse do dia anterior com o acesso da conta. **Ler os repasses agora** pede a leitura dos últimos 7 dias. Quando o canal gera o relatório sob pedido, a leitura volta sozinha depois de alguns minutos; enquanto isso, a tela mostra **O relatório ainda está sendo gerado pelo canal**. Se o canal não terminar a tempo, aparece um aviso na Saúde da integração e você pode enviar o relatório.
- **Por arquivo:** **Enviar o relatório do canal** com o relatório de liberações baixado no painel do canal (até 5 MB, no computador; no celular aparece "Disponível no computador"). O repasse leva o selo **arquivo enviado por {pessoa}**, que não sai nem troca. Enviar o arquivo pede, além de editar os canais, a permissão de aprovar repasses, porque o arquivo já traz as tarifas finais dos pedidos.
- Arquivo de outra conta, ilegível ou de outro relatório é recusado e **nada é gravado**. Quando o relatório não diz de qual conta é, o sistema confere pelos pedidos: o arquivo precisa ter pelo menos 3 pedidos desta conta, a maior parte dos pedidos dele precisa ser daqui, e as movimentações sem pedido (ajustes e tarifas avulsas) não podem passar de 20% do valor do relatório. Se não, aparece "Este relatório não parece ser desta conta". O mesmo arquivo de novo mostra "Este repasse já foi importado". O relatório corrigido pelo canal substitui o repasse ainda não confirmado. Nenhuma linha some sem aviso. Duas linhas iguais (por exemplo, dois estornos do mesmo valor no mesmo dia) contam as duas quando o relatório traz a linha de total, que confere a soma. Sem a linha de total, o relatório é recusado com "O relatório repete a mesma movimentação". Se uma movimentação já importada em outro repasse voltar com outro valor, o relatório é recusado e nada muda.

### Como baixar o relatório de repasses no canal
Vale para o canal que ainda não deixa o sistema ler o relatório com o acesso da conta (no Mercado Livre, o relatório é o de **liberações** do Mercado Pago).

1. No painel do canal, abra os relatórios e escolha o relatório de **liberações** (o dinheiro que ficou disponível).
2. Escolha o período (um dia ou uma semana) e gere o relatório em **CSV**, sem mudar as colunas.
3. Baixe o arquivo e, aqui, use **Enviar o relatório do canal**, na conta certa.

Se aparecer **Relatório não reconhecido**, o arquivo não é o relatório de liberações ou foi aberto e salvo de novo numa planilha (o que troca o separador e os números). Baixe de novo no canal, pelo link da mensagem, e envie o arquivo como veio.

Os tipos aparecem assim: a venda é a **Liberação do pedido**, com a **Comissão** descontada; **Antecipação**, **Frete do vendedor**, **Impostos retidos** e **Outras tarifas** vêm como tarifas à parte do mesmo pedido; **Estorno**, **Contestação**, **Saque** e **Ajuste**. Movimentação sem número de pedido (por exemplo, uma venda fora do canal) entra como ajuste sem pedido, para você classificar na confirmação.

### Situações
- **Repasse ainda não conferido:** tem pedido que ainda não virou título.
- **Sem diferença:** todos os pedidos batem (ou estão dentro da tolerância).
- **Com diferença:** algum pedido passa da tolerância ou há movimentação sem pedido no sistema.
- **Confirmado:** a baixa foi feita e as tarifas foram lançadas.

### Confirmar o repasse
Quem aprova nos canais confirma, no computador, com a verificação em duas etapas. A confirmação relê tudo na hora (títulos, contas das tarifas e a linha do extrato) e mostra antes o efeito.

No exemplo acima, sem diferença, a confirmação faz assim:

```
linha do extrato  09/12  R$ 240,00  (conta "Onde o dinheiro cai")
  └─ título do pedido 2000001  baixado R$ 240,00  (data do repasse)
despesas          Comissão R$ 40,00 · Frete R$ 20,00  (contas de "Onde lançar cada tarifa")
receita           R$ 300,00  (já estava, pela venda; não muda)
```

O saldo da conta sobe só o que caiu (R$ 240,00); as tarifas entram no DRE como despesa, uma vez.

- **Confirmar N repasses sem diferença:** marque os repasses **Sem diferença** na visão **Por repasse** e confirme todos de uma vez, com uma verificação só. Cada repasse é confirmado separado: o que falhar mostra o motivo e não impede os outros. Nada vem marcado ao abrir.
- **Com diferença:** abra o repasse e escolha, pedido a pedido, **Aceitar como tarifa** (vira despesa de "Outras tarifas"), **Lançar ajuste** (despesa de "Ajustes") ou **Deixar em aberto** (o título fica com o saldo). Movimentação sem pedido: **Lançar como ajuste** ou **Deixar fora deste repasse**. Com diferença, a justificativa é obrigatória. Diferença dentro da tolerância fica em aberto.
- **O que bloqueia:** falta a linha do extrato com o valor do repasse, tipo de tarifa sem conta ("Escolha a conta para lançar {tipo}"), pedido ainda sem título, título baixado à mão por outro valor ou em outra conta, ou entrada sem pedido. Cada bloqueio vem com a ação que resolve.
- **Quem confirma:** quem enviou o arquivo do repasse nunca confirma. Repasse lido pelo sistema segue o parâmetro de autoconfirmação da conciliação.
- **Desfazer a confirmação:** com o motivo; estorna as baixas e as despesas (nada é apagado) e o repasse volta a conferido.

### Estorno no repasse
Estorno ou contestação no repasse abre a pendência **Estorno no repasse** no pedido. A venda não é estornada sozinha e o título não muda.

## Perguntas frequentes
**O arquivo enviado fica guardado?** O arquivo tem dado do comprador. Ele é apagado no prazo de guarda do dado do comprador, contado da importação, confirmado ou não; as liberações ficam. Baixar o arquivo exige a permissão de ver o dado do comprador, e cada leitura fica registrada.

**Importar o repasse baixa o título?** Não. Importar e conferir é só leitura. A baixa e as tarifas entram só quando alguém **confirma** o repasse.

**Apareceu "Este repasse já foi importado".** O mesmo arquivo já entrou antes. Abra o repasse pelo link da mensagem.

**Por que só vejo a aba Previsão?** Falta definir "Onde o dinheiro cai" na conta do canal, ou o Financeiro não está liberado.
