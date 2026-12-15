---
titulo: Preços a revisar
rota: /app/precificacao/revisar
aba: revisar
padrao: true
modulo: pricing
---

## Para que serve
Avisar quando o custo de um item mudou a ponto de o preço da tabela pedir atenção, e deixar você decidir em lote. O sistema recalcula sozinho o custo de referência, o preço sugerido e o mínimo; **a tabela de preço nunca muda sozinha**.

## Quando um item entra na lista
- O custo mudou por uma **entrada de nota** ou outro movimento que mexe no custo médio, pelo **custo-hora de um cargo**, por uma **ficha de custo salva** ou por uma **estrutura padrão liberada** na Engenharia. As fichas que usam o item como componente também são recalculadas.
- O recálculo roda alguns minutos depois (os custos que mudam juntos, como os itens de uma nota, vão no mesmo cálculo).
- O item entra quando o preço da **tabela padrão** está **abaixo do mínimo**, **abaixo do sugerido** (a margem ficou abaixo da meta) ou quando o **sugerido mudou** mais que o "Aviso de custo" da política (padrão 5%).
- Quem pode alterar preço recebe um aviso no sino, uma vez por dia.

## Como usar
- A lista mostra o item, o motivo, o **preço atual** (lido agora na tabela padrão), o **sugerido** (com quanto mudou), o **mínimo** e a **margem hoje → com o sugerido**. Os mais graves vêm primeiro; filtre pelo motivo.
- Marque os itens e clique em **Aplicar sugerido**: a confirmação mostra quantos preços, a soma antes e depois e a menor margem antes e depois. Confirme com **Aplicar**. Tudo vai numa versão nova da tabela, com histórico por produto.
- **Manter preço** fecha o item sem mexer na tabela. Ele só volta se o custo mudar de novo além do limite ou se o preço ficar abaixo do mínimo.
- Item **sem preço de tabela** (sem produto no Catálogo) só aceita **Manter preço**.
- Depois de aplicar, o próximo passo leva às tabelas de preço.

## Perguntas frequentes
**Apareceu "preços mudaram depois que a lista foi aberta".** O custo, a tabela ou outra pessoa mudou algum item enquanto você olhava. Nada foi gravado: recarregue, confira e aplique de novo.

**Por que o orçamento já enviado não mudou?** Orçamento enviado, contrato, pedido confirmado, venda e assinatura nunca mudam por causa do custo. Só a tabela muda, e só quando você aplica.

**Quem vê e quem decide?** Ver a lista exige Precificação → Ver. O custo de referência e as margens só aparecem para quem também tem "Ver custo e margem" no Catálogo ou nos Orçamentos; sem isso, essas colunas ficam vazias. Aplicar e manter exigem Catálogo → Alterar preço (sem ela, os botões não aparecem).

**Uma revisão de "sugerido mudou" não some sozinha?** Não some no recálculo seguinte só porque o custo parou de mudar. Ela fecha quando o preço da tabela chega perto do sugerido (dentro do "Aviso de custo") ou quando o sugerido volta para perto do que era quando ela abriu; senão, decida com Aplicar ou Manter.

**Quero revisar outra tabela (canal, cliente).** Por enquanto a lista compara com a tabela padrão. As tabelas derivadas de outra acompanham sozinhas; a tabela "pelo custo" tem o botão "Gerar pelo custo" no Catálogo.
