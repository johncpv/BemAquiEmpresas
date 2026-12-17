# MKT-06h2 — Mercado Livre: validar, criar, conferir sem duplicar, moderação, custo de vender, editar e encerrar

| Campo | Valor |
|---|---|
| ID | MKT-06h2 |
| Título | O conector do Mercado Livre implementa a escrita da publicação: validar (`/items/validate`), criar no modelo antigo (com variações) e no novo (um anúncio por variação, com nome do grupo), procurar pelo SKU para a conferência sem duplicar, ler a moderação com motivo e solução, estimar o custo de vender por tipo de anúncio, editar só o que mudou dentro das travas do canal, pausar, reativar e encerrar |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio |
| Status | Done (17/12/2026; P6-06 decidida em 13/12/2026) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §2, §5 e §7 (R-03, R-05, R-12, R-14, R-19, R-20, R-23) · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §1, §2, §4, §7, §8 e §10 · MKT-01c (situações e variações lidas), MKT-01d (preço pela API de preços) · MKT-06d, 06e, 06f, 06h1 |
| Dependências | MKT-06h1, MKT-06d, MKT-06e, MKT-06f |
| Bloqueia | MKT-06z |
| Repositórios | ERP |
| Ordem | 11 do M6 |

## User story
Como **dono de uma loja que vende no Mercado Livre**, quero **publicar, corrigir, pausar e encerrar anúncios do Mercado Livre pelo sistema, com a mesma segurança dos outros envios**, para **não precisar abrir o painel do canal no dia a dia**.

