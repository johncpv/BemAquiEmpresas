# MKT-06a — Ficha do anúncio: rascunho neutro por conta, contrato de publicação e permissão

| Campo | Valor |
|---|---|
| ID | MKT-06a |
| Título | Nasce a **ficha do anúncio**: um rascunho por conta do canal, produto e tipo de anúncio, preenchido a partir do produto, com as situações da publicação, o **perfil de publicação da conta** (o canal monta o título? variações num anúncio ou um anúncio por variação?), o contrato neutro do conector para publicar (com o conector de teste) e a ação **`marketplaces.publish`** |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio |
| Status | Em revisão (implementada em 13/12/2026; P6-01 e P6-04 decididas em 13/12/2026) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §3, §5, §6 e §7 (R-06, R-09, R-10, R-11, R-17, R-19) · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §1, §2 e §8 · [épico MKT-06](../integracoes/marketplaces/06-epicos-outros-canais.md) · [plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípios 2, 6, 10 e 12) e §4 · [revisão](../integracoes/marketplaces/05-revisao.md) A-1, A-3, A-10, A-13, S-4 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §1 e §2 · ADR 0003 (ações) |
| Dependências | MKT-01 em produção (M1 a M3: MKT-00a, 00d1, 00e1, 00e2, 00g1, 00g2, 00h), CAT-10a |
| Bloqueia | MKT-06b, 06c, 06d |
| Repositórios | ERP |
| Ordem | 3 do M6 |

> **Texto de tela.** A ficha chama-se **"Anúncio a publicar"** na lista e **"Ficha do anúncio"** no detalhe. Situações: **"Rascunho"**, **"Pronta para publicar"**, **"Publicando"**, **"Conferindo no canal"**, **"Em revisão no canal"**, **"Publicado"**, **"Reprovado pelo canal"**, **"Não publicado: erro"**, **"Encerrado"**. Nunca "draft", "item" ou "listing".

## User story
Como **dono de uma loja que vende em marketplace**, quero **começar o anúncio a partir do produto, com o que o sistema já sabe preenchido, e ver o que falta antes de publicar**, para **não redigitar no canal e não publicar nada pela metade**.

