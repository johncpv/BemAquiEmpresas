# MKT-00e1 — Importar anúncios

| Campo | Valor |
|---|---|
| ID | MKT-00e1 |
| Título | O ERP importa os anúncios que a conta já tem no canal, com as variações, mantém a lista em dia (importação diária e releitura de um anúncio), avisa quando aparece anúncio novo e mostra a lista com o link seguro para ver cada um no canal |
| Tamanho | M |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.2, §3 (S-11), §4 (A-10), §5 (U-15) e §7 (foto do anúncio) · [Plano](../integracoes/marketplaces/00-plano.md) §1.1 (item 4), §2.3 e §5 (Anúncios e vínculos) · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.2 e §5.1 (anúncios) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §5 · [telas](../integracoes/marketplaces/04-telas.md) §5 e §15 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §2 e §3 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §2 e §7.5 · ADR 0006 |
| Dependências | MKT-00d1 |
| Bloqueia | MKT-00e2, MKT-01c |
| Repositórios | ERP |
| Ordem | 5 do marco M1 |

> **Texto de tela.** Diz-se **Anúncio**, **Variação**, **"Ver no {canal}"** e **"Importar anúncios"**. Nunca "listing", "item", "sincronizar catálogo" nem o código de situação do canal.

## User story
Como **dono de uma empresa que vende em marketplace**, quero **ver no sistema os anúncios que já tenho no canal e ser avisado quando eu criar um novo**, para **ter a lista certa na mão antes de ligar cada anúncio a um produto**.

## Contexto (conferido no código em 03/12/2026)
- **O ERP não publica anúncio** (plano §1.1, D-05): ele importa o que já existe. O produto não tem marca, peso, dimensões nem várias fotos (plano §1.3, lacuna 14).
- **Imagem de fora não carrega.** A política de conteúdo do Host é `img-src 'self' data: blob:` (`src/Host/BemAqui.Host/Security/SecurityHeadersMiddleware.cs:10`): a foto do anúncio, hospedada no canal, é bloqueada. A revisão §7 decidiu: **sem foto**.
- **Cursor de varredura.** A MKT-00a criou `marketplaces.sync_cursors`, fora da linha auditada (A-10); a importação em páginas usa essa tabela.
- **Fila.** A MKT-00d1 entrega `ISyncQueue`, `ISyncExecutor`, a junção, a serialização por chave, o orçamento e os eventos de saúde.
- **Avisos no sistema.** O sino já existe; avisos de rotina saem agrupados (MKT-00d2).
- **Não existe** tabela de anúncio. A MKT-00a entrega a conta e o conector de teste; a MKT-000, as respostas saneadas de lista e de detalhe de anúncio.
- **O que a revisão achou (segurança 12, UX 14).** O link "Ver no canal" vinha do canal e era aberto sem conferência; e, como o ERP não publica anúncio, o lojista que cria um anúncio no canal não tinha como saber que precisa vinculá-lo.

