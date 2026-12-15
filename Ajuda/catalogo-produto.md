---
titulo: Produto
rota: /app/catalogo/produtos/$id
aba: produto
padrao: true
modulo: catalog
---

## Para que serve
Ver e ajustar um produto: dados, marca, embalagem para envio, prazo de fabricação, descrição de venda, variações (grade), códigos de barras, preço, kit, galeria de fotos, custo e margem.

## Como usar
- **Dados**: ajuste o nome de venda, a categoria, o PLU e onde o produto vende, e clique em **Salvar produto**. No produto pai, nome e categoria descem para as variações.
- **Marca**: fica ao lado do nome de venda. Digite um trecho (sem se preocupar com acento) e escolha na lista; se a marca ainda não existe, clique em **Criar a marca "…"**. Produto sem marca? Escolha **Sem marca**: os canais pedem essa escolha explícita. Se a marca já existe com outra grafia ("FERRAX" e "Ferrax"), o sistema mostra a existente e oferece **Usar esta**. As marcas ficam em Catálogo → Marcas. Na variação, a marca é a do produto principal.
- **Embalagem para envio** (seção recolhida): peso bruto e altura, largura e comprimento **da caixa em que você despacha**, não do produto. Informe os quatro ou nenhum. O peso aceita gramas ou quilos (a tela mostra "1,25 kg = 1250 g" e grava em gramas). Se a caixa parecer pequena demais para o peso, aparece um aviso: confira, mas o sistema não impede de salvar. No kit, informe a caixa do conjunto (o sistema não soma os componentes). Na variação, deixe vazio para usar a do produto principal ("Igual ao produto principal") ou preencha quando a caixa muda (tamanho P e GG, por exemplo).
- **Prazo de fabricação**: quantos dias da venda até o produto ficar pronto para despachar (0 = pronto na hora). Vazio quer dizer "não informado". Cada canal tem o seu teto (no Mercado Livre, até 60 dias): quem confere é a ficha do anúncio, na hora de publicar.
- **Descrição de venda** (seção recolhida): o texto que o comprador lê, em **texto simples**, até 5.000 caracteres (o contador mostra quanto falta). As quebras de linha ficam; formatação e HTML não: o que você digitar aparece como texto. Na variação, vale a do produto principal.
- **Avisos de contato**: se o nome de venda ou a descrição têm telefone, e-mail ou link, a tela avisa ("A descrição tem um telefone…"). Os canais costumam moderar anúncio com contato. É só um aviso: o produto salva assim mesmo.
- Nada disso é obrigatório no cadastro: peso, medidas e marca só são cobrados quando você for publicar um anúncio. Com tudo preenchido e os canais de venda liberados, o próximo passo oferecido é **Publicar este produto**.
- **Variações**: clique em **Gerar grade**, informe os atributos (ex.: Cor: Azul, Preto; Tamanho: P, M, G) e veja quantas variações saem. Cada combinação ganha item no estoque, código de barras e preço próprios. Combinações que já existem ficam como estão.
- **Códigos de barras**: clique em **Adicionar código**. A caixa ou o fardo têm código próprio: informe em **Quantidade da embalagem** quantas unidades vêm nele.
- **Preço**: **Alterar preço** só aparece para quem tem essa permissão. No produto pai, marque **Aplicar a todas as variações** para usar o mesmo preço em toda a grade. O histórico mostra o preço anterior, o novo, a versão da tabela, quem mudou e quando.
- **Fotos**: a galeria do produto, com até 20 fotos. A primeira é a **principal**: aparece na lista de produtos, no caixa e como capa do anúncio.
  - **Enviar fotos**: escolha várias de uma vez ou arraste para o bloco. O sistema reduz, grava em JPEG (o formato que os canais aceitam), tira os dados de localização da câmera e mostra a prévia de cada uma antes de enviar. Cada foto mostra o próprio progresso e o próprio erro (ex.: "praia.heic: tipo não aceito"). Se nem todas couberem (galeria cheia ou muitos envios nesta hora), o aviso aparece antes de começar, com quantas ficam para depois.
  - **Pôr em ordem**: arraste a foto pela alça ou use as setas **Mover para a esquerda** e **Mover para a direita** (dá para usar só o teclado). **Tornar principal** leva a foto para o começo. A ordem grava na hora; se outra pessoa mudou as fotos ao mesmo tempo, o sistema avisa e recarrega.
  - **Foto da variação**: no produto com grade, em **Esta foto é de**, escolha o valor (ex.: Cor = Azul). As variações azuis mostram essa foto primeiro e depois as fotos sem marca. Enviar foto pela ficha de uma variação grava no produto pai, já marcada com a cor da variação.
  - **Excluir foto**: a foto sai do produto e o arquivo é apagado do sistema. Anúncios já publicados com ela continuam com a cópia do canal. Se era a principal, a seguinte vira a principal.
  - Os avisos de cada foto: **Em verificação** (o antivírus ainda não liberou; ela não aparece em lugar nenhum até ficar limpa), **Pequena para os canais (mínimo 500 px)** e **Formato não aceito por alguns canais** (foto em WebP enviada por fora da tela: reenvie pela tela).
  - Depois de enviar, o sistema sugere **Pôr em ordem** e, com os canais de venda liberados, **Publicar este produto**.
  - Não envie foto com pessoa identificável sem a autorização dela. Não há envio por link: só arquivos do seu computador ou celular.
