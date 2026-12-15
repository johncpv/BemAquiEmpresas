---
titulo: Receita recorrente — MRR, churn, atraso, renovações e reajustes
rota: /app/assinaturas
aba:
padrao: true
modulo: subscriptions
---

## Para que serve
Ver em uma tela quanto entra todo mês com as assinaturas, quem entrou, quem saiu e o que pede atenção nos próximos 60 dias. Os números são **por competência**: cada assinatura conta com a mensalidade do mês a que ela se refere, a mesma que a cobrança gera.

## O que cada número quer dizer
- **MRR** (receita recorrente mensal): a soma das mensalidades do mês das assinaturas com receita nele. Fica fora a **suspensa**, a que ainda está na **carência** e a que **ainda não começou** (elas aparecem à parte, em "Suspensas e a começar"). A cancelada no aviso prévio conta até a última mensalidade cobrada.
- **ARR**: o MRR × 12. É uma projeção, não o que entrou no caixa.
- **Assinaturas com receita** e **ticket médio** (MRR ÷ assinaturas).
- **Novas no mês**: as que tiveram a primeira mensalidade neste mês (a carência adia a entrada). As que voltaram de uma suspensão aparecem como **reativadas**.
- **Canceladas no mês (churn)**: as que tiveram a última mensalidade no mês anterior. O **churn** é por valor: o MRR perdido ÷ o MRR do início do mês.
- **Expansão e contração**: a diferença das mensalidades por reajuste anual e troca de plano.
- **Em atraso**: assinaturas com mensalidade vencida e não paga, com o saldo, e a **inadimplência** (saldo vencido ÷ MRR). Os títulos são do Financeiro: sem acesso a ele, o cartão mostra só um traço.

A composição sempre fecha: MRR do mês = MRR do mês anterior + novo + reativado + expansão − contração − churn − suspensas.

## Como usar
1. Escolha a **competência** (padrão: o mês atual) e, se quiser, o **plano**. Para ver um cliente, clique no nome dele na tabela; o filtro aparece em cima e sai no **X**.
2. Os cartões, os gráficos e a tabela usam os mesmos filtros. O total da tabela é igual ao MRR do cartão.
3. O gráfico **MRR dos últimos 12 meses** é reconstruído do histórico (reajustes, trocas, suspensões e cancelamentos), não do que está valendo hoje. Use **Ver como tabela** para os valores; no celular a tabela já vem aberta.
4. Em **Próximas renovações e reajustes**, cada linha leva direto à ação: **Confirmar reajuste** abre a assinatura no contrato com a proposta; **Abrir assinatura** leva ao cartão da assinatura para renovar, trocar o plano ou cobrar o atraso.
5. **Exportar CSV** baixa as linhas do filtro (cliente, plano, mensalidade, MRR, início, fidelidade, situação e próxima competência), sem CPF, CNPJ nem e-mail. A exportação fica registrada na auditoria.

## Sem nenhuma assinatura
Enquanto nenhum plano mensal for vendido, **Assinaturas** não aparece no menu e esta tela mostra **Criar o primeiro plano**: crie um item de serviço, marque **Plano de assinatura** e venda no orçamento.

## Quem pode ver
Só quem tem **Ver** em Assinaturas. O atraso e a inadimplência também pedem **Ver** no Financeiro.

## Perguntas frequentes
**Por que o MRR é diferente do que entrou no caixa?** O MRR é por competência: conta a mensalidade do mês, paga ou não. O que entrou fica no Financeiro (fluxo de caixa e DRE); o que venceu e não foi pago aparece em "Em atraso".

**Cancelei uma assinatura hoje e o MRR não caiu.** Ela continua com receita até a última mensalidade do aviso prévio. No mês seguinte sai como churn.

**Por que o gráfico de um mês passado mudou?** O gráfico é reconstruído do histórico. Desfazer um cancelamento, por exemplo, devolve a assinatura aos meses em que ela seguiu ativa.

**Onde aparece o cartão no painel do proprietário?** Depois da primeira fotografia diária (06:30), para quem pode ver Assinaturas.
