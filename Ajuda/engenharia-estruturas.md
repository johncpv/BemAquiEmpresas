---
titulo: Estruturas padrão
rota: /app/engenharia/estruturas
aba:
padrao: true
modulo: engineering
---

## Para que serve
Cadastrar uma vez a estrutura padrão de cada produto acabado e de cada conjunto que a fábrica faz (item **Fabricado**): os componentes e a quantidade de cada um para fazer **uma unidade** do produto. A estrutura liberada vira o ponto de partida da BOM de cada nova OS do produto e, se a empresa usa a Precificação, o material da ficha de custo.

## Como usar
- A lista mostra os produtos que já têm estrutura, com a revisão liberada e o rascunho em andamento. A mais recente vem primeiro. Busque pelo código ou pelo nome.
- **Nova estrutura padrão** pede o produto acabado ou o item fabricado (item fabricado é o que tem "Como é suprido: Fabricado" no cadastro, como cabine, quadro de comando ou porta; produto acabado tem estrutura pelo tipo, mesmo que esteja como Comprado). Se alguma OS desse produto já tem BOM liberada, o sistema sugere partir dela, para não digitar tudo de novo.
- Clique no produto para montar, liberar ou revisar a estrutura.

## Perguntas frequentes
**Qual a diferença entre a estrutura padrão e a BOM da OS?** A estrutura padrão é o modelo do produto, por unidade. A BOM da OS é a lista de uma OS específica, com a quantidade da OS, e é ela que reserva o material. A BOM da OS pode partir da estrutura e ser ajustada.

**Por que meu produto não aparece em "Nova estrutura padrão"?** Só itens ativos do tipo **Produto acabado**, ou de outro tipo (menos Serviço) marcados **Fabricado** em "Como é suprido", têm estrutura. Confira o tipo e o "Como é suprido" no cadastro do item. Item comprado que não é produto acabado recebe a mensagem "Só item fabricado tem estrutura padrão".

**Para que serve a estrutura de um conjunto?** Exemplo: no elevador de 10 paradas, a cabine, a arcada, a porta de pavimento e o quadro de comando são conjuntos que a fábrica faz. Cada um ganha a sua estrutura (a cabine leva chapa, perfis e a porta de cabine, que também tem estrutura). A estrutura do elevador lista os conjuntos como componentes:

```
Elevador 10 paradas, 8 pessoas
├── Cabine 8 pessoas ......... 1 un   (estrutura própria)
│   └── Porta de cabine ...... 1 un   (estrutura própria)
├── Arcada (chassi) .......... 1 un   (estrutura própria)
├── Porta de pavimento ...... 10 un   (estrutura própria)
├── Quadro de comando ........ 1 un   (estrutura própria)
└── Máquina de tração, cabos, guias, botoeiras (comprados)
```

A ficha de custo do elevador soma cada conjunto pela estrutura dele (até 5 níveis), e a BOM da OS de um conjunto pode partir da estrutura do conjunto.

**E se o item deixar de ser Fabricado?** A mudança grava e o sistema avisa "Este item tem estrutura padrão". A estrutura fica e continua valendo; o item só deixa de ser oferecido em "Nova estrutura padrão".
