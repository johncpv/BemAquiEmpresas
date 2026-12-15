# CAT-10b — Produto: galeria de fotos com envio seguro

| Campo | Valor |
|---|---|
| ID | CAT-10b |
| Título | A foto única do produto vira uma **galeria ordenada** (até 20 fotos, a primeira é a principal), com **fotos da variação** por valor de atributo (a cor Azul), gravadas em **JPEG** com o tamanho que os canais aceitam, pelo mesmo caminho seguro de hoje: tipo pelo conteúdo, SVG recusado, metadados regravados, antivírus e limite de pixels |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio (pré-requisito; anda já) |
| Status | Done (13/12/2026) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §1, §3 e §7 (R-01, R-02, R-15) · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §5 · ADR 0019 §7 (anexos) · UX-01 CA 8 (componente de envio de imagem) · PAT-01a CA 8 (metadados) · CAT-01 CA 16 (foto do pai) |
| Dependências | UX-01 (componente de imagem), CAT-10a só pela tela (as seções ficam juntas) |
| Bloqueia | MKT-06c |
| Repositórios | ERP |
| Ordem | 2 do M6 |

## User story
Como **dono de uma loja**, quero **subir várias fotos do produto, escolher a principal, pôr a ordem e dizer quais fotos são de cada cor**, para **publicar anúncios bonitos sem mandar foto de novo a cada canal**, com a certeza de que nenhum arquivo perigoso nem a localização do meu celular sai junto.

