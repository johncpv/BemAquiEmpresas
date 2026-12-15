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
4. Ajuste o título (ou o nome do grupo), a condição, a garantia e o prazo e use **Salvar ficha**. As fotos e a descrição têm botões próprios na seção **Fotos e descrição**. As pendências são conferidas de novo.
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

- A categoria do canal escolhida e a ficha técnica com os campos obrigatórios preenchidos.
- O tipo de anúncio disponível para a conta, a condição aceita pela categoria, a garantia e o prazo dentro do que o canal aceita.
- As fotos escolhidas (pelo menos 1, sem passar do máximo da categoria) e a descrição, quando o canal exige.

## Fotos e descrição
As fotos vêm da **galeria do produto**. Aqui você só escolhe quais vão para este anúncio e em que ordem; para enviar ou trocar foto, use **Abrir as fotos do produto**.

1. Enquanto você não mexe, a ficha usa as fotos da galeria que servem, na ordem do produto, até o máximo da categoria. O contador mostra quantas vão, por exemplo "5 de 10".
2. Marque ou desmarque **Usar no anúncio** em cada foto. Arraste pela alça (ou use as setas, também pelo teclado) para mudar a ordem. A primeira é a **Foto principal do anúncio**, a que aparece na busca do canal; **Tornar principal** leva uma foto para o primeiro lugar.
3. Use **Salvar fotos**. A partir daí a ficha guarda a sua escolha.
4. Foto que não serve aparece com o motivo e não pode ser escolhida: **Em verificação** (o antivírus ainda está conferindo), **Formato não aceito** (reenvie pela tela do produto) ou **Pequena** (por exemplo "Pequena: 400 × 400 px, o canal pede 500 px").
5. Se a galeria do produto mudar (foto apagada ou trocada), a ficha tira a foto da lista e avisa "A galeria do produto mudou: confira as fotos".

Exemplo:

```
Fotos do anúncio — 3 de 10
├── 1º Mesa vista de frente   Principal · Enviada
├── 2º Mesa com cadeiras      Enviada
├── 3º Detalhe do tampo       Recusada pelo canal: imagem com marca d'água
└──    Etiqueta da caixa      Pequena: 300 × 300 px (fora do anúncio)
```

**Como a foto vai para o canal.** Quando a ficha fica pronta, o sistema envia ao canal o próprio arquivo da foto, nunca um endereço público. Só vai foto que passou pelo antivírus e já está sem os dados de localização. Cada foto vai **uma vez por conta**: se outra ficha da mesma conta usar a mesma foto, o sistema reaproveita o envio. Foto **Recusada pelo canal** não é enviada de novo sozinha: troque a foto no produto ou tire-a do anúncio.

**Descrição.** Nasce igual à descrição de venda do produto e acompanha o produto enquanto você não mexer. Editou aqui, ela vira **Própria deste anúncio** e não muda mais com o produto; **Voltar à do produto** desfaz. A descrição vai em texto simples, sem formatação, e o contador mostra o limite do canal.

**Atenção** aparece, sem bloquear, quando o título ou a descrição têm e-mail, telefone, link ou termo que o canal costuma moderar (por exemplo "estoque" no título). O link nunca vai no texto enviado.

Depois de publicado, se o canal recusar a descrição, aparece "Descrição não enviada: {motivo}" e, para quem pode publicar, **Reenviar descrição**.

## Categoria e ficha técnica
O canal organiza os anúncios em **categorias** (por exemplo Casa > Ferramentas > Furadeiras) e cada categoria tem a sua **ficha técnica**: marca, modelo, voltagem, peso da embalagem e outros campos. O campo marcado **Obrigatório para o canal** precisa estar preenchido para publicar.

1. Na seção **Categoria e ficha técnica**, escolha uma das **sugestões**. Elas vêm do título (o canal sugere) e da categoria que você usou antes para produtos da mesma categoria do sistema nesta conta (aparece como **Usada da última vez**). Se nenhuma servir, use **Procurar na árvore** ou a busca por nome. Quando o canal não acha nada pelo título, aparece **Nenhuma sugestão: escolha na árvore.**
2. Só a categoria final (sem subcategorias) pode ser escolhida. Se ela só aceitar anúncio de catálogo, a lista do que falta avisa e traz o link para publicar pelo próprio canal.
3. A ficha técnica aparece com os obrigatórios primeiro e o contador, por exemplo "12 de 14 obrigatórios". Cada valor mostra de onde veio:
   - **Do produto**: marca, código de barras, SKU, peso e medidas da embalagem vêm do cadastro do produto, já na unidade do canal. Mudou o produto, a ficha acompanha.
   - **Lembrado**: o valor que você usou na última ficha desta conta na mesma categoria (nunca o modelo nem o código de barras).
   - **Digitado**: o que você mudou aqui. Não volta sozinho; use **Voltar ao do produto** para desfazer.
4. Campo travado é preenchido pelo próprio canal. Faltou um dado do produto (por exemplo o peso da embalagem)? A pendência leva ao cadastro do produto: **Completar no produto**.
5. Use **Salvar ficha técnica**. Trocar a categoria pede confirmação quando apaga valores que não existem na nova.

Exemplo:

```
Categoria: Casa > Ferramentas > Furadeiras
├── Marca: Ferrax              (Do produto)
├── Modelo: FX-200             (Digitado)
├── Cor: Vermelho              (Lembrado)
├── Peso da embalagem: 1250 g  (Do produto)
└── Voltagem: —                Obrigatório para o canal
```

Os dados das categorias vêm do canal e são guardados pelo sistema por até 7 dias. Quando uma categoria ainda não foi lida, a tela avisa "chegando do canal": confira de novo em alguns minutos. Se o canal mudar a categoria (migrada ou fechada para anúncios), a ficha avisa e pede para escolher de novo.

Com muitas categorias pedidas ao canal ao mesmo tempo, a tela avisa "Muitas categorias pedidas ao canal ao mesmo tempo": espere alguns minutos e tente de novo.

## Tipo de anúncio e condições
O **tipo de anúncio** define a exposição no canal (por exemplo Clássico ou Premium) e é lido do canal para a sua conta, depois de escolher a categoria. A tela mostra também as condições aceitas pela categoria, o prazo de fabricação máximo e a garantia mínima para recondicionado, quando o canal exige.

**Conferir com o canal** manda a ficha para o canal conferir sem publicar. O botão aparece quando a ficha não tem mais nada a resolver por aqui. O resultado aparece em alguns minutos: erros entram na lista do que falta e avisos aparecem separados, sem bloquear. A conferência vale para o conteúdo conferido: mudou a ficha, confira de novo. Quando o canal não responde, a ficha continua salva; tente de novo em alguns minutos.

Alguns canais têm **obrigatórios condicionais**: atributos que só passam a ser exigidos conforme o que você preencheu (por exemplo, o código de barras para certas marcas). Nesses canais, o sistema confere sozinho com o canal depois que você salva a ficha, e ela só fica **Pronta** depois dessa conferência. Se a conferência não deu certo, aparece **"Não deu para conferir os obrigatórios condicionais: tente de novo."** com o botão **Conferir com o canal**. Exemplo: você preenche a marca Ferrax, salva, e o canal responde que para essa marca o código universal é obrigatório; o campo entra na lista do que falta.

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