- **Custo e margem**: para quem tem "Ver custo e margem", o painel mostra o custo médio do item, a margem e o markup. Enquanto a política de preço não está configurada, se a categoria tem margem padrão, aparece o preço sugerido, com **Usar este preço**. Com a política configurada, o sugerido passa a vir só da **Formação de preço**.
- **Formação de preço**: com a política de preço configurada, quem pode ver a Precificação vê, na coluna ao lado, o preço na tabela, o custo de referência, o preço sugerido, o mínimo e a **margem atual** (quanto sobra do preço da tabela depois do custo e das despesas). A margem fica vermelha abaixo do mínimo e âmbar abaixo do sugerido. Com mais de uma tabela, escolha a tabela no topo do bloco.
- **Aplicar sugerido**: para quem também pode alterar preço. A confirmação mostra o preço atual e o novo, a diferença em reais e a margem antes e depois. Ao confirmar, a versão da tabela sobe e o histórico do preço guarda a mudança. Se o sugerido mudou enquanto a prévia estava aberta (custo, ficha ou política), nada é gravado e a prévia é recarregada: confira e aplique de novo.
- **Custo e preço**: a ficha de custo do item ligado ao produto (a mesma da aba "Custo e preço" do item): linhas de custo, custo de referência, preço sugerido, mínimo e margem. Sem custo de referência, a Formação de preço oferece **Completar a ficha de custo**, que traz você até aqui. Salvar a ficha atualiza a Formação de preço.
- **Kit**: um produto que vende vários itens juntos (ex.: "Kit portão": motor, dois controles e a instalação) com um preço só. Clique em **Transformar em kit**, busque cada componente pelo código ou nome, informe a **quantidade por kit** (na unidade do estoque do componente) e clique em **Salvar kit**. Depois, confira o preço do kit na tabela: o preço não é a soma dos componentes.
  - **O kit não tem estoque próprio.** Cada venda (caixa, pedido de venda ou aplicativo) baixa os componentes; cancelar a venda e devolver o kit devolvem os componentes. Faltou componente no caixa: a venda passa e a falta vai para Estoque, Divergências, como num item comum.
  - **Disponível do kit**: quantos kits inteiros dá para montar com o disponível dos componentes. A seção mostra qual componente limita.
  - **Custo do kit**: a soma do custo dos componentes vezes a quantidade (para quem vê custo). Na ficha de custo, os componentes aparecem como "Do kit"; você pode somar embalagem e mão de obra nas linhas digitadas.
  - Não pode ser kit: produto com grade, vendido por peso, com lote ou série, ou que já tem saldo ou movimento no estoque. Componente com lote ou série e kit dentro de kit não são aceitos. Serviço pode ser componente: entra no custo e não baixa estoque.
  - **Mudar a composição** não muda venda feita: cada venda guarda a composição do momento em que foi concluída e baixa, devolve e cancela por ela. Com pedido de venda aberto (reserva ativa) com o kit, a composição não muda: conclua ou cancele o pedido antes.
  - **Caixa sem internet:** a venda feita no caixa fora do ar guarda a composição de quando chega ao servidor. Evite mudar a composição de um kit enquanto há caixa trabalhando sem conexão.
  - O item do kit e os itens usados como componentes não trocam o tipo, o lote ou a série nem são inativados no Estoque enquanto estiverem no kit.
  - Mudar os componentes vale para as próximas vendas; a venda feita guarda os componentes que usou.
