# Marketplaces: M6 — Publicar anúncio (épico MKT-06), histórias e revisão

| Campo | Valor |
|---|---|
| Situação | **Histórias detalhadas e revisadas (12/12/2026)**, como pede a decisão D-05 do PO (03/12/2026): "as histórias do MKT-06 são detalhadas (com revisão) antes de a M6 começar". Nada codado. Aguarda as perguntas **[PO]** da seção 6, que já trazem a recomendação (a opção mais conservadora que não fica abaixo do piso de mercado) |
| Pedido | Detalhar o épico MKT-06: a história CAT do pré-requisito (marca, peso, dimensões, descrição e fotos, com envio seguro de imagem) e as histórias do M6, com núcleo neutro e conector do Mercado Livre separados, dependências, tamanho, riscos, perguntas ao PO e uma revisão adversarial aplicada |
| Fontes lidas | `CLAUDE.md` · [plano](00-plano.md) (§1.3 lacuna 14, §2.2, §5, §8 M6) · [benchmark](01-benchmark.md) · [modelo de dados](02-modelo-de-dados.md) · [fluxos](03-fluxos.md) · [telas](04-telas.md) §6 e §7 · [revisão](05-revisao.md) (S-4, U-15, A-1, A-13) · [épicos](06-epicos-outros-canais.md) (MKT-06) · [achados do Mercado Livre](07-achados-mercado-livre.md) · [duvidas](duvidas.md) · [ADR 0060](../../adr/0060-marketplaces-base-de-canais.md) · histórias MKT-00*, MKT-01* e CAT-09 · **leitura pública nova** da documentação de publicação do Mercado Livre: [08-achados-publicacao-mercado-livre.md](08-achados-publicacao-mercado-livre.md) |
| Código conferido | `Marketplaces` (contrato do conector `MarketplaceConnector.cs`, `Listing`, `ListingLink`, fila `SyncRequest`, saúde `ChannelThrottle`, conector `MercadoLivre/`), `Catalog` (`Product`, `ProductPhotoService`, registro do dono `ProductPhoto`), `Inventory` (`Item`), `BuildingBlocks/Attachments` (`AttachmentService`, `AttachmentOwnerRules`, `AttachmentImageLimits`, `ImageMetadata`), `ModuleCatalog`, front `src/Web/src/lib/image-fit.ts`. `Engineering` não tem nada de marca, peso, medida nem descrição de venda |

---

## 1. O que o código já entrega e o que falta

| Peça | Onde | Serve para |
|---|---|---|
| Anúncio importado (cópia do canal, sem foto), com variações, situação neutra (`Active`, `Paused`, `Closed`, `UnderReview`), logística e marca de catálogo | `Marketplaces.Domain/Listings/Listing.cs`, `ListingText.cs:9-22` | O anúncio publicado pelo ERP passa a existir aqui também, com a origem marcada |
| Vínculo anúncio ↔ produto, com fonte (`SkuMatch`, `BarcodeMatch`, `SkuNormalized`, `Manual`, `Spreadsheet`), quantidade inteira ≥ 1, auditado | `ListingLink.cs:6-31` | O anúncio publicado nasce vinculado (fonte nova) |
| Contrato do conector com capacidades e limites, sem `if` de canal; leitura de anúncios, estoque, preço, pedido, nota | `Marketplaces.Application/Connectors/MarketplaceConnector.cs:8-31`, `:378-590` | Cresce com as operações de publicar |
| Fila de chamadas serializada por (conta, tipo, chave), com prioridades e tipos registrados por executor | `Marketplaces.Domain/Queue/SyncRequest.cs:18-60` | Publicar, enviar foto, editar e mudar situação viram tipos novos |
| Estoque publicado e preço publicado, com mínimo, disjuntor e `marketplaces.approve` | MKT-00g1, 00g2, 00h, 00h2 | O anúncio nasce com o estoque e o preço que o ERP já calcula |
| Foto do produto: **uma**, a mais recente limpa, só no produto raiz; PNG, JPEG e WebP até 5 MB, sem EXIF e GPS, antivírus, limite de pixels | `Catalog.Application/ProductPhotoService.cs`, `CatalogInfrastructure.cs:58-59`, `AttachmentImageLimits.cs` | Base segura da galeria (CAT-10b) |
| A tela já reduz e comprime a imagem antes de enviar, **gravando WebP primeiro** | `src/Web/src/lib/image-fit.ts:75-76` | O Mercado Livre não aceita WebP (08 §5): a galeria passa a gravar JPEG |
| Garantia em meses no item | `Inventory.Domain/Item.cs:53` (`WarrantyMonths`) | Preenche a garantia do anúncio |

