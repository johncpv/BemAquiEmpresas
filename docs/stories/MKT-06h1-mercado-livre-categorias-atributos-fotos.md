# MKT-06h1 — Mercado Livre: categorias, atributos, tipos de anúncio, fotos e descrição

| Campo | Valor |
|---|---|
| ID | MKT-06h1 |
| Título | O conector do Mercado Livre implementa a parte de leitura e preparo da publicação: perfil da conta (modelo antigo ou novo), preditor e árvore de categorias, atributos e obrigatórios condicionais, tipos de anúncio da conta, mapa dos atributos neutros (marca, código de barras, SKU, embalagem, condição, garantia, prazo), envio direto de foto e descrição em texto simples, com os números transcritos do 08 para a tabela de limites |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio |
| Status | Done (14/12/2026) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §2, §5 e §7 (R-02, R-03, R-07, R-18, R-19) · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §2 a §6 e §8 · [achados do Mercado Livre](../integracoes/marketplaces/07-achados-mercado-livre.md) §1 (escopos) e §3 (limites) · MKT-01a (conector e limites), MKT-01b2 (acesso do aplicativo) · MKT-06a, 06b, 06c |
| Dependências | MKT-06b, MKT-06c, MKT-01a, MKT-01b2 (acesso do aplicativo para o job de plataforma) |
| Bloqueia | MKT-06h2 |
| Repositórios | ERP |
| Ordem | 10 do M6 (pode andar junto com a 06d depois de 06b e 06c) |

## User story
Como **dono de uma loja que vende no Mercado Livre**, quero **que o sistema fale a língua do Mercado Livre (categorias, ficha técnica, Clássico e Premium, fotos, descrição)**, para **preparar o anúncio no ERP como eu faria no painel do canal, sem errar campo**.

## Contexto (conferido no código em 12/12/2026)
- O conector (`src/Modules/Marketplaces/BemAqui.Marketplaces.Infrastructure/Connectors/MercadoLivre/`) chama só `https` nos hosts fixos (`MercadoLivreConnector.cs:23-53`, `IsAllowedApiUri` em `:315`), sem seguir redirecionamento, com corpo de resposta limitado; todo número do canal mora em `MercadoLivreLimits.cs` com fonte e data (`:5-40`), e o que a página não traz leva `NotDocumented`.
- O acesso do aplicativo para job de plataforma já existe (`RequestAppAccessAsync`, `MarketplaceConnector.cs:560`; usado em `Application/Notices/AppMissedNotices.cs:128`, MKT-01b2).
- Escopos do aplicativo: `offline_access read write` ([07](../integracoes/marketplaces/07-achados-mercado-livre.md) §1): `write` já cobre publicar; a MKT-06z confere com usuário de teste.
- A leitura pública de 12/12/2026 ([08](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md)) traz: preditor `GET /sites/MLB/domain_discovery/search` (limite 1 a 8), `GET /categories/{id}` (com `listing_allowed`, `status`, `max_title_length`, `max_pictures_per_item`, `max_pictures_per_item_var`, `max_variations_allowed`), `GET /categories/{id}/attributes` (`value_type`, unidades, etiquetas, `value_max_length`), `POST /categories/{id}/attributes/conditional`, `GET /categories/{id}/sale_terms`, `GET /users/{id}/available_listing_types?category_id=`, a etiqueta `user_product_seller` em `GET /users/{id}`, `POST /pictures/items/upload` (multipart), `POST /items/{id}/description` (`plain_text`), os atributos `SELLER_SKU`, `GTIN`, `BRAND`, `SELLER_PACKAGE_HEIGHT/WIDTH/LENGTH/WEIGHT`, `ITEM_CONDITION`, `MANUFACTURING_TIME`, `WARRANTY_TYPE` e `WARRANTY_TIME`, e as etiquetas de domínio só de catálogo.

## Critérios de aceite

### Limites e fontes
1. **Dado** a tabela `MercadoLivreLimits`, **quando** esta história entra, **então** ganha, com fonte (P1 a P13 do 08) e data 12/12/2026: formatos de foto (JPG, PNG), tamanho máximo (10 MB), menor lado mínimo (500 px), recomendado (1200), sugestões do preditor (3), faixa do prazo de fabricação (0 a 60), garantia mínima de recondicionado (90 dias), unidades da embalagem (cm, g inteiro), termos proibidos no título ("estoque"); o tamanho da descrição e o limite de publicações ficam `NotDocumented` com valor inicial prudente (descrição 5.000; publicações conforme a 06g) (teste: unidade conferindo que toda linha tem fonte ou a marca).

