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
5. Sem pendência, a ficha fica **Pronta para publicar**. Confira a seção **Prévia** e use **Publicar no {canal}** (veja "Publicar", abaixo).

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
- **Publicando**: o pedido de criar o anúncio está na fila do canal. Com a conta fora de Conectada, aparece **Aguardando a conta** e a publicação segue quando ela voltar.
- **Conferindo no canal**: o canal não respondeu se criou o anúncio. O sistema procura o anúncio no canal antes de tentar de novo, para não criar em dobro.
- **Em revisão no canal**: o canal recebeu o anúncio e está revisando.
- **Publicado**: o anúncio está no canal, vinculado ao produto.
- **Reprovado pelo canal**: o canal recusou ou pediu correção. O motivo e como corrigir aparecem na Prévia.
- **Não publicado: erro**: o anúncio não foi achado depois de quatro conferências, as fotos não chegaram ao canal a tempo, o canal recusou a validação ou não respondeu depois de várias tentativas, ou um possível anúncio em dobro ficou 3 dias sem conferência. O motivo aparece na ficha. Use **Tentar de novo**: ele procura o anúncio antes de criar.
- **Encerrado**: o canal cancelou o anúncio. Use **Criar outra ficha a partir desta**.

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

**Como a foto vai para o canal.** Quando a ficha fica pronta, o sistema envia ao canal o próprio arquivo da foto, nunca um endereço público. Só vai foto que passou pelo antivírus e já está sem os dados de localização. Cada foto vai **uma vez por conta**: se outra ficha da mesma conta usar a mesma foto, o sistema reaproveita o envio. Foto **Recusada pelo canal** não é enviada de novo sozinha por 7 dias: troque a foto no produto, tire-a do anúncio ou use **Tentar de novo as fotos recusadas**.

**Descrição.** Nasce igual à descrição de venda do produto e acompanha o produto enquanto você não mexer. Editou aqui, ela vira **Própria deste anúncio** e não muda mais com o produto; **Voltar à do produto** desfaz. A descrição vai em texto simples, sem formatação, e o contador mostra o limite do canal.

**Atenção** aparece, sem bloquear, quando o título ou a descrição têm e-mail, telefone, link ou termo que o canal costuma moderar (por exemplo "estoque" no título). O link nunca vai no texto enviado.

Depois de publicado, se o canal recusar a descrição, aparece "Descrição não enviada: {motivo}" e, para quem pode publicar, **Reenviar descrição** (10 minutos depois da última resposta do canal).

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

## Variações
Produto com grade (cor, tamanho) é publicado com as variações que você escolher, no canal que aceita anúncio com variações (nos outros, a ficha do produto com grade não é criada: crie a de cada variação). A ficha do produto pai ganha a seção **Variações**, com cada variação, os valores, a ligação ao canal, o estoque publicado, o preço da tabela da conta, as fotos e a situação.

- **Quais vão**: vêm marcadas as que têm estoque publicado de 1 ou mais. Variação sem preço mínimo, abaixo do mínimo, sem estoque ou inativa aparece desmarcada com o motivo. Pelo menos uma marcada é obrigatória.
- **Ligação ao canal**: cada atributo da grade (Cor, Tamanho) é ligado a um atributo do canal que aceita variação, e cada valor a um valor da lista do canal (ou a um texto, se o canal aceitar). O sistema sugere pelo nome e lembra a sua escolha para a mesma categoria nesta conta. Valor sem par vira pendência, por exemplo "'Grafite' não está na lista de 'Cor' do canal: escolha um valor".
- **Teto**: o canal limita quantas variações cabem num anúncio (ou quantos anúncios por produto). Passou do teto, desmarque algumas ou publique em duas fichas.
- **Cada variação leva** o SKU (o código do produto da variação; cada uma precisa de um código diferente, senão vira pendência), o código de barras e a embalagem dela (sem embalagem, a do produto pai), a ficha técnica do pai mais os atributos que variam e as fotos marcadas com o valor dela primeiro.

O formato é o da sua conta no canal, lido de novo antes de criar:

