---
titulo: Fluxo de caixa
rota: /app/financeiro/fluxo-de-caixa
aba:
padrao: true
modulo: finance
---

## Para que serve
Ver quanto entra, quanto sai e qual será o saldo dia a dia, para antecipar falta de caixa antes que ela aconteça. Além da data combinada, o sistema mostra o caixa considerando que cada cliente costuma pagar com o atraso de sempre.

## Como usar
- O **saldo atual** é o saldo inicial das contas mais tudo o que já entrou e saiu até hoje.
- Até ontem, a tabela mostra o **realizado** (baixas, pagamentos e lançamentos). De hoje em diante, o **projetado**: títulos em aberto pelo saldo, no vencimento, e as despesas recorrentes que ainda não viraram título.
- Os **vencidos em aberto** entram no dia de hoje, numa linha destacada.
- Escolha o **cenário** acima do gráfico: **Os dois** (padrão), **Base** ou **Ajustado**.
  - **Base:** cada título entra no vencimento combinado.
  - **Ajustado:** cada recebimento entra com o **atraso médio** do cliente nos últimos 12 meses, em dias corridos (sem pular fim de semana nem feriado). Cliente que ainda não tem pagamento registrado usa a **média da empresa**. Recebimento vencido e ainda em aberto entra no dia mais tarde entre hoje e o vencimento mais o atraso. Pagamentos, recorrentes e o realizado ficam iguais aos da base.
- No gráfico, o realizado é a linha contínua, a base é a tracejada fina e o ajustado é a tracejada grossa com pontos. Cada linha tem o nome no fim, e há as marcas **Hoje** e **Saldo zero**. O texto acima do gráfico diz o menor saldo de cada cenário. Clique em **Ver como tabela** para ver os mesmos valores numa tabela.
- O quadro de destaques mostra o **menor saldo previsto** no ajustado e na base, com a data, e a **diferença causada por atrasos** (menor saldo da base menos o menor saldo do ajustado).
- **Risco de não receber no período:** quando a inadimplência do cliente passa do limite (20,00% no começo, em Configurações → Parâmetros), o ajustado conta só a parte que provavelmente entra. O quadro mostra o total e os clientes, com os links para a **Inadimplência** e para os títulos do cliente.
- **Deslocado para depois de:** recebimentos que vencem no período, mas que, com o atraso de sempre, entram depois do fim do horizonte.
- Troque a **visão** (diária, semanal ou mensal), o **horizonte** (30, 60 ou 90 dias) e a **conta** nos filtros do topo.
- **Centro de custo:** quando a empresa usa centros de custo, escolha um ou mais centros, ou **Sem centro de custo**, no filtro do topo. O filtro vale para o realizado e o projetado, e para o que compõe cada dia. Cada centro leva os filhos. Empresa sem centro de custo não vê o filtro.
  - O realizado de cada centro vem do documento de origem: o título recebido, o título pago ou o lançamento bancário. Transferência entre contas não é de nenhum centro e não entra.
  - O saldo das contas não é de nenhum centro: com o filtro, a série parte de zero no início do período e o destaque vira **Acumulado do centro até hoje**. Como não há saldo de conta, os destaques mostram o **menor acumulado** e o **primeiro dia com acumulado negativo**, não o menor saldo. O aviso "Mudou desde a sua última consulta" do DRE é da empresa inteira, mesmo com o filtro.
  - Com o filtro, só o cenário base: o ajustado é sempre da empresa inteira.
- Na visão diária, clique no dia para ver o que compõe o valor, com o link de cada título. No ajustado, cada recebimento mostra o vencimento original, a data ajustada e o motivo, e os que saíram do dia aparecem à parte. O total do painel é o mesmo da tabela.
- No celular, a tabela mostra o período e os saldos; toque em **Entradas e saídas** para ver o resto da linha.