**O que falta** (plano §1.3, lacuna 14, conferido de novo em 12/12/2026): o produto não tem marca, peso, dimensões da embalagem, descrição de venda nem várias fotos; o contrato do conector não tem categoria, atributos, foto, criar, editar nem mudar situação; não existe ficha de anúncio; nada impede publicar duas vezes o mesmo produto por uma nova tentativa.

## 2. O que o canal impõe (resumo do 08)

1. **Não há ambiente de teste**: o que se publica, mesmo com usuário de teste, está em produção.
2. **O formato muda por vendedor, sem aviso**: no modelo novo (User Products), o vendedor não consegue mais publicar com título e variações num anúncio; publica-se um anúncio por variação, agrupados pela família, e o título é do canal.
3. **Título travado com vendas**, tipo de anúncio troca uma vez, **encerrar é definitivo**.
4. Foto JPG ou PNG, 500 px ou mais, até 10 MB, quantidade por categoria; envio direto sem URL pública.
5. Descrição só em texto simples, enviada depois de criar.
6. Peso em gramas inteiros e medidas da embalagem em cm, exigidos no Mercado Envios 2 mesmo quando a categoria não os marca.
7. Anúncio duplicado é fechado pelo canal; uma criação sem resposta certa, repetida às cegas, pode publicar duas vezes.

## 3. Piso de mercado (benchmark) e onde o M6 fica

O [benchmark](01-benchmark.md) registrou que Bling e Omie publicam anúncio a partir do cadastro (Tiny/Olist, parcial). O que esses ERPs anunciam publicamente para o Mercado Livre e que este épico trata como **piso** (a MKT-06a reconfere cada linha com fonte antes de codar, porque a fonte do benchmark é comercial):

| Recurso | Piso | M6 |
|---|---|---|
| Publicar a partir do cadastro do produto | Sim | MKT-06d |
| Publicar em lote (vários produtos de uma vez) | Sim | MKT-06g |
| Categoria sugerida pelo canal e ficha técnica (atributos) | Sim | MKT-06b |
| Várias fotos e descrição | Sim | CAT-10a, CAT-10b, MKT-06c |
| Variações (grade) | Sim | MKT-06e |
| Tipo de anúncio (Clássico e Premium) | Sim | MKT-06b, 06d |
| Editar, pausar, reativar e encerrar | Sim | MKT-06f |
| Estoque e preço mantidos depois | Sim | Já entregue (M3) |

**Acima do piso, alinhado ao objetivo do produto (visibilidade financeira):** a prévia de publicar mostra **quanto sobra** em cada tipo de anúncio, com a tarifa estimada pelo canal, o custo e o imposto estimado (MKT-06d, [PO] P6-06); o anúncio nasce vinculado e entra direto no resultado do canal; nada publica abaixo do mínimo.

## 4. As histórias

Tamanhos: P (até 2 dias), M (3 a 5). Nenhuma G. O núcleo (06a a 06g) é neutro e é provado com o conector de teste; o Mercado Livre mora em duas histórias próprias (06h1 e 06h2), como o MKT-00 e o MKT-01.

