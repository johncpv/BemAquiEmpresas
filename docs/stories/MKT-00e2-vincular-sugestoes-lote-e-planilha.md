# MKT-00e2 — Vincular: sugestões, lote e planilha

| Campo | Valor |
|---|---|
| ID | MKT-00e2 |
| Título | O ERP sugere o vínculo de cada anúncio a um produto (SKU igual, código de barras ou SKU quase igual), deixa a pessoa confirmar em lote, vincular à mão ou por planilha, por variação, a um kit e com a quantidade por unidade vendida, e mostra primeiro o que mais vende |
| Tamanho | M |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.2, §3 (S-4), §4 (A-10), §5 (U-2, U-15) e §7 (permissão de vincular) · [Plano](../integracoes/marketplaces/00-plano.md) §2.3 e §5 (Anúncios e vínculos) · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.2, §5.4 e §6 (`ProductChanged`) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §5 · [telas](../integracoes/marketplaces/04-telas.md) §2 (passo 2), §5, §15 e §17 (pontos 4 e 5) · [benchmark](../integracoes/marketplaces/01-benchmark.md) §2 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §2 e §7.5 |
| Dependências | MKT-00e1 |
| Bloqueia | MKT-00g1, MKT-00h, MKT-00j2, MKT-01c |
| Repositórios | ERP |
| Ordem | 6 do marco M1 |

> **Texto de tela.** Diz-se **Vínculo**, **Sem vínculo**, **Sugestão de vínculo**, **"Quase igual: confira"** e **Quantidade por unidade vendida**. Nunca "mapeamento", "de-para" nem "listing".

## User story
Como **dono de uma empresa com centenas de anúncios**, quero **aceitar de uma vez as sugestões certas, resolver o resto pela planilha ou à mão e começar pelo que mais vende**, para **o sistema saber qual produto cada anúncio vende sem eu passar dias vinculando um a um**.

## Contexto (conferido no código em 03/12/2026)
- **Produto vendável.** `ISellableProducts` resolve produto por id e o par produto ↔ item de estoque (`FindAsync`, `FindManyAsync`, `ItemLinksAsync`: `src/Modules/Catalog/BemAqui.Catalog.Contracts/CatalogContracts.cs:41-53`). O **pai de uma grade não é vendável**: vende-se a variação (`:38-40`); o `SellableProduct` traz `ParentProductId` e `IsActive` (`:23-35`).
- **O "código do produto" é o código do item de estoque.** Ele aparece em `CatalogListing(Product, Code, Gtin)` (`CatalogContracts.cs:93`). A busca em lote por código existe no Estoque: `IItems.FindByCodesAsync` (`src/Modules/Inventory/BemAqui.Inventory.Contracts/Items.cs:57`). Caminho da sugestão: código → item (Estoque) → produto (`ItemLinksAsync`).
- **Código de barras.** `ICatalogLookup.ByGtinAsync` acha o produto pelo GTIN; há também `SearchAsync` (termo) e `ByPluAsync` (`CatalogContracts.cs:74-80`).
- **Kit.** `IKits.ForItemsAsync` devolve a composição e `AvailableAsync` o disponível pelo menor componente (`src/Modules/Catalog/BemAqui.Catalog.Contracts/KitContracts.cs:19-31`).
- **Produto desativado ou excluído.** O Catálogo publica `ProductChanged(ProductId)` (`CatalogContracts.cs:128`).
- **Importação por planilha** já existe no Catálogo (CAT-02) e é o molde de prévia com erro por linha.
- **O que a revisão achou (UX 4, segurança 3).** Só a sugestão por SKU exato deixava a maior parte de uma conta com centenas de anúncios para vincular à mão, sem ordem de importância; e a quantidade por unidade aceitava fração, o que permite, por engano ou má-fé, publicar estoque multiplicado.
- A MKT-00e1 entrega `listings`, `listing_variations`, a importação e a lista de anúncios.

