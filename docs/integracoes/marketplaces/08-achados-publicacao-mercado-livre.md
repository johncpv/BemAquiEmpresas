# Marketplaces: achados da leitura pública sobre publicar anúncio no Mercado Livre (base do MKT-06)

Parte do [plano de marketplaces](00-plano.md), do épico [MKT-06](06-epicos-outros-canais.md#mkt-06--publicar-anúncio) e do [plano do M6](09-publicar-anuncio.md). Mesmo método do [07-achados](07-achados-mercado-livre.md): leitura em 12/12/2026 só das páginas públicas da documentação oficial, por requisição HTTP direta (sem login, sem aplicativo, sem usuário de teste, sem credencial). O que a página não diz aparece como **"não documentado — conferir na MKT-06z com usuário de teste"**. Número de blog, fórum ou concorrente não conta. A MKT-06z reconfere tudo antes da implantação, porque estas páginas mudam com frequência (a de "Preço por variação" foi atualizada em 17/09/2026).

## 0. Fontes oficiais lidas

| Código | Página | Última atualização dita pela página |
|---|---|---|
| P1 | https://developers.mercadolivre.com.br/pt_br/publicacao-de-produtos | 09/01/2026 |
| P2 | https://developers.mercadolivre.com.br/pt_br/categorizacao-de-produtos | 29/12/2025 |
| P3 | https://developers.mercadolivre.com.br/pt_br/atributos | 08/06/2026 |
| P4 | https://developers.mercadolivre.com.br/pt_br/trabalhar-com-imagens | 24/03/2026 |
| P5 | https://developers.mercadolivre.com.br/pt_br/descricao-de-produtos | 13/03/2026 |
| P6 | https://developers.mercadolivre.com.br/pt_br/validacoes | 29/12/2025 |
| P7 | https://developers.mercadolivre.com.br/pt_br/validador-de-publicacoes | 30/12/2025 |
| P8 | https://developers.mercadolivre.com.br/pt_br/produto-sincronizacao-de-publicacoes | 21/10/2026 |
| P9 | https://developers.mercadolivre.com.br/pt_br/gerenciar-moderacoes | 30/12/2025 |
| P10 | https://developers.mercadolivre.com.br/pt_br/tutorial-tipos-de-publicacao-y-atualizacao-de-artigos | 01/06/2026 |
| P11 | https://developers.mercadolivre.com.br/pt_br/user-products | 17/06/2026 |
| P12 | https://developers.mercadolivre.com.br/pt_br/preco-variacao | 17/09/2026 |
| P13 | https://developers.mercadolivre.com.br/pt_br/itens-atributos-de-envio-e-dimensoes (perguntas frequentes) | 14/08/2026 |
| P14 | https://developers.mercadolivre.com.br/pt_br/comissao-por-vender (Custos por vender; lida em 17/12/2026, MKT-06h2) | 03/09/2026 |
| F8 | https://developers.mercadolivre.com.br/pt_br/variacoes (já lida no 07) | 29/12/2025 |

## 1. Criar o anúncio

| Item | Valor | Fonte |
|---|---|---|
| Criar | `POST /items` com o token da conta; a descrição **não vai no corpo**: é enviada depois, por `POST /items/{id}/description` | P1, P5 |
| Validar antes de criar | `POST /items/validate` com o mesmo corpo: 204 sem conteúdo quando está certo; 400 com `cause[]` (cada causa com `type` `error` ou `warning`, `code`, `references` e `message`) | P7, P6 |
| Ambiente de teste | Não há sandbox: tudo o que se publica, mesmo com usuário de teste, está em produção | P7 |
| Campos obrigatórios | Categoria (folha, com `listing_allowed = true` e `status = enabled`), preço, moeda, quantidade, tipo de anúncio, condição (`item_condition` como atributo; `condition` em descontinuação) e os atributos obrigatórios da categoria | P1, P3 |
| Modalidade de compra | Só `buy_it_now` | P1 |
| SKU | No atributo `SELLER_SKU`, nunca em `seller_custom_field` | P1, F8 |
| Garantia | Em `sale_terms` (tipo e tempo), lidos de `/categories/{id}/sale_terms`; recondicionado exige garantia de 90 dias ou mais | P1 |
| Prazo de fabricação | `MANUFACTURING_TIME` em `sale_terms`: inteiro em dias; **ausente ou nulo bloqueia a publicação** em ME2 com dimensões do pacote; 0 = disponível na hora; até 60 dias; não vale para Flex nem Full | P13, P8 |
| Quantidade zero | Só no Full nasce pausado (`out_of_stock`); fora dele: não documentado — conferir na MKT-06z | P1 |
| Item recém-criado fechado em minutos | Causa mais frequente: **duplicado** de um item da mesma conta, ou filtro de imagem; o canal pode criar outro id no lugar | P13 |
| Canal de venda | Array `channels` (o atributo `EXCLUSIVE_CHANNEL` saiu) | P1 |

## 2. Título

| Item | Valor | Fonte |
|---|---|---|
| Tamanho | Por categoria, no campo `max_title_length` de `/categories/{id}` | P1 |
| Regras | Produto + marca + modelo + especificação; sem frete, parcelamento, devolução, condição, cor (use variação); **a palavra "estoque" faz o anúncio ser moderado**; marca de terceiro só como compatibilidade ("para" ou "compatível com") | P1 |
| Editar | Só **sem vendas** (`sold_quantity = 0`) | P8 |
| Modelo novo (User Products) | **O título não é enviado**: o canal monta; o vendedor envia `family_name` (obrigatório), que entra no cálculo da família | P1, P12 |

## 3. Categoria e atributos

| Item | Valor | Fonte |
|---|---|---|
| Preditor | `GET /sites/{site}/domain_discovery/search?q=` (título no idioma do site; `limit` 1 a 8, padrão 4; o canal recomenda 3); devolve domínio, categoria e atributos | P2 |
| Árvore | `GET /sites/{site}/categories` e `GET /categories/{id}`; dump completo disponível para quem não usa o preditor | P2 |
| Categoria migrada | Aviso 382 `item.category_id.migrated`: o canal troca a categoria sozinho | P6 |
| Atributos da categoria | `GET /categories/{id}/attributes`; `value_type`: string, number, number_unit (com unidades permitidas), list, boolean e outros; `value_max_length` (255 nos casos citados) | P3, P6 |
| Etiquetas que importam | `required`; `new_required` (só para novo); `conditional_required` (confirmar por `POST /categories/{id}/attributes/conditional` com o item inteiro); `allow_variations` e `variation_attribute`; `defines_picture`; `hidden`; `read_only` (não se envia); `inferred` (não se muda); `catalog_listing_required` | P3 |
| Obrigatório não pode ser "N/A" | Atributo `required` não aceita "não se aplica"; `value_id = -1` com `value_name` preenchido é ignorado | P3 |
| Atributos que só afetam a posição | `/categories/{id}/technical_specs/input`; anúncio incompleto ganha a etiqueta `incomplete_technical_specs` e perde exposição | P3 |
| Dimensões do pacote | `SELLER_PACKAGE_HEIGHT`, `_WIDTH`, `_LENGTH` em **cm** e `SELLER_PACKAGE_WEIGHT` em **gramas inteiros**, como texto numérico **sem unidade**; obrigatórios em ME2 `cross_docking` e `xd_drop_off` mesmo sem a etiqueta `required`, e a exigência cresce; o canal recusa medida irreal (pequena demais); ME1 usa `shipping.dimensions` | P3, P13 |
| Identificador | GTIN como atributo; pode ser `conditional_required` | P3 |
| Domínios só de catálogo | Etiquetas `catalog_only_restricted` e `opt_obey`: o domínio exige anúncio de catálogo | P1 |

## 4. Tipo de anúncio

| Item | Valor | Fonte |
|---|---|---|
| Tipos | `free`, `gold_special`, `gold_pro` (variam por site); disponíveis por conta e categoria em `GET /users/{id}/available_listing_types?category_id=` | P10 |
| Troca | O tipo **só pode ser alterado uma vez** | P8 |
| Duração | `gold_special` e `gold_pro` sem prazo; pausam com estoque 0 e voltam sozinhos | P10 |
| Fotos | `gold_special` exige foto (validação 173) | P6 |
| Custo de vender | `GET /sites/MLB/listing_prices?price=&currency_id=BRL&category_id=` devolve uma lista por tipo de anúncio com `listing_type_id`, `currency_id` e `sale_fee_amount` (com o detalhe em `sale_fee_details`); o conector usa só `sale_fee_amount` em real, arredondado a 2 casas, como estimativa (nunca vira lançamento) | P14 |

## 5. Fotos

| Item | Valor | Fonte |
|---|---|---|
| Formatos | JPG, JPEG e PNG (**WebP não aparece**) | P4 |
| Tamanho do arquivo | Até 10 MB | P4 |
| Dimensões | Mínimo 500 × 500 px (menor fica como está, não é ampliada); recomendado 1200 × 1200; acima de 1920 × 1920 é reduzida; largura acima de 800 px liga o zoom | P4 |
| Quantidade | `max_pictures_per_item` e `max_pictures_per_item_var` da categoria; acima, erro 201 | P4, P6 |
| Envio sem URL pública | `POST /pictures/items/upload` (multipart, só dados diretos) devolve o `id` da foto; depois o anúncio usa `{"id": ...}` | P4 |
| Envio por URL | Campo `source`; o canal baixa; anúncio fica pausado em `picture downloading pending` até baixar; trocar a imagem pede **outro nome** de arquivo | P4, P8 |
| Ordem | A ordem do array é a ordem de exibição; para acrescentar, reenviar os ids que ficam mais os novos | P4 |
| Moderação de imagem | Etiquetas `poor_quality_picture` e `poor_quality_thumbnail` (anúncio ativo, perde exposição); moderação própria de imagens | P1, P9 |

## 6. Descrição

| Item | Valor | Fonte |
|---|---|---|
| Formato | Só **texto simples** (`plain_text`): sem fonte, tamanho nem negrito; quebra de linha com `\n` | P5 |
| Envio | Depois de criar o anúncio, `POST /items/{id}/description`; troca por `PUT` | P5 |
| Tamanho máximo | não documentado — conferir na MKT-06z | P5 |

## 7. Situações, moderação e edição

| Item | Valor | Fonte |
|---|---|---|
| Situações | `payment_required`; `under_review` (`warning`: ativo com correção pendente, vira `waiting_for_patch` em 2 dias; `waiting_for_patch`: oculto até corrigir; `held`: revisão manual; `pending_documentation`: denúncia de marca; `forbidden`: cancelado por moderação, só pode ser excluído); `paused` (`out_of_stock`, `paused_by_seller`, `picture downloading pending`, `moderation_penalty`); `closed`; `inactive` | P8, P9 |
| Motivo e solução | `GET /moderations/last_moderation/{id}-ITM`: `wordings` com `REASON` (motivo) e `REMEDY` (como corrigir); anúncio removido sem volta traz só o `REASON`; o id da moderação deixa de existir quando ela é resolvida | P9 |
| Achar os moderados | `GET /users/{id}/items/search?status=pending`; também os pausados por "alteração incomum de preço" e os ativos com moderação de imagem | P9 |
| Pausar e reativar | `PUT /items/{id}` com `status` `paused` ou `active`; `paused_by_seller` não volta sozinho quando entra estoque, `out_of_stock` volta | P8 |
| Encerrar | `status = closed`: **definitivo**, não volta a ativo; o caminho é republicar (cria outro anúncio) | P8 |
| Com vendas não se muda | Título, modalidade de compra e meios de pagamento | P8 |
| Ativo pode mudar | Quantidade, preço (pela API de preços), vídeo, fotos, descrição e envio | P8 |
| Preço só no `PUT /items` | Desde 18/03/2026, `PUT` só com `price` é recusado (400); junto com outros campos, o preço é ignorado com aviso (já tratado na MKT-01d) | P8 |
| Modelo novo: edição propagada | O canal replica de forma assíncrona, para todos os anúncios do mesmo User Product, título, `family_name`, atributos, fotos, domínio, condição e quantidade | P11 |

## 8. Variações e o modelo novo (User Products)

| Item | Valor | Fonte |
|---|---|---|
| Modelo antigo | Um anúncio com `variations[]`; cada variação com `attribute_combinations` (atributos com `allow_variations`), estoque, fotos e `SELLER_SKU` próprios; **mesmo preço** para todas | F8, P11 |
| Teto | 100 variações por anúncio (250 em Moda, Acessórios para celulares e Autopeças), `max_variations_allowed` | P2 |
| Modelo novo | **Ativado por vendedor, aos poucos**: o vendedor com a etiqueta `user_product_seller` (em `GET /users/{id}`) **não consegue mais publicar no modelo antigo** (400) | P12 |
| Como se publica no novo | Um anúncio **por variação**, todos com o mesmo `family_name`, domínio e condição; o canal agrupa pela família (atributos `PARENT_PK` iguais, `CHILD_PK` variando); o array `variations` deixa de existir; o título é do canal | P11, P12 |
| Condições de venda | Até 30 anúncios por User Product (preços e tipos diferentes para a mesma variação) | P12 |
| O que o integrador deve mostrar | Agrupar por família e por User Product, mostrar `family_name` e `user_product_id`, travar a edição do título e permitir a do `family_name` | P12 |
| Teste | Usuário de teste precisa ser habilitado por formulário para o modelo novo | P11, P12 |

## 9. O que muda nas histórias

| História | O que a leitura fixa |
|---|---|
| CAT-10a | Peso em gramas inteiros e dimensões em cm da **embalagem** (não do produto); prazo de fabricação em dias (0 a 60) |
| CAT-10b | A galeria precisa entregar **JPEG ou PNG**, 500 px ou mais no menor lado (1200 recomendado), até 10 MB: hoje a tela grava WebP primeiro |
| MKT-06a | O contrato neutro não pode assumir título enviado pelo vendedor nem variações num anúncio só: o **formato da publicação é por conta** (o vendedor muda de modelo sem avisar) |
| MKT-06b | Cache de categorias e atributos é dado do canal, igual para todas as empresas; `conditional_required` só se resolve chamando o canal com o item inteiro; tipos de anúncio são por conta e categoria (não vão para o cache comum) |
| MKT-06c | Foto por envio direto (multipart), nunca por URL pública; descrição em texto simples enviada depois da criação |
| MKT-06d | Validar no canal antes de criar; criação sem resposta certa pode virar **duplicado** (e o canal fecha duplicados): nunca repetir às cegas; moderação com motivo e solução |
| MKT-06e | Dois formatos de variação; teto de variações; família no modelo novo |
| MKT-06f | Título travado com vendas; tipo de anúncio troca uma vez; encerrar é definitivo; `paused_by_seller` não volta com estoque |
| MKT-06h1, 06h2 | Endereços, campos e códigos desta leitura, transcritos para o conector e conferidos com usuário de teste na MKT-06z |

## 10. Fica para a MKT-06z (com usuário de teste)

Tamanho máximo da descrição; o que acontece ao criar com quantidade zero fora do Full; conferir com a conta de teste o valor de `sale_fee_amount` contra o painel (custos por vender lidos em P14); limite de publicações por dia ou por conta (não encontrado); lote máximo e taxa das chamadas de publicação; tempo típico da revisão do canal; se `POST /items/validate` consome a mesma cota; como o canal responde a dois `POST /items` iguais em sequência (duplicado aceito, recusado ou fechado depois); o caminho de publicação de um vendedor de teste habilitado no modelo novo.
