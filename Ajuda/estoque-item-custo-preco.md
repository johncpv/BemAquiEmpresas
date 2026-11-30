---
titulo: Custo e preço do item
rota: /app/estoque/itens/$id
aba: custo-preco
padrao: false
modulo: pricing
---

## Para que serve
Montar uma vez a ficha de custo do item (material, horas por cargo, instalação, frete, impostos e outros) e ver o custo de referência, o preço sugerido, o preço mínimo e a margem que saem da política de preço. Os custos acompanham as fontes: mudou o custo médio ou o custo-hora do cargo, a ficha mostra o valor novo sem redigitar.

A aba só aparece depois que a política de preço foi configurada (Precificação → Política de preço) e para quem pode ver a Precificação.

## Como usar
- Na primeira vez, a ficha vem **sugerida pelo tipo do item**: revenda e itens de estoque com "O próprio item"; serviço com uma hora de mão de obra; produto acabado com uma linha de material e uma de mão de obra. Nada é gravado até você clicar em **Salvar ficha**.
- No produto acabado com **estrutura padrão liberada** na Engenharia, marque **Usar a estrutura padrão (rev. N)**: o material da ficha passa a ser lido da estrutura, sem copiar, e cada linha aparece como "Da estrutura padrão, rev. N", só leitura. As linhas de material digitadas antes continuam na ficha; remova as que a estrutura já cobre. A caixa vem desmarcada até você marcar e salvar a ficha: o orçamento só usa a estrutura pela ficha salva com ela.
- Em cada natureza, clique em **Adicionar linha** e preencha. No material, escolha o item e a quantidade; na mão de obra, o cargo (e o centro, se quiser) e as horas; nas demais, a descrição e o valor.
- A coluna **Custo atual** mostra o custo vivo e de onde ele vem: custo médio, última compra, custo-hora do cargo ou a ficha do componente.
- Para travar um custo, digite em **Custo fixado**. Ele deixa de acompanhar a fonte e aparece como "Fixado em dd/mm/aaaa". Apague o valor para voltar ao custo vivo.
- Em **Despesas e margem do item**, deixe em branco para herdar da categoria do item ou da política. Preencha só o que for diferente para este item. O **Mínimo fixo** vence a margem mínima.
- Clique em **Salvar ficha**. A versão sobe a cada gravação e o **Histórico da ficha** mostra quem mudou o quê.

## Perguntas frequentes
**Por que o custo de referência está em branco?** Alguma linha está sem custo: item sem custo médio, sem compra, cargo sem custo-hora ou base manual sem valor. A linha mostra "Sem custo". Fixe o custo dela ou corrija a fonte. Com linha sem custo, o sistema não sugere preço, para não sugerir um preço baixo demais.

**Posso usar um item que tem ficha própria como componente?** Sim. Ele entra pelo custo de referência da ficha dele, até 5 níveis. Uma ficha que leva de volta ao próprio item é recusada.

**Mudar a ficha muda o preço da tabela ou de um orçamento já feito?** Não. O preço de tabela nunca muda sozinho, e documentos já feitos guardam os valores deles.

**De onde vem o custo-hora?** Do cadastro do cargo no RH, calculado pelo salário e pelos encargos. Nunca é o custo de um funcionário.
