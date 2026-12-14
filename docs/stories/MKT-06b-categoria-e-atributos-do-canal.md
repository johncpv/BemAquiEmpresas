# MKT-06b — Categoria e atributos obrigatórios do canal: cache, sugestão, preenchimento e validação

| Campo | Valor |
|---|---|
| ID | MKT-06b |
| Título | A ficha do anúncio ganha **categoria do canal** (sugerida pelo canal a partir do título, lembrada pela categoria do produto, ou escolhida na árvore), a **ficha técnica** com os atributos da categoria preenchidos a partir do produto, o **tipo de anúncio** disponível para a conta e a validação do que falta; categorias e atributos ficam num **cache da plataforma**, escrito só por job de plataforma |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio |
| Status | Done (14/12/2026: núcleo neutro, cache da plataforma e conector simulado; a parte do Mercado Livre é a MKT-06h1) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §5 e §7 (R-03, R-07, R-09, R-18) · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §2, §3 e §4 · [épico MKT-06](../integracoes/marketplaces/06-epicos-outros-canais.md) · [revisão](../integracoes/marketplaces/05-revisao.md) A-1, A-10 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §2 e §6 |
| Dependências | MKT-06a, CAT-10a |
| Bloqueia | MKT-06d, MKT-06h1 |
| Repositórios | ERP |
| Ordem | 4 do M6 |

## User story
Como **dono de uma loja**, quero **que o sistema sugira a categoria certa no canal e já preencha a ficha técnica com o que o produto tem (marca, código de barras, medidas)**, para **só completar o que falta e não ter o anúncio recusado ou escondido por ficha incompleta**.

