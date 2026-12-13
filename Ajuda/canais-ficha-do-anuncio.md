---
titulo: Canais de venda — Ficha do anúncio
rota: /app/canais/fichas/$id
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
A **ficha do anúncio** é o que o sistema vai publicar numa conta de canal de venda: o produto, o título, a categoria, a ficha técnica, as fotos, a descrição, o tipo de anúncio e as condições. Ela nasce preenchida com o que o cadastro do produto já sabe, para você não digitar de novo no canal, e mostra o que ainda falta antes de publicar.

A ficha **não tem preço nem quantidade**. O preço é o da tabela de preço da conta, nunca abaixo do mínimo, e a quantidade é o estoque publicado (o disponível menos a reserva de segurança). Os dois são calculados na hora de publicar.

## Como usar
1. Abra a ficha por **Publicar este produto**, no cadastro do produto, ou por **Novo anúncio**, na aba **A publicar** de Anúncios.
2. Veja no topo a lista **O que falta para publicar**. Cada item diz o campo e traz a ação que leva ao lugar de corrigir, por exemplo "Falta o título — Preencher o título" ou "O produto não tem preço mínimo — Definir o mínimo".
3. Percorra as seções: **Produto**, **Categoria e ficha técnica**, **Fotos e descrição**, **Tipo de anúncio e condições** e **Prévia**. Cada seção mostra quantas pendências tem ("2 pendências").
4. Ajuste o título (ou o nome do grupo), a condição, a garantia, o prazo e a descrição e use **Salvar ficha**. As pendências são conferidas de novo.
5. Sem pendência, a ficha fica **Pronta para publicar**. Publicar entra numa próxima etapa.

No celular, as seções viram passos: use **Próximo** e **Anterior**.

Exemplo: o produto "Mesa de jantar 6 lugares" (código MESA-06) vira esta ficha:

```
Ficha do anúncio "Mesa de jantar 6 lugares"
├── Produto: MESA-06 · marca, embalagem e prazo do cadastro
├── Título: Mesa de jantar 6 lugares   (pode mudar aqui)
├── SKU: MESA-06                       (o código do produto)
├── Condição: Novo · Garantia: 12 meses (do item)
└── O que falta: "A conta não tem tabela de preço — Escolher a tabela da conta"
```

## Situações da ficha
- **Rascunho**: ainda falta algo para publicar.
- **Pronta para publicar**: nada falta. Se o produto, o preço ou o estoque mudar, a ficha pode voltar a Rascunho sozinha.
- **Publicando**, **Conferindo no canal**, **Em revisão no canal**, **Publicado**, **Reprovado pelo canal**, **Não publicado: erro** e **Encerrado** aparecem quando a publicação estiver ligada.

## O que o sistema confere
- O título (ou o nome do grupo) preenchido.
- O produto ativo.
- A conta com tabela de preço, o produto com preço nessa tabela, o preço mínimo definido e o preço da tabela não abaixo do mínimo.
- A conta com local de estoque e o produto com estoque para publicar.
- A conta com **Importar pedidos** e **Enviar estoque** ligadas.

Categoria, ficha técnica, fotos e descrição exigidas pelo canal entram nas próximas etapas, na mesma lista.

## Nome do grupo
Em algumas contas o canal monta o título sozinho, a partir do nome do grupo e da ficha técnica. Nesse caso o campo **Título** vira **Nome do grupo**. O sistema lê esse formato da conta e confere de novo quando a leitura tem mais de 24 horas.

## Excluir rascunho
**Excluir rascunho** tira a ficha da lista. Fica registrado na auditoria. Ficha que já foi publicada não é excluída: o anúncio é encerrado.

## Ficha reprovada pelo canal ou com erro ao publicar
A ficha em **Reprovado pelo canal** ou **Não publicado: erro** tem três saídas:
- **Corrigir** volta a ficha para Rascunho e confere de novo o que falta. Ajuste e publique de novo.
- **Encerrar** tira a ficha da lista sem chamar o canal (nada ficou no ar) e libera o produto para uma ficha nova.
- **Excluir ficha** apaga a ficha da lista (exclusão lógica, registrada na auditoria).

## Perguntas frequentes
**Por que a ficha não tem preço?** Para nunca publicar um preço fora da tabela da conta nem abaixo do mínimo. O preço vem da tabela na hora de publicar.

**Mudei o preço do produto e a pendência continuou.** A lista é refeita quando o preço, o produto ou o estoque mudam, e de novo ao abrir a ficha. O preço mínimo não avisa quando muda: ele é conferido de hora em hora.

**Posso ter dois anúncios do mesmo produto?** Sim, um por tipo de anúncio (por exemplo, um Clássico e um Premium). O sistema pergunta antes de criar o segundo.

**Apareceu "Este produto já tem anúncio nesta conta".** O produto já está vinculado a um anúncio importado do canal. Use **Ver anúncio** para conferir, ou **Publicar outro mesmo assim**.

**Apareceu "Não foi possível carregar a ficha".** Use **Tentar de novo**. Se continuar, veja a Saúde da integração.

**Quem pode publicar?** Criar e editar a ficha pede a ação Editar de Canais de venda. Publicar e encerrar anúncio pede a ação própria "Publicar e encerrar anúncio", que nasce só com o grupo Proprietário.
