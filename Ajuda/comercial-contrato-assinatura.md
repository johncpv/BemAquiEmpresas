---
titulo: Contrato — assinatura
rota: /app/contratos/$id
aba: assinatura
padrao: false
modulo: subscriptions
---

## Para que serve
Ver o plano mensal do contrato: a mensalidade, as condições combinadas no orçamento e a situação da assinatura.

## Como usar
- Cada plano aparece com a situação: **Agendada** (espera a data ou o evento de início), **Ativa**, **Suspensa**, **Cancelada** ou **Encerrada**.
- A linha de início diz quando a cobrança começa, como "Começa na aprovação" ou "Começa quando o projeto for aceito". Ativa, mostra a data em que começou.
- As condições (vencimento, fidelidade, carência, 1º mês, reajuste, multa e aviso prévio) ficam congeladas como no orçamento aprovado. Mudança só por aditivo.
- Contrato só de assinatura mostra **Sem projeto**. Ele conclui quando todas as assinaturas forem encerradas ou canceladas. Contrato com projeto e assinatura conclui só quando os dois acabam.
- Os valores aparecem só para quem tem acesso às **Assinaturas**.
- Cada assinatura mostra os **itens**: quantidade × preço por unidade = total do item. A mensalidade é a soma dos itens. Exemplo: 2 usuários administrativos a R$ 49,90 (R$ 99,80) + 5 operacionais a R$ 19,90 (R$ 99,50) = R$ 199,30 por mês.

## Quantidade por mês (assinatura de aplicativo)
A assinatura que vem de um aplicativo parceiro é **por uso**: o aplicativo informa, a cada mês calendário (do dia 1 ao último dia), quantos de cada item o cliente usou.

```
jan/2027  aplicativo informa 3 adm + 5 operacionais  ->  R$ 249,20 (+25%)   Informado
fev/2027  nada informado                             ->  vale a última (R$ 249,20)
mar/2027  aplicativo informa 9 adm + 5 operacionais  ->  R$ 548,60 (+120%)  Aguardando confirmação
```

- **Cobrança pelo ERP (ligar ou desligar):** a assinatura de aplicativo nasce com a cobrança **desligada**: quem cobra é o aplicativo. Só liga se o aplicativo pedir no envio do contrato ou se o financeiro clicar em **Ligar cobrança** no cartão (precisa editar assinaturas). Ao ligar, nada retroativo: o primeiro título é o do mês com vencimento a pelo menos 3 dias. Ligue só se o aplicativo não emitir o mesmo título, para o cliente não pagar em dobro.
- **Um título por mês** (com a cobrança pelo ERP ligada), com uma linha por item. Reenvio antes do título substitui a quantidade; depois do título, a diferença vai no mês seguinte.
- **Mês sem envio** cobra a última quantidade que valeu.
- **Variação acima do limite** (padrão 30%, em Configurações → Parâmetros → Assinatura por uso), comparada com o último mês já cobrado ou confirmado (sem nenhum, com a quantidade contratada): o título espera. A pauta mostra "Confirmar quantidade" para quem aprova assinaturas. Confirmada, o título sai na próxima geração. Os meses seguintes também esperam essa confirmação.
- **Informar quantidade:** quem edita assinaturas pode informar à mão o mês que o aplicativo não mandou. O formulário vem com o próximo mês aberto e a última quantidade. A quantidade informada à mão ou confirmada não é trocada pelo aplicativo.
- O aplicativo informa até o mês seguinte ao atual.
- Mês com valor zero vira cortesia (sem título).

## Perguntas frequentes
**A assinatura começou no evento errado?** O início vale uma vez só: o primeiro evento certo do projeto marca a data. Evento repetido não muda o início.

**Cancelei o contrato. E a assinatura?** É cancelada junto.

**O aplicativo mandou quantidade errada e o título já saiu?** Não dá para mudar o título do mês. Peça ao aplicativo a quantidade certa no mês seguinte, ou cancele o título em Contas a receber e gere de novo.

**Por que "Confirmar quantidade" pede a verificação em duas etapas?** Porque muda o valor cobrado do cliente.

**O que é carência?** Meses no começo em que a mensalidade não é cobrada.

**O que é 1º mês proporcional?** O primeiro vencimento cobra só os dias desde o início, em vez da mensalidade inteira.

**Como funciona a multa de rescisão?** Percentual das mensalidades que faltam para completar a fidelidade, cobrado se o cliente cancelar antes.