## Contexto (conferido no código em 12/12/2026)
- Não existe nada de categoria de canal no ERP. As tabelas de catálogo de plataforma ficam no módulo `Platform` (A-10), como a caixa de avisos e o índice de vendedores do M1.
- A fila tem prioridade e orçamento por aplicativo, com cotas no catálogo (`SyncRequest.cs:26-33`, MKT-00d1); jobs de plataforma existem (`GlobalRecurringJob`), e a MKT-01b2 já obtém o acesso do aplicativo para um job de plataforma.
- O produto tem categoria do ERP (`Product.CategoryId`, `Catalog.cs:58`), código de barras (`ProductBarcode`, `:118-128`) e, com a CAT-10a, marca, embalagem e prazo.
- No Mercado Livre ([08](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §3 e §4): preditor por título (1 a 8 sugestões), árvore e detalhe da categoria (`listing_allowed`, `max_title_length`, fotos máximas, variações máximas), atributos com `value_type`, unidades e etiquetas (`required`, `new_required`, `conditional_required`, `allow_variations`, `read_only`, `inferred`, `hidden`), obrigatórios condicionais conferidos chamando o canal com o item inteiro, dimensões do pacote exigidas sem a etiqueta `required`, tipos de anúncio disponíveis **por conta e categoria**, domínios só de catálogo.

## Glossário
- **Categoria do canal:** a folha da árvore do canal em que o anúncio entra.
- **Ficha técnica:** os atributos da categoria (marca, modelo, voltagem…).
- **Origem do valor:** "Do produto" (marca, código de barras, medidas, SKU, condição, garantia, prazo), "Lembrado" (o que a empresa usou da última vez nessa categoria), "Sugerido pelo canal" ou "Digitado".
- **Memória de categoria:** categoria do ERP → categoria do canal, por conta, a última usada.

## Critérios de aceite

### Cache da plataforma (R-07)
1. **Dado** o catálogo de plataforma, **quando** esta história entra, **então** nascem `channel_categories` (canal, site, id, pai, nome, caminho, folha, publicação permitida, ajustes conferidos: tamanho do título, fotos por anúncio e por variação, variações máximas, só catálogo) e `channel_category_attributes` (canal, categoria, id, nome, tipo de valor, unidades, tamanho máximo, etiquetas de uma lista fechada, até 500 valores permitidos), **sem nenhum dado de empresa**; texto limpo e cortado (nome 120, valor 255), sem HTML; categoria com mais de 400 atributos ou mais de 500 valores num atributo grava só o teto e registra (teste: integração no catálogo).
2. **Dado** o cache, **quando** uma empresa pede uma categoria ausente ou com mais de 7 dias, **então** a leitura devolve o que houver (com "atualizado em") e enfileira **um** pedido de plataforma `channel.categories` por (canal, categoria), coalescido entre empresas; **só o job de plataforma escreve**, com a credencial do aplicativo, e **nunca** a partir da resposta de uma conta de empresa; o job não toca banco de empresa (teste: integração: duas empresas pedindo a mesma categoria geram um pedido; tentativa de escrita pelo caminho do tenant falha no teste de arquitetura).
3. **Dado** uma categoria que o canal migrou ou desativou, **quando** o job relê, **então** a antiga fica marcada "Migrada para {nova}" ou "Não aceita mais anúncios", e as fichas em Rascunho ou Pronta que a usam ganham a pendência "A categoria mudou no canal: escolha de novo" (teste: integração).

### Escolher a categoria
4. **Dado** uma ficha em Rascunho, **quando** abro "Categoria e ficha técnica", **então** a sugestão vem nesta ordem: (a) a **memória** da conta para a categoria do ERP do produto ("Usada da última vez para Ferragens"); (b) as **3 sugestões do canal** pelo título (chamada pela fila com a conta, `CategoryPredict`, resultado só para esta ficha); (c) a **árvore** com busca por nome; cada opção mostra o caminho completo ("Casa > Ferramentas > Furadeiras"); só **folha com publicação permitida** é escolhível (teste: integração com o conector de teste; Vitest).
5. **Dado** a escolha de uma categoria **só de catálogo** (P6-03), **quando** escolho, **então** a ficha ganha a pendência que não se resolve no ERP: "Esta categoria só aceita anúncio de catálogo: publique pelo {canal} (abre em outra aba)" (teste: integração).
6. **Dado** uma categoria escolhida, **quando** salvo, **então** a memória da conta é atualizada para a categoria do ERP do produto, auditada; trocar de categoria numa ficha que já tem atributos pergunta "Trocar a categoria apaga os valores que não existem na nova. Trocar?" e mantém os que existem nas duas (teste: integração).

### Ficha técnica
7. **Dado** a categoria, **quando** a ficha técnica abre, **então** mostra primeiro os **obrigatórios** (inclusive os que o conector declara exigidos sem a etiqueta, como as medidas da embalagem no envio do canal) e depois os recomendados, recolhidos; não mostra `read_only` nem `hidden`; `inferred` aparece travado com o valor do canal; o campo segue o tipo (lista com busca, número, número com unidade escolhida entre as permitidas, sim ou não, texto com o tamanho máximo) (teste: unidade do montador; Vitest).
8. **Dado** o produto, **quando** a ficha técnica abre, **então** o conector declara quais atributos neutros cada atributo do canal recebe (marca, código de barras, SKU, peso, altura, largura, comprimento, condição, garantia, prazo de fabricação), e o núcleo preenche **"Do produto"** convertendo unidade (gramas inteiros, cm) e casando valor de lista por nome normalizado ("Ferrax" → id da lista); sem casamento, fica vazio com "O canal não tem 'Ferax' na lista: escolha um valor"; valor "Do produto" que a pessoa muda vira "Digitado" e não volta sozinho (teste: unidade das conversões e do casamento).
9. **Dado** dado do produto que falta para um obrigatório (peso, marca, código de barras), **quando** a ficha calcula as pendências, **então** a pendência leva ao produto ("Falta o peso da embalagem — Completar no produto") e, salvo o produto, a ficha recalcula sozinha (P6-10) (teste: integração do consumidor de `ProductChanged`).
10. **Dado** o "Lembrado", **quando** abro uma ficha nova na mesma categoria do canal, **então** os atributos que não vêm do produto e que a empresa usou da última vez nessa conta e categoria vêm preenchidos como "Lembrado", nunca os que identificam o produto (modelo, código de barras, SKU) (teste: unidade).

### Tipo de anúncio e condições
11. **Dado** a conta e a categoria, **quando** abro "Tipo de anúncio e condições", **então** os tipos vêm do canal **para esta conta** (nunca do cache comum), com o nome do canal ("Clássico", "Premium") e a nota de exposição; escolher é obrigatório; a condição (Novo, Usado, Recondicionado) segue os valores que a categoria aceita, e Recondicionado exige garantia de 90 dias ou mais quando o conector declara a regra; o prazo de fabricação vem do produto e respeita a faixa do conector (teste: integração com o conector de teste).

### Validar
12. **Dado** uma ficha com categoria e ficha técnica, **quando** clico "Conferir com o canal" ou a ficha vai a "Pronta", **então** o núcleo confere local (obrigatórios, tipo, tamanho, unidade, lista) e, com `ListingValidate`, pede ao canal a conferência dos **obrigatórios condicionais** e da ficha inteira (pela fila, prioridade baixa); cada causa vira pendência com o campo, a mensagem limpa e cortada e a ação; aviso do canal que não bloqueia vira "Atenção" sem impedir a publicação (teste: integração com causas montadas de erro e de aviso).

### Segurança e limites
13. **[Segurança]** **Dado** nome de categoria, nome e valor de atributo, unidade e mensagem de validação vindos do canal, **quando** chegam, **então** são entrada não confiável: limpos, cortados, sem HTML e sem link, e mostrados sempre como texto; id de categoria e de atributo têm a forma conferida pelo conector (letras, dígitos, `_` e `-`, até 40) e forma inválida é descartada com registro (teste: respostas montadas malformadas).
14. **[Segurança]** **Dado** ficha, memória ou conta de outra empresa ou de outra conta, **quando** leio ou gravo, **então** 404 igual ao de inexistente; o cache de plataforma é só leitura para as empresas, por contrato (teste: integração de IDOR; arquitetura).
15. **Dado** os números do canal (tamanho do título, teto de valores, faixa do prazo), **quando** o núcleo confere, **então** lê da categoria em cache ou dos limites do conector, nunca de constante do núcleo (R-18) (teste: arquitetura e unidade com dois perfis de limite no conector de teste).

### Telas, ajuda e próximo passo
16. **Dado** a seção "Categoria e ficha técnica", **quando** abro, **então** vejo a categoria com o caminho e "Trocar", os obrigatórios com o chip de origem ("Do produto", "Lembrado", "Digitado") e o contador "12 de 14 obrigatórios"; estados de carregando, vazio ("Escolha a categoria para ver a ficha técnica") e erro ("O canal não respondeu. A ficha continua salva; tente de novo em alguns minutos", com "Tentar de novo"); a 400 px os campos empilham; `Ajuda/canais-ficha-do-anuncio.md` atualizada no mesmo commit, com `<Dica>` em "Ficha técnica", "Tipo de anúncio" e "Obrigatório para o canal"; completa a ficha técnica, o próximo passo é "Escolher as fotos" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O cache comum é do canal, não da empresa** (R-07): escrito só pela plataforma; o que é por conta (tipos de anúncio, condicionais, sugestões do preditor) nunca entra nele.
- **O conector declara o mapa** atributo neutro → atributo do canal e as conversões; o núcleo só aplica.
- **Nada publica com obrigatório vazio.** Aviso do canal informa, não bloqueia.
- **Chamadas ao canal pela fila**, prioridade baixa, coalescidas; o preditor tem fatia própria do orçamento para não competir com pedido e estoque.

## O que muda
- **Catálogo de plataforma (`Platform`):** `channel_categories`, `channel_category_attributes`; job `channel.categories`.
- **Tenant (schema `marketplaces`):** `listing_draft_attributes` (ficha, atributo, id do valor, texto, unidade, origem), `category_memory` (conta, categoria do ERP, categoria do canal, quando, quem); `listing_drafts.category_id`, `listing_type_id`, `condition`.
- **Contrato do conector:** `PredictCategoryAsync`, `GetCategoryAsync`, `GetCategoryAttributesAsync`, `ListListingTypesAsync`, `ValidateListingAsync` (só conferência), mapa de atributos neutros e conversões; conector de teste com uma árvore pequena.
- **Endpoints:** árvore e busca de categoria, sugestões, ficha técnica, tipos de anúncio, conferir com o canal.
- **Permissões:** `marketplaces.view` para ler, `marketplaces.edit` para gravar a ficha.

## Plano de testes
- **Unidade:** montador da ficha técnica por tipo e etiqueta; conversões; casamento de lista; "Lembrado"; pendências.
- **Integração (Testcontainers, conector de teste), `ChannelCategoryCacheTests` e `ListingDraftSpecsTests`:** cache coalescido entre empresas; categoria migrada; sugestões; só catálogo; memória; troca de categoria; preenchimento do produto; recálculo por evento; tipos por conta; validação com erro e aviso; respostas malformadas; IDOR.
- **Arquitetura:** só a plataforma escreve o cache; números do canal fora do núcleo.
- **Vitest:** seção, chips de origem, contador, estados, 400 px.

## Fora do escopo
- Anúncio de catálogo (P6-03); tabela de medidas de moda; compatibilidades de autopeças.
- O conector do Mercado Livre: **MKT-06h1**.

## Riscos
- Categorias mudam no canal com frequência: cache de 7 dias, migração marcada, pendência nas fichas.
- Atributo obrigatório novo no canal depois da ficha pronta: a validação na hora de publicar (06d) pega e devolve à pendência.
- Casamento de marca errado ("Ferrax" × "Ferrax Pro"): só casa por igualdade normalizada; o resto fica para a pessoa.

## Perguntas [PO]
- **P6-03** Anúncio de catálogo no M6? **Recomendação: fora**, com a pendência que aponta o canal.
- **P6-10** Peso e medidas obrigatórios só para publicar? **Recomendação: sim** (a ficha cobra, o cadastro não).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do épico MKT-06, do plano do M6 e da leitura pública de publicação do Mercado Livre, com o contexto conferido no código. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): cache escrito só pela plataforma e nunca pela resposta de uma conta, com teto de tamanho (R-07); o que é por conta fora do cache; texto do canal não confiável (R-03); números do canal fora do núcleo (R-18); IDOR (R-06); jobs de empresa com `tenantId` e o de plataforma sem banco de empresa (R-09). | Claude |