## Imprimir e exportar
- Clique em **Exportar**, ao lado dos filtros, e escolha **Excel (.xlsx)** ou **PDF**. Valem a visão, o horizonte, a conta, o centro de custo e o cenário da tela. Com o filtro de centro de custo, o arquivo leva o filtro com o nome dos centros e a nota de que o saldo parte de zero.
- Cada período é uma linha com início, fim, tipo (Realizado, Hoje ou Projetado), entradas, saídas, vencidos a receber e a pagar e o saldo do cenário escolhido; com **Os dois**, saem lado a lado "Saldo base", "Entradas ajustadas" e "Saldo ajustado".
- A aba **Destaques** traz o saldo atual, o menor saldo e o primeiro dia negativo de cada cenário, a diferença causada por atrasos, o risco de não receber (com os clientes acima do limite) e o deslocado para depois do período. A aba **A receber sem data** lista as parcelas que esperam um marco.
- O PDF sai em paisagem, com os destaques no topo e a tabela de períodos. O gráfico não vai para o arquivo; a tabela é a mesma da tela.
- A folha prevista sai como na tela: só o total de cada folha para quem não aprova nem paga no Financeiro.
- O limite é de 10.000 linhas no Excel e 2.000 no PDF. Acima disso, o sistema avisa e pede para refinar os filtros (período, situação ou busca).
- Toda exportação fica registrada na auditoria (quem, quando, formato, quantas linhas e os filtros). Com a lista vazia, **Exportar** fica desabilitado.

## Perguntas frequentes
**Por que o caixa aparece negativo?** A soma do que vence é maior que o saldo. O alerta vermelho mostra o primeiro dia negativo; no ajustado, o alerta diz "Considerando os atrasos de sempre". Clique no botão do alerta para ver o que entra e sai nesse dia.

**Como é calculada a inadimplência do cliente?** O que ele deve vencido há mais de 30 dias, dividido pelo que ele faturou nos últimos 12 meses, até 100%. Os títulos da implantação contam na dívida, mas não no faturado. Quem não faturou nada e tem dívida vencida fica com 100%.

**Como é calculado o atraso médio?** Pelos títulos quitados nos últimos 12 meses: dias entre o vencimento e a baixa, pesando pelo valor. Pagar antes do vencimento conta como zero. Os títulos da implantação não entram no cálculo, mas são deslocados como os outros. No deslocamento, o atraso é arredondado para dias inteiros.

**Por que o ajustado está igual à base?** Ainda não há histórico de pagamento na empresa. A tela avisa: "Ainda não há histórico de pagamento: o ajustado é igual à base."

**Onde entra o dinheiro aplicado (CDB, poupança, fundo)?** Fora do saldo do fluxo: o fluxo mostra o caixa disponível. As contas do tipo Aplicação financeira aparecem à parte, em **Aplicações financeiras**, ao lado do saldo atual. Aplicar é uma saída do caixa disponível e resgatar é uma entrada, sem passar pela DRE. Filtrando pela conta de aplicação, você vê o fluxo dela.

**Por que, filtrando por conta, não aparece o previsto nem o ajustado?** Os títulos ainda não têm conta definida. A projeção, na base e no ajustado, é só no consolidado.

**O que é "Estimado"?** Um título com data estimada, como o pagamento do instalador antes da OS terminar.

**Onde estão a folha e as compras?** A folha entra pelos títulos do fechamento e pela folha prevista; as compras, pelos títulos previstos dos pedidos aprovados.

**O que é "A receber sem data"?** Parcelas que dependem de um marco, como a entrega. Elas entram no fluxo quando o marco acontecer, na base e no ajustado.

**O que é "Estimativa do 13º"?** Desde janeiro, as duas parcelas do 13º de cada funcionário ativo aparecem no fluxo de caixa como estimativa, nos meses das datas limite (novembro e dezembro): o salário atual × os avos projetados do ano, metade em cada parcela. Quando a folha da parcela fecha, a estimativa sai e entra a folha real. O RH desliga em Configurações → Parâmetros → RH ("13º no fluxo de caixa").

**O que é "Folha prevista"?** Os próximos meses da folha (3, por padrão), com o 13º e as férias, como títulos "Estimado". Quando a folha real do mês fecha, a previsão daquele mês sai e entra a folha real, sem contar duas vezes. Quem não aprova nem paga no Financeiro vê só o total de cada folha, sem o salário de cada pessoa.
