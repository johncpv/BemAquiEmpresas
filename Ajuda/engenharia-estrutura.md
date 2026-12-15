---
titulo: Estrutura padrão do produto
rota: /app/engenharia/estruturas/$itemId
aba:
padrao: true
modulo: engineering
---

## Para que serve
Montar, liberar e revisar a estrutura padrão de um produto acabado ou de um conjunto fabricado (item **Fabricado**): os componentes, a quantidade por unidade do produto, a unidade e a perda %.

## Como usar
- No rascunho, adicione cada componente com a **quantidade por unidade do produto**. A unidade de estoque vem preenchida; outra unidade só com a conversão cadastrada no item.
- A coluna **Por unidade, em estoque** mostra a quantidade já com a perda e na unidade de estoque: é o que a ficha de custo usa.
- **Salvar estrutura** grava o rascunho sem efeito nenhum. **Liberar estrutura** (pede a permissão de aprovar da Engenharia) faz a estrutura valer: as próximas BOMs de OS do produto podem partir dela e a ficha de custo passa a usá-la.
- Estrutura liberada não muda. Para mudar, clique **Revisar estrutura**: nasce a revisão seguinte em rascunho, e a liberada continua valendo até a nova ser liberada.
- **Descartar rascunho** apaga só o rascunho. **Revisões** mostra todas as revisões; **Histórico de alterações** mostra quem mudou o quê.

## Perguntas frequentes
**Liberar a estrutura muda as OS que já existem?** Não. As BOMs das OS abertas continuam como estão. Só as BOMs criadas depois podem partir da estrutura nova.

**A ficha de custo atualiza sozinha?** Se a ficha usa a estrutura padrão, ela mostra a revisão liberada vigente na hora. O preço gravado do item só muda quando a ficha for salva de novo.

**Liberar reserva material?** Não. Quem reserva é a BOM da OS liberada.

**Por que a estrutura não libera?** A liberação confere cada componente: item inativo não entra, a quantidade não pode virar 0 na unidade de estoque (até 6 casas) e um componente não pode levar de volta a este produto pela estrutura padrão dele (até 5 níveis). A mensagem diz qual componente corrigir. A conferência de ciclo vale também para os conjuntos fabricados: a cabine não pode ter, na estrutura dela, o elevador que a usa.

**Um componente fabricado pode ter a própria estrutura?** Pode. A cabine do elevador tem estrutura própria, e a porta de cabine, que entra na cabine, também. A ficha de custo do elevador soma o custo da cabine pela estrutura dela.