### Perfil da conta (R-19)
2. **Dado** `GetPublishProfileAsync`, **quando** o conector lê `GET /users/{id}` com o token da conta, **então** devolve `ListingPerVariation` e `ChannelAssignsTitle = true` quando a conta tem a etiqueta `user_product_seller`, e `InListing` com `ChannelAssignsTitle = false` quando não tem; resposta sem a lista de etiquetas é tratada como modelo antigo **e** a 06h2 trata a recusa por formato (teste: contrato com respostas gravadas ou montadas dos dois perfis).

### Categorias e atributos
3. **Dado** o job de plataforma `channel.categories`, **quando** pede uma categoria, **então** usa o acesso do **aplicativo** (nunca token de conta), lê `GET /categories/{id}` e `GET /categories/{id}/attributes`, traduz para o tipo neutro (folha, publicação permitida = `listing_allowed` e `status = enabled`, ajustes, só catálogo pelas etiquetas `catalog_only_restricted` e `opt_obey`), descarta `read_only`, marca `hidden` e `inferred`, e devolve as etiquetas numa lista fechada; id com forma diferente de `^MLB[0-9]{1,12}$` (categoria) ou `^[A-Z0-9_]{1,40}$` (atributo) é descartado com registro (teste: contrato; malformados).
4. **Dado** `PredictCategoryAsync`, **quando** a ficha pede sugestões, **então** chama o preditor com o título (cortado a 200, sem caracteres de controle) e o token da conta, `limit=3`, e devolve categoria, domínio e caminho; resposta vazia é "Nenhuma sugestão: escolha na árvore" (teste: contrato).
5. **Dado** `ValidateListingAsync` no modo de conferência de obrigatórios, **quando** a ficha pede, **então** chama `POST /categories/{id}/attributes/conditional` com a ficha montada e devolve os obrigatórios condicionais (`required_attributes`); sem resposta, a ficha mostra "Não deu para conferir os obrigatórios condicionais: tente de novo" e **não** fica "Pronta" (teste: contrato).
6. **Dado** `ListListingTypesAsync`, **quando** a ficha pede, **então** lê os tipos disponíveis **para a conta e a categoria** e devolve id e nome de tela ("Clássico" para `gold_special`, "Premium" para `gold_pro`, "Grátis" para `free`), nunca pelo cache comum (R-07) (teste: contrato).

### Mapa dos atributos neutros
7. **Dado** o mapa do conector, **quando** a ficha técnica é montada, **então** o conector declara: SKU → `SELLER_SKU` (nunca `seller_custom_field`); código de barras → `GTIN`; marca → `BRAND`; peso → `SELLER_PACKAGE_WEIGHT` (gramas inteiros, texto numérico sem unidade); altura, largura e comprimento → `SELLER_PACKAGE_HEIGHT/WIDTH/LENGTH` (cm, texto numérico sem unidade), **exigidos** quando a conta envia pelo Mercado Envios 2 mesmo sem a etiqueta `required`; condição → `ITEM_CONDITION` (novo, usado, recondicionado conforme os valores da categoria); garantia → `sale_terms` `WARRANTY_TYPE` e `WARRANTY_TIME` lidos de `/categories/{id}/sale_terms`; prazo → `MANUFACTURING_TIME` em dias, sempre enviado (0 quando o produto não tem prazo e a pessoa confirmar "Pronto para despachar") (teste: unidade das conversões com os exemplos do 08 §3; arredondamento do peso).

### Fotos e descrição (R-02)
8. **Dado** `UploadPictureAsync`, **quando** a fila envia uma foto, **então** o conector faz `POST /pictures/items/upload` multipart com os bytes recebidos (JPEG ou PNG, até 10 MB; outro tipo é recusado **antes** da chamada como `Rejected("format")`), lê só o `id` da resposta (forma conferida) e descarta as URLs devolvidas (nunca guardadas nem mostradas); o conector **não** tem caminho de foto por `source` (teste: contrato; arquitetura sem `source` no conector).
9. **Dado** `SetDescriptionAsync`, **quando** a fila envia, **então** `POST /items/{id}/description` com `plain_text` (quebras como `\n`), e `PUT` quando já existe; recusa vira `Rejected` com a mensagem limpa (teste: contrato).

