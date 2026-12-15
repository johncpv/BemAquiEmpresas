# MKT-01c — Anúncios do Mercado Livre: variações e anúncios de catálogo

| Campo | Valor |
|---|---|
| ID | MKT-01c |
| Título | O conector do Mercado Livre lista e relê os anúncios da conta e os entrega à base nos tipos neutros: situação, SKU, variações com os atributos, anúncio de catálogo e anúncio atendido pelo centro do canal |
| Tamanho | M |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 07/12/2026; aguarda revisão) |
| Requisitos | [Plano](../integracoes/marketplaces/00-plano.md) §5 (Anúncios e vínculos) e §6 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §3 (itens 4 e 5), §4 (Estoque, Preço, Limite de taxa) e §6 (anúncios de catálogo sem fonte) · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.2 e §5.1 (anúncios) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §5 · [telas](../integracoes/marketplaces/04-telas.md) §5 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §2 e §7.5 · MKT-00e, MKT-01a |
| Dependências | MKT-00e, MKT-01a |
| Bloqueia | MKT-01d |
| Repositórios | ERP |
| Ordem | 6 do marco M1 (fecha o marco, antes da MKT-01z) |

> **Texto de tela.** Diz-se **Anúncio**, **Variação**, **"Catálogo"** (chip) e **"Enviado pelo canal"** (chip). Nunca "item", "user product", "Full" como rótulo de regra nem o código de situação do canal.

## User story
Como **dono de uma empresa que vende no Mercado Livre**, quero **ver no sistema todos os meus anúncios, com cada variação separada e sabendo quais são de catálogo e quais o próprio canal envia**, para **vincular cada um ao produto certo e não mandar estoque para onde não devo**.

## Contexto (conferido no código em 03/12/2026)
- **A base já importa e vincula.** A MKT-00e entrega `listings`, `listing_variations`, `listing_links`, os executores `ImportListings` e `FetchListing`, a sugestão por SKU e a tela; a MKT-00d, a fila e o orçamento de chamadas; a MKT-01a, o conector do Mercado Livre com a autorização e o `HttpClient` de hosts fixos.
- **O produto com grade existe no Catálogo:** o pai da grade não é vendável e a variação é o produto vendável (`src/Modules/Catalog/BemAqui.Catalog.Contracts/CatalogContracts.cs:23-40`). É a ele que a variação do anúncio se vincula.
- **O canal de preço `Marketplace` já existe** no Catálogo (`src/Modules/Catalog/BemAqui.Catalog.Domain/Catalog.cs:137-145`), mas a tabela desse canal ainda não pode ser criada (plano §1.2); não é desta história.
- **Imagem de fora não carrega** (`img-src 'self' data: blob:`, `src/Host/BemAqui.Host/Security/SecurityHeadersMiddleware.cs:10`): a tela não mostra a foto do anúncio (MKT-00e).
- **O que se levantou do canal, só por trecho de busca** (benchmark §3 e §4): a quantidade fica no anúncio ou na variação; há anúncios com **estoque por origem**, em que o campo de quantidade do anúncio é ignorado; anúncio com automatização de preço recusa edição; os campos de preço do anúncio estão sendo trocados por uma API de preços; o limite de taxa é principalmente por aplicativo. **Sem fonte** (benchmark §6): anúncios de catálogo, onde fica o SKU do anúncio, a paginação de contas grandes e os códigos de situação.
- **Nada do Mercado Livre existe no código** além do que a MKT-01a e a MKT-01b trazem.

## Glossário
- **Variação:** a combinação de atributos de um anúncio (cor, tamanho), com SKU, preço e quantidade próprios.
- **Anúncio de catálogo:** anúncio ligado à ficha de produto do canal, que concorre pela compra na página do produto.
- **Atendido pelo centro do canal:** anúncio cujo estoque está no depósito do canal (`fulfillment = Channel`); no Mercado Livre, o Full.
- **Estoque por origem:** modelo em que o estoque não fica no anúncio, e sim num recurso próprio do canal.
- **Respostas montadas:** respostas de teste escritas à mão, com ids fictícios.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant com `marketplaces` ou `marketplace_mercadolivre` desligado, **quando** os recorrentes disparam ou chega um aviso de anúncio, **então** nenhuma importação roda para ele, o aviso é gravado como ignorado e os anúncios já importados ficam em leitura; para quem não tem o canal, a tela de anúncios e o Catálogo são os de antes (teste: integração desligando cada módulo).

