# MKT-00a — Módulo `marketplaces`, contas de canal e contrato do conector, com um conector de teste

| Campo | Valor |
|---|---|
| ID | MKT-00a |
| Título | Nasce o módulo "Canais de venda" (`marketplaces`), fora de todos os perfis: a conta do canal com as suas situações e parâmetros, o contrato neutro do conector (`IMarketplaceConnector`) com o autenticador, o registro de conectores e um conector de teste, as telas de contas, o bloco de CI do módulo e a varredura única "módulo desligado, nada muda" |
| Tamanho | M |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 04/12/2026; aguarda revisão de segurança) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §4 (A-3, A-10, A-11, A-13), §5 (U-3, U-14) e §6 · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §2.3, §4, §5 (Conta do canal) e §8 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §1, §2.1, §5.1, §7 e §10 (pontos 15 e 16) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §1.1 e §15.2 · [telas](../integracoes/marketplaces/04-telas.md) §1, §3 e §14 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §1 e §2 · ADR 0046 (perfis e exceção manual) · ADR 0052 §5 e §6 · ADR 0003 · ADR 0006 |
| Dependências | MKT-000 |
| Bloqueia | MKT-00b1, MKT-00d1 |
| Repositórios | ERP |
| Ordem | 1 do marco M1 |

> **Texto de tela.** No código o nome é `marketplaces`, `ChannelAccount`, `listing`. Na interface vale o vocabulário do plano §2.3, das telas §0 e da revisão §6: **Canais de venda**, **Conta do canal**, situação **"Acesso vencido"** (a ação é "Reautorizar"), **"Pausada"** só quando uma pessoa pausou e **"Canal não liberado"** quando o módulo do canal está desligado. Nunca "integração", "loja" (loja é a do PDV), "token" nem "marketplace" como rótulo de menu.

## User story
Como **dono de uma empresa que vende em marketplace**, quero **ver no sistema as contas que tenho em cada canal, com a situação de cada uma e os parâmetros que valem para ela**, para **saber o que está conectado e preparar o terreno para os pedidos, o estoque e o preço, sem que quem não vende em canal perceba qualquer mudança**.