## Contexto (conferido no código em 12/12/2026)
- O conector já lê anúncios e variações, traduz situações para o neutro (`Active`, `Paused`, `Closed`, `UnderReview`) e marca situação desconhecida com `ListingNote` (`MarketplaceConnector.cs:198-226`, MKT-01c), e escreve estoque e preço (`MercadoLivreConnector.Writes.cs`, `MercadoLivreWrites.cs`, MKT-01d), com "recusado pelo canal" como estado e a API de preços (o `PUT /items` só com `price` é recusado desde 18/03/2026).
- O aviso `items` já é roteado e reconsultado (MKT-01b); a moderação é lida por `GET /moderations/last_moderation/{id}-ITM` ([08](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §7).
- Busca por SKU existe para os dois campos (`items/search?sku=` e `?seller_sku=`, [07](../integracoes/marketplaces/07-achados-mercado-livre.md) §5); o SKU do ERP vai sempre em `SELLER_SKU`.
- Modelo novo: um anúncio por variação com `family_name`, sem título e sem `variations[]`; vendedor com `user_product_seller` recebe 400 ao publicar no modelo antigo (08 §8).

## Critérios de aceite

### Validar e criar
1. **Dado** `ValidateListingAsync`, **quando** a 06d valida, **então** o conector monta o corpo do modelo da conta e chama `POST /items/validate`: 204 é "sem causa"; 400 traduz cada `cause` (`type` `error` → pendência, `warning` → atenção, `code`, `references` → campo neutro quando o conector reconhece, `message` limpa e cortada a 500) (teste: contrato com as causas 101, 109, 126, 147, 173, 201, 204, 369 e 382 do 08 §1 e §6, montadas).
2. **Dado** `CreateListingAsync` no **modelo antigo**, **quando** cria, **então** envia `title`, `category_id`, `price` (2 casas, `currency_id = BRL`, outra moeda recusada antes), `available_quantity`, `buying_mode = buy_it_now`, `listing_type_id`, `pictures` só por `id`, `attributes` (com `SELLER_SKU`, `ITEM_CONDITION` e a embalagem), `sale_terms` e, com variações, `variations[]` com `attribute_combinations`, `available_quantity`, `picture_ids` e `SELLER_SKU` de cada uma; devolve o id do anúncio e os ids das variações (forma conferida) (teste: contrato; corpo conferido campo a campo).
3. **Dado** `CreateListingAsync` no **modelo novo** (perfil `ListingPerVariation`), **quando** cria cada variação, **então** envia `family_name` (nunca `title`) e um anúncio por variação com os atributos que variam; a resposta traz `user_product_id`, guardado nos dados do conector do anúncio; 400 que indica modelo errado vira `ConflictError("publish_shape_changed")`, que a 06e transforma em "O formato da sua conta no canal mudou: refaça a prévia" (R-19) (teste: contrato com as duas respostas).
4. **[Dinheiro]** **Dado** o preço na criação, **quando** a categoria tem preço mínimo do canal (causa 109) ou o anúncio tem automatização de preço, **então** vira pendência ou `Rejected` com o motivo, nunca ajuste de preço pelo conector; o conector nunca muda o preço que o núcleo mandou (teste: contrato).

### Conferir sem duplicar (R-05)
5. **Dado** `CreateListingAsync` sem resposta (tempo esgotado depois de enviar, conexão caída, 5xx), **quando** acontece, **então** o conector devolve `TransientError` **marcado como "pode ter criado"**, e o núcleo **não repete** (06d CA 7); 4xx de validação devolve `Rejected` com as causas (teste: contrato simulando cada caso).
6. **Dado** `FindListingsBySkuAsync(call, sku, since)`, **quando** a conferência procura, **então** busca `GET /users/{id}/items/search?seller_sku=` (e `sku=` para os antigos), lê os achados em lote (`/items/bulk`) e devolve só os **criados depois de `since`** e do vendedor da conta; no modelo novo, procura pelo SKU de cada variação (teste: contrato com 0, 1 e 2 achados; anúncio de outro vendedor descartado).

### Moderação (R-20)
7. **Dado** um anúncio em `under_review`, `paused` por moderação ou `closed` por moderação, **quando** a leitura traz a situação, **então** o conector traduz para o neutro com a subsituação (`warning` → ativo com correção pendente; `waiting_for_patch` e `held` → em revisão; `pending_documentation` → em revisão com "Documentação pedida pelo canal"; `forbidden` → reprovado sem volta; `picture downloading pending` → em revisão; `moderation_penalty` → reprovado), e `GetModerationAsync` lê `last_moderation` com `REASON` e `REMEDY` e a seção (fotos, categoria, ficha técnica) quando o canal informa (teste: contrato com cada subsituação montada).
8. **Dado** as etiquetas de qualidade (`poor_quality_picture`, `poor_quality_thumbnail`, `incomplete_technical_specs`), **quando** a leitura as traz, **então** viram observações neutras ("Fotos de baixa qualidade: o anúncio perde exposição", "Ficha técnica incompleta") mostradas como "Atenção" na ficha, sem mudar a situação (teste: contrato).

### Custo de vender (P6-06, R-12)
9. **Dado** `EstimateFeesAsync(call, categoria, tipo, preço)`, **quando** a prévia pede, **então** o conector consulta o custo de vender do canal para a categoria, o tipo e o preço e devolve a tarifa estimada em reais (2 casas); o endereço e o formato são lidos da documentação oficial na primeira tarefa desta história e registrados no 08 (a página "Custos por vender" não foi lida em 12/12/2026); sem a leitura ou sem resposta, o conector não declara a operação e a prévia mostra "Tarifa: o canal não informa antes da venda" (teste: contrato).

### Editar, pausar, reativar e encerrar (R-23)
10. **Dado** `EditRules`, **quando** a leitura do anúncio traz `sold_quantity > 0`, a troca de tipo já feita ou o modelo novo, **então** o conector devolve as travas: título travado com vendas, tipo travado depois da troca, título sempre travado no modelo novo (o editável é o nome do grupo) (teste: contrato).
11. **Dado** `UpdateListingAsync` com só os campos que mudaram, **quando** envia, **então** usa `PUT /items/{id}` sem `price` (preço continua pela API de preços da MKT-01d), fotos por `id` na ordem nova, `PUT /items/{id}/description` para a descrição, e, no modelo novo, avisa no retorno que o canal replica a mudança a todos os anúncios do mesmo User Product; resposta 200 com aviso de campo ignorado vira `Rejected` daquele campo (teste: contrato por campo).
12. **Dado** `SetListingStatusAsync`, **quando** pausa, reativa ou encerra, **então** `PUT /items/{id}` com `status` `paused`, `active` ou `closed`; reativar com estoque zero devolve o estado do canal (pausado sem estoque) sem erro; encerrar aceito é definitivo e o conector recusa reativar encerrado antes da chamada (teste: contrato).

### Segurança e erros
13. **[Segurança]** **Dado** qualquer resposta de escrita, **quando** chega, **então** corpo limitado, ids com forma conferida, texto limpo e cortado, link só `https` em `mercadolivre.com.br` (S-11); resposta que traz anúncio de outro vendedor é descartada como falha de integração (teste: respostas malformadas).
14. **Dado** 429, 401, 403 e 5xx nas escritas, **quando** acontecem, **então** seguem a classificação da MKT-01a e a fila de hoje, exceto a criação incerta (CA 5) (teste: contrato).
15. **Dado** os testes de contrato, **quando** rodam, **então** usam respostas montadas a partir dos exemplos públicos até a MKT-06z gravar as reais saneadas; nenhum teste automatizado fala com o canal (teste: varredura de dado real).

## Regras de negócio e técnicas
- **O conector traduz e não decide**: não escolhe preço, não repete criação, não aceita categoria.
- **Preço só pela API de preços** depois de criado (MKT-01d); na criação, vai no corpo.
- **Dois modelos de publicação** escolhidos pelo perfil da conta, nunca por configuração fixa.

## O que muda
- **Conector:** `MercadoLivreConnector.Publish.cs` (validar, criar nos dois modelos, procurar por SKU, moderação, custo, editar, situação), tradução de subsituações, travas; linhas em `MercadoLivreLimits` para as causas e situações.
- **Capacidades declaradas:** `ListingPublish`, `ListingValidate`, `ListingEdit`, `ListingStatus`.
- **Testes de contrato:** `MercadoLivrePublishWriteContractTests`.

## Plano de testes
- **Unidade:** montagem do corpo nos dois modelos; tradução de causas e subsituações; travas.
- **Contrato (respostas montadas):** validar com cada causa; criar nos dois modelos; formato mudou; preço mínimo do canal; criação incerta; procurar com 0, 1 e 2; moderação por subsituação; etiquetas de qualidade; custo; editar por campo; aviso de campo ignorado; pausar, reativar e encerrar; erros; malformados.
- **Arquitetura:** nome do canal só na pasta.

## Fora do escopo
- Anúncio de catálogo e "Publicar no catálogo".
- Promoções e campanhas do canal; republicar encerrado.
- Homologação com usuário de teste: **MKT-06z**.

## Riscos
- Indexação da busca por SKU demorando mais que as conferências: a 06d avisa a pessoa e não repete; a MKT-06z mede o tempo.
- Mudanças frequentes na API (as páginas mudaram em 2026): testes de contrato e a reconferência na MKT-06z.
- Custo de vender sem leitura oficial: a operação só é declarada depois da leitura.

## Perguntas [PO]
- **P6-06** Quanto sobra na prévia com o custo de vender do canal? **Recomendação: sim.**

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do plano do M6 e da leitura pública de publicação do Mercado Livre (08), com o contexto conferido no código. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): criação incerta marcada "pode ter criado" e nunca repetida pelo conector, busca só de anúncios do vendedor criados depois da tentativa (R-05); moderação com subsituações (R-20); custo só declarado com leitura oficial e nunca lançado (R-12); só real (R-14); travas do canal (R-23); formato mudou como conflito (R-19); texto e link do canal conferidos (R-03). | Claude |
| 17/12/2026 | 1.0 | Implementada: `/items/validate` com as causas em PT-BR (validar declara 2 chamadas), criação nos dois modelos com formato que mudou como conflito (`publish_shape_changed`, tratado no núcleo), procura pelo SKU em `seller_sku` e `sku` com lote, moderação por subsituação com motivo e solução, custos por vender (P14, `listing_prices`), edição por campo sem preço (título travado com vendas; no modelo novo, nome do grupo e aviso de replicação), pausar/reativar/encerrar. Etiquetas de qualidade viram observação e evento de saúde "Atenção" (não na tela do rascunho); o tipo já trocado só se sabe pela recusa do canal; moeda fixa em real. Formatos a confirmar na MKT-06z. | Claude |
| 17/12/2026 | 1.1 | Revisão de segurança: 403 numa escrita (situação, edição) é recusa e nunca anúncio removido (M1); procura pelo SKU ordena do mais novo ao mais antigo antes do corte de 20 e aceita o SKU da variação quando o pai não tem (M2); testes de integração do formato que mudou no anúncio único e na família e do custo declarado contra as chamadas reais (M3); só os códigos de formato viram "o formato da sua conta mudou" (M4); SKU vazio não vai na edição (B5); 200 fora da forma na situação é passageira (B7). B6, B8, B9 e B10 e as confirmações de M2 e M4 ficaram como pendências da MKT-06z. | Claude |