- **Anúncio com variações**: um anúncio só, com todas as variações marcadas. **Mesmo preço para todas**: quando o canal exige o mesmo preço e as variações custam diferente na tabela, a prévia mostra a pendência com a faixa de preço e a saída "Publicar só as de R$ X". O sistema nunca escolhe o preço sozinho: você desmarca as outras ou ajusta a tabela.
- **Família de anúncios**: um anúncio por variação, agrupados pelo canal com o mesmo nome do grupo. A prévia mostra o andamento ("3 de 5 publicadas"). Se parte falhar, a ficha fica "Publicado em parte: 4 de 5" com o motivo e o botão **Tentar de novo só as que faltam**, que nunca repete o que já foi publicado.

Se a conta mudar de formato entre a prévia e a publicação, nada é criado e a ficha volta com "O formato da sua conta no canal mudou: refaça a prévia". Na família, quando parte das variações já foi enviada ao canal, a ficha nunca volta a Rascunho: as que faltam ficam "Não publicadas" com o motivo e a saída é **Tentar de novo**, que procura antes de criar. Cada variação publicada nasce **vinculada** ao produto dela, com o estoque e o preço publicados por variação. Depois de publicado, variação nova no produto aparece como "Nova variação no produto" e variação desativada sugere "Tirar a variação do anúncio": as duas são feitas pela edição do anúncio, nunca sozinhas.

## Publicar
A seção **Prévia** mostra o anúncio como vai para o canal: o título, a categoria, o tipo de anúncio, as fotos, o preço da tabela (e o mínimo) e a quantidade. Nada aqui grava ou chama o canal: a tarifa é pedida ao canal pela fila e aparece em alguns segundos.

1. Veja **Antes de publicar**: o que impede (por exemplo a conta fora de Conectada ou o preço abaixo do mínimo).
2. Compare os **tipos de anúncio lado a lado**: para cada um, a tarifa estimada do canal, o imposto estimado da conta e **Quanto sobra**. Quem não pode ver custo vê "Sem acesso ao custo". Canal que não informa a tarifa mostra "Tarifa: o canal não informa antes da venda".
3. Use **Publicar no {canal}**. O sistema confere tudo de novo na hora: se o preço ou a quantidade mudaram desde a prévia, aparece "A prévia mudou: confira de novo". Se o preço cair abaixo do mínimo ou faltar estoque antes de a fila rodar, a publicação para sem chamar o canal e a ficha volta a Rascunho com o motivo.
4. As fotos que faltam sobem primeiro, depois o anúncio é criado e a descrição vai em seguida. Quando o anúncio é criado, o **vínculo** com o produto nasce sozinho (1 unidade por venda), com o preço e a quantidade enviados. Publicar não lança nada no financeiro nem no estoque.

Exemplo, com a tabela a R$ 150,00 e o mínimo a R$ 100,00:

```
Prévia — Mesa de jantar 6 lugares
├── Preço: R$ 150,00 · mínimo R$ 100,00 · Quantidade: 10
├── Clássico: tarifa estimada R$ 18,00 · sobra R$ 92,00
└── Premium:  tarifa estimada R$ 25,50 · sobra R$ 84,50
```

**Conferindo no canal**: a criação nunca é repetida às cegas. O sistema procura o anúncio pelo SKU em 1, 5, 15 e 60 minutos:

```
Publicar ─► sem resposta ─► Conferindo no canal
                             ├── achou 1 ──► Publicado (ou Em revisão no canal)
                             ├── achou 2+ ─► "Pode haver anúncio em dobro: confira no canal"
                             │                 └── 3 dias assim ► Não publicado: erro (o alerta fica aberto)
                             └── 4 sem achar ► Não publicado: erro ─► Tentar de novo (procura antes)
```

Quando o sistema liga o anúncio achado à ficha, o preço e o estoque que o canal mostra ficam como **publicados**. Se forem diferentes da tabela ou do estoque de agora, ficam **Aguardando envio**, e o envio de preço e de estoque corrige.

**Tetos da conta.** Cada publicação conta no **teto por dia** da conta (padrão 200 em 24 horas), também a feita aqui, uma a uma, e o **Tentar de novo**. Passou do teto, a ficha espera o dia seguinte. Quem não tem **Aprovar** e passaria do limite de lote da conta nas últimas 24 horas usa **Publicar vários**: o lote fica retido até alguém com Aprovar confirmar. Assim, publicar uma a uma não contorna a conferência.

**Publicando** que não anda (por exemplo, a conta desconectou no meio) volta para a fila na conferência diária. **Tentar de novo** só sai com o canal liberado e o formato de publicação da conta lido há pouco: se ele venceu, o sistema pede a leitura e você tenta de novo em alguns minutos.