## Contexto (conferido no código em 03/12/2026)
- **Catálogo de módulos.** `ModuleCatalog.All` é a fonte única (`src/BuildingBlocks/BemAqui.BuildingBlocks/Modules/ModuleCatalog.cs:74-173`). A área "Loja" existe (`ModuleAreas.Store`, `:12`) e tem hoje `catalog` (ordem 45), `sales` (46) e `pos` (47) (`:105`, `:112`, `:120`). O `conecta` é o precedente de módulo fora de todos os perfis, **com** `view` e `edit` (`:167-172`).
- **Perfis.** `BusinessProfileCatalog.All` lista os módulos de cada perfil (`Modules/BusinessProfileCatalog.cs:40-71`); o `conecta` não está em nenhum. O teste `PermissionRulesTests.Catalogo_tem_os_16_modulos_aprovados_na_ADR_0010_e_os_do_PDV` trava a **lista fixa** de códigos (`tests/BemAqui.Architecture.Tests/PermissionRulesTests.cs:35-38`), e `SolutionArchitectureTests.Existem_os_19_modulos_com_as_5_camadas_e_o_Dashboard_so_de_composicao` trava a lista de projetos de módulo (`SolutionArchitectureTests.cs:15-20`). Os dois precisam ser atualizados nesta história.
- **Ocultos fixados em teste.** O retrato dos módulos ocultos por perfil está em `tests/BemAqui.Integration.Tests/Platform/PlatformAuthTests.Profiles.cs:63` ("compara os 16 módulos de hoje") e a regra de ocultos em `tests/BemAqui.BuildingBlocks.Tests/BusinessProfileCatalogTests.cs:34`, `:56` e `:75`: módulo novo fora de todos os perfis entra em `hidden` e esses testes precisam ser corrigidos aqui (A-11).
- **Dono de provedor de aviso.** O registro de provedores exige um módulo dono com `view` e `edit` (`src/BuildingBlocks/BemAqui.BuildingBlocks/Webhooks/WebhookProviders.cs:92-128`). Por isso o módulo de canal não pode nascer sem ação (A-11).
- **Ações reservadas.** `ModuleCatalog.ReservedActions` (`ModuleCatalog.cs:191`) é a fonte do que nunca vai a aplicativo conectado nem a PIN; `*.approve` soma-se pela regra. A ação `sales.view_customer_document` é o precedente de ação que nasce só com o Proprietário, sem seed patch (`:115-116`).
- **Literal de módulo vigiado.** `AppDefinitionRulesTests.Literal_conecta_so_aparece_nos_lugares_permitidos` (`tests/BemAqui.Architecture.Tests/AppDefinitionRulesTests.cs:14-37`) é o molde da varredura "nome de canal só na pasta do conector".
- **CI em blocos.** O job `backend` roda em blocos por namespace, com um bloco "resto" que pega o que os outros excluem (`.github/workflows/ci.yml:36-70`). Não há bloco para o módulo novo (A-13).
- **Módulos existentes.** `src/Modules/` não tem `Marketplaces`; o `Catalog` é o exemplo recente das cinco camadas. O catálogo de plataforma é o `CatalogDbContext` (`src/Modules/Platform/BemAqui.Platform.Infrastructure/Catalog/CatalogDbContext.cs:17-47`).
- **Front.** O mapa de navegação é `src/Web/src/navigation/modules.ts`: a área `store` (`:27`), o módulo `sales` com o slug `loja` (`:104`) e o `conecta` com `menu: false` (`:157`). As rotas usam `gated(<módulo>, <Página>)` (`src/Web/src/router.tsx:281`); as de Configurações → Integrações estão em `router.tsx:299-316`.
- **Ajuda.** `src/Web/src/help/help.test.tsx:19-23` falha se uma rota ficar sem ajuda em `Ajuda/`; `HelpFilesTests` valida o cabeçalho.
- **O que não existe:** conta de canal, conector, qualquer tabela `marketplaces.*`. "Lojas e caixas" e "Pedidos" são **abas do módulo `sales`**, não módulos: o item novo entra depois do `pos` na área Loja.
- A MKT-000 entrega o documento de achados do Mercado Livre e a comparação com a Shopee, base da rodada em papel do CA 9.

