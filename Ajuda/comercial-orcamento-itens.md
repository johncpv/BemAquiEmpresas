---
titulo: Orçamento — itens
rota: /app/orcamentos/$id
aba: itens
padrao: false
modulo: quotes
---

## Para que serve
Listar o que o cliente vai comprar, com a quantidade e o preço, e montar o custo de cada item.

## Como usar
- Em **Adicionar item**, busque o **item cadastrado** pelo código, pelo nome ou pelo código de barras. Cada resultado mostra o tipo, a unidade e, para quem vê custo, o custo médio.
- Escolhido o item, a descrição vem preenchida (dá para ajustar) e a linha fica ligada ao item, com a unidade dele. O tipo vem do cadastro: serviço entra como **Serviço**, produto acabado como **Equipamento** e o resto como **Produto**.
- O item ainda não está cadastrado? Use **Digitar à mão**: escolha o tipo, escreva a descrição e a quantidade. A linha fica sem ligação com o estoque.
- Abra a **Composição de custo** do item e preencha as seções: material (item do estoque e custo unitário), mão de obra (centro, cargo e horas), instalação, frete, impostos estimados e outros.
- O **custo unitário** do item é a soma da composição para uma unidade. O preço sugerido sai do % (markup ou margem) do item ou do padrão da empresa.
- Com a **política de preço** configurada (Precificação), escolhido o item, o orçamento já traz a **ficha de custo** dele: a composição, o % e as despesas (impostos, comissão e despesas variáveis). A composição mostra a origem, **Ficha do item, versão N** ou **Custo do próprio item** (revenda sem ficha). É uma cópia: mudar aqui não muda a ficha.
- O preço vem da **tabela de preços** do produto quando ela tem preço (marca **Da tabela**, ou **Da tabela** seguido do nome quando não é a padrão). Vale, nesta ordem: uma promoção vigente, a tabela do cliente do orçamento, a tabela de **Venda direta** e a padrão. Senão, é o **Sugerido** pelo custo, pelo % e pelas despesas. Quem vê custo tem o sugerido ao lado do preço da tabela, com **Usar sugerido**.
- Digite outro preço para fixar à mão. A marca **Digitado à mão** aparece, com **Voltar ao sugerido**. Salvar o item sem mudar o preço mantém a marca.
- **Atualizar custos** traz o custo-hora atual dos cargos e, com a Precificação, o custo atual do material copiado da ficha, com o antes e o depois. Preço digitado à mão ou da tabela não muda; custo fixado na ficha também não.
- Com o módulo **Configurador** liberado e um configurador pronto, o botão **Configurar** aparece em cada item de equipamento ou produto. O painel tem 3 passos: **1. Perguntas** (só as do Comercial, já com o valor mais provável; as da Engenharia ficam recolhidas em "Dados que a Engenharia confirma"), **2. Resultado** (produto recomendado, especificação, preço sugerido e, para quem vê custo, a lista de materiais) e **3. Aplicar ao item** (antes e depois). Calcular não grava nada: só **Aplicar ao item** muda o orçamento.
- Aplicado, o item mostra o chip **Sugestão a validar**, **Validado por {nome}** ou **Depende da Engenharia**, o número do memorial (CFG-AAAA-NNNN), a especificação e a marca **Estimado** nos dados que a Engenharia ainda não confirmou. **Ver memorial** abre o memorial completo (para quem tem acesso a ele). **Reconfigurar** refaz as respostas e cria uma revisão do mesmo memorial. **Pedir validação** avisa no sino quem valida e põe o memorial na Minha pauta dele; quando for validado, você recebe o aviso de volta (com o convite para **Atualizar o item** ou **Enviar o orçamento**). **Desvincular** (com confirmação) solta o item do memorial e o deixa como item comum; se o memorial aplicado ainda não foi validado, as linhas de material que vieram dele saem da composição.
- No item configurado, o produto só muda por **Reconfigurar** (salvar o item com outro produto mostra "Troque o produto pelo Configurar").
- Só a composição de **Material** vem do memorial; mão de obra, instalação, frete, impostos e outros continuam como você deixou. Na composição, as linhas **Do memorial** aparecem à parte e não são editadas: mudam só por **Reconfigurar** ou **Atualizar o item**. O preço digitado à mão não é trocado: o sugerido aparece ao lado, com **Usar sugerido**.
- Se a Engenharia mudar o memorial depois de aplicado, o item mostra **O memorial mudou depois de aplicado**, com **Atualizar o item** (antes e depois, e você confirma). No orçamento enviado, a faixa oferece **Criar revisão do orçamento**.
- Na cópia do orçamento, o memorial do item é copiado como um novo (número novo, em sugestão) e o item mostra **O memorial mudou depois de aplicado**: confira com **Atualizar o item**. Se o memorial não puder ser copiado (configurador sem revisão liberada), o item vem com o chip **Reconfigurar**, sem as linhas do memorial, e o orçamento só segue depois de **Reconfigurar** ou **Desvincular**.
- Item marcado como plano (**Cobrança recorrente**) entra como **Assinatura**: quantidade 1, preço = mensalidade e o bloco **Condições da assinatura** logo abaixo. A mensalidade fica fora do total à vista/marcos. Veja a ajuda "Orçamento — plano de assinatura".

