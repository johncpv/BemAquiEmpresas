---
titulo: OS de fabricação — etapas
rota: /app/producao/os/$id
aba: etapas
padrao: true
modulo: production
---

## Para que serve
Ver e ajustar as etapas desta OS antes de a fábrica começar: letra, nome, centro de trabalho, horas padrão, etapa de qualidade e checklist.

## Como usar
- O cabeçalho mostra o número, a situação, o cliente, o produto, a quantidade e a etapa atual (o display de andar com a letra da etapa).
- A faixa de fatos mostra a data prometida, o **Fim previsto** pelo plano, as horas padrão somadas, a etapa atual e o roteiro de origem.
- **Previsão do plano:** cada etapa que falta mostra **Previsto {início} → {fim}** e as **horas restantes**, calculados pelo Planejamento a partir da fila e das horas de cada centro por dia. Quando o plano não consegue datar, aparece **Sem previsão: {motivo}** (por exemplo, etapa sem centro de trabalho). A data prevista muda sozinha a cada cálculo e não entra no histórico da OS. Veja **Produção → Planejamento**.
- Com material em falta, o cabeçalho mostra o chip **Falta material** com quantos itens faltam. Clique nele para abrir a aba **Material**.
- Enquanto nenhuma etapa começou, quem edita na produção inclui, remove e reordena etapas, troca o centro e as horas e edita o checklist. Clique em **Salvar etapas**. A primeira etapa fica pronta e as demais aguardando.
- **Trocar roteiro** substitui as etapas pelas do roteiro escolhido. O diálogo mostra quantas etapas e horas mudam, antes e depois. O roteiro sugerido aparece com a tag **Sugerido**.
- **Conforme contrato:** quando o item do projeto tem memorial de cálculo validado, a etapa de qualidade traz, depois dos itens do roteiro, os itens de conferência tirados da especificação (por exemplo, "Largura do vão: 2,40 m"), agrupados sob **Conforme contrato** com o número do memorial. Se o memorial foi revisado depois do contrato, o item que mudou leva a marca **difere do contrato: aditivo pendente**. Esses itens não se editam nem se removem aqui: para mudar, revise o memorial antes de a OS começar. Na OS ainda não iniciada, eles aparecem abaixo do editor das etapas, só para leitura. A OS criada antes do memorial validado mostra **Trazer a conferência do contrato** (só enquanto nenhuma etapa começou). Itens que passam do limite de 30 por etapa ficam de fora, e quem edita a produção recebe o aviso "N itens da especificação não couberam no checklist da OS". Roteiro sem etapa de qualidade não recebe a conferência; o aviso diz isso. Depois que a OS começa, o checklist não muda; se o memorial ganhar revisão mais nova, a tela avisa "O memorial tem revisão mais nova que o checklist".
- **Cancelar OS** pede o motivo. A OS que já começou só é cancelada por quem aprova na produção.
- **Etapas ajustadas pelo memorial:** quando o item da OS tem memorial de cálculo validado e o configurador tem regras de roteiro, a OS já nasce com as etapas que entram e as horas calculadas. A faixa no topo da aba mostra o memorial (número e revisão), as etapas que saíram, as horas que mudaram e os avisos. Etapa de qualidade ou que exige aprovação nunca sai. **Trocar roteiro** tira a marca.
- **Aplicar o roteiro do memorial:** na OS aberta e ainda não iniciada, quando o memorial validado vigente do item tem regras de roteiro e ainda não foi aplicado, a faixa oferece a ação. O diálogo mostra o que sai, as horas que mudam e o total. Só as etapas mudam.
- Depois da primeira etapa iniciada, as etapas ficam só para leitura.
- **Como a etapa anda:** o operador toca em **Iniciar etapa** no tablet (/fab) e a etapa fica **Em andamento**. Ao **Pausar**, o chip mostra **Pausada: {motivo}** (Falta de material, Máquina parada, Intervalo, Fim do turno ou Outro); ao **Retomar**, volta a **Em andamento**. **Finalizar etapa** conclui e deixa a próxima pronta.
- **Iniciada · ninguém trabalhando agora:** a etapa já teve apontamento, mas ninguém está nela e não há pausa aberta. Acontece, por exemplo, depois de um **Apontar por funcionário** (o apontamento do supervisor nasce fechado e não conclui a etapa) ou quando o supervisor corrigiu e fechou um apontamento que estava aberto. Para continuar, o operador toca em **Iniciar etapa** no tablet; para encerrar sem novo apontamento, use **Concluir etapa**.
- **Concluir etapa** (quem aprova na produção): aparece no cartão da etapa atual quando ela já começou e não foi concluída. Informe o motivo. Os apontamentos abertos da etapa fecham com a marca **Encerrado pelo supervisor** e a próxima etapa fica pronta. É o mesmo diálogo do menu do Kanban. A etapa de qualidade é decidida na inspeção, não aqui.
- A aba **BOM** (para quem vê a Engenharia) tem a lista de materiais da OS. A primeira etapa começa sem BOM; as seguintes só começam, e só são concluídas pelo supervisor, com a BOM liberada.
- **Pronta para concluir:** todas as etapas e a qualidade foram feitas. A OS espera o supervisor concluir. Ela aparece assim na lista, no Kanban e aqui. Para quem aprova na produção, o próximo passo é **Concluir OS**. A etapa **Expedição** do roteiro é preparar e embalar: a saída do produto é pelo romaneio, depois de concluir.
- **Concluir OS** (quem aprova na produção, com login completo): o diálogo mostra o que muda. A OS passa a **Concluída**; se é a última OS de fabricação do projeto, o projeto passa a **Fabricado** e a parcela do marco "fabricação concluída" é liberada, com valor e vencimento para quem vê o financeiro. A OS conclui com a quantidade inteira.
- **Entrada no estoque** (com o Estoque liberado): na mesma conclusão, o produto acabado entra no estoque com a quantidade da OS. O diálogo mostra o **local de entrada** (o local padrão, com a tag **Sugerido**; dá para trocar), os **números de série** de cada unidade (gerados no formato código do item, ano e sequência, e editáveis antes de confirmar), as reservas de material que sobraram e serão liberadas e, para quem vê custo e margem, o **custo apurado da OS** e o custo unitário. A mensagem é **OS concluída. Produto acabado no estoque.**
- O **custo apurado da OS** são as horas apontadas mais o material baixado para a OS, menos o devolvido. O produto entra no estoque por esse custo dividido pela quantidade, mesmo quando quem conclui não vê o custo.
- **Custo da OS zerado:** sem horas nem material, o diálogo mostra o aviso âmbar e pede para marcar **Confirmo a entrada com custo 0** antes de concluir.
- Se algo falha (por exemplo, um número de série que já existe no item), nada é gravado: a OS continua **Pronta para concluir** e o erro aparece no diálogo. Se a conclusão demorar mais de 30 segundos, o diálogo avisa; não feche a tela.
- **Sem item de estoque do produto:** **Concluir OS** fica desabilitado com "Escolha o item de estoque do produto antes de concluir.". Quem edita na produção clica em **Escolher item do produto**, busca o produto acabado ou componente e confirma.
- **Antes de concluir a OS: escolha o item do produto.** Com o Estoque liberado, a OS sem item de estoque do produto mostra esse aviso logo no começo, para não travar só na hora de concluir. Quem edita na produção clica em **Escolher item do produto** no próprio aviso.
- Enquanto falta etapa, qualidade ou há apontamento aberto, **Concluir OS** fica desabilitado e diz o motivo, por exemplo "Falta aprovar a Qualidade".
- Depois de concluir, os próximos passos levam à parcela liberada, ao **Novo romaneio** (já com o projeto e as séries da OS), às séries e ao projeto. A aba **Séries** mostra a entrada, as séries e os lotes consumidos.
- **Estornar conclusão** (quem aprova na produção): informe o motivo. A OS volta para a última etapa e o projeto volta de Fabricado para Em andamento. A entrada no estoque ganha o movimento inverso, as séries ficam **Canceladas** e a reserva do material volta a seguir a BOM. A parcela já liberada continua em aberto e o Financeiro é avisado. A mensagem é **Conclusão estornada**.
- O estorno é recusado se uma série já foi **expedida** no romaneio ("O produto já foi expedido."), se o produto está num romaneio aberto (cancele o romaneio antes) ou se o produto sem série já saiu do estoque.
- **Concluída antes do controle de estoque:** a OS foi concluída antes de o sistema dar entrada do produto acabado. O produto não entrou no estoque e não tem séries.