### Erros, segurança e limites
10. **[Segurança]** **Dado** qualquer resposta destas chamadas, **quando** chega, **então** o corpo é limitado (o teto de hoje do conector), texto do canal é limpo e cortado (nome 120, valor 255, mensagem 500), sem HTML, e nenhuma URL do canal é devolvida ao núcleo além do "Ver no canal" já conferido (S-11) (teste: respostas montadas malformadas e enormes).
11. **Dado** 429, 401 e 403 do canal nestas chamadas, **quando** acontecem, **então** viram os erros neutros de hoje (`RateLimitedError`, `UnauthorizedError`, `AppUnauthorizedError`) com a classificação da MKT-01a; o preditor e o job de categorias contam na fatia de orçamento do M6 (teste: contrato).
12. **Dado** os testes de contrato, **quando** rodam, **então** usam respostas **montadas** a partir dos exemplos públicos (sem dado real) até a MKT-06z gravar as reais saneadas, como no M1 (teste: varredura de dado real nas respostas).

## Regras de negócio e técnicas
- **Nada do Mercado Livre fora da pasta do conector** (teste de arquitetura de hoje).
- **Cache comum só pelo acesso do aplicativo** (R-07); o que é por conta usa o token da conta e não vai ao cache.
- **Foto só por bytes** (R-02); URLs do canal descartadas.
- **Todo número com fonte** na tabela de limites; o que falta fica marcado.

## O que muda
- **Conector:** `MercadoLivreConnector.Publish.cs` (perfil, preditor, categoria, atributos, condicionais, tipos, foto, descrição), mapa de atributos, linhas novas em `MercadoLivreLimits`.
- **Capacidades declaradas:** `CategoryPredict`, `ListingValidate` (parte de conferência), `PictureUpload`.
- **Testes de contrato:** `MercadoLivrePublishContractTests` com respostas montadas.

## Plano de testes
- **Unidade:** conversões de unidade; mapa de atributos; tradução das etiquetas; formas de id.
- **Contrato (respostas montadas):** perfil nos dois modelos; categoria folha, não folha, migrada, só catálogo; atributos com todos os tipos; condicionais; tipos de anúncio; foto aceita e recusada; descrição; erros 429, 401, 403; malformados.
- **Arquitetura:** nome do canal só na pasta; sem `source` de foto.

## Fora do escopo
- Criar, editar, pausar e encerrar, moderação e custo de vender: **MKT-06h2**.
- Tabela de medidas de moda, compatibilidades de autopeças, anúncio de catálogo.

## Riscos
- A página "Custos por vender" e o tamanho da descrição não foram lidos: ficam marcados e a MKT-06z confere.
- Etiqueta `user_product_seller` ausente na resposta de uma conta já migrada: a recusa por formato na 06h2 cobre.
- Revisão de segurança (B2): o "descrição já existe" é reconhecido por trecho do código de erro (`already`/`exist`), o que é frágil. A MKT-06z casa o código exato com a resposta gravada.
- Revisão de segurança (B7): o GET da ficha que grava pedido de leitura na fila é um padrão que já existia (MKT-06b), não foi criado aqui. A espera depois de uma falha (M1) limita o efeito.

## Perguntas [PO]
- Nenhuma nova.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do plano do M6 e da leitura pública de publicação do Mercado Livre (08), com o contexto conferido no código. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): cache comum só pelo acesso do aplicativo e tipos de anúncio por conta (R-07); foto só por bytes, URLs do canal descartadas (R-02); texto do canal limpo e corpo limitado (R-03); números com fonte na tabela de limites (R-18); perfil por etiqueta da conta (R-19). | Claude |
| 14/12/2026 | 1.0 | Implementada: conector do Mercado Livre com perfil, árvore e atributos (com condições de venda) pelo acesso do aplicativo, preditor, condicionais, tipos de anúncio, foto por bytes e descrição (POST e, se já existe, PUT); custo declarado por chamada (atributos 2, descrição 2) com reserva exata e devolução no job de categorias; obrigatórios condicionais conferidos antes de "Pronta" (opt-in do conector); "Nenhuma sugestão: escolha na árvore." na tela. Sem capacidade nova; publicar segue na MKT-06h2. | Claude |
| 15/12/2026 | 1.1 | Revisão de segurança: leitura por conta que falhou não volta à fila pelo GET da ficha por 15 min (`Marketplaces:Specs:FailedReadCooldownMinutes`), salvo se a ficha mudou depois da falha (M1); fim de texto `\z` nos ids (B1); medidor nas leituras de categoria (B3); lote do job para no primeiro acesso do aplicativo recusado (B4); o que é por conta recusado com o acesso do aplicativo (B5); pendência condicional com o nome do cache (B6). B2 e B7 registrados em Riscos. | Claude |