| ID | História | Tam. | Depende de | Repositório |
|---|---|---|---|---|
| [CAT-10a](../../stories/CAT-10a-marca-peso-dimensoes-descricao.md) | Produto: marca, peso e medidas da embalagem, prazo de fabricação e descrição de venda | M | CAT-01, CAT-09 | ERP |
| [CAT-10b](../../stories/CAT-10b-galeria-de-fotos.md) | Produto: galeria de fotos com envio seguro (ordem, principal, foto da variação, JPEG para canal) | M | CAT-10a (só a tela), UX-01 | ERP |
| [MKT-06a](../../stories/MKT-06a-ficha-do-anuncio-rascunho-neutro.md) | Ficha do anúncio: rascunho neutro por conta, contrato de publicação, formato por conta, permissão `marketplaces.publish` | M | MKT-01 em produção (M1 a M3), CAT-10a | ERP |
| [MKT-06b](../../stories/MKT-06b-categoria-e-atributos-do-canal.md) | Categoria e atributos obrigatórios do canal: cache na plataforma, sugestão, preenchimento pelo produto, memória, validação | M | 06a | ERP |
| [MKT-06c](../../stories/MKT-06c-fotos-e-descricao-enviadas.md) | Fotos e descrição: escolha, regras do canal, envio direto e memória do que já subiu | M | 06a, CAT-10b | ERP |
| [MKT-06d](../../stories/MKT-06d-publicar-e-acompanhar-a-moderacao.md) | Publicar e acompanhar a moderação: prévia com quanto sobra, confirmação, sem publicar duas vezes, vínculo nascido, "Em revisão no canal" e "Reprovado" | M | 06b, 06c, MKT-00g2, 00h | ERP |
| [MKT-06e](../../stories/MKT-06e-variacoes.md) | Variações: grade do produto em anúncio com variações ou em família de anúncios | M | 06d | ERP |
| [MKT-06f](../../stories/MKT-06f-editar-pausar-e-encerrar.md) | Editar, pausar, reativar e encerrar; "Alterado no canal" sem sobrescrever calado | M | 06d | ERP |
| [MKT-06g](../../stories/MKT-06g-publicar-em-lote.md) | Publicar em lote a partir de uma seleção de produtos, com teto, retenção e resumo aos Proprietários | M | 06d (06e para grade) | ERP |
| [MKT-06h1](../../stories/MKT-06h1-mercado-livre-categorias-atributos-fotos.md) | Mercado Livre: categorias, atributos, tipos de anúncio, fotos e descrição | M | 06b, 06c, MKT-01a, MKT-01b2 | ERP |
| [MKT-06h2](../../stories/MKT-06h2-mercado-livre-publicar-moderar-editar.md) | Mercado Livre: validar, criar (modelo antigo e novo), conferir sem duplicar, moderação, custo de vender, editar e encerrar | M | 06h1, 06d, 06e, 06f | ERP |
| [MKT-06i](../../stories/MKT-06i-adotar-anuncio-importado.md) | Adotar anúncio importado: ficha criada a partir do canal, edição pelo ERP, sem escrever no canal | M | 06f, 06h2 | ERP |
| [MKT-06z](../../stories/MKT-06z-fechamento-m6-e2e-implantacao.md) | Fechamento do M6: homologação com usuários de teste (modelo antigo e novo), E2E por fluxo e implantação com piloto | P | todas | ERP |

**13 histórias: 12 M e 1 P.** Estimativa: **6 a 8 semanas** com agentes em paralelo. Trilhas: CAT-10a e CAT-10b andam já (não dependem do MKT-01); 06h1 anda junto com 06d depois de 06b e 06c; 06e, 06f e 06g andam em paralelo depois de 06d; 06h2 fecha o conector.

Ordem: **CAT-10a → CAT-10b → MKT-06a → 06b → 06c → 06d → 06e → 06f → 06g → 06h1 → 06h2 → 06i → 06z.**

## 5. Desenho em uma página

```
Produto (CAT-10a/10b): marca, peso, medidas, prazo, descrição, galeria (JPEG)
   │
Ficha do anúncio (06a) por conta ─ Rascunho ─► Pronta ─► Publicando ─► Em revisão no canal ─► Publicado
   │   categoria e atributos (06b)                │            │                         │
   │   fotos e descrição (06c)                    │       Conferindo (sem resposta certa: procura pelo SKU, nunca repete às cegas)
   │   variações (06e)                            │                                      └─► Reprovado (motivo e como corrigir)
   │                                              └─ prévia: preço da tabela da conta (nunca abaixo do mínimo),
   │                                                 estoque publicado (≥ 1), quanto sobra por tipo de anúncio
   │
Publicado ─► anúncio + vínculo (fonte "Publicado pelo sistema") ─► estoque, preço, pedidos, nota, repasse (M1 a M5)
   │
Editar / pausar / reativar / encerrar (06f) · "Alterado no canal" (divergência visível)
Lote (06g): seleção → rascunhos → revisão → "Publicar 37 prontos" (teto, retenção, resumo)
```