## OS dos conjuntos
Quando a BOM liberada da OS tem itens marcados como **Fabricado** (cabine, porta, quadro), cada um vira uma **OS do conjunto**, com as próprias etapas. A OS que consome os conjuntos é a **OS de origem**. Exemplo, um elevador de 10 paradas para 8 pessoas:

```
PROJETO PRJ-2026-0042
└── Item vendido: Elevador 10 paradas, 8 pessoas
    └── OS DE ORIGEM  OS-0101 · Elevador 10p/8p
        Etapas: [Pré-montagem] → [Teste] → [Qualidade] → [Expedição]
        ├── FABRICADOS → OS DOS CONJUNTOS
        │   ├── OS-0102 · Cabine 8 pessoas ........ 1 un  [Corte chapa] → [Dobra] → [Solda] → [Pintura] → [Montagem]
        │   │   └── OS-0106 · Porta de cabine ..... 1 un  [Corte] → [Dobra] → [Pintura]   (conjunto do conjunto)
        │   ├── OS-0103 · Arcada (chassi) ......... 1 un  [Corte viga U] → [Solda] → [Pintura]
        │   ├── OS-0104 · Porta de pavimento ..... 10 un  [Corte] → [Dobra] → [Pintura]
        │   └── OS-0105 · Quadro de comando ....... 1 un  [Montagem elétrica] → [Teste]
        └── COMPRADOS → sugestão de compra / pedido (como hoje)
            Máquina de tração · Cabos de aço · Guias · Botoeiras
```

