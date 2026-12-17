# MKT-06e — Variações: a grade do produto em anúncio com variações ou em família de anúncios

| Campo | Valor |
|---|---|
| ID | MKT-06e |
| Título | Produto com grade (cor, tamanho) é publicado com as variações escolhidas, no **formato que a conta aceita**: um anúncio com variações (modelo antigo) ou **um anúncio por variação agrupado em família** (modelo novo), cada variação com SKU, código de barras, fotos e estoque próprios, **vinculada** ao seu produto |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio |
| Status | Done (15/12/2026) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §2, §5 e §7 (R-18, R-19) · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §3 e §8 · [achados do Mercado Livre](../integracoes/marketplaces/07-achados-mercado-livre.md) §3 (teto de variações) · CAT-01 (grade), CAT-10b (foto da variação), MKT-00e2 (vínculo por variação), MKT-01c (variações importadas) |
| Dependências | MKT-06d |
| Bloqueia | MKT-06g (grade no lote), MKT-06h2 |
| Repositórios | ERP |
| Ordem | 7 do M6 |

## User story
Como **dono de uma loja de roupa ou de ferragem com medidas**, quero **publicar o produto com todas as cores e tamanhos de uma vez, cada um com o seu estoque**, para **o comprador escolher no anúncio e o sistema baixar o estoque certo**.

