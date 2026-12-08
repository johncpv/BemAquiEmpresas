---
titulo: Orçamento — plano de assinatura
rota: /app/orcamentos/$id
aba: assinatura
padrao: false
modulo: subscriptions
---

## Para que serve
Vender um plano mensal (manutenção, suporte, conservação) no orçamento. Ao aprovar, o contrato já nasce com a assinatura pronta, e a mensalidade começa na data certa sem abrir projeto.

## Como usar
- Primeiro, marque o serviço como plano: em **Estoque → Itens**, abra o item de **Serviço** e marque **Cobrança recorrente (assinatura)**.
- Na aba **Itens** do orçamento, busque o plano e adicione. A linha ganha a marca **Assinatura**, com quantidade 1, e o preço vira a **mensalidade por unidade**. Se o plano tem produto no Catálogo, o preço vem da tabela padrão; senão, digite.
- **Quantidade:** para plano cobrado por unidade (usuário, equipamento, licença), informe a quantidade. A mensalidade é quantidade × preço por unidade. Exemplo: 3 licenças × R$ 49,90 = R$ 149,70 por mês. A proposta mostra a conta.
- Abaixo da linha aparece **Condições da assinatura**, já preenchido com o mais comum: vencimento dia 10, início na aprovação, 12 meses de fidelidade, sem carência, 1º mês cheio, reajuste pelo IPCA, multa de rescisão de 30% e aviso prévio de 30 dias. Ajuste e use **Salvar condições**.
- **Início da cobrança**: na aprovação, numa data ou num evento do projeto (entrega, aceite ou conclusão de uma etapa). O evento só aparece quando o orçamento tem itens além do plano, porque só então nasce projeto.
- O rodapé mostra **À vista/marcos** e **Mensalidade** em linhas separadas. Os marcos de pagamento fecham 100% só do valor à vista; a mensalidade não entra na soma.
- Vários planos no mesmo orçamento viram várias assinaturas, cada uma cobrada por título próprio.

## Perguntas frequentes
**O que é carência?** Meses no começo em que a mensalidade não é cobrada. Conta dentro da fidelidade.

**1º mês cheio ou proporcional?** Cheio cobra a mensalidade inteira no primeiro vencimento. Proporcional cobra só os dias desde o início.

**Como funciona a multa de rescisão?** É o percentual das mensalidades que faltam para completar a fidelidade, cobrado se o cliente cancelar antes. O valor sugerido (30%) é a confirmar com o jurídico.

**Muda a quantidade depois de aprovado?** No contrato, por troca de plano. Só a assinatura de aplicativo parceiro recebe quantidade por mês.

**Por que o dia de vencimento vai só até 28?** Para o dia existir em todo mês, fevereiro inclusive.

**Orçamento só com plano precisa de marco de pagamento?** Não. Ele não tem valor à vista: a aprovação gera o contrato e a assinatura, sem projeto e sem marcos.