### Listar e reler
2. **Dado** uma conta `Connected`, **quando** a fila executa `ImportListings`, **então** o conector lista os anúncios em páginas e busca os detalhes em lotes do tamanho de `Limits`, devolvendo a página neutra com o cursor; a base grava e retoma como na MKT-00e (teste: integração com servidor HTTP falso e três páginas montadas).
3. **Dado** uma conta com mais anúncios do que a paginação comum do canal alcança, **quando** importo, **então** o conector usa o modo de varredura que o canal oferece para listas grandes, sem perder nem repetir anúncio; o limite e o modo ficam em `Limits`, a confirmar (teste: integração com páginas montadas acima do limite configurado).
4. **Dado** a situação do anúncio no canal, **quando** o conector a traduz, **então** vira `Active`, `Paused`, `Closed` ou `UnderReview`; situação desconhecida vira `UnderReview` (não recebe nada) e abre um evento de saúde informativo com o código (teste: unidade com cada situação e uma inventada).
5. **Dado** um anúncio, **quando** o conector lê o SKU, **então** usa a ordem de leitura declarada no conector (o atributo de SKU do vendedor e, na falta dele, o campo antigo), a confirmar; sem SKU, o anúncio vem sem sugestão (teste: unidade com os três casos).
6. **Dado** um pedido `FetchListing`, **quando** é executado, **então** o conector relê um anúncio só; resposta "não existe" marca o anúncio como removido; "muitas chamadas" e "não autorizado" viram os erros neutros que a fila trata (teste: integração por caso).
7. **Dado** uma reimportação sem mudança no canal, **quando** roda, **então** o `raw_hash` é o mesmo e nada é gravado nem enfileirado; o hash é calculado sobre os campos que o ERP usa, não sobre a resposta inteira (teste: integração com a mesma resposta em ordem de campos diferente).

### Variações
8. **Dado** um anúncio com variações, **quando** é importado, **então** `has_variations` fica verdadeiro e nasce uma `listing_variations` por variação, com o id externo, o SKU próprio, os atributos (nome e valor), o preço e a quantidade; a sugestão por SKU é por variação (teste: integração com anúncio montado de duas cores e três tamanhos).
9. **Dado** uma variação removida no canal, **quando** o anúncio é relido, **então** ela ganha `removed_at`, e o vínculo dela aparece em "Com erro" com "O anúncio mudou no canal e não bate com o vínculo" e a ação "Conferir vínculo"; as outras variações não mudam (teste: integração).
10. **Dado** uma variação nova no canal, **quando** o anúncio é relido, **então** ela aparece em "Sem vínculo" (ou em "Sugestão de vínculo", se o SKU bater) e as variações já vinculadas seguem como estão (teste: integração).
11. **Dado** um anúncio que passou a ter variações, ou deixou de ter, **quando** é relido, **então** o vínculo antigo (do anúncio inteiro ou das variações) não é reaproveitado: vai para "Com erro" com a ação "Conferir vínculo", e nada é publicado por ele (teste: integração nos dois sentidos).

### Anúncio de catálogo e centro do canal
12. **Dado** um anúncio de catálogo, **quando** é importado, **então** `is_catalog` fica verdadeiro e a linha mostra o chip "Catálogo"; ele é vinculado como qualquer outro, e o par "anúncio comum e anúncio de catálogo do mesmo produto" é aceito como dois anúncios ligados ao mesmo produto (teste: integração).
13. **Dado** um anúncio cujo tipo de logística é o do centro do canal, **quando** é importado, **então** `fulfillment` é `Channel` e a linha mostra "Enviado pelo canal"; ele pode ser vinculado e nunca receberá estoque (D-15); se o tipo de logística mudar no canal, a releitura atualiza a marca (teste: integração).
14. **Dado** um anúncio com estoque por origem, **quando** é importado, **então** o conector grava essa característica nos dados próprios do conector do anúncio, para a MKT-01d escolher o caminho de envio de estoque; nesta história ela só é mostrada no detalhe ("Estoque controlado por origem no canal") (teste: integração).