## Contexto (conferido no código em 12/12/2026)
- O anúncio de hoje é **cópia do canal**: `Listing` (`src/Modules/Marketplaces/BemAqui.Marketplaces.Domain/Listings/Listing.cs:66-115`) não é auditado, "muda a cada importação", e não tem origem; `ListingLink` (`ListingLink.cs:32`) é auditado, com fonte `SkuMatch`, `BarcodeMatch`, `SkuNormalized`, `Manual`, `Spreadsheet` (`:16-23`).
- O contrato do conector (`Marketplaces.Application/Connectors/MarketplaceConnector.cs`) tem capacidades em `[Flags]` (`:8-31`, até `StockByOrigin = 1024`), erros neutros (`RejectedError(Code, SafeMessage)`, `ConflictError`, `TransientError`, `RateLimitedError`, `:141-171`) e métodos com implementação padrão para os canais que não os têm (`:439-590`): o modelo é **crescer por história** (A-3).
- A fila (`Marketplaces.Domain/Queue/SyncRequest.cs`) aceita tipos registrados por executor (`SyncKinds`, `:36-60`), com `payload` plano só de ids (`SyncPayload`, `:58`), prioridades `Price`, `Import`, `Sweep` e as anteriores (`:26-33`).
- O módulo tem as ações `view`, `create`, `edit`, `approve`, `delete`, `view_buyer_data` e `ship` (`BuildingBlocks/Modules/ModuleCatalog.cs:148-152`), fora dos perfis (`ManualOnly`).
- O preço publicado vem da tabela da conta e do mínimo (MKT-00h); o estoque publicado, do disponível menos a reserva de segurança (MKT-00g1). Nenhum dos dois é campo de anúncio.
- O produto ganha marca, embalagem, prazo e descrição na CAT-10a, lidos por `ISellableProducts`; a garantia está em `Item.WarrantyMonths` (`Inventory.Domain/Item.cs:53`), lida pelo contrato do Estoque.
- O Mercado Livre muda o formato por vendedor (modelo novo: o canal monta o título, um anúncio por variação, [08](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §8): o núcleo não pode fixar um formato.

## Glossário
- **Ficha do anúncio:** o que o ERP quer publicar numa conta: produto, título (ou nome do grupo), categoria, atributos, condição, garantia, prazo, tipo de anúncio, fotos e descrição. **Não tem preço nem quantidade**: os dois são calculados na hora de publicar.
- **Perfil de publicação:** o que a conta aceita hoje: se o canal monta o título, se variações vão num anúncio ou em anúncios agrupados, os tipos de anúncio. Vem do conector, por conta, relido antes de publicar.
- **Pendência da ficha:** o que impede publicar, com o campo e a ação ("Falta o peso da embalagem — Completar no produto").

## Critérios de aceite

### Leitura do piso, antes de codar
1. **Dado** o piso da seção 3 do [plano do M6](../integracoes/marketplaces/09-publicar-anuncio.md), **quando** a história começa, **então** cada linha é reconferida na ajuda pública de Bling, Tiny/Olist e Omie (fonte e data por linha, no 01-benchmark §7 novo), incluindo **anúncio de catálogo** (P6-03), **dois anúncios do mesmo produto** (P6-04) e **adotar anúncio importado** (P6-05); recurso que for piso e estiver fora do M6 vira pergunta ao PO antes da 06d (teste: revisão do documento). **Feito em 13/12/2026:** [01-benchmark §7](../integracoes/marketplaces/01-benchmark.md); o piso da seção 3 se confirma; catálogo não fecha piso (Omie sem fonte); dois anúncios do mesmo produto é diferencial; **adotar anúncio importado parece piso** e, pela P6-05, vira a MKT-06i (o PO confirma antes da 06d).

### Regressão: módulo desligado, nada muda
2. **Dado** a varredura única "módulo desligado, nada muda" (A-13), **quando** esta história entra, **então** ganha o caso "ficha do anúncio": sem `marketplaces` liberado, as rotas novas respondem 403 `module_not_released`, nenhum job de ficha roda e o cadastro do produto não mostra "Publicar"; a migration é só aditiva e nenhum anúncio importado nem vínculo muda (teste: caso novo na varredura; migration sobre cópia).

### Criar a ficha
3. **Dado** `marketplaces.edit`, uma conta "Conectada" e um produto vendável ativo (simples, kit ou pai de grade; nunca uma variação sozinha), **quando** escolho "Publicar este produto" no produto ou "Novo anúncio" em Anúncios, **então** nasce a ficha em **Rascunho**, auditada, com: título = nome de venda (cortado ao limite neutro de 200; o limite do canal é conferido na 06b), marca, embalagem, prazo e descrição da CAT-10a, condição **"Novo"**, garantia dos meses do item (vazia se não houver), tipo de anúncio vazio e o SKU = código do produto; o próximo passo é "Escolher a categoria" (teste: integração; Vitest).
4. **Dado** uma ficha existente para a mesma (conta, produto, tipo de anúncio) que não está "Encerrado", **quando** tento criar outra, **então** 409 `draft_exists` com o link para a existente; com outro tipo de anúncio, a tela pergunta "Já existe um anúncio Clássico deste produto. Publicar também como Premium?" e cria só com a confirmação (P6-04) (teste: integração).
5. **Dado** um produto já vinculado a um anúncio **importado** na mesma conta, **quando** escolho "Publicar este produto", **então** a tela avisa "Este produto já tem anúncio nesta conta: {título} (vinculado)" com "Ver anúncio" e "Publicar outro mesmo assim" (teste: Vitest; integração lendo os vínculos confirmados).

### Situações e pendências
6. **Dado** uma ficha, **quando** ela é lida, **então** a situação é uma das nove do texto de tela, com as transições do domínio: Rascunho ⇄ Pronta (calculada pelas pendências), Pronta → Publicando (06d), Publicando → Conferindo, Em revisão, Publicado ou Não publicado (06d), Em revisão → Publicado ou Reprovado (06d), Publicado → Encerrado (06f); transição inválida dá 409 `invalid_transition`; a situação é texto conferido no domínio, sem `CHECK` fechado (A-10) (teste: unidade da máquina de estados).
7. **Dado** uma ficha em Rascunho, **quando** salvo, **então** as pendências são recalculadas e devolvidas (campo, código, mensagem, ação): nesta história, as do núcleo (título vazio, produto inativo ou excluído, produto sem preço mínimo ou abaixo dele pela tabela da conta, conta sem tabela, sem estoque publicado, conta sem as chaves exigidas, P6-02); as de categoria, atributos, fotos e descrição entram com 06b e 06c pelo mesmo mecanismo; **sem pendência, a ficha é "Pronta para publicar"** (teste: unidade das regras; integração).
8. **Dado** o produto, a tabela, o mínimo ou o estoque mudando, **quando** o evento chega (`ProductChanged`, `PriceChanged`, mudança do mínimo, disponível mudou), **então** as pendências das fichas em Rascunho ou Pronta daquele produto são recalculadas por job (com `tenantId`), sem chamada ao canal (teste: integração dos consumidores).

### Perfil de publicação e contrato do conector
9. **Dado** o contrato `IMarketplaceConnector`, **quando** esta história entra, **então** ganha, com implementação padrão "não suportado": as capacidades `ListingPublish`, `ListingEdit`, `ListingStatus`, `PictureUpload`, `CategoryPredict` e `ListingValidate`; `GetPublishProfileAsync(call)` → `PublishProfile(VariationShape: InListing | ListingPerVariation, ChannelAssignsTitle, MaxTitleLength?)`; e o tipo neutro `ListingDraftData` (título ou nome do grupo, categoria, atributos, condição, garantia, prazo, tipo de anúncio, ids de foto do canal, SKU, preço, quantidade, variações) que o núcleo monta e o conector traduz; **nenhum nome de canal** no núcleo (teste de arquitetura de hoje) (teste: unidade do contrato com o conector de teste).
10. **Dado** o conector de teste, **quando** a ficha abre, **então** o perfil da conta é lido pela fila (tipo `listing.profile`, por conta, coalescido) e guardado na conta com a hora; com `ChannelAssignsTitle`, o campo "Título" vira **"Nome do grupo"** com a dica "O canal monta o título a partir do nome do grupo e da ficha técnica"; perfil com mais de 24 h é relido antes de publicar (R-19) (teste: integração com os dois perfis).

### Permissão (P6-01)
11. **Dado** o `ModuleCatalog`, **quando** esta história entra, **então** o módulo `marketplaces` ganha a ação específica **`publish`** ("Publicar e encerrar anúncio": publicar, enviar alterações, pausar, reativar e encerrar), nascendo **só com o Proprietário**, sem seed patch, como a `view_buyer_data`; criar e editar a ficha seguem com `marketplaces.edit`; a ação nunca é concedida a aplicativo conectado (ADR 0008) (teste: varredura do catálogo de ações; `EndpointAuthorizationTests` sem teste de padrão novo).

### Segurança e dados
12. **[Segurança]** **Dado** ficha, conta ou produto de **outra empresa**, ou ficha de **outra conta** que não a da rota, **quando** leio, gravo ou excluo, **então** 404 igual ao de inexistente; o produto é conferido pelo contrato do Catálogo (existe, ativo, da empresa), nunca pelo id enviado (teste: integração de IDOR entre contas e entre empresas).
13. **[Segurança]** **Dado** os textos da ficha, **quando** gravo, **então** são cortados aos limites neutros (título 200, descrição 5.000, valor de atributo 255), sem caracteres de controle, e sempre mostrados como texto; **a fila leva só ids** (nunca título, descrição ou atributo, `SyncPayload`), e o texto da ficha nunca vai a log (R-17) (teste: unidade; integração conferindo o `payload`).
14. **Dado** uma ficha em Rascunho ou Pronta, **quando** clico "Excluir rascunho" (`marketplaces.edit`), **então** é exclusão lógica auditada; ficha que já passou por "Publicando" não é excluída, só encerrada (06f) (teste: integração).

### Telas, ajuda e próximo passo
15. **Dado** Anúncios → aba nova **"A publicar"** e a ficha (`/app/canais/anuncios/novo` e `/app/canais/fichas/$id`), **quando** abro, **então** vejo a ficha em seções (Produto · Categoria e ficha técnica · Fotos e descrição · Tipo de anúncio e condições · Prévia), cada uma com o chip de pendências ("2 pendências") e a lista "O que falta para publicar" no topo, cada item com a ação que leva ao campo ou ao produto; estados de carregando, vazio ("Nenhum anúncio a publicar. Escolha um produto para começar.", com "Escolher produto") e erro ("Não foi possível carregar a ficha", com "Tentar de novo"); a 400 px as seções viram passos; `Ajuda/canais-ficha-do-anuncio.md` (nova) e `Ajuda/canais-anuncios.md` atualizada no mesmo commit, com `<Dica>` em "Ficha do anúncio", "Nome do grupo" e "Pronta para publicar"; no cadastro do produto, o link "Criar anúncio no Mercado Livre (abre em outra aba)" (U-15) dá lugar a **"Publicar este produto"** quando o módulo do canal tem `ListingPublish`, e o "Copiar o código para o SKU do anúncio" continua (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **A ficha não tem preço nem quantidade** (R-11): o preço é o alvo da tabela da conta e o estoque é o publicado, calculados na hora (06d).
- **Uma ficha por (conta, produto, tipo de anúncio)** enquanto não encerrada.
- **O formato é da conta e muda sem aviso:** o perfil é lido do canal, guardado com a hora e relido antes de publicar.
- **O que o ERP publica, o ERP edita** (06f): a ficha é a fonte do conteúdo depois de publicado.
- **Jobs com `tenantId`**, fila `channels`; tipos `listing.profile` aqui; os de publicar nas histórias seguintes.
- **Migration só aditiva.**

## O que muda
- **Tabelas (schema `marketplaces`):** `listing_drafts` (conta, produto, tipo de anúncio, situação, título, nome do grupo, condição, garantia, prazo, SKU, descrição, categoria, versão, auditoria, exclusão lógica), `listing_draft_issues` (pendências calculadas); `channel_accounts.publish_profile` (jsonb pequeno, conferido) e `publish_profile_read_at`; `listings.origin` (`Imported` padrão, `PublishedBySystem`) e `listings.draft_id`.
- **Contrato do conector:** capacidades, `GetPublishProfileAsync`, `ListingDraftData`; conector de teste com os dois perfis.
- **Catálogo de ações:** `marketplaces.publish`.
- **Endpoints:** `/api/v1/marketplaces/drafts` (criar, ler, salvar, excluir, pendências), perfil da conta.
- **Front:** aba "A publicar", ficha em seções, "Publicar este produto" no produto; OpenAPI e cliente gerado.

## Plano de testes
- **Unidade:** máquina de estados; pendências do núcleo; preenchimento a partir do produto; limites de texto; troca de "Título" por "Nome do grupo".
- **Integração (Testcontainers, conector de teste), `ListingDraftTests`:** criar; duplicada; segunda por outro tipo; produto já vinculado; pendências e recálculo por evento; perfil lido e relido; excluir; IDOR; `payload` só com ids.
- **Regressão:** caso "ficha do anúncio" na varredura da MKT-00a; anúncios importados e vínculos intactos.
- **Arquitetura:** nome de canal só na pasta do conector; `Catalog` sem referência a `Marketplaces`.
- **Vitest:** ficha, pendências, estados, 400 px.

## Fora do escopo
- Categoria e atributos (06b), fotos e descrição (06c), publicar (06d), variações (06e), editar e encerrar (06f), lote (06g), o conector do Mercado Livre (06h1, 06h2).
- Anúncio de catálogo do canal (P6-03) e adotar anúncio importado (P6-05).

## Premissas da implementação (13/12/2026)
- **Pai de grade fica para a 06e.** O contrato de vendáveis do Catálogo não devolve o pai de grade como produto vendável; nesta história a ficha nasce de produto simples ou kit, e variação sozinha continua recusada (`variation_not_allowed`).
- **Recálculo por evento no consumidor do outbox**, que já roda por empresa (`tenantId` no envelope), mais uma passada de hora em hora no job de preço (o preço mínimo não tem evento próprio) e a cada leitura da ficha. Nenhuma chamada ao canal.
- **Rotas presas à conta:** `/marketplaces/accounts/{id}/drafts` (lista, criar, ler, salvar, pendências, excluir). A ficha de outra conta dá 404 (CA 12).
- **Criar exige um conector com `ListingPublish`.** Nenhum canal real tem a capacidade ainda (entra na 06h1); em produção, a aba e o botão "Publicar este produto" só aparecem quando a conta pode publicar.
- **`marketplaces.publish` vai para a lista de ações nunca concedidas a aplicativo conectado** (ADR 0008), mas não para as reservadas ao PIN; se o PO quiser PIN para publicar, entra na 06d.
- Sem `CHECK` na situação: texto conferido no domínio (A-10).
- **Saída da ficha presa (revisão de segurança, M3):** "Reprovado pelo canal" e "Não publicado: erro" vão para Rascunho ("Corrigir", que recalcula as pendências) ou Encerrado ("Encerrar", sem chamar o canal), e podem ser excluídas; senão o índice único prenderia o produto. Rotas `POST .../drafts/{draftId}/reopen` e `.../close`, com `marketplaces.edit`.
- **Leitura não grava (M2):** abrir a ficha calcula as pendências em memória; quem grava são os consumidores, a conferência de hora em hora e o salvar. O recálculo só mexe na ficha quando a lista ou a situação muda (M1); a marca do recálculo e a hora do perfil ficam fora da auditoria.
- **Kit e aviso de estoque:** o aviso de disponível de um componente recalcula as fichas dos kits que o usam. O recálculo pelo disponível roda dentro do consumidor único do aviso de estoque (`StockAvailabilityConsumer`), porque o Estoque só admite esse consumidor (e o de pedidos) para o aviso.

## Riscos
- Contrato desenhado só sobre um canal: mitigado pelo perfil por conta e pela leitura do 08; a rodada em papel da Shopee (ADR 0060 anexo A) ganha a linha "publicar" no PR desta história.
- Ficha parada com pendência por mudança do produto: o recálculo por evento mantém a lista honesta.

## Perguntas [PO]
- **P6-01** Ação própria `marketplaces.publish`? **Recomendação: sim**, só com o Proprietário por padrão.
- **P6-04** Dois anúncios do mesmo produto na mesma conta? **Recomendação: um por tipo de anúncio**, com pergunta explícita.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do épico MKT-06, do plano do M6 e da leitura pública de publicação do Mercado Livre, com o contexto conferido no código. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): ficha sem preço nem quantidade (R-11), fila só com ids e texto fora do log (R-17), IDOR entre contas (R-06), perfil relido antes de publicar (R-19), caso na varredura "módulo desligado" (R-10), jobs com `tenantId` (R-09); critério 1 de leitura do piso antes de codar. | Claude |
| 13/12/2026 | 0.3 | Implementação: piso reconferido (01-benchmark §7), ficha, pendências do núcleo, perfil por conta pela fila, contrato do conector, ação `marketplaces.publish`, telas e ajuda; premissas registradas. | Claude |
| 13/12/2026 | 0.4 | Revisão de segurança do PR: recálculo sem mudança não grava (M1), leitura sem gravar (M2), saída de Reprovado e Não publicado (M3), conferência de hora em hora que anda pela lista (B1), corrida do salvar com `draft_exists` (B2), kit pelo componente (B3), título no máximo de 200 (B4) e hora do perfil fora da auditoria (B5). | Claude |