**Em revisão no canal**: o sistema acompanha pelos avisos do canal e confere uma vez por dia. Aprovado, fica **Publicado**; pediu correção, fica **Reprovado pelo canal** com o motivo e como corrigir. Quem publicou recebe o aviso.

**Fotos recusadas.** A recusa do canal vale por 7 dias. Para pedir de novo antes, quem pode publicar usa **Tentar de novo as fotos recusadas** (15 minutos depois da recusa).

## Editar o anúncio publicado
Depois de publicar, a ficha continua editável (título, descrição, fotos, ficha técnica e tipo de anúncio). Nada vai ao canal sozinho: a seção **O que muda no canal** compara o que foi publicado com a ficha de agora, campo a campo, e **Enviar alterações** manda só o que mudou.

Exemplo:

```
Publicado:  Título "Mesa de jantar" · 3 fotos · descrição A
Ficha agora: Título "Mesa de jantar 6 lugares" · 4 fotos · descrição A
O que muda no canal: Título: alterado · Fotos: 1 nova
```

- A **categoria** não muda depois de publicado. O canal também pode travar campos (por exemplo, o título depois da primeira venda, ou o tipo de anúncio que só troca uma vez): o campo travado mostra o motivo e não vai.
- **Enviar alterações** pede confirmação, com o resumo do que muda. Com o anúncio **Alterado no canal**, o botão fica parado com o motivo: escolha antes **Trazer para a ficha** ou **Reenviar a ficha**.
- Vai ao canal só o conteúdo que foi confirmado. Se a ficha mudar depois da confirmação e antes de sair da fila, nada é enviado e a ficha mostra "A ficha mudou depois da confirmação: confira o que muda no canal e envie de novo".
- Com a fila da conta cheia, o envio é recusado na hora com o motivo e a ficha não fica presa em "Enviando".
- Enquanto as alterações vão para o canal, a ficha mostra **Enviando alterações**. Aceitas, o publicado passa a ser o enviado. Recusadas, a ficha mostra "Alteração recusada pelo canal" com o motivo, e o anúncio continua como estava.
- Ficha de família (um anúncio por variação) ainda não envia alterações por aqui.

## Ficha adotada
A ficha **adotada** nasceu de um anúncio que já existia no canal (veja **Adotar anúncio importado** na ajuda dos Anúncios). Ela já começa em **Publicado**, com o conteúdo lido do canal: os campos da ficha técnica vêm marcados **Do canal**, a descrição vem como **Própria deste anúncio** (se o canal não deixou ler a descrição, a ficha começa com a do produto e avisa "Não foi possível ler a descrição: complete na ficha.") e as fotos são as que já estão no canal, por referência ("Foto do canal 1 de 4"). Para trocar as fotos, use **Escolher fotos do produto**.

Daqui em diante vale o mesmo de **Editar o anúncio publicado**: mude a ficha e use **Enviar alterações**. Se o preço do sistema estiver **abaixo do mínimo** (ou o produto sem mínimo), o envio fica bloqueado com o motivo até corrigir o preço. Enquanto a ficha não foi editada, **Desfazer adoção** volta o anúncio a importado, sem tocar o canal.

## Alterado no canal
Quando alguém muda o anúncio direto no painel do canal, a ficha ganha a faixa âmbar **Alterado no canal** com o que mudou, e quem publicou recebe o aviso. O sistema não envia nada até você escolher:
- **Trazer para a ficha**: a ficha passa a ter o título, a descrição e a ficha técnica do canal. As fotos ficam como **do canal** (o sistema não baixa as imagens).
- **Reenviar a ficha**: a ficha volta para o canal. Isto **desfaz no canal** as mudanças feitas lá.

## O produto mudou
Quando o nome, a descrição de venda, a galeria, a marca ou a embalagem do produto mudam depois de publicar, a ficha ganha **O produto mudou** com os campos. **Atualizar a ficha com o produto** traz a mudança para a ficha, sem enviar: confira em "O que muda no canal" e envie. Estoque e preço seguem pelos envios de sempre.

## Excluir rascunho
**Excluir rascunho** tira a ficha da lista. Fica registrado na auditoria. Ficha que já foi publicada não é excluída: o anúncio é encerrado (na lista de anúncios, com **Encerrar**).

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