## Contexto (conferido no código em 12/12/2026)
- Grade no Catálogo: o pai (`HasVariants`) agrupa e cada variação é um produto com item, código de barras e preço próprios, `VariantOfProductId` e `VariantAttributes` (nome → valor, na ordem da grade) (`src/Modules/Catalog/BemAqui.Catalog.Domain/Catalog.cs:80-90`). **Pai com variação não é vendido**: vende-se a variação.
- O anúncio importado guarda variações (`ListingVariation`, `Listing.cs:186-207`) e o vínculo é por (anúncio, variação) (`ListingLink.cs:24-31`); o estoque e o preço publicados já trabalham por variação (MKT-00g1, 00h, MKT-01d com estoque por origem).
- A ficha (06a) aceita o pai de grade; o perfil da conta diz `VariationShape: InListing | ListingPerVariation` e `ChannelAssignsTitle`.
- No Mercado Livre ([08](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §8): modelo antigo com `variations[]` e `attribute_combinations` (só atributos com `allow_variations`), **mesmo preço para todas**, teto de 100 (250 em algumas categorias); modelo novo com um anúncio por variação, mesmo `family_name`, título do canal, até 30 condições de venda por User Product; o vendedor muda de modelo sem avisar.

## Glossário
- **Atributo da grade:** o nome da variação no ERP (Cor, Tamanho).
- **Atributo de variação do canal:** o atributo da categoria que pode variar (Cor, Tamanho do canal).
- **Família:** no modelo novo, os anúncios do mesmo produto com variações diferentes, agrupados pelo canal.

## Critérios de aceite

### Escolher as variações
1. **Dado** uma ficha de um pai de grade, **quando** abro a seção nova **"Variações"**, **então** vejo todas as variações ativas com os valores, o estoque publicado e o preço de cada uma, marcadas por padrão as que têm estoque publicado ≥ 1; variação sem preço mínimo, abaixo do mínimo ou sem estoque aparece desmarcada com o motivo; pelo menos uma marcada é pendência (teste: integração; Vitest).
2. **Dado** os atributos da grade, **quando** a categoria do canal é escolhida, **então** cada atributo da grade é ligado a um atributo de variação do canal (sugestão por nome normalizado; memória da conta por categoria, como na 06b) e cada valor ao valor da lista do canal (ou texto, se o canal aceitar); valor sem casamento é pendência na variação ("'Grafite' não está na lista de cores do canal: escolha um valor") (teste: unidade do casamento; integração da memória).
3. **Dado** o teto de variações do conector ou da categoria e o teto de condições por produto no modelo novo, **quando** marco mais do que cabe, **então** pendência "Esta categoria aceita até 100 variações por anúncio" (número do canal, R-18) (teste: unidade com dois perfis).

### Dados de cada variação
4. **Dado** cada variação marcada, **quando** a ficha monta o que vai ao canal, **então** cada uma leva: SKU = código do produto da variação, código de barras da variação, ficha técnica do pai mais os atributos que o canal deixa variar (`variation_attribute` na leitura da 06b), **fotos**: as marcadas com o valor da variação (CAT-10b) primeiro e depois as sem marca, dentro do máximo por variação; embalagem da variação ou a do pai (CAT-10a) (teste: unidade da montagem).
5. **[Dinheiro]** **Dado** o formato **anúncio com variações**, **quando** as variações têm preços diferentes na tabela da conta e o conector declara "mesmo preço para todas", **então** a prévia mostra a pendência "Este canal exige o mesmo preço para todas as variações neste formato: as variações custam de R$ 89,90 a R$ 99,90" com as saídas "Publicar só as de R$ 89,90" ou "Ajustar a tabela"; o ERP **nunca** escolhe o preço sozinho nem publica abaixo do mínimo de qualquer variação (teste: integração).

### Publicar nos dois formatos
6. **Dado** o perfil `InListing`, **quando** publico (fluxo da 06d), **então** cria **um** anúncio com as variações; cada variação devolvida pelo canal entra em `listing_variations` e ganha o **vínculo confirmado** (fonte `Published`) com o produto da variação; o estado publicado nasce por variação (teste: integração com o conector de teste).
7. **Dado** o perfil `ListingPerVariation`, **quando** publico, **então** a ficha usa o **nome do grupo** (o canal monta o título), cria **um anúncio por variação** com o mesmo nome do grupo e a mesma ficha técnica do pai, cada um com chave de tentativa própria e a regra de "não publicar duas vezes" da 06d **por variação**; a ficha mostra o progresso "3 de 5 publicadas" e cada anúncio entra vinculado ao produto da variação (teste: integração; criação incerta numa das cinco).
8. **Dado** uma publicação em família em que **parte** das variações falha, **quando** termina, **então** a ficha fica "Publicado em parte: 4 de 5" com o motivo da que falhou e "Tentar de novo só as que faltam" (`marketplaces.publish`); nada do que já foi publicado é repetido (teste: integração).
9. **Dado** a conta que **mudou de formato** entre a prévia e a execução (R-19), **quando** o perfil relido difere, **então** nada é criado e a ficha volta a "Pronta" com "O formato da sua conta no canal mudou: refaça a prévia" (teste: integração trocando o perfil do conector de teste no meio).

### Depois de publicado
10. **Dado** uma variação nova criada no ERP para um produto já publicado, **quando** o evento chega, **então** a ficha mostra "Nova variação no produto: Azul GG" com "Acrescentar ao anúncio" (envio pela 06f), nunca acrescentada sozinha (teste: integração).
11. **Dado** uma variação desativada no ERP, **quando** o evento chega, **então** o estoque publicado dela vai a zero pela regra de hoje (MKT-00g2) e a ficha sugere "Tirar a variação do anúncio" (06f) (teste: integração).

### Segurança e telas
12. **[Segurança]** **Dado** variação de outro produto, de outra empresa ou de outra conta, **quando** marco ou publico, **então** 404 igual ao de inexistente; só variações do pai da ficha entram (teste: integração de IDOR).
13. **Dado** a seção "Variações", **quando** abro, **então** vejo a tabela de variações (valores, ligação ao canal, estoque, preço, fotos, situação) com chips de texto; no celular, cartão por variação; estados de carregando, vazio ("Este produto não tem variações ativas") e erro; `Ajuda/canais-ficha-do-anuncio.md` atualizada no mesmo commit, com `<Dica>` em "Família de anúncios" e "Mesmo preço para todas"; publicada, o próximo passo é "Ver as variações no canal" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O formato é da conta**, relido antes de publicar; os dois formatos saem da mesma ficha.
- **Cada variação é um vínculo**, como no anúncio importado.
- **O ERP não escolhe preço** para caber na regra do canal: mostra e a pessoa decide.
- **Não publicar duas vezes vale por variação** no formato família.

## O que muda
- **Tabela (schema `marketplaces`):** `listing_draft_variations` (ficha, produto da variação, marcada, valores ligados, chave da tentativa, situação, id no canal); `variation_memory` (conta, categoria do canal, atributo da grade → atributo do canal).
- **Contrato do conector:** `ListingDraftData.Variations`, regra "mesmo preço para todas", teto de variações e de condições; conector de teste nos dois formatos.
- **Endpoints:** variações da ficha (marcar, ligar valores), tentar as que faltam.

## Plano de testes
- **Unidade:** casamento de atributos e valores; montagem por variação; fotos por valor; teto; regra de mesmo preço.
- **Integração (Testcontainers, conector de teste), `ListingDraftVariationsTests`:** os dois formatos; vínculos por variação; preços diferentes; parcial; formato mudou; criação incerta numa variação; variação nova e desativada; IDOR.
- **Vitest:** tabela e cartão, ligação de valores, chips, estados.

## Fora do escopo
- Preço diferente por variação no modelo novo além do que a tabela da conta já dá (cada variação já tem o seu preço na tabela).
- Tabela de medidas de moda.
- Acrescentar e tirar variação depois de publicado: envio pela **MKT-06f**.

## Riscos
- Família desagrupada no canal se o atributo que varia não for o certo: o conector declara os atributos de variação da categoria; a MKT-06z confere com usuário de teste habilitado no modelo novo.
- Grade grande (mais que o teto): pendência clara; publicar em duas fichas fica com a pessoa.

## Perguntas [PO]
- Nenhuma nova.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do épico MKT-06, do plano do M6 e da leitura pública de publicação do Mercado Livre, com o contexto conferido no código. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): formato relido antes de criar (R-19); tetos do canal fora do núcleo (R-18); ERP nunca escolhe preço para caber na regra do canal nem publica abaixo do mínimo de alguma variação (R-11); "não publicar duas vezes" por variação (R-05); IDOR (R-06). | Claude |
| 15/12/2026 | 1.0 | Implementada: pai de grade aceito na ficha (contrato `IProductGrades` do Catálogo), seção "Variações" (escolha, ligação ao canal com memória por categoria, tetos, mesmo preço), publicação nos dois formatos com o formato relido antes de criar (R-19), família com "não publicar duas vezes" por variação, parcial e "Tentar de novo só as que faltam". Sem capability nova: `Variations` + `VariationPublishRules` no conector. | Claude |