**Dados (schema `marketplaces`, só aditivo).** `listing_drafts` (a ficha, auditada, uma por conta, produto e tipo de anúncio), `listing_draft_attributes`, `listing_draft_pictures`, `listing_draft_variations` (06e), `channel_pictures` (memória do que já subiu, por conta) e `category_memory` (categoria do ERP → categoria do canal, por conta). `listings` ganha `origin` (`Imported` ou `PublishedBySystem`) e `draft_id`. **No catálogo de plataforma** (módulo `Platform`, como as outras tabelas de catálogo, A-10): `channel_categories` e `channel_category_attributes`, cache do que o canal publica para todos, sem dado de empresa.

**Contrato do conector (cresce por história).** 06a: capacidades `ListingPublish`, `ListingEdit`, `ListingStatus`, `PictureUpload`, `CategoryPredict`, `ListingValidate` e o perfil de publicação da conta (`GetPublishProfileAsync`: formato das variações e se o canal monta o título). 06b: categoria, atributos, obrigatórios condicionais, tipos de anúncio. 06c: enviar foto e descrição. 06d: validar, criar, procurar por SKU, ler moderação, estimar a tarifa. 06f: editar e mudar situação.

**Fila.** Tipos novos `listing.publish`, `listing.picture`, `listing.update`, `listing.status` (tenant) e `channel.categories` (plataforma). Publicar tem a **prioridade mais baixa** e uma **fatia máxima do orçamento** do aplicativo: um lote de uma empresa nunca atrasa pedido nem estoque de outra (A-1, S-9).

**Permissão.** Ação nova **`marketplaces.publish`** ("Publicar e encerrar anúncio"): publicar, enviar alterações, pausar, reativar e encerrar. Rascunho com `marketplaces.edit`. Encerrar com 2FA no ato. Lote acima do limite de lote da conta fica retido para `marketplaces.approve`. Dados do produto com `catalog.edit`. ([PO] P6-01)

## 6. Perguntas ao PO (com a recomendação)

Também em [duvidas.md](duvidas.md), seção "M6". A recomendação é a premissa adotada nas histórias até a resposta.

| Nº | Pergunta | Recomendação (premissa) | Histórias |
|---|---|---|---|
| P6-01 | Publicar ganha **ação própria** (`marketplaces.publish`) ou cabe em `marketplaces.edit`? | **Ação própria**, nascendo só com o Proprietário (sem seed patch), como a `view_buyer_data`: publicar é oferta pública com preço, e quem vincula ou liga chave não precisa poder publicar. Encerrar com 2FA no ato | 06a, 06d, 06f, 06g |
| P6-02 | Publicar exige a conta com **"Importar pedidos" e "Enviar estoque" ligadas**? | **Sim, as duas.** Sem pedidos importados o canal vende o que o ERP não reservou; sem estoque enviado, o anúncio vende além do disponível. "Enviar preço" desligada só gera aviso ("o preço não acompanha a tabela depois de publicado") | 06d |
| P6-03 | **Anúncio de catálogo** do canal (entrar na página única do produto) no M6? | **Fora do M6**, como história seguinte. Nas categorias que só aceitam catálogo, a ficha diz "Esta categoria só aceita anúncio de catálogo: publique pelo Mercado Livre" com o link. A 06a confere se é piso; se for, entra antes de fechar a frente C | 06b, 06d |
| P6-04 | **Dois anúncios do mesmo produto** na mesma conta (Clássico e Premium)? | **Sim, um por tipo de anúncio** (é prática comum e o piso permite), com a pergunta explícita "Já existe um anúncio Clássico deste produto. Publicar também como Premium?" | 06a, 06d |
| P6-05 | **Adotar um anúncio importado** (feito no canal) para editar o conteúdo pelo ERP? | **Aprovada pelo PO em 14/12/2026: MKT-06i** (depois da 06h2). Pausar, reativar e encerrar valem para qualquer anúncio da conta; a adoção cria a ficha a partir do canal sem escrever nele | 06f |
| P6-06 | A prévia mostra **quanto sobra** por tipo de anúncio (tarifa estimada pelo canal, custo e imposto estimado)? | **Sim.** É o diferencial do produto; o custo só aparece para quem tem `sales.view_cost` | 06d, 06h2 |
| P6-07 | **Tetos do lote**: quantos por envio e por dia por conta? | **50 por envio e 200 por dia por conta**, parâmetros com teto; acima do limite de lote da conta (MKT-00g2), o lote fica retido para `marketplaces.approve`; resumo diário por e-mail aos Proprietários | 06g |
| P6-08 | Produto **sem estoque** ou feito **sob encomenda** (fábrica) pode ser publicado? | **Não no M6**: estoque publicado precisa ser 1 ou mais. "Vender sob encomenda" (quantidade fixa com prazo de fabricação) vira pendência registrada, porque vende o que não existe | 06d |
| P6-09 | **Marca** como tabela (cadastro de marcas) ou texto livre? | **Tabela simples de marcas** por empresa, com busca e criação no próprio campo, e a opção explícita "Sem marca" (evita "Ferrax" e "FERRAX" virando duas) | CAT-10a |
| P6-10 | Peso e medidas **obrigatórios** no cadastro? | **Opcionais no cadastro, obrigatórios só para publicar** (a ficha mostra a pendência com "Completar no produto"); empresa que não vende em canal não ganha campo obrigatório | CAT-10a, 06b |
| P6-11 | A descrição de venda é **só texto simples**? | **Sim** nesta fase: é o que o canal aceita; formatação para a loja própria fica para quando ela existir | CAT-10a, 06c |
| P6-12 | **Encerrar** pede 2FA no ato? | **Sim**: é definitivo no canal (perde o histórico de vendas e a reputação do anúncio) | 06f |