- O bloco **OS dos conjuntos**, acima da faixa de fatos, mostra cada OS do conjunto com o número, o item, a quantidade, a situação, a etapa atual e o fim previsto. Se o conjunto termina depois do início da montagem desta OS, a previsão aparece em âmbar.
- **Gerar OS dos conjuntos** (quem cria na produção) aparece com a BOM liberada e algum item fabricado nela. A prévia mostra, para cada conjunto, a necessidade da OS, o disponível no estoque, o que falta, as OS do conjunto que já existem e a **quantidade sugerida** (o que falta). Ajuste a quantidade ou deixe em branco o que não quer gerar e clique em **Gerar N OS**.
- O limite é a necessidade da OS **mais 20%**. Esse limite conta todas as OS do conjunto da linha, abertas e concluídas (só as canceladas ficam de fora): gerou 12 para uma necessidade de 10 e concluiu, não dá para gerar mais. Acima disso, o diálogo avisa e não deixa gerar: revise a BOM da OS de origem. Se o mesmo item fabricado aparece em mais de uma linha, a prévia soma a necessidade e gera uma OS só.
- Sem nenhum item fabricado na BOM, a prévia mostra "Esta BOM não tem itens fabricados.". Para marcar um item, abra Estoque, Itens, **Como é suprido: Fabricado**.
- Cada OS do conjunto nasce no mesmo projeto, com o roteiro sugerido para o item (sem roteiro, ela aparece com **Sem roteiro** e o aviso de sempre). A BOM dela começa pela **estrutura padrão** do conjunto, se houver: abra a aba BOM e clique em **Criar pela estrutura padrão**. Nada é liberado sozinho.
- Depois de gerar, o próximo passo é **Abrir a BOM da OS** gerada.
- Já existe OS do conjunto aberta para o mesmo item: o sistema recusa e mostra o número. Se a necessidade cresceu (por exemplo, a BOM foi revista), use **Gerar o complemento** para fabricar só a diferença.
- Na OS do conjunto, o topo mostra **OS do conjunto · Conjunto da OS-…**, com o link para a OS de origem. No Kanban, o cartão mostra o chip **de OS-…**.
- **Cancelar a OS de origem** não cancela as OS dos conjuntos: o diálogo lista as abertas, e você abre cada uma para cancelar a que não for mais necessária.
- **Plano:** as OS dos conjuntos andam em paralelo, cada uma nos seus centros. A OS de origem só começa no dia seguinte ao fim previsto dos conjuntos dela. Conjunto sem etapas deixa a origem **Sem previsão: Aguarda a OS do conjunto OS-…**.

```
Semana:            1         2         3         4         5
Cabine (0102)      [Corte][Dobra][Solda][Pintura][Mont.]
  Porta cabine     [Corte][Dobra][Pint]
Arcada (0103)      [Corte][Solda][Pintura]
Portas pav (0104)  [Corte........][Dobra.......][Pintura]
Quadro (0105)           [Mont. elétrica][Teste]
Compras            ── pedido ──────── chegada ──┐
OS DE ORIGEM (0101)                              [Pré-montagem][Teste][Qualid.][Expedição]
```

- **Estoque:** ao concluir a OS do conjunto, ele entra no estoque pelo custo apurado e já fica reservado para a OS de origem. A baixa na OS de origem é pela requisição de material, como qualquer item.
- **Estornar a conclusão da OS do conjunto:** enquanto o conjunto não foi baixado na OS de origem, o estorno tira a entrada do estoque e a OS de origem volta a esperar o conjunto. Se ele já foi baixado, o sistema recusa com "O conjunto já foi baixado na OS-…": devolva o conjunto ao estoque pela OS de origem antes.
- **Custo congelado:** depois de concluída, a OS do conjunto não aceita correção de apontamento nem devolução ou estorno de material, porque o custo dela já entrou no estoque com o conjunto. Estorne a conclusão antes de corrigir.
- **Custo:** as horas e o material da OS do conjunto não entram no projeto direto. O conjunto entra no projeto **uma vez**, quando é baixado na OS de origem, pelo custo que levou ao estoque. Até lá, o Projeto 360 mostra a linha **Em conjuntos (em produção)**. Se a OS do conjunto é cancelada, o que ela já gastou volta para o projeto na hora.

