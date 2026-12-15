---
titulo: OS de fabricação — BOM
rota: /app/producao/os/$id
aba: bom
padrao: false
modulo: engineering
---

## Para que serve
Montar a lista de materiais (BOM) desta OS e liberá-la para o estoque reservar o material e o comprador saber o que falta. A BOM é da OS: cada OS tem a sua, com revisões.

## Como usar
- **Criar BOM** abre a revisão 0 em rascunho, vazia. **Copiar de outra OS** traz as linhas de uma BOM já liberada; a última OS do mesmo produto vem com a tag **Sugerido**.
- Quando o produto da OS tem **estrutura padrão liberada** na Engenharia, a ação principal é **Criar pela estrutura padrão (rev. N)**: a BOM nasce com os componentes da estrutura e a necessidade desta OS, e mostra "Copiada da estrutura padrão, rev. N". No rascunho, **Copiar da estrutura padrão** troca as linhas pelas da estrutura. Sem estrutura liberada, nada muda.
- Quando o item do projeto tem **memorial de cálculo validado** e você vê memoriais do Configurador, a ação principal é **Criar pelo memorial CFG-… (rev. N)**: a BOM nasce em rascunho com as linhas do memorial (item, quantidade por unidade, unidade e perda) e a necessidade desta OS, e mostra "Criada do memorial CFG-…, rev. N". É uma cópia: mudar o memorial depois não muda a BOM. No rascunho, **Copiar do memorial** substitui as linhas pelas do memorial vigente.
- Linha que o responsável técnico ajustou no memorial vem com o chip **Ajuste manual**, e o motivo dele fica na observação.
- Itens do memorial que não podem entrar na BOM (inativo, excluído, serviço ou o próprio produto da OS) ficam **de fora**, listados com o motivo. A BOM aceita até 200 linhas; acima disso, divida o produto em conjuntos ou monte a BOM à mão.
- Se o memorial validado vigente não é o que foi vendido no contrato, aparece o aviso **"O memorial validado é diferente do que foi vendido (vendido: rev. N; vigente: rev. M)"**. **Ver o que mudou** mostra respostas e especificação lado a lado. Dá para criar mesmo assim, confirmando. O chip **Muda o que foi vendido** indica que uma medida ou opção vendida mudou depois do contrato: combine com o comercial, porque o contrato não muda sozinho.
- Quando o produto desta OS é diferente do recomendado no memorial, o sistema avisa antes de criar; a BOM fica com o produto da OS.
- **Revisão mais nova do memorial:** se o memorial foi revisado e validado depois que a BOM foi criada, a aba mostra **Há uma revisão mais nova do memorial**, com **Comparar**. No **rascunho**, **Atualizar o rascunho** troca as linhas pelas do memorial vigente (depois da confirmação). Na BOM **liberada**, nada muda sozinho: **Revisar a BOM pelo memorial rev. N** cria o rascunho da próxima revisão com as linhas do memorial, e quem edita a Engenharia recebe a notificação.
- Em cada linha: o item (só materiais ativos; serviço e o próprio produto da OS não entram), a **quantidade por unidade do produto**, a unidade (a de estoque vem preenchida; outra só com a conversão cadastrada no item), a **perda %** e uma observação.
- A coluna **Necessidade da OS** mostra a conta ao vivo: quantidade por unidade × quantidade da OS × (1 + perda %), na unidade de estoque, com o disponível do estoque e o chip **Falta** quando a necessidade passa dele. Quem vê custo enxerga também o custo previsto (necessidade × custo médio), que não é gravado.
- **Salvar BOM** grava o rascunho sem mexer no estoque. Mude à vontade.
- **Liberar BOM** abre o resumo do impacto por item (necessidade, disponível, quanto vai reservar e falta). Ao confirmar, a BOM fica liberada e o estoque começa a reservar o material. BOM sem nenhuma linha também pode ser liberada: é a OS só de mão de obra.
- Depois de liberada, a BOM não é editada. Para mudar, clique em **Revisar BOM**: nasce a revisão seguinte em rascunho, e a liberada continua valendo até a nova ser liberada em **Liberar revisão**. A anterior fica **Substituída**.
- **Descartar rascunho** apaga a revisão em rascunho. A liberada, se houver, continua valendo.
- **Revisões** lista todas as revisões e compara duas lado a lado. **Histórico de alterações** mostra quem mudou o quê, inclusive o rascunho descartado.

## Imprimir e exportar
- **Baixar BOM em PDF** e **Imprimir**, no alto da aba, geram a lista de materiais da revisão que está na tela (o rascunho em edição ou a liberada): OS, produto, quantidade da OS, revisão, situação, quem liberou e quando, de onde foi copiada (com o memorial de origem, a revisão e quem validou, quando veio do memorial) e as linhas (código, descrição, quantidade por unidade, unidade, perda, necessidade da OS e observação), com o campo **Conferido por**.
- Em **Revisões**, cada revisão tem o próprio **Baixar PDF**.
- O rascunho sai com a marca **Rascunho**; a revisão substituída sai com a faixa "Revisão substituída pela {n}"; a liberada vigente sai sem marca.
- Na linha ajustada no memorial, a observação sai como "Ajuste manual: motivo".
- O PDF **nunca** traz custo, nem para quem vê o custo previsto na tela.
- Ao liberar a BOM, o próximo passo **Imprimir a BOM para a fábrica** baixa o PDF da revisão liberada.

## Perguntas frequentes
**A OS pode começar sem BOM?** A primeira etapa, sim: a BOM nasce na etapa Projeto. Da segunda etapa em diante, a etapa só começa (e só é concluída pelo supervisor) com a BOM liberada. Sem ela, a fábrica vê "A BOM desta OS ainda não foi liberada. Fale com a Engenharia."

**O que quer dizer "Sem item de estoque"?** A OS veio de um item do orçamento que não tem o produto cadastrado no estoque. A BOM pode ser montada e liberada normalmente; para concluir a OS, cadastre o item e ligue à OS.

**O que acontece com o estoque ao liberar?** O diálogo mostra, por item, o disponível, quanto **vai reservar** e a falta. Ao liberar, o estoque reserva o material para a OS e o que faltar vira falta para compras; acompanhe na aba **Material**. Quem libera BOM recebe o aviso "Material reservado: {n} itens, {f} em falta.". Numa revisão, o diálogo mostra também o que já foi baixado.

**Quem pode liberar?** Quem tem a ação "Aprovar" da Engenharia. Quem libera a BOM precisa da verificação em duas etapas no login.

**A revisão diminuiu um material que já foi baixado. E agora?** O resumo da liberação avisa quanto já foi baixado. A sobra volta ao estoque pela devolução da requisição.