### Segurança
15. **[Segurança]** **Dado** a resposta do canal para um anúncio, **quando** o conector a lê, **então** ela é tratada como não confiável: id fora do formato configurado, título com HTML ou caractere de controle, atributo gigante, endereço do anúncio fora dos hosts do canal, preço ou quantidade negativos, não numéricos ou em moeda diferente de BRL fazem o **item** ser saneado ou recusado, sem derrubar a página; o que foi recusado conta num evento de saúde (teste: unidade com anúncios montados maliciosos).
16. **[Segurança]** **Dado** a releitura de um anúncio, **quando** a resposta traz um vendedor diferente do da conta, **então** o anúncio é descartado e nada é gravado: a conta só enxerga o que é dela, mesmo que o id venha de um aviso forjado ou de outra conta da mesma empresa (teste: integração com duas contas e dois tenants).
17. **[Segurança]** **Dado** uma conta com milhares de anúncios, **quando** importo e reimporto, **então** as chamadas respeitam o orçamento da conta e do aplicativo, a importação cede a vez a pedidos de prioridade maior e uma resposta "muitas chamadas" pausa em vez de repetir (teste: integração contando as chamadas no servidor falso; o volume grande fica no teste de carga, fora do PR).
18. **[Segurança]** **Dado** o repositório, **quando** as varreduras rodam, **então** o nome do canal, os nomes de campo e os números dele só aparecem na pasta do conector; as respostas de teste são montadas, com ids fictícios e o aviso de origem, sem anúncio, vendedor ou imagem reais; e o token usado nas chamadas não aparece em log (teste: varreduras da MKT-00a e da MKT-01a; canário).

### Tela e ajuda
19. **Dado** a tela de anúncios com uma conta do Mercado Livre, **quando** abro, **então** o anúncio com variações é uma linha-mãe recolhível com uma linha por variação (atributos em texto: "Azul · M"), os chips "Catálogo" e "Enviado pelo canal" trazem texto e ícone, e "Abrir no Mercado Livre" abre o anúncio no canal em outra aba, sem repassar a origem; carregando, vazio e erro são os da MKT-00e; a 400 px cada variação é um cartão dentro do cartão do anúncio (teste: Vitest).
20. **Dado** a história, **então** `Ajuda/canais-anuncios.md` ganha, no mesmo commit, "Variações", "Anúncio de catálogo" e "Enviado pelo canal", com `<Dica>` nos dois chips; depois da primeira importação, o próximo passo oferecido é "Ver sugestões" (ou "Ver anúncios sem vínculo", quando não há sugestão) (teste: cobertura de ajuda; Vitest).

## Regras de negócio e técnicas
- **O conector traduz; a base decide.** Situação, logística, variações e catálogo chegam em tipos neutros; a regra de vínculo e de quem recebe estoque é da base.
- **Anúncio de outro vendedor nunca entra.** A conferência do vendedor é feita em toda leitura.
- **Tudo do canal é configuração a confirmar.** Antes de codar, conferir na documentação oficial, logada: recursos de listagem e de detalhe, tamanho do lote, paginação de contas grandes, onde fica o SKU, códigos de situação, marca de catálogo, tipos de logística e o modelo de estoque por origem.
- **Esta história só lê.** Nenhuma chamada altera anúncio, estoque ou preço no canal (isso é da MKT-01d).
- **Sem migration e sem job novo**, além de uma coluna aditiva para os dados próprios do conector (ver Pontos em aberto). Os jobs são os da base, com `tenantId`.
- **Nenhum dado real** de lojista ou de canal em código, seed ou teste.

## O que muda
- **Conector do Mercado Livre:** `ListListingsAsync`, `GetListingAsync`, a capacidade `Variations` e `ChannelFulfillment`, os limites de listagem e os mapas de situação e de logística.
- **Coluna aditiva:** `listings.connector_data` (jsonb nulo, só chaves do conector, validado por ele).
- **Saúde:** eventos informativos de item recusado e de situação desconhecida.
- **Front:** linha-mãe e variações, chips "Catálogo" e "Enviado pelo canal", "Abrir no Mercado Livre", aviso de estoque por origem no detalhe.
- **Tabelas novas, contratos entre módulos, eventos e permissões:** nenhum.