## Perguntas frequentes
**O que é "Sugestão a validar"?** O cálculo é uma sugestão do sistema para quem orça: ele não substitui o projeto, a conferência da Engenharia nem a ART. Quando a Engenharia valida o memorial, o chip passa a **Validado por {nome}**. Conforme a regra da empresa (Configurações → Parâmetros), enviar ou aprovar o orçamento pode exigir essa validação.

**Por que apareceu "Depende da Engenharia"?** As medidas ficaram fora do que está cadastrado no configurador (o motivo detalhado fica no memorial, para a Engenharia). O item entra sem produto definido, com a descrição "A definir pela Engenharia", e a Engenharia define o produto no memorial. Depois é só **Atualizar o item**.

**Por que não vejo a lista de materiais?** Ela mostra custo e só aparece para quem tem a permissão de ver custo do orçamento.

**O que é "Estimado"?** A resposta ficou no valor inicial, porque quem sabe a medida é a Engenharia. A Engenharia confirma antes da validação.

**Não achei o que procuro na lista. Preciso sair da tela?** Não. Use **+ Novo item** ao lado de Item cadastrado (ou **Cadastrar …** no fim da busca): o cadastro abre num painel ao lado, com o mesmo formulário da tela de cadastro. Ao salvar, o painel fecha e o novo já fica escolhido; o que você já digitou continua aqui. O botão só aparece para quem pode cadastrar naquele módulo.

**Por que o item que procuro não aparece?** A busca mostra só itens ativos, até 20 por vez. Digite mais do código ou do nome. Item inativo não pode ser escolhido; a linha que já estava ligada a ele continua editável.

**Por que não vejo o custo médio na busca?** Ele aparece só para quem tem a permissão de ver custo do orçamento.

**De onde vem o custo da mão de obra?** Do cargo, pelo salário e pelos encargos. Nunca do salário de um funcionário.

**Por que o custo do material já vem preenchido?** É o último custo usado para o mesmo item em outro orçamento. Confira e ajuste.

**O que são as despesas "por dentro"?** Impostos, comissão e despesas variáveis em % do preço. O preço sugerido já os cobre, e o rodapé mostra as despesas e a margem de contribuição. Na aprovação, viram o orçado do projeto: impostos em Impostos, o resto em Outros.

**Por que o preço veio R$ 0,00?** A ficha do item tem linha sem custo (sem custo médio, por exemplo). O sistema não sugere preço com custo faltando: complete o custo na composição ou digite o preço.

**O que é "Abaixo do mínimo"?** O preço do item ficou abaixo do mínimo da Precificação (margem mínima da política, da categoria ou do item, ou o mínimo fixo da ficha). Enviar e aprovar o orçamento pedem a aprovação de outra pessoa que aprova orçamentos: use **Pedir aprovação** na faixa **Preço mínimo** e siga editando. Quem gravou um preço abaixo do mínimo ou pediu a aprovação não aprova; mudar o preço depois apaga a aprovação. O valor do mínimo só aparece para quem vê a Precificação ou o custo do orçamento. A autoaprovação (quando não há outro aprovador) fica no **Histórico de alterações**.

**O que acontece se o preço ficar abaixo do custo?** O rodapé mostra **Preço abaixo do custo**. O sistema avisa, mas não bloqueia.
