---
titulo: Fabricados em falta
rota: /app/producao/fabricados-em-falta
aba:
padrao: true
modulo: production
---

## Para que serve
Ver o que você fabrica aqui e está faltando nas OS. A falta de item marcado como **Fabricado** não vira solicitação de compra: ela aparece nesta lista para o PCP mandar fabricar.

## Como usar
- Cada linha mostra o item, quanto falta (na unidade de estoque), as OS que precisam dele, a data mais próxima e se já existe OS de fabricação aberta para o item.
- **Sem OS de fabricação** (chip de atenção) marca o que ninguém mandou fabricar ainda. **Já tem OS** mostra o número da OS aberta: clique para abri-la.
- Clique no número de uma OS que precisa do item para ver a aba Material dela.
- A lista não mostra custo e não grava nada: ela só lê a falta do estoque.
- Em cada OS que precisa do item, **Gerar OS do conjunto** (quem cria na produção) abre essa OS com o diálogo **Gerar OS dos conjuntos** já com o item. Se a OS do conjunto já existe, o link vira **Abrir a OS-…**. Veja a ajuda da OS de fabricação, em **OS dos conjuntos**, com o exemplo do elevador.
- Quem tem permissão para editar a Produção recebe o aviso "N itens fabricados em falta", uma vez por OS de origem, quando a falta nasce sem OS de fabricação aberta.
- No celular, a lista vira cartões.

## Perguntas frequentes
**Como um item entra aqui?** Em Estoque, Itens, o campo **Como é suprido** do item precisa estar em **Fabricado**. Para vários itens de uma vez, marque-os na lista e use **Marcar como fabricado**.

**A lista está vazia, mas sei que falta material.** A falta de item **Comprado** continua indo para as solicitações de compra. Só o item Fabricado vem para cá. Se a empresa não usa o módulo Produção, a regra não se aplica e a falta segue para a compra.

**Marquei o item como Fabricado e a compra já estava feita.** A solicitação em aberto, sem edição à mão, sai sozinha e quem compra é avisado. A linha já cotada, pedida ou editada à mão continua na solicitação, e o comprador decide se compra ou cancela.