## Imprimir e exportar
- **Baixar PDF** e **Imprimir**, no cabeçalho, geram a **ficha da OS** para levar ao chão de fábrica: número, situação, projeto, cliente, produto, quantidade, data prometida, fim previsto, roteiro, o indicador de etapa e o QR da OS.
- Na seção **Etapas**, cada etapa vem com a letra, o nome, o centro, as horas padrão, o previsto (ou "Sem previsão" e o motivo), a situação, a marca **Qualidade**, o checklist com uma caixa por item (marcada quando a etapa já foi concluída; os itens **Conforme contrato** vêm depois dos do roteiro) e o **QR da etapa**, que abre a etapa no app do operador para apontar. No fim, o campo **Visto do supervisor**.
- A seção **Materiais** traz o que a aba Material mostra: item, necessidade, unidade, reservado, baixado, falta e local. Sem BOM liberada, aparece "BOM ainda não liberada."; com a BOM em rascunho, "BOM em rascunho: materiais a confirmar.".
- A seção **Desenhos e documentos** lista os anexos (nome, tipo, tamanho e data); os desenhos não vão impressos na ficha.
- A ficha **nunca** traz custo, custo-hora, preço nem margem, para ninguém. O QR só leva o endereço: abrir continua pedindo login.
- Cancelada, a ficha sai com a marca **Cancelado** e o motivo. Aberta sem etapa iniciada, sai com a faixa "Etapas ainda podem mudar.".
- Com a BOM liberada e o material reservado, o próximo passo é **Imprimir a ficha da OS**.

## Perguntas frequentes
**Mudar as etapas aqui muda o roteiro?** Não. A mudança vale só para esta OS. Para mudar o roteiro de todos, edite em Engenharia → Roteiros.

**O que é "Sem roteiro"?** Nenhum roteiro foi sugerido para o item. Clique em **Escolher roteiro** para a OS ganhar as etapas.

**O que são as horas padrão?** As horas de trabalho esperadas para uma unidade em cada etapa. O planejamento usa este número.

**Concluir a OS dá entrada no estoque?** Sim, com o Estoque liberado nesta versão do sistema: o produto acabado entra pelo custo apurado da OS, com as séries e os lotes consumidos. Essa entrada não soma de novo no custo do projeto: o custo já entrou pelo material baixado e pelas horas.

**E as OS concluídas antes da entrada no estoque?** Continuam sem entrada e sem séries, com o aviso "Concluída antes do controle de estoque". O sistema não refaz o estoque delas. Se o produto ainda está na fábrica, lance a entrada pelo Estoque (Saldos → Lançar entrada).

**Por que o estorno da conclusão foi recusado?** Porque a parcela "fabricação concluída" já foi recebida, mesmo em parte, ou o projeto já está instalando ou entregue. Fale com o Financeiro antes de estornar.

**O estorno cancela a parcela?** Não. O título a receber continua em aberto; quem decide é o Financeiro. Concluir a OS de novo não libera a parcela outra vez.

**Quem só aprova a qualidade conclui a OS?** Não. Concluir e estornar a conclusão são do supervisor, com a ação **Aprovar** da Produção.

**A etapa diz "Iniciada · ninguém trabalhando agora". O que fazer?** Se o trabalho continua, o operador toca em **Iniciar etapa** no tablet. Se a etapa já terminou, quem aprova na produção clica em **Concluir etapa** e informa o motivo. O **Apontar por funcionário** só registra horas: ele não conclui a etapa.

**Por que as horas da OS do conjunto não aparecem nos custos do projeto?** Porque o conjunto entra no projeto quando é baixado na OS de origem, pelo custo que levou ao estoque (horas e material dele). Contar as horas antes faria o projeto pagar o conjunto duas vezes. Enquanto isso, veja a linha **Em conjuntos (em produção)** na aba Custos do projeto.

**A OS do conjunto pode ter os próprios conjuntos?** Pode, até 5 níveis (como a porta de cabine dentro da cabine). Gere pela OS do conjunto, do mesmo jeito.

**Quando a OS sai de Aberta?** No primeiro apontamento da OS, não quando a primeira etapa é concluída. Com alguém trabalhando, ela fica **Em produção**; se o primeiro apontamento já nasceu fechado, fica **Pausada** até alguém iniciar de novo.