- Para tirar de venda, **Desative**. Produto já vendido não é excluído.
- Quando a empresa vende por marketplace e o produto ainda não tem anúncio vinculado, aparece **Copiar o código para o SKU do anúncio**: copie, cole no campo SKU do anúncio, no canal, e na próxima importação o sistema sugere o vínculo sozinho. Nada é alterado no canal por aqui.

## Perguntas frequentes
**Por que não consigo mudar o preço na edição?** Mudar preço é uma permissão separada ("Alterar preço"). Quem só edita o produto não altera o preço.

**De onde vem o custo?** Do custo médio do item no estoque, que muda a cada entrada (compra ou ajuste).

**Por que não vejo a Formação de preço?** Ela aparece só depois que a política de preço é configurada em Precificação e para quem pode ver a Precificação (custo e margem são dela). Sem a política, o produto funciona como antes.

**Por que o kit não pode receber entrada de estoque?** O kit não tem saldo próprio: compre e dê entrada nos componentes. O disponível do kit sai deles.

**A nota fiscal sai com o kit ou com os componentes?** Com os componentes (cada um com o NCM e a tributação dele), com o valor do kit rateado entre eles.

**Por que não há sugerido?** O item ainda não tem custo de referência: sem entrada no estoque ou sem custo nas linhas da ficha. Complete a ficha de custo.

**Por que a embalagem é da caixa e não do produto?** O frete e os canais cobram pela caixa que viaja. Uma panela de 2 kg numa caixa de 30 × 20 × 15 cm: informe 30, 20 e 15, e o peso com a caixa.

**Por que o aviso "a embalagem parece pequena para esse peso"?** O peso dividido pelo volume da caixa ficou maior que o de qualquer material real (mais de 20 g por cm³), ou um lado tem menos de 1 cm com mais de 30 kg. Geralmente é o peso em quilos digitado como gramas, ou a medida em metros. Confira e salve.

**Por que a descrição não aceita negrito ou lista?** Os canais recebem só texto simples. Use quebras de linha e frases curtas; o que você digitar aparece exatamente como texto.

**Marca é obrigatória?** Não no cadastro. Os canais exigem marca (ou "Sem marca") para publicar: a ficha do anúncio avisa e leva até aqui.

**Qual foto aparece no caixa e na lista?** A principal: a primeira da galeria. Para trocar, use **Tornar principal**.

**Por que a variação mostra outra foto?** Porque há uma foto marcada com o valor dela (ex.: Cor = Azul). A variação mostra primeiro as fotos do valor dela e depois as sem marca.

**Excluí uma foto por engano. Dá para recuperar?** Não: o arquivo é apagado do sistema. Envie a foto de novo. O histórico guarda quem excluiu e quando.

**Por que a foto aparece "Em verificação"?** O antivírus ainda não liberou o arquivo. Ela não aparece no caixa nem nos anúncios até ficar limpa; confira em alguns minutos.

**A foto leva a localização de onde foi tirada?** Não. Os dados da câmera (incluindo GPS) são apagados antes de a foto ser guardada.