## Contexto (conferido no código em 12/12/2026)
- `ProductPhotoService` (`src/Modules/Catalog/BemAqui.Catalog.Application/ProductPhotoService.cs`) grava a foto pelo `AttachmentService.UploadCheckedAsync` com o dono `ProductPhoto`, **sempre no produto raiz**, e lê "a foto limpa mais recente" (`PhotosAsync` → `LatestCleanAsync`): é **uma foto por produto**; cada envio substitui a anterior na leitura.
- O dono é registrado em `CatalogInfrastructure.cs:58-59`: PNG, JPEG e WebP, 5 MB, `PhotoMaxSide`, `OwnerExists`, `CanAttach: ByProductOnly` (só pela rota do produto), `StripImageMetadata: true` e `MaxImagePixels: PhotoMaxPixels` (`AttachmentImageLimits.cs`: lado 8192, 40 milhões de pixels).
- `AttachmentService.UploadAsync` (`BuildingBlocks/Attachments/AttachmentService.cs:134-225`) já faz: limite de envios por usuário por hora (429), tamanho, recusa de SVG (`AttachmentPolicy.LooksLikeSvg`), tipo pelo conteúdo (`AttachmentPolicy.Match`), regras do dono, **regravação sem EXIF, GPS e textos** (`ImageMetadata`), hash SHA-256, armazenamento e **antivírus** (infectado é apagado; pendente fica `Pending` e não é servido, com nova varredura pelo `RescanPendingAttachmentsJob`).
- A tela reduz e comprime antes de enviar e **grava WebP primeiro** no plano de foto (`src/Web/src/lib/image-fit.ts:75-76`: WebP 0,85, depois JPEG). O Mercado Livre aceita **JPG e PNG**, 500 px ou mais (1200 recomendado), até 10 MB ([08](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §5).
- A ajuda (`Ajuda/catalogo-produto.md`) fala em "Enviar foto" (uma).

## Glossário
- **Galeria:** as fotos do produto raiz, em ordem; a primeira é a **principal** (a que aparece na lista e no PDV).
- **Foto da variação:** foto da galeria marcada com um valor de atributo da grade (Cor = Azul); as variações com esse valor a mostram primeiro.
- **Foto pronta para canal:** limpa no antivírus, JPEG ou PNG, menor lado de 500 px ou mais.

## Critérios de aceite

### Regressão
1. **Dado** produtos com a foto de hoje, **quando** a migration roda, **então** cada foto atual vira a **primeira** da galeria (posição 0, principal), sem copiar arquivo nem mudar o anexo; PDV, lista de produtos, API de integração e o feed do caixa continuam mostrando a mesma foto (a principal) (teste: migration sobre cópia; classes do PDV e do feed que leem `PhotosAsync`).

### Galeria
2. **Dado** `catalog.edit`, **quando** envio fotos no bloco "Fotos" do produto (várias de uma vez, arrastar ou escolher), **então** cada uma passa pelo `AttachmentService` com as regras do dono `ProductPhoto` e entra no fim da galeria; o envio é por arquivo, com progresso e erro por arquivo ("praia.heic: tipo não aceito"); até **20 fotos por produto** (parâmetro com teto 30), acima: 422 "A galeria aceita até 20 fotos." (teste: integração; Vitest).
3. **Dado** a galeria, **quando** arrasto para reordenar (ou uso "Mover para a esquerda/direita" pelo teclado) e "Tornar principal", **então** a ordem grava inteira numa chamada com a versão da galeria (409 se outra pessoa mudou), é auditada e publica `ProductChanged` do raiz e das variações (teste: integração; Vitest com teclado).
4. **Dado** uma foto, **quando** clico "Excluir foto" e confirmo ("Excluir a foto? Ela sai deste produto e é apagada do sistema. Anúncios já publicados com ela continuam com a cópia do canal."), **então** o anexo é excluído **com o arquivo** (não só escondido), a ordem fecha o buraco e a auditoria guarda quem, quando e o hash (sem o arquivo); a principal excluída passa para a seguinte (teste: integração conferindo que o arquivo saiu do armazenamento).

### Formato pronto para canal
5. **Dado** uma imagem escolhida na tela, **quando** a tela prepara o envio para a **galeria**, **então** usa o plano de "foto de vitrine": **JPEG** (qualidade 0,85, depois 0,7), maior lado até 2048 px, até 5 MB, sem ampliar; PNG com transparência vira JPEG com fundo branco; a prévia mostra o resultado antes de salvar. O plano da foto de outros donos (logo, anexos) não muda (teste: Vitest do `image-fit` com os planos novos e antigos).
6. **Dado** uma foto cujo menor lado fica abaixo de 500 px, **quando** envio, **então** grava e ganha o chip "Pequena para os canais (mínimo 500 px)"; a ficha do anúncio não a usa (MKT-06c) (teste: integração lendo as dimensões pelo cabeçalho, sem decodificar).
7. **Dado** uma chamada direta à API com WebP, **quando** chega, **então** é aceita (compatibilidade com o dono de hoje), mas marcada "Formato não aceito por alguns canais: reenvie pela tela"; a ficha do anúncio só usa JPEG e PNG (teste: integração).

### Foto da variação
8. **Dado** um produto com grade (CAT-01), **quando** marco numa foto "Esta foto é de: Cor = Azul" (valores existentes nas variações, um atributo por foto), **então** as variações com Cor = Azul mostram essa foto primeiro e depois as fotos sem marca; foto marcada com valor que deixou de existir fica com o chip "Valor não existe mais na grade" e não se perde (teste: unidade da escolha; integração).
9. **Dado** uma variação, **quando** tento enviar foto pela rota da variação, **então** a foto grava no pai, como hoje (CA 16), já marcada com os valores da variação, e o retorno diz isso (teste: integração).

### Segurança e LGPD
10. **[Segurança]** **Dado** um arquivo que não é imagem com extensão de imagem, um poliglota, um SVG (mesmo renomeado), uma imagem com mais pixels que o limite pelo cabeçalho, uma imagem que não dá para percorrer para tirar os metadados, ou um arquivo infectado, **quando** envio, **então** é recusado com a mensagem de hoje de cada caso, nada fica no armazenamento e nada entra na galeria; a foto com antivírus **pendente** aparece com o chip "Em verificação" e não é servida nem usada pela ficha do anúncio até ficar limpa (teste: integração com os arquivos de teste que já existem do `AttachmentService`).
11. **[Segurança]** **Dado** a foto de um produto de **outra empresa**, ou de outro produto da mesma empresa, **quando** leio, reordeno, marco ou excluo pela rota de um produto, **então** 404 igual ao de inexistente; a rota genérica de anexos continua recusando o dono `ProductPhoto` (só pela rota do produto, `ByProductOnly`); leitura com `catalog.view`, escrita com `catalog.edit` (teste: integração de IDOR).
12. **[LGPD]** **Dado** qualquer foto aceita, **quando** gravo, **então** EXIF, GPS e textos são regravados fora **antes** do hash e do armazenamento (já é o comportamento do dono); o servidor nunca baixa imagem de um endereço informado (não existe "enviar por link"); a ajuda orienta não subir foto com pessoa identificável sem autorização (teste: integração conferindo a ausência de EXIF no arquivo guardado).
13. **[Segurança]** **Dado** o limite de envios por usuário (`attachments.max_uploads_per_hour`), **quando** envio 20 fotos de uma vez, **então** o lote cabe no limite padrão (30 por hora) ou a tela avisa antes de começar quantas ficam para depois; o servidor continua recusando com 429 o que passar (teste: Vitest; integração).

### Telas, ajuda e acessibilidade
14. **Dado** o bloco "Fotos" do produto, **quando** abro, **então** vejo a galeria em grade com a principal destacada ("Principal"), chips de estado com texto ("Em verificação", "Pequena para os canais", "Formato não aceito por alguns canais", "Cor: Azul"), contador "7 de 20", e estados de carregando (miniaturas-esqueleto), vazio ("Este produto ainda não tem fotos. Envie a primeira: ela vira a foto principal.", com "Enviar fotos") e erro ("Não foi possível carregar as fotos", com "Tentar de novo"); cada miniatura tem texto alternativo com o nome do produto e a posição; a 400 px a grade vira duas colunas; `Ajuda/catalogo-produto.md` atualizada no mesmo commit, com `<Dica>` em "Principal" e "Foto da variação"; depois de enviar, o próximo passo é "Pôr em ordem" (se houver mais de uma) e, com `marketplaces` liberado, "Publicar este produto" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Um dono só:** continua `ProductPhoto`, com as mesmas regras de segurança; a galeria é a ordem e a marca de variação em tabela própria do Catálogo, não um dono novo.
- **A principal é a posição 0.** `PhotosAsync` passa a devolver a principal (não "a mais recente"); quem lê hoje continua recebendo uma foto.
- **JPEG para canal:** a tela grava JPEG na galeria; o servidor não converte imagem (não há decodificador no servidor) e só marca o que um canal não aceita.
- **Excluir apaga o arquivo.** A auditoria guarda metadados e hash, nunca a imagem.
- **Nada de URL:** nem pública para fora, nem de fora para dentro.

## O que muda
- **Tabela (schema `catalog_products`):** `product_photos` (produto raiz, anexo, posição, atributo e valor da variação opcionais, versão da galeria no produto), auditada.
- **Serviço:** `ProductPhotoService` ganha listar galeria, reordenar, tornar principal, marcar variação e excluir; `PhotosAsync` lê a principal; `PhotosForChannelAsync(productId, variationProductId?)` para o módulo de canais (só limpas, JPEG ou PNG, com dimensões), exposto em `Catalog.Contracts`.
- **Endpoints:** `/api/v1/catalog/products/{id}/photos` (listar, enviar, ordem, variação, excluir).
- **Front:** bloco "Fotos" com grade, arrastar e teclado; plano "foto de vitrine" no `image-fit.ts`.
- **Permissões:** as de hoje.

## Plano de testes
- **Unidade:** ordem e principal; escolha da foto por variação; plano de codificação; chips.
- **Integração (Testcontainers), `ProductGalleryTests`:** migration da foto atual; enviar várias; teto; reordenar com versão; excluir com arquivo; variação; WebP pela API; pequena; pendente de antivírus; recusas de segurança; IDOR; ausência de EXIF; 429.
- **Regressão:** classes do PDV, do feed do caixa e da lista de produtos que leem a foto.
- **Vitest:** grade, arrastar e teclado, chips, estados, `image-fit`.

## Fora do escopo
- Editor de imagem (recortar, tirar fundo), vídeo, foto por URL.
- Enviar a foto ao canal: **MKT-06c**.
- Galeria por variação com fotos próprias separadas do pai (continua tudo no pai, com marca de valor).

## Riscos
- Fotos antigas em WebP: continuam no PDV; para canal, a ficha pede reenvio pela tela (chip "Formato não aceito por alguns canais").
- Armazenamento cresce (20 × até 5 MB por produto): o teto é parâmetro; o custo é baixo perto do valor.
- Limite de envios por hora travando quem sobe catálogo inteiro: a tela avisa antes; o parâmetro já existe.

## Perguntas [PO]
- Nenhuma nova. O teto de 20 fotos é parâmetro técnico (acima do que os canais usam por anúncio, para não ficar abaixo do piso).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do épico MKT-06 e da leitura pública de publicação do Mercado Livre, com o contexto conferido no código. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): pendente de antivírus nunca usado (R-01), sem URL em nenhum sentido (R-02), excluir apaga o arquivo e a auditoria guarda só o hash (R-15), IDOR por produto (R-06), limite de envios por hora antes do lote. | Claude |
| 13/12/2026 | 1.0 | Implementada. Premissas: a versão da galeria é um resumo da ordem e das marcas (não um campo no produto), para a ficha aberta não ganhar 409 por causa das fotos; o envio pela variação marca a foto com o primeiro atributo da variação; a variação não mostra as fotos marcadas com outro valor; a migration leva só a foto limpa mais recente (fotos antigas substituídas continuam como anexos fora da galeria e não são servidas pela rota do produto); "Publicar este produto" leva à aba Anúncios até a MKT-06d. | Claude |
| 13/12/2026 | 1.1 | Revisão de segurança. M1: o anexo da foto excluída fica marcado como conteúdo removido, com o arquivo apagado, e continua contando no limite de envios por hora. M2: a foto infectada na nova varredura ou com o conteúdo removido some da galeria, não conta no teto nem na versão e sai na próxima mudança. B1: o dono `ProductPhoto` é só verificado, e as rotas genéricas de anexos recusam. B2: o envio grava na mesma transação da galeria e, se a transação falhar, o arquivo é apagado. B3: o corpo do envio tem teto de 6 MB e a recusa vem antes de ler o arquivo. B4: a variação sem foto aplicável fica sem foto. B5: o contrato dos canais usa os atributos da variação pedida direto. B6: a falha ao apagar o arquivo vira log. | Claude |