## 7. Revisão adversarial (12/12/2026), aplicada às histórias

Feita depois da primeira versão das histórias, com cinco olhares: segurança, multi-tenant, dinheiro, LGPD e limites do canal. Cada achado tem a decisão e a história que mudou (Change Log 0.2 de cada uma).

### 7.1 Segurança

| # | Achado | Decisão | Histórias |
|---|---|---|---|
| R-01 | **Imagem maliciosa** (poliglota, bomba de descompressão, SVG com script, EXIF com GPS) indo para o canal com o nome da empresa | A galeria usa o `AttachmentService` como a foto de hoje: tipo pelo conteúdo, SVG recusado, metadados regravados, antivírus, limite de pixels pelo cabeçalho. Só foto **limpa** vai ao canal; pendente de antivírus não entra na ficha | CAT-10b, 06c |
| R-02 | **URL pública** de foto (para o canal baixar) expõe arquivo da empresa e abre caminho de SSRF se o ERP aceitar URL de fora | O ERP **nunca** publica URL de foto e **nunca** baixa imagem de URL informada por pessoa ou pelo canal. Foto vai ao canal por envio direto dos bytes, lidos do armazenamento dentro do job | 06c, 06h1 |
| R-03 | Texto do canal (nome de categoria, atributo, motivo de moderação) mostrado no ERP | Entrada não confiável: limpa, cortada, sem HTML, nunca vira link (exceto "Ver no canal", só `https` no host do canal, S-11) | 06b, 06d, 06h1, 06h2 |
| R-04 | **Publicação em massa como arma** (conta comprometida publicando centenas de anúncios a preço baixo, ou encerrando tudo) | Nada abaixo do mínimo nem sem mínimo; teto por envio e por dia; lote acima do limite retido para `approve`; encerrar com 2FA e teto; resumo diário aos Proprietários; trilha de auditoria por ficha | 06d, 06f, 06g |
| R-05 | **Publicar duas vezes** por nova tentativa depois de uma resposta perdida (o canal fecha duplicado e a conta perde reputação) | Criar **nunca** é repetido sozinho: sem resposta certa, a ficha vai a "Conferindo" e o ERP procura o anúncio pelo SKU e pela chave da tentativa; só uma pessoa manda tentar de novo, e a nova tentativa confere de novo antes | 06d, 06h2 |
| R-06 | IDOR: ficha, conta, produto, foto ou categoria de outra empresa ou de outra conta | 404 igual ao de inexistente; foto só se for do produto da ficha (ou do pai); conta só da rota; teste de IDOR em toda rota nova | todas |

### 7.2 Multi-tenant