## Glossário
- **Vínculo:** a ligação de um anúncio, ou de uma variação, a um produto vendável, com a quantidade por unidade vendida (`listing_links`).
- **Sugestão de vínculo:** vínculo proposto pelo sistema (`Suggested`), que ainda não vale para nada.
- **Quase igual:** sugestão em que o SKU do anúncio só bate com o código do produto depois de ignorar maiúsculas e espaços. Nunca vem marcada.
- **Quantidade por unidade vendida:** quantas unidades do produto saem a cada venda do anúncio (caixa com 6 = 6). **Inteira e maior ou igual a 1.**
- **Peso dos sem vínculo:** a parte das vendas dos últimos 30 dias que vem de anúncios ainda sem vínculo.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplaces`, **quando** a varredura única roda, **então** os casos desta história passam: as rotas de vínculo e de planilha respondem 403 `module_not_released` e o consumidor de `ProductChanged` não grava nada; o Catálogo e o Estoque são os de antes (teste: casos acrescentados a `MarketplacesDisabledSweepTests`).
2. **Dado** todos os tenants, **quando** a migration roda, **então** só entram `listing_links` e `listing_link_issues` no schema `marketplaces`: a pendência do vínculo é **linha de tabela**, não coluna `jsonb`, e o tipo dela é texto conferido no domínio (teste: migration sobre cópia; A-10).

### Sugestões
3. **Dado** um anúncio, ou uma variação, sem vínculo, **quando** o SKU do anúncio é **igual** ao código de **um e só um** produto vendável ativo, **então** nasce um vínculo `Suggested`, origem `SkuMatch`, com quantidade por unidade 1; SKU vazio, ou igual ao código de mais de um produto, fica sem essa sugestão (teste: integração com os três casos).
4. **Dado** um anúncio sem sugestão por SKU, **quando** o **código de barras** que o canal informa é o de **um e só um** produto vendável ativo, **então** nasce a sugestão com origem `BarcodeMatch` e o motivo "Código de barras igual"; código de barras inválido ou de mais de um produto não sugere (teste: integração; U-2).
5. **Dado** um anúncio ainda sem sugestão, **quando** o SKU do anúncio bate com o código de um e só um produto **ignorando maiúsculas, minúsculas e espaços**, **então** nasce a sugestão com origem `SkuNormalized`, mostrada com o chip **"Quase igual: confira"** e os dois códigos lado a lado; ela **nunca vem marcada** no lote e "Marcar todas" não a inclui (teste: integração e Vitest; U-2).
6. **Dado** uma sugestão, **quando** nada mais acontece, **então** ela **não vale para nada**: só vínculo `Confirmed` publica estoque e preço e resolve linha de pedido; e, numa nova importação, vínculo confirmado não é tocado, e sugestão cujo SKU mudou no canal é refeita ou some (teste: unidade da regra que as próximas histórias usam; integração).

### Confirmar em lote
7. **Dado** a aba "Sugestão de vínculo" e **`marketplaces.edit`**, **quando** aciono "Vincular sugestões", **então** vejo a prévia com anúncio, produto sugerido e motivo, as sugestões **exatas** (SKU igual e código de barras igual) já marcadas, as "Quase igual: confira" desmarcadas, e o botão com a contagem (**"Vincular 87 anúncios"**); linha com conflito (produto inativo, SKU repetido no cadastro) vem sem caixa, com o motivo, e nunca entra no lote (teste: Vitest; integração da prévia; revisão §7 para a permissão).
8. **Dado** a confirmação, **quando** aplico o lote, **então** os vínculos marcados viram `Confirmed`, com quem e quando; os que não puderam (o produto mudou no meio do caminho) voltam na resposta com o motivo; o resultado é anunciado em `aria-live` ("87 anúncios vinculados. 3 não puderam ser vinculados: ver motivos"); o lote tem teto de itens por chamada (teste: integração; Vitest).
9. **Dado** um lote aplicado há poucos minutos, **quando** aciono "Desfazer", **então** o lote inteiro volta a `Suggested`, com auditoria; depois do prazo, a ação some (teste: integração com o relógio controlado).

### Vincular à mão
10. **Dado** um anúncio sem vínculo e `marketplaces.edit`, **quando** aciono "Vincular", **então** busco o produto por código, nome ou código de barras, informo a quantidade por unidade vendida e confirmo com **"Vincular"** → "Anúncio vinculado"; o vínculo nasce `Confirmed`, origem `Manual` (teste: integração; Vitest).
11. **[Segurança]** **Dado** a quantidade por unidade vendida, **quando** é informada na tela, no lote ou na planilha, **então** só é aceita se for **inteira e maior ou igual a 1**, até o teto configurado; zero, negativa, fração (0,5; 1,5), texto ou valor acima do teto respondem 422 "Informe um número inteiro a partir de 1", e a coluna é inteira no banco: um vínculo nunca multiplica o estoque publicado (teste: unidade e integração com os cinco casos; S-4).
12. **Dado** um anúncio com variações, **quando** tento vincular o anúncio inteiro, **então** recebo 422: ele só é vinculado por variação; **dado** um produto que é kit, **então** o vínculo é aceito, a linha mostra o chip "Kit" e o painel mostra os componentes e a quantidade de cada um que a venda vai baixar; **dado** um anúncio atendido pelo centro do canal (`fulfillment = Channel`), **então** o vínculo é aceito, a linha mostra "Enviado pelo canal" e ele nunca receberá estoque (D-15) (teste: integração nos três casos; Vitest).
13. **Dado** `marketplaces.edit`, **quando** aciono "Trocar vínculo" ou "Desvincular", **então** a mudança é auditada com antes e depois; duas mudanças juntas no mesmo vínculo resultam em uma aceita e outra com 409 `concurrency_conflict`; um segundo vínculo para o mesmo anúncio ou variação é recusado com 409 (teste: integração).
14. **[Segurança]** **Dado** duas contas e dois tenants, **quando** tento vincular, trocar, desvincular, exportar ou importar pela rota de outra conta ou de outra empresa, **então** recebo 404; produto inexistente, inativo ou pai de grade responde 422, sem revelar nada de outra empresa (teste: integração de IDOR entre contas e entre empresas).

### Planilha
15. **[Segurança]** **Dado** a tela de anúncios e `marketplaces.view`, **quando** aciono "Exportar vínculos", **então** baixo uma planilha com uma linha por anúncio ou variação (conta, id e título do anúncio, variação, SKU do anúncio, código do produto vinculado ou sugerido, quantidade por unidade, situação do vínculo); toda célula de texto que começa com `=`, `+`, `-`, `@`, tabulação ou retorno de carro sai **neutralizada**, porque título e SKU vêm do canal; a exportação tem limite de taxa e é auditada (teste: integração com anúncio de título `=CMD(...)`; U-2).
16. **[Segurança]** **Dado** `marketplaces.edit`, **quando** envio a planilha preenchida (código do produto e quantidade), **então** o arquivo é conferido (tipo, tamanho e número de linhas máximos; fórmula nunca é avaliada; valores lidos como texto) e vejo a **prévia**: quantas linhas vinculam, quantas trocam, quantas não mudam e cada linha com erro e o motivo (anúncio que não é desta conta, produto inexistente ou inativo, quantidade inválida, anúncio com variações na linha-mãe); **nada é gravado antes de "Vincular {N} anúncios"**; confirmado, vale como um lote, com "Desfazer" e auditoria (teste: integração com arquivo válido, com erros, gigante e de outro tipo; U-2).

### O que mais vende primeiro
17. **Dado** a aba "Sem vínculo", **quando** abro, **então** a ordem padrão é pelas **vendas dos últimos 30 dias**, do maior para o menor, com a quantidade vendida na linha; e o cabeçalho e o passo 2 do Primeiros passos mostram o peso: **"21 anúncios sem vínculo respondem por 34% das suas vendas"**; conta sem dado de venda cai na ordem alfabética e a frase do peso não aparece (teste: integração da ordem e do cálculo; Vitest; U-2).

### Produto e anúncio mudam
18. **Dado** um vínculo confirmado, **quando** o produto é desativado ou excluído (`ProductChanged`), **então** nasce a pendência "Produto vinculado está inativo" em `listing_link_issues`, o vínculo aparece em "Com erro" com a ação "Trocar vínculo" e deixa de valer para estoque, preço e pedido até ser resolvido; reativado o produto, a pendência fecha (teste: integração do consumidor).
19. **Dado** um produto sem anúncio vinculado e o módulo liberado, **quando** estou no painel de vínculo ou na tela do produto, **então** há a ação **"Copiar o código para o SKU do anúncio"**, que copia o código do produto e explica "Cole no campo SKU do anúncio, no {canal}. Na próxima importação o sistema sugere o vínculo sozinho."; é uma ação só de tela, e o Catálogo não passa a depender do módulo (teste: Vitest; arquitetura de referências entre módulos sem mudança; U-15).

### Tela
20. **Dado** `/app/canais/anuncios` e `marketplaces.view`, **quando** abro, **então** a lista da MKT-00e1 ganha quatro abas-filtro com contagem: **Sem vínculo · Sugestão de vínculo · Vinculados · Com erro**; a tela abre na primeira aba com contagem maior que zero; a busca aceita também o código do produto; filtros e contagens são do servidor (teste: Vitest; integração da contagem).
21. **Dado** as abas e os painéis, **então** têm carregando, aba vazia com mensagem positiva e a indicação da próxima aba com pendência, e erro ("Não foi possível carregar os vínculos" com "Tentar de novo"); conta `Paused`, `AccessExpired`, `Disconnected` ou com o canal não liberado deixa tudo em leitura, com o motivo; a 400 px as linhas viram cartões, e o lote e a planilha mostram "Disponível no computador" (teste: Vitest).
22. **Dado** a história, **então** `Ajuda/canais-anuncios.md` ganha, no mesmo commit, uma entrada por aba, "Vincular pela planilha" e "Quase igual: confira"; "Vínculo" e "Quantidade por unidade vendida" ganham `<Dica>` ("Se o anúncio vende uma caixa com 6, informe 6. Sempre um número inteiro."); o passo 2 do Primeiros passos mostra as contagens, o peso e "Ver sugestões"; e depois de vincular o próximo passo oferecido é o que ainda falta ("Ver anúncios sem vínculo") (teste: cobertura de ajuda; Vitest).

## Regras de negócio e técnicas
- **Só vínculo confirmado vale.** Sugestão é proposta; nada é publicado nem resolvido por ela.
- **Vínculo não pode virar arma (S-4).** Quantidade inteira, maior ou igual a 1, com teto.
- **Vincular é `marketplaces.edit`** (revisão §7): confirmar, vincular à mão, trocar, desvincular e importar planilha. Ver e exportar é `marketplaces.view`.
- **"Quase igual" nunca entra sozinho.** Só o que é exato vem marcado.
- **Anúncio com variações só se vincula por variação.**
- **Um produto pode estar em vários anúncios**; um anúncio (ou variação) aponta para um produto só.
- **Nada é apagado.** Vínculo desfeito fica na auditoria.
- **Planilha é entrada não confiável**, na ida e na volta: células neutralizadas na exportação, fórmula nunca avaliada na importação.
- **Esta história não publica nada no canal.**
- **Migration só aditiva; nenhum dado real** de lojista ou de canal em código, seed ou teste.

## O que muda
- **Tabelas:** `marketplaces.listing_links` (quantidade por unidade inteira) e `listing_link_issues`.
- **Sugestão:** três origens (`SkuMatch`, `BarcodeMatch`, `SkuNormalized`), refeitas a cada importação.
- **Consumidor:** `ProductChanged` (pendência no vínculo).
- **Contratos usados:** `IItems.FindByCodesAsync`, `ISellableProducts`, `ICatalogLookup`, `IKits`. Nenhum contrato novo em outro módulo.
- **Endpoints:** contagens por aba, prévia e confirmação do lote, desfazer, vincular, trocar, desvincular, exportar e importar planilha (prévia e confirmação).
- **Permissões:** `marketplaces.view` (ver e exportar) e `marketplaces.edit` (todo o resto).
- **Front:** abas de vínculo em `/app/canais/anuncios`, painel de vínculo, painel do lote, painel da planilha, ação "Copiar o código para o SKU do anúncio", passo 2 do Primeiros passos; OpenAPI e cliente gerado.

## Telas e estados
- **Anúncios e vínculos** (`/app/canais/anuncios`), conforme [telas](../integracoes/marketplaces/04-telas.md) §5: as quatro abas, a ordem por vendas e o peso dos sem vínculo.
- **Vincular em lote** (painel lateral com a prévia), **Vincular** (painel com busca de produto) e **Vincular pela planilha** (exportar, enviar, prévia).
- **Primeiros passos:** passo 2 ("Vincular os anúncios"), com o peso.

## Plano de testes
- **Unidade:** as três regras de sugestão; normalização do SKU; quantidade por unidade; neutralização de célula; regra "só confirmado vale".
- **Integração (Testcontainers):** `ListingLinkTests` com o conector de teste: sugestão (um, nenhum e vários produtos; código de barras; quase igual), reimportar sem tocar no confirmado, prévia e lote, desfazer, vínculo à mão, quantidade inválida, variação, kit, centro do canal, trocar, desvincular, concorrência, único, IDOR, exportar, importar planilha (válida, com erros, gigante), ordem por vendas e peso, produto desativado e reativado, conta em cada situação.
- **Regressão:** casos na varredura única.
- **Arquitetura:** o módulo só referencia `*.Contracts`; ninguém referencia o Marketplaces.
- **Vitest:** abas e contagens, chip "Quase igual: confira", painel de vínculo, lote com `aria-live`, planilha, peso, estados, cartões a 400 px.
- **Carga (fora do PR):** sugestão e contagens numa conta com milhares de anúncios.
- Sem teste de padrão repetido e sem E2E (MKT-01z).

## Fora do escopo
- Importar os anúncios e a lista: **MKT-00e1**.
- Estoque publicado e a prévia antes de ligar: **MKT-00g1**. Preço publicado: **MKT-00h**.
- Linha de pedido sem vínculo e "Aguardando vínculo": **MKT-00j2**.
- Publicar ou editar anúncio pelo ERP, inclusive gravar o SKU no anúncio pelo ERP: épico **MKT-06** (D-05).
- Copiar os vínculos de uma conta desconectada para a conta nova (a exportação e a importação por planilha resolvem o caso).
- E2E: **MKT-01z**.

## Pontos em aberto
- **Anúncio atendido pelo centro do canal (D-15, [PO]).** Premissa: pode ser vinculado e nunca recebe estoque.
- **De onde vêm as vendas dos últimos 30 dias na entrega M1.** Os pedidos só chegam na M2. Premissa: enquanto não há pedido importado, a ordem usa a quantidade vendida que o canal informa no anúncio, quando o conector a tem (a MKT-000 e a MKT-01c confirmam); depois da M2, usa os pedidos do ERP. Sem dado, ordem alfabética e sem a frase do peso (CA 17).
- **Teto da quantidade por unidade.** Premissa: 1.000, configurável.
- **Dois anúncios para o mesmo produto.** Premissa: permitido (anúncio comum e de catálogo do mesmo produto são o caso normal); a prévia só avisa.
- **Fechado (U-2) — vínculo "Parecido" no lote (telas §17, ponto 4).** Entra como "Quase igual: confira", só por diferença de maiúsculas e espaços, nunca marcado.
- **Fechado (S-4) — quantidade por unidade.** Inteira e maior ou igual a 1; a fração e as quatro casas saíram.
- **Fechado (revisão §7) — permissão de vincular.** `marketplaces.edit`, e não `create`.
- **Fechado (A-10) — pendência do vínculo.** Tabela `listing_link_issues`, no lugar da coluna `issue`.
- **Fechado (U-2) — copiar vínculos da conta antiga.** Pela planilha.
- **Fechado — "código do produto".** É o código do item de estoque; a sugestão usa `IItems.FindByCodesAsync` e `ISellableProducts.ItemLinksAsync`, sem contrato novo.

## Decisões da implementação
| # | Ponto | Decisão |
|---|---|---|
| 1 | Vendas dos últimos 30 dias na M1 | Decisão (pendente de confirmação do PO): porta `IListingSalesSource`, sem fonte na M1 (o conector de teste não informa venda); sem dado, ordem alfabética e sem a frase do peso. O peso usa a quantidade vendida. A MKT-01c (ou a M2, com os pedidos) liga a fonte. |
| 2 | Partição das abas | Decisão (pendente de confirmação do PO): Sem vínculo = sem vínculo e sem sugestão; Sugestão de vínculo = tem sugestão; Com erro = confirmado com pendência aberta; Vinculados = o resto com vínculo confirmado. O peso é calculado sobre os Sem vínculo. |
| 3 | Desvincular | Decisão (pendente de confirmação do PO): exclusão lógica (`is_deleted`), auditada com antes e depois; a sugestão que deixou de se sustentar também sai por exclusão lógica. |
| 4 | Sugestão na planilha exportada | Decisão (pendente de confirmação do PO): o código do produto sai só para vínculo confirmado; a sugestão vai numa coluna à parte ("Produto sugerido (confira e copie)"), para a volta da planilha nunca confirmar "Quase igual" sem querer. |
| 5 | Fórmula na planilha | Decisão (pendente de confirmação do PO): linha com fórmula é recusada com o motivo, e a fórmula nunca é avaliada; célula exportada perigosa ganha apóstrofo literal, que sai na volta. |
| 6 | Conta em leitura | Decisão (pendente de confirmação do PO): vincular, trocar, desvincular, lote e planilha exigem a conta `Connected` e o canal liberado; senão 409 `account_read_only` (com o motivo) ou 403 `module_not_released`. Exportar continua liberado. |
| 7 | Tetos | Decisão (pendente de confirmação do PO): "Desfazer" por 10 minutos; lote de até 500 por chamada; planilha de até 2 MB, 2.000 linhas e 4 MB descompactada (era 40 MB; revisão de segurança B3); quantidade por unidade até 1.000. Tudo em `Marketplaces:Links`. |
| 8 | Quantidade como texto | Decisão (pendente de confirmação do PO): a API recebe a quantidade como texto, para fração (1,5) e texto responderem 422 com a mensagem da regra, e não erro de leitura do JSON. |
| 9 | "SKU repetido no cadastro" | Decisão (pendente de confirmação do PO): o código do item é único no Estoque, então o conflito de SKU repetido quase não acontece; fica o motivo pronto e o conflito comum é o produto inativo. |
| 10 | Centro do canal (D-15) | Decisão (pendente de confirmação do PO): aceito como premissa; a linha mostra "Enviado pelo canal". |
| 11 | Prévia do lote | Decisão (pendente de confirmação do PO): a prévia refaz as sugestões da conta antes de mostrar (POST), para nunca mostrar sugestão velha. |
| 12 | Próximo passo depois de vincular | Decisão (pendente de confirmação do PO): faixa "Próximo passo" com "Ver anúncios sem vínculo" na própria tela, e o mesmo botão no resultado do lote e da planilha. |
| 13 | Desfazer o lote de outra pessoa (revisão de segurança B6) | Decisão (pendente de confirmação do PO): qualquer usuário com `marketplaces.edit` pode desfazer o lote de outro usuário na mesma conta, dentro dos 10 minutos, e a ação fica auditada com quem desfez. Não foi corrigido: restringir a quem aplicou o lote (ou a quem aprova) é regra de negócio a confirmar. |

## Revisão de segurança
Achados da revisão de segurança e o que foi feito em cada um.

| # | Achado | O que foi feito |
|---|---|---|
| M1 | O "Desfazer" devolvia o vínculo ao produto antigo como confirmado sem reabrir a pendência "Produto vinculado está inativo": um vínculo com produto inativo voltava a valer. | `UndoBatchAsync` confere, no Catálogo, o produto de cada vínculo que volta a confirmado; inativo ou excluído, reabre a pendência `ProductInactive` (sem duplicar a aberta, respeitando o índice único). Teste de integração: vínculo com pendência, lote troca para outro produto, Desfazer, a pendência fica aberta e o vínculo não vale. |
| B1 | A gravação da planilha (e do lote de sugestões) sobrescrevia o que mudou depois da prévia. | A prévia da planilha devolve `Version` por linha (nula = não havia vínculo) e a gravação a manda de volta em `ApplySheetRequest`; vínculo mudado, nascido ou removido depois da prévia: 409 `concurrency_conflict`, nada gravado. O lote de sugestões ganhou `Versions` (mesma ordem de `LinkIds`) com o mesmo 409. A tela mostra "Algum vínculo mudou depois da prévia" com **Refazer a prévia** (planilha) ou recarrega a lista (sugestões). |
| B2 | Planilha forjada: o diretório central do zip declara tamanho pequeno e o deflate é grande. | Teste com zip forjado (tamanho declarado pequeno, conteúdo grande): a resposta é `link_sheet_invalid_file` ou leitura truncada, sem estourar memória. O teste documenta o comportamento do .NET (o `DeflateStream` não passa do tamanho declarado). |
| B3 | O arquivo todo era carregado antes de conferir o limite de linhas; teto descompactado de 40 MB. | Teto descompactado padrão em 4 MB. No Host (limitador global), no máximo 2 prévias ou gravações da planilha ao mesmo tempo por instância, sem fila; acima disso, 429. |
| B4 | A rota de upload não tinha limite de tamanho. | `RequestSizeLimit` de 2 MB + 64 KB e `RequestFormLimits` na rota da prévia; o comentário "nunca vai para disco" foi corrigido (o ASP.NET pode usar um temporário acima de 64 KB e o apaga no fim). |
| B5 | A prévia da planilha alterava entidades rastreadas sem gravar. | `ChangeTracker.Clear()` logo depois de montar a prévia (as versões são lidas antes). A prévia do lote de sugestões só grava as sugestões refeitas, de propósito, e não usa `ApplyItemsAsync`. |
| B6 | Qualquer usuário com `marketplaces.edit` desfaz o lote de outro na mesma conta, por 10 minutos. | Não corrigido: registrado como decisão 13, pendente de confirmação do PO. Fica auditado. |

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), como MKT-00e, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a MKT-00e foi dividida, e esta parte fica com o vínculo; sugestão por código de barras e "Quase igual: confira", exportar e importar por planilha com células neutralizadas, ordem por vendas e peso dos sem vínculo (U-2); quantidade por unidade inteira e maior ou igual a 1 (S-4); "Copiar o código para o SKU do anúncio" (U-15); permissão `edit` para vincular (§7); pendência em tabela (A-10); casos na varredura única (A-13). 22 critérios. | Claude |
| 06/12/2026 | 1.0 | Implementada: tabelas `listing_links` e `listing_link_issues`, sugestões refeitas a cada importação, lote com "Desfazer", vínculo à mão, planilha (exportar e importar com prévia), consumidor de `ProductChanged`, abas com contagem, passo 2 do Primeiros passos e "Copiar o código para o SKU do anúncio". Decisões acima, pendentes de confirmação do PO. | Claude |
| 06/12/2026 | 1.1 | Revisão de segurança: M1 (Desfazer reabre a pendência do produto inativo), B1 a B5 corrigidos e B6 registrado como decisão pendente. | Claude |