## Telas e estados
- **Anúncios e vínculos** (`/app/canais/anuncios`), conforme [telas](../integracoes/marketplaces/04-telas.md) §5 ("Variação"): linha-mãe recolhível, chips e o atalho para o canal.
- **Detalhe do anúncio:** os dados que o canal informou e, quando houver, "Estoque controlado por origem no canal".

## Plano de testes
- **Unidade:** tradução de situação e de logística; leitura do SKU; cálculo do `raw_hash`; saneamento e recusa de item.
- **Integração (Testcontainers):** `MercadoLivreListingTests` com servidor HTTP falso e respostas montadas: páginas, conta grande, releitura, removido, variações (nova, removida, anúncio que ganha e perde variações), catálogo, centro do canal, estoque por origem, vendedor diferente, erros neutros, módulos desligados.
- **Contrato:** as respostas montadas ficam numa pasta de exemplos versionada, com o aviso "montadas a partir da documentação pública; conferir na documentação logada".
- **Segurança:** canário de token; varredura de nome de canal e de dado real; conta e empresa trocadas.
- **Vitest:** linha-mãe, variações, chips, cartões a 400 px.
- **Carga (fora do PR):** conta com milhares de anúncios.
- Sem teste de padrão repetido. **Sem E2E** (MKT-01z).

## Fora do escopo
- Enviar estoque e preço, tratar "recusado pelo canal" e os dois caminhos de estoque: **MKT-01d**.
- Publicar, editar, pausar ou encerrar anúncio pelo ERP: épico **MKT-06** (D-05).
- Foto do anúncio na tela (MKT-00e, Pontos em aberto).
- Perguntas dos compradores nos anúncios.
- Homologação com usuários de teste e E2E: **MKT-01z**.

## Pontos em aberto
- **Estoque no centro do canal (D-15, [PO]).** Premissa: o anúncio é lido, pode ser vinculado e nunca recebe estoque.
- **Publicar anúncio fora (D-05, [PO]).** Premissa: esta história só lê.
- **Cadastro do aplicativo e conta de teste (D-01).** Premissa: desenvolvimento contra respostas montadas.
- **Anúncios de catálogo sem fonte** (benchmark §6). Premissa (a mais segura): tratar o anúncio de catálogo como um anúncio independente, só com a marca; não assumir que o canal sincroniza estoque entre ele e o anúncio comum.
- **Estoque por origem** (benchmark §3, item 5). Premissa: aqui só se registra a característica; os dois caminhos de envio são da MKT-01d.
- **Novo — onde guardar o que é só do conector no anúncio.** O modelo §2.2 não tem a coluna (só a conta tem `connector_settings`). Premissa: `listings.connector_data` (jsonb, aditiva), com chaves fixas validadas pelo conector e sem dado pessoal.
- **Novo — anúncio que ganha ou perde variações.** Não está nos fluxos. Premissa: o vínculo antigo não é reaproveitado e vai para "Com erro".
- **Novo — situação desconhecida.** Premissa: `UnderReview` (não publica nada) com evento informativo, em vez de falhar a importação.
- **Novo — moeda e país.** Premissa: anúncio fora de BRL é importado sem preço e sinalizado; junto com a MKT-01a (só a operação brasileira).
- **Novo — teto de anúncios por conta.** Concorrentes limitam por plano (benchmark §1.2). Premissa: sem limite comercial; só o teto técnico configurável da MKT-00e.
- **Novo — kits e pacotes do próprio canal.** O plano trata kit como produto do ERP; não diz nada de anúncio que o canal monta como pacote. Premissa: importado como anúncio comum; a quantidade por unidade vendida resolve o caso simples.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), com o contexto conferido no código. | Claude |
| 07/12/2026 | 1.0 | Implementada: leitura dos anúncios do Mercado Livre (busca por página e varredura acima de 1.000, detalhe em lote, anúncio avulso), variações, catálogo, envio pelo canal e estoque por origem, anúncio de outro vendedor descartado, vínculo que deixou de valer vira pendência "O anúncio mudou no canal", tela e ajuda. Decisões na PR, pendentes de confirmação do PO. | Claude |