## Glossário
- **Conta do canal:** a conta de vendedor que a empresa já tem num marketplace, vista no ERP (`channel_accounts`).
- **Conector:** a implementação de `IMarketplaceConnector` de um canal. Traduz o canal para tipos neutros; não lê credencial, não grava e não decide.
- **Autenticador:** o objeto (`IChannelAuthenticator`) que a base entrega ao conector a cada chamada e que **aplica a credencial na requisição** (cabeçalho, assinatura ou token restrito). O conector nunca recebe o token cru.
- **Conector de teste:** conector `test`, que só existe nos projetos de teste e responde com dados montados.
- **Módulo do canal:** o módulo `marketplace_<canal>`, com `view` e `edit`, que libera o conector (primeira camada) e é o dono do provedor de avisos do canal.
- **Situação:** `Connected` ("Conectada"), `AccessExpired` ("Acesso vencido"), `Paused` ("Pausada"), `Disconnected` ("Desconectada").
- **Varredura única:** o teste `MarketplacesDisabledSweepTests`, uma tabela de casos "com o módulo desligado, nada muda", que nasce aqui e recebe um caso de cada história seguinte.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplaces` liberado (todos os de hoje), **quando** a **varredura única** roda, **então** ela confere, por caso declarado numa tabela, que nada mudou: menu, busca e ajuda nos perfis `factory` e `retail`; `GET /me/permissions`, cuja única diferença é a entrada dos módulos novos em `hidden`; toda rota de `/api/v1/marketplaces/*` e toda tela de `/app/canais/*` com 403 `module_not_released` e a tela `ModuleNotReleased` ("Funcionalidade não liberada nessa versão do sistema." e a linha "Canais de venda conecta a sua conta de marketplace, traz os pedidos para o sistema e mantém estoque e preço."); e o registro de conectores, que **não resolve** conector para esse tenant; as histórias seguintes **só acrescentam casos** a essa tabela (job que não enfileira, aviso ignorado, consumidor que não reage), sem retrato "antes e depois" próprio (teste: `MarketplacesDisabledSweepTests`, com os casos desta história; A-13).
2. **Dado** todos os tenants e o catálogo, **quando** as migrations rodam, **então** só nascem o schema `marketplaces` com `channel_accounts` e `sync_cursors`; nenhuma tabela existente muda e o módulo **não** entra em `plan_modules`; valem desde já as regras de dados da revisão: tabela de catálogo de plataforma (`catalog.marketplace_*`) é mapeada **dentro do módulo de plataforma** e lida pelo `Platform.Contracts`; cursor de varredura mora em `sync_cursors`, **fora** da linha auditada da conta; tipo e situação são texto conferido no domínio, **sem `CHECK` fechado**; lista que cresce (pendências, membros) é tabela, não `jsonb` (teste: migration sobre cópia; contagem de `plan_modules`; arquitetura: nenhum `DbSet` de `catalog.*` fora de `Platform.Infrastructure`; A-10).
3. **Dado** o CI, **quando** um PR toca o módulo, **então** existe o bloco **`canais`** no job `backend` (`--filter-namespace "BemAqui.Integration.Tests.Marketplaces*"`), excluído do bloco "resto", e a varredura única e a varredura de dado real da MKT-000 rodam nele (teste: o próprio workflow; conferência de que nenhum teste do namespace roda em dois blocos; A-13).

### Módulo e permissões
4. **Dado** o `ModuleCatalog`, **quando** a aplicação sobe, **então** existe `marketplaces` ("Canais de venda", área Loja, ordem 48), com `view`, `create`, `edit`, `approve` (significado: "confirmar o repasse e liberar publicação retida"), `delete` e as específicas `view_buyer_data` ("Ver dados do comprador") e **`ship`** ("Imprimir etiqueta e corrigir o endereço de entrega", U-3); o módulo **não** está em perfil algum (teste: `BusinessProfileCatalogTests`; listas fixas de `PermissionRulesTests` e `SolutionArchitectureTests` atualizadas para 20 módulos).
5. **[Segurança]** **Dado** o seed de grupos, **quando** o módulo é liberado num tenant, **então** `marketplaces.view_buyer_data` nasce só com o Proprietário (sem seed patch) e entra em `ReservedActions`: nunca é concedida a aplicativo conectado nem a sessão por PIN; `marketplaces.approve` já fica fora pela regra do `.approve`; `marketplaces.ship` também nasce só com o Proprietário e **não** dá acesso ao documento do comprador, que segue mascarado para quem só tem `ship`; `ship` nunca é concedida a aplicativo conectado (fica em `ConnectedAppScopes.NeverGranted`), mas fora de `ReservedActions`, para não exigir PIN do auxiliar de expedição (o grupo "Expedição" sugerido no seed chega com a MKT-00o) (teste: unidade do `ConnectedAppScopes` e do seed).
6. **Dado** a regra do módulo de canal (A-11), **quando** um conector declara o seu `RequiredModule`, **então** o registro exige que esse módulo exista no `ModuleCatalog` **com `view` e `edit`**, fora de todos os perfis; com isso o provedor de avisos do canal pode ter o módulo do canal como dono; os testes que fixam a lista de ocultos (`PlatformAuthTests.Profiles`, `BusinessProfileCatalogTests`) são corrigidos para contar os módulos fora de perfil (teste: unidade do registro com módulo sem `edit`; os dois testes corrigidos).
7. **Dado** um tenant com o módulo liberado por exceção manual, **quando** abro o menu, **então** "Canais de venda" aparece na área Loja, depois dos módulos de hoje, com as abas **Visão geral** e **Contas** (as outras chegam com as histórias delas); sem liberação, o item fica oculto no menu, na busca e na ajuda (teste: Vitest de `navigation`).

### Contrato do conector
8. **Dado** `Marketplaces.Application`, **quando** leio o contrato, **então** `IMarketplaceConnector` declara `Channel`, `RequiredModule`, `Capabilities`, `Limits` e os erros neutros (`RateLimited(escopo)`, `Unauthorized`, `AppUnauthorized`, `NotFound`, `Conflict`, `Transient`, `Rejected(code, safeMessage)`); **toda chamada autenticada recebe um `IChannelAuthenticator`**, que aplica a credencial na requisição, e nenhuma assinatura de método do contrato tem o token como texto (a Shopee assina cada chamada; a Amazon pede token restrito) (teste: unidade do registro; arquitetura: nenhum parâmetro `string` de token no contrato; A-3).
9. **Dado** o contrato, **quando** esta história fecha, **então** ele tem **só o núcleo**: cada grupo de método (autorização, avisos, anúncios, pedidos, repasse) entra na história que o usa, com o conector de teste implementando junto; e fica registrada no PR a **rodada em papel da Shopee**: o núcleo e o autenticador conferidos contra a tabela comparativa da MKT-000, com o que precisou mudar; os tipos neutros de **pedido** e de **repasse** só são fixados depois de a mesma rodada ser repetida na história que os cria (MKT-00j1 e MKT-00m1) (teste: revisão do registro da rodada, anexado à ADR 0060; A-3).
10. **Dado** o registro de conectores, **quando** a aplicação sobe com dois conectores do mesmo canal, com código fora de `^[a-z][a-z0-9]{1,31}$` ou com `RequiredModule` inválido (CA 6), **então** a subida falha com o motivo; o conector de teste só existe nos projetos de teste, e o build publicado desta história não registra conector algum (teste: unidade; arquitetura sobre o registro do Host).
11. **[Segurança]** **Dado** a pasta `Marketplaces.Infrastructure/Connectors/`, **quando** a varredura roda, **então** nenhum tipo dela referencia `DbContext`, `ISecretProtector` nem contrato de outro módulo (o conector traduz e não decide), e nenhum nome de canal aparece em `Domain`, `Application`, `Contracts` ou `Endpoints` do módulo, só na pasta do conector e no `ModuleCatalog` (teste: arquitetura, com o caso que a regra acusa).
12. **[Segurança]** **Dado** qualquer valor devolvido por um conector (id do vendedor, apelido, código de erro, mensagem), **quando** o núcleo o recebe, **então** ele é tratado como entrada não confiável: id só com letras, dígitos, hífen e sublinhado, até 40; apelido sem caractere de controle, até 80; `safeMessage` até 300, sem quebra de linha; valor fora disso é recusado com erro neutro e nada é gravado (teste: unidade com o conector de teste devolvendo HTML, texto gigante e id com barra).

### Conta do canal
13. **Dado** a entidade `ChannelAccount`, **quando** mudo a situação, **então** valem só as transições dos fluxos §1.1 (`Connected` ↔ `Paused`, `Connected` → `AccessExpired`, `AccessExpired` → `Connected`, qualquer uma → `Disconnected`, que é final); a única transição automática é `Connected` → `AccessExpired`, e `Paused` só nasce de ação de pessoa ou da proteção de cópia de ambiente da MKT-00b2 (S-6), nunca de módulo desligado (teste: unidade da máquina de estados).
14. **Dado** duas contas do mesmo canal com vendedores diferentes, **quando** são gravadas, **então** as duas existem (D-16); com o **mesmo** vendedor e as duas não desconectadas, a segunda é recusada pelo índice único parcial `(channel, seller_id) WHERE status <> 'Disconnected'`; conta `Disconnected` nunca é apagada (teste: integração).
15. **Dado** uma conta e um usuário com `marketplaces.edit`, **quando** edito os parâmetros desta história (apelido no ERP, loja e local de estoque), **então** o local e a loja são conferidos pelos contratos do Estoque e do Vendas, o padrão sugerido é o local principal, a mudança é auditada (antes e depois) e duas gravações juntas resultam em uma aceita e outra com 409 `concurrency_conflict`; as três chaves da conta (`import_orders_enabled`, `publish_stock_enabled`, `publish_price_enabled`) nascem **desligadas** e nenhuma rota desta história as liga (teste: integração).
16. **Dado** `marketplaces.edit`, **quando** aciono "Pausar" ou "Retomar", **então** a confirmação repete o verbo e diz o efeito ("o que acontecer no canal enquanto estiver pausada será importado ao retomar"), a situação muda, a auditoria registra quem e quando e o outbox recebe `ChannelAccountStatusChanged(AccountId, Channel, Status)`, só com ids (teste: integração).
17. **Dado** uma conta cujo módulo do canal (`RequiredModule`) não está liberado, **quando** abro a lista ou o detalhe, **então** ela aparece com o chip **"Canal não liberado"** (e não "Pausada", que é só de pessoa) e o motivo "Funcionalidade não liberada nessa versão do sistema.", somente leitura, **sem mudar a situação gravada**; editar, pausar ou retomar responde 403 `module_not_released`; contas de outros canais não mudam (teste: integração com o conector de teste; caso na varredura única).
18. **[Segurança]** **Dado** dois tenants com contas, **quando** um usuário do tenant A pede a conta do tenant B pelo id, **então** recebe 404; e, dentro do tenant, loja ou local inexistente no parâmetro responde 422 sem dizer se o id existe em outra empresa (teste: integração de IDOR com dois tenants).

### Telas
19. **Dado** `/app/canais/contas` e `/app/canais/contas/$id` com `marketplaces.view`, **quando** abro, **então** a lista mostra conta ("{Canal} — {apelido}"), chip de situação com ícone e texto e data da conexão, e o detalhe mostra o cabeçalho (nome, chip, identificação do vendedor), "Pausar" / "Retomar" e as abas **Parâmetros** e **Histórico**; sem `marketplaces.edit` os campos ficam em leitura e sem botão; **vazio**: "Nenhuma conta conectada. Conecte a conta que você já tem no marketplace para receber os pedidos e manter o estoque certo."; **erro**: "Não foi possível carregar as contas. Tente de novo; se continuar, veja a Saúde da integração."; **carregando**: linhas-esqueleto (teste: Vitest).
20. **Dado** `/app/canais` e Configurações → Integrações, **quando** o módulo está liberado, **então** a Visão geral mostra as contas e a situação de cada uma (sem conta, o vazio explica o que o módulo faz e aponta o próximo passo) e Configurações → Integrações ganha **só um cartão** "Canais de venda", com os chips das contas e o link para o módulo (U-14); as credenciais do aplicativo do ERP **não** aparecem (são da plataforma); sem o módulo, o cartão não existe (teste: Vitest).
21. **Dado** as telas desta história, **então** a 400 px a lista vira cartões de uma coluna com a situação no topo e os parâmetros ficam em leitura; os chips nunca dependem só de cor; nenhuma tela usa a palavra "token"; `Ajuda/canais-visao-geral.md`, `Ajuda/canais-contas.md` e `Ajuda/integracoes-canais.md` nascem no mesmo commit, com `modulo: marketplaces`, e "Conta do canal" e "Acesso vencido" ganham `<Dica>` (teste: cobertura de ajuda; Vitest).

## Regras de negócio e técnicas
- **Liberação em dois níveis.** `marketplaces` é o módulo base, com as ações de negócio; o módulo do canal tem `view` e `edit`, vale na primeira camada, é conferido pelo módulo ao resolver o conector e é o dono do provedor de avisos daquele canal (A-11). As rotas de negócio continuam exigindo as ações do `marketplaces`.
- **Mão única.** `Marketplaces.Application` referencia `*.Contracts` de outros módulos; **nenhum** módulo referencia `Marketplaces.Contracts`. A regra entra nos testes de arquitetura nesta história.
- **O conector traduz e não decide.** Recebe o que precisa por parâmetro, autentica pelo autenticador e devolve tipos neutros. Hub (D-18) seria só mais um conector.
- **O contrato cresce por história** (A-3): nada de pedido, envio ou repasse é fixado antes da história dona e da rodada em papel da Shopee.
- **Regra de terceiro é configuração.** Todo número de canal mora em `Limits` do conector, com a fonte da MKT-000; nenhum no núcleo.
- **Nenhum dado real.** Nenhum nome de lojista, credencial ou resposta não saneada em código, seed ou teste.
- **Migration só aditiva.** Schema novo e tabelas novas; nada destrutivo.
- **Sem job nesta história.** O primeiro job do módulo nasce na MKT-00b2 e na MKT-00d1, sempre `TenantJob` com `tenantId`.

## O que muda
- **Projeto novo** `src/Modules/Marketplaces/` com as cinco camadas; schema `marketplaces`.
- **Tabelas:** `marketplaces.channel_accounts` (modelo §2.1; `IAuditable`, `xmin`; as três chaves desligadas) e `marketplaces.sync_cursors` (conta, tipo, cursor; sem auditoria).
- **`ModuleCatalog`:** módulo `marketplaces` e as ações `view_buyer_data` e `ship`; `ReservedActions` ganha `marketplaces.view_buyer_data`.
- **Contrato interno:** `IMarketplaceConnector` (núcleo), `IChannelAuthenticator`, `ConnectorRegistry`, erros neutros (com `AppUnauthorized`, usado pela MKT-00b2).
- **Evento** (`Marketplaces.Contracts`): `ChannelAccountStatusChanged(AccountId, Channel, Status)`.
- **Endpoints** `/api/v1/marketplaces/accounts` (listar, detalhe, editar parâmetros, pausar, retomar), com `RequireModule("marketplaces")` e as ações do modelo §7.
- **Front:** entrada `marketplaces` em `navigation/modules.ts` (slug `canais`), rotas `/app/canais`, `/app/canais/contas`, `/app/canais/contas/$id` e o cartão em Configurações → Integrações; OpenAPI e cliente gerado.
- **CI:** bloco `canais` em `.github/workflows/ci.yml`.
- **Testes:** `MarketplacesDisabledSweepTests` (varredura única); listas fixas e testes de ocultos atualizados; regras novas da pasta do conector, do nome de canal e do catálogo de plataforma.

## Telas e estados
- **Visão geral** (`/app/canais`): resumo das contas; vazio com o próximo passo. Pendências, ocorrências e saúde ganham lugar nela com as histórias delas (U-14).
- **Contas do canal** (`/app/canais/contas`): lista, conforme [telas](../integracoes/marketplaces/04-telas.md) §3.1, com as colunas que já têm dado.
- **Conta do canal** (`/app/canais/contas/$id`): cabeçalho, "Pausar" / "Retomar", abas Parâmetros e Histórico, conforme §3.2.
- **Configurações → Integrações:** um cartão, com a situação das contas e o atalho.
- O botão **"Conectar conta"** chega com a MKT-00b1; até lá a lista só mostra o vazio.

## Plano de testes
- **Unidade:** máquina de estados da conta; validação dos valores devolvidos pelo conector; registro de conectores (duplicado, código inválido, módulo inexistente ou sem `view` e `edit`).
- **Integração (Testcontainers):** `ChannelAccountTests` com o conector de teste: único por vendedor, mais de uma conta por canal, parâmetros, pausar e retomar, canal não liberado, concorrência, auditoria, evento no outbox, IDOR com dois tenants.
- **Regressão:** `MarketplacesDisabledSweepTests` (a varredura única, que as outras histórias estendem); `BusinessProfileCatalogTests` e `PlatformAuthTests.Profiles` corrigidos; `OpenApiDocumentTests`.
- **Arquitetura:** listas de módulos; ninguém referencia o Marketplaces; pasta do conector sem banco nem segredo; contrato sem token em texto; nome de canal só no conector e no catálogo; conector de teste fora do Host; tabelas de catálogo só no módulo de plataforma.
- **Vitest:** menu e abas, lista, detalhe, estados, cartão de Integrações.
- Sem teste de padrão repetido (as três camadas por endpoint e as rotas anônimas ficam com as varreduras). Sem E2E (é da MKT-01z).

## Fora do escopo
- Autorização e token: **MKT-00b1**. Renovar, reautorizar, desconectar e o segredo do aplicativo: **MKT-00b2**.
- Volta da autorização pelo domínio central: **MKT-00c1**. Avisos: **MKT-00c2**.
- Fila de chamadas: **MKT-00d1**. Saúde da integração: **MKT-00d2**.
- Anúncios e vínculos: **MKT-00e1** e **MKT-00e2**. As três chaves da conta e a reserva de segurança: **MKT-00g1** e **MKT-00h**. "Onde o dinheiro cai" e "Onde lançar cada tarifa": **MKT-00l**.
- O grupo "Expedição" e o uso de `marketplaces.ship`: **MKT-00o** e **MKT-01g**.
- O módulo `marketplace_mercadolivre` e o conector dele: **MKT-01a**.
- E2E: **MKT-01z**.

## Pontos em aberto
- **Módulo base mais um por canal (D-02, [PO]).** Premissa: sim; esta história cria só o base e o mecanismo (`RequiredModule`).
- **Mais de uma conta por canal (D-16, [PO]).** Premissa: aceito pelo modelo.
- **Ação `marketplaces.ship` (U-3, [PO]).** Entra no catálogo aqui; se o PO desfizer, sai do catálogo antes de a MKT-00o e a MKT-01g a usarem.
- **Fechado (A-11) — módulo de canal sem ação.** O módulo de canal tem `view` e `edit`, porque o dono de um provedor de avisos exige as duas. A alternativa "registro próprio no catálogo de plataforma" foi descartada.
- **Fechado (A-3) — o contrato do conector cresce por história** e a chamada leva um autenticador, não o token cru.
- **Fechado (A-10) — dados.** Cursor em tabela própria, catálogo no módulo de plataforma, texto conferido no domínio e listas em tabela.
- **Fechado (A-13) — retrato por história.** Trocado pela varredura única, que nasce aqui.
- **Fechado (U-1, revisão §7) — "Sincronização desligada".** A coluna única `sync_enabled` dá lugar às três chaves da conta, que nascem desligadas; quem as liga é a MKT-00g1 (pedidos e estoque) e a MKT-00h (preço).
- **Fila própria do Hangfire (modelo §10, ponto 16).** Não é desta história; fica na MKT-00d1.
- **Conector de teste e o módulo do canal.** O `ModuleCatalog` é estático. Premissa: nos testes, o conector de teste declara como `RequiredModule` um código já existente no catálogo que tenha `view` e `edit`, escolhido pelo teste; nenhum módulo "de teste" entra no catálogo.
- **"Primeiros passos".** Premissa: a rota e o passo 1 nascem na MKT-00b1; o passo 2, na MKT-00e2; os seguintes, com as histórias das chaves.
- **Posição no menu.** Premissa: "Canais de venda" é o último módulo da área Loja (ordem 48).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): autenticador no lugar do token cru, contrato por história e rodada em papel da Shopee (A-3); regras de dados e `sync_cursors` (A-10); módulo de canal com `view` e `edit` e testes de ocultos corrigidos (A-11); bloco de CI e varredura única "módulo desligado, nada muda" (A-13); ação `marketplaces.ship` (U-3); vocabulário "Acesso vencido" e "Canal não liberado" (§6); três chaves da conta no lugar de `sync_enabled` (U-1); um cartão em Integrações (U-14); depende da MKT-000; de 23 para 21 critérios. | Claude |
| 04/12/2026 | 0.3 | Achados da revisão de segurança do PR #354: `marketplaces.ship` fora de aplicativo conectado (sem entrar em `ReservedActions`), apelido recusa caractere invisível de formatação, motivo de acesso vencido recusado e nunca cortado, teto de 1 h para `RetryAfter` do canal. | Claude |