| # | Achado | Decisão | Histórias |
|---|---|---|---|
| R-07 | **Cache comum envenenado**: categorias e atributos guardados no catálogo, lidos por todas as empresas | Só um job de plataforma escreve, com a credencial do aplicativo; **nunca** a partir da resposta de uma conta de empresa; texto limpo e cortado; teto de tamanho por categoria. O que é por conta (tipos de anúncio disponíveis, obrigatórios condicionais) nunca vai ao cache comum | 06b, 06h1 |
| R-08 | Um lote de uma empresa ocupando a fila do aplicativo | Publicar é a menor prioridade, com fatia máxima do orçamento do aplicativo e lote máximo por execução, com rodízio entre contas (A-1, S-9) | 06d, 06g |
| R-09 | Job sem `tenantId` | Todo job de ficha recebe `tenantId`; o job de categorias é de plataforma e não toca banco de empresa | 06a, 06b |
| R-10 | Módulo desligado ou conta pausada no meio de uma publicação | Nada sai; a ficha fica como está ("Aguardando a conta"); caso novo na varredura "módulo desligado, nada muda" (A-13) | 06a, 06d |

### 7.3 Dinheiro

| # | Achado | Decisão | Histórias |
|---|---|---|---|
| R-11 | Preço da publicação digitado na ficha fugiria da tabela e do mínimo | A ficha **não tem preço**: o preço é o alvo da tabela da conta (MKT-00h), conferido com o mínimo na hora de publicar; sem mínimo, não publica (S-4) | 06a, 06d |
| R-12 | Tipo de anúncio muda a tarifa sem o lojista ver | A prévia mostra a tarifa estimada pelo canal e quanto sobra por tipo; estimativa nunca gera lançamento; a tarifa real continua vindo do pedido (MKT-00l) | 06d, 06h2 |
| R-13 | Estoque publicado na criação acima do disponível | A quantidade é o estoque publicado (disponível menos a reserva de segurança, kit pelo menor componente), 1 ou mais; Full fora | 06d |
| R-14 | Moeda | Só real; outra moeda é recusada pelo conector | 06h2 |

### 7.4 LGPD

| # | Achado | Decisão | Histórias |
|---|---|---|---|
| R-15 | Foto com pessoa, ou com GPS no EXIF | Metadados regravados sempre; excluir foto apaga o arquivo do armazenamento (a cópia no canal fica: a ajuda e a confirmação dizem isso) | CAT-10b |
| R-16 | Descrição ou título com telefone, e-mail ou endereço pessoal do vendedor | Aviso não bloqueante na ficha ("A descrição tem um telefone: o canal pode moderar o anúncio"); nada do comprador entra na ficha; a ficha é auditada como qualquer cadastro | CAT-10a, 06c |
| R-17 | Fila e log com conteúdo da ficha | A fila leva só ids (esquema do `payload` da MKT-00d1); texto da ficha nunca vai a log | 06a |

### 7.5 Limites do canal

| # | Achado | Decisão | Histórias |
|---|---|---|---|
| R-18 | Números do canal no núcleo | Tamanho de título, fotos por anúncio e por variação, teto de variações, condições por User Product, tamanho de atributo, prazo de fabricação: **no conector ou nos dados da categoria**, nunca no núcleo | 06b, 06c, 06e, 06h1 |
| R-19 | Vendedor muda para o modelo novo (User Products) entre a prévia e a publicação | O perfil de publicação é relido na execução; recusa do canal por formato vira "O formato da sua conta no canal mudou: refaça a prévia", sem nova tentativa | 06a, 06e, 06h2 |
| R-20 | Aviso de moderação perdido | Além do aviso `items`, uma conferência diária dos anúncios publicados pelo ERP que estão "Em revisão no canal" | 06d |
| R-21 | Produto muda depois de publicado (nome, foto, descrição) | Nada é enviado sozinho além de estoque e preço (chaves); a ficha mostra "O produto mudou depois de publicado: revisar a ficha" | 06f |
| R-22 | Edição no painel do canal sobrescrita pelo ERP | "Alterado no canal" com o que mudou; a pessoa escolhe "Trazer para a ficha" ou "Reenviar a ficha" | 06f |
| R-23 | Regras de edição do canal (título com vendas, tipo uma vez) | O conector devolve o que pode ser editado; a tela trava o campo com o motivo; recusa do canal é estado, não falha | 06f, 06h2 |

### 7.6 O que a revisão não fechou

- Os pontos sem número oficial do 08 §10 (descrição máxima, publicação por dia, duplicado em sequência): ficam na MKT-06z, com usuário de teste.
- A confirmação de que o piso da seção 3 vale linha por linha: é o primeiro critério da MKT-06a, antes de codar.
- As perguntas P6-01 a P6-12.