## Glossário
- **Anúncio:** o que a conta tem publicado no canal (`listings`); pode ter **variações** (`listing_variations`).
- **SKU do anúncio:** o código que o lojista pôs no anúncio, no canal.
- **Anúncio novo:** anúncio que aparece numa importação depois da primeira e ainda não tem vínculo.
- **Endereço do canal:** os hosts que o conector declara como sendo do canal, para links.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplaces` (ou com o módulo desligado depois), **quando** a varredura única roda, **então** os casos desta história passam: a importação diária não enfileira nada para ele, um aviso de anúncio alterado fica `Ignored` sem pedido de releitura, nenhum aviso de "anúncio novo" nasce e as rotas de anúncios respondem 403 `module_not_released` (teste: casos acrescentados a `MarketplacesDisabledSweepTests`).
2. **Dado** todos os tenants, **quando** a migration roda, **então** só entram `listings` e `listing_variations` no schema `marketplaces`; nenhuma coluna nasce no Catálogo nem no Estoque; situação e logística são texto conferido no domínio; **não há coluna de imagem**; o cursor da importação fica em `sync_cursors` (teste: migration sobre cópia; A-10).

### Importar
3. **Dado** uma conta `Connected` e `marketplaces.edit`, **quando** aciono "Importar anúncios", **então** nasce um pedido de chamada `ImportListings` na fila (um por conta: repetir não cria outro); o mesmo pedido nasce sozinho quando a conta é conectada (`ChannelAccountConnected`) e na importação diária, enfileirada por tenant, com `tenantId` (teste: integração).
4. **Dado** a importação em páginas, **quando** uma página falha, **então** o cursor guardado em `sync_cursors` permite retomar dali; repetir a importação não duplica (gravação por `(account_id, external_id)`); e, dentro de uma execução da fila, a importação respeita o lote e o tempo máximos e cede a vez (teste: integração com o conector de teste falhando na segunda página).
5. **Dado** um anúncio que deixou de vir do canal, **quando** a importação termina, **então** ele ganha `removed_at` e **não é apagado**; se voltar, a marca sai (teste: integração).
6. **[Segurança]** **Dado** os dados de um anúncio vindos do canal, **quando** são gravados, **então** são tratados como não confiáveis: título, SKU e atributos sem caractere de controle e cortados no tamanho da coluna; atributos com teto de itens; página maior que o limite do conector é cortada; preço e quantidade negativos ou não numéricos fazem o **item** ser recusado, sem derrubar a página; e o título é sempre mostrado como texto, nunca como HTML (teste: unidade e integração com anúncio montado trazendo `<script>`, mil atributos e preço negativo).
7. **[Segurança]** **Dado** o endereço do anúncio vindo do canal, **quando** é gravado, **então** só é guardado se for **`https`** e de um host do **endereço do canal** declarado pelo conector; qualquer outro (`http`, `javascript:`, host parecido, endereço com usuário e senha) é descartado e o anúncio fica sem link; na tela, "Ver no {canal}" abre em outra aba, sem repassar a origem (`noopener noreferrer`), e não aparece quando não há link válido (teste: unidade com endereços maliciosos; Vitest; S-11).
8. **[Segurança]** **Dado** a leitura de um anúncio, **quando** a resposta traz um vendedor diferente do da conta, **então** o anúncio é descartado e nada é gravado: a conta só enxerga o que é dela, mesmo que o id venha de um aviso forjado ou de outra conta da mesma empresa (teste: integração com duas contas e dois tenants).
9. **[Segurança]** **Dado** uma conta com muitos anúncios, **quando** importo, **então** a importação respeita o orçamento de chamadas da fila e o botão "Importar anúncios de novo" tem limite de taxa por usuário; acima do teto de anúncios por conta (configuração), a importação para e abre um evento de saúde (teste: integração contando chamadas no conector de teste).
10. **Dado** um pedido `FetchListing` (um anúncio mudou no canal), **quando** é executado, **então** só aquele anúncio é relido; se o que veio é igual ao guardado (`raw_hash`, calculado sobre os campos que o ERP usa), nada é gravado; resposta "não existe" marca o anúncio como removido (teste: integração).

### Anúncio novo
11. **Dado** uma importação **depois da primeira**, **quando** ela encontra anúncios que não existiam, **então** quem tem `marketplaces.edit` recebe **um** aviso agrupado no sino ("1 anúncio novo para vincular" ou "{N} anúncios novos para vincular"), que leva à lista já filtrada nos novos; a primeira importação da conta não gera esse aviso, e o aviso some quando os anúncios são vinculados (teste: integração com duas importações; U-15).
12. **Dado** a tela de anúncios e a lista vazia ou com poucos anúncios, **quando** olho o cabeçalho, **então** há o link **"Criar anúncio no {canal} (abre em outra aba)"**, com o endereço vindo da configuração do conector (só `https`, no endereço do canal) e a frase "Depois de criar, volte aqui: o anúncio aparece na próxima importação ou em 'Importar anúncios de novo'." (teste: Vitest; U-15).

### Conta muda
13. **Dado** uma conta `Paused`, `AccessExpired`, `Disconnected` ou com o canal não liberado, **quando** abro os anúncios dela, **então** a lista fica em leitura, "Importar anúncios de novo" fica indisponível com o motivo e, na desconectada, os anúncios continuam guardados (teste: integração; Vitest).
14. **[Segurança]** **Dado** duas contas e dois tenants, **quando** peço a lista, o detalhe ou a importação pela rota de outra conta ou de outra empresa, **então** recebo 404 (teste: integração de IDOR).

### Tela
15. **Dado** `/app/canais/anuncios` e `marketplaces.view`, **quando** abro, **então** vejo o seletor de conta, a busca (título ou SKU do anúncio), a lista com título, SKU, situação (chip com ícone e texto), quantidade e preço **que o canal informou** e "Ver no {canal}"; anúncio com variações é uma linha-mãe recolhível, com uma linha por variação; **não há foto**: a linha não tem miniatura nem espaço reservado para ela; a paginação e os filtros são do servidor; "Última importação: {data e hora}" aparece no cabeçalho (teste: Vitest; integração da lista; revisão §7).
16. **Dado** a tela, **então** tem carregando (linhas-esqueleto), vazio sem conta ("Conecte uma conta para ver os anúncios." com "Conectar conta"), vazio com conta ("Nenhum anúncio encontrado nesta conta. Confira se a conta tem anúncios ativos no canal." com "Importar anúncios de novo" e o link do CA 12), importação em andamento ("Importando os anúncios… {N} até agora") e erro ("Não foi possível carregar os anúncios" com "Tentar de novo"); a 400 px as linhas viram cartões (teste: Vitest).
17. **Dado** a história, **então** `Ajuda/canais-anuncios.md` nasce no mesmo commit, com "Como os anúncios chegam aqui", "Criei um anúncio no canal e ele não apareceu" e "Por que não vejo a foto"; depois da primeira importação, o próximo passo oferecido é "Vincular os anúncios" (quando a MKT-00e2 existir) (teste: cobertura de ajuda; Vitest).

## Regras de negócio e técnicas
- **Esta história só lê o canal.** Nenhuma chamada altera anúncio, estoque ou preço.
- **Nada é apagado.** Anúncio que some ganha `removed_at`.
- **Toda leitura do canal passa pela fila** (MKT-00d1), com o limite, o lote e o rodízio dela.
- **O conector traduz**: situação, logística e variações chegam em tipos neutros; nenhum nome de canal no núcleo.
- **Anúncio de outro vendedor nunca entra.** O vendedor é conferido em toda leitura.
- **Link só `https` e no endereço do canal** (S-11); **sem foto** (revisão §7).
- **Publicar anúncio continua fora** (U-15, D-05): o ERP avisa do anúncio novo e aponta onde criar.
- **Jobs sempre com `tenantId`**; migration só aditiva; nenhum dado real de lojista ou de canal em código, seed ou teste.

## O que muda
- **Tabelas:** `marketplaces.listings` e `listing_variations` (modelo §2.2), sem coluna de imagem.
- **Conector:** grupo de anúncios (`ListListingsAsync`, `GetListingAsync`), a capacidade `Variations`, o endereço do canal para links e o endereço de "criar anúncio".
- **Fila:** executores `ImportListings` e `FetchListing`; recorrente diário de importação.
- **Consumidor:** `ChannelAccountConnected` (primeira importação).
- **Avisos:** "anúncios novos para vincular", agrupado.
- **Endpoints:** anúncios (lista, detalhe) e importar.
- **Permissões:** `marketplaces.view` (ver) e `marketplaces.edit` (importar).
- **Front:** `/app/canais/anuncios`, aba **Anúncios** no módulo e no detalhe da conta; OpenAPI e cliente gerado.

## Telas e estados
- **Anúncios** (`/app/canais/anuncios`), conforme [telas](../integracoes/marketplaces/04-telas.md) §5, sem a foto. As abas de vínculo chegam com a MKT-00e2; as colunas **Estoque** e **Preço** publicados, com a MKT-00g1 e a MKT-00h.

## Plano de testes
- **Unidade:** validação e corte dos dados do anúncio; regra do link; `raw_hash`.
- **Integração (Testcontainers):** `ListingImportTests` com o conector de teste: importar em páginas e retomar, anúncio que some e volta, releitura, item recusado, vendedor diferente, teto, anúncio novo (segunda importação), conta em cada situação, IDOR.
- **Contrato:** o executor lê as respostas saneadas de anúncio da MKT-000 pelo conector do canal quando ele existir (MKT-01c); aqui, o conector de teste.
- **Regressão:** casos na varredura única.
- **Arquitetura:** o módulo só referencia `*.Contracts`; leitura do canal só pela fila.
- **Vitest:** lista, linha-mãe e variações, link, estados, cartões a 400 px, ausência de imagem.
- **Carga (fora do PR):** conta com milhares de anúncios, marcada como carga.
- Sem teste de padrão repetido e sem E2E (MKT-01z).

## Fora do escopo
- Vínculo, sugestões, lote e planilha: **MKT-00e2**.
- Estoque e preço publicados: **MKT-00g1**, **MKT-00g2** e **MKT-00h**.
- Como o Mercado Livre entrega variações e anúncios de catálogo: **MKT-01c**.
- Publicar ou editar anúncio pelo ERP: épico **MKT-06** (D-05).
- E2E: **MKT-01z**.

## Pontos em aberto
- **O ERP não publica anúncio (D-05, [PO]).** Premissa: só importa; os paliativos são os da U-15.
- **Teto de anúncios por conta.** Premissa: sem limite comercial; só o teto técnico configurável.
- **Fechado (revisão §7) — foto do anúncio.** Sem foto: a política de conteúdo do site bloqueia imagem de fora, e ela não será aberta.
- **Fechado (S-11) — link "Ver no canal".** Só `https` e no endereço do canal.
- **Fechado (U-15) — anúncio criado no canal depois da conexão.** Vira aviso agrupado; o link para criar no canal fica na tela.
- **Fechado — tamanho.** A MKT-00e foi dividida em 00e1 (importar) e 00e2 (vincular) (revisão §2.2, UX 4).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), como MKT-00e, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a MKT-00e foi dividida, e esta parte fica com a importação; link só `https` e no endereço do canal (S-11); aviso de anúncio novo e link para criar no canal (U-15); sem foto (§7); cursor em `sync_cursors` e texto sem `CHECK` (A-10); conferência do vendedor em toda leitura; casos na varredura única (A-13). 17 critérios. | Claude |
| 05/12/2026 | 0.3 | Implementada. Tipos de pedido da fila: `listings.import` (um por conta, chave `all`; uma página por execução) e `listings.fetch` (chave = id do anúncio). Cursor em `sync_cursors` nos tipos `Listings` (última importação), `ListingsRun` (retomada) e `ListingsIncomplete` (importação que não conclui remoção). Contrato do conector ganha `ChannelHosts`, `CreateListingUrl`, `ListListingsAsync` e `GetListingAsync` (padrão "não suportado"). Fora desta história: o aviso de "anúncio novo" não some ao vincular (não há vínculo até a MKT-00e2, que fecha o aviso) e as colunas `sold_units_30d` e `sold_amount_30d` (ninguém as preenche aqui). | Claude |
