# Revisão dos termos e dos cadastros base por perfil de negócio

- **Data:** 12/12/2026 · **Status:** levantamento e proposta (nenhum código alterado) · **Base:** `origin/main` em 48198ada
- **Pedido do PO:** conferir se os termos e os cadastros base que o sistema mostra correspondem ao perfil do cliente. Cliente de Comércio não pode ver terminologia nem registro base de fábrica.
- **Referências:** [ADR 0046](../adr/0046-perfis-de-negocio-e-modulo-oculto.md) (perfis, oculto, vocabulário §6, recursos por perfil, pacotes de dados iniciais) · [PERF-03](../pdv/stories/PERF-03-area-loja-vocabulario.md) · [PERF-04](../pdv/stories/PERF-04-seeds-primeiros-passos.md)

## 1. Resumo

O mecanismo existe e funciona: módulo fora do perfil fica oculto, há recurso por perfil dentro de módulo comum, pacote de dados iniciais por perfil e vocabulário por perfil. O problema é a **cobertura**:

1. **O vocabulário tem 1 chave de 30** (`area.factory`). Fora do menu e de uma frase da ajuda do Início, nenhum texto passa por ele.
2. **Os dados iniciais básicos não olham o perfil.** Todo tenant, de qualquer perfil, nasce com grupos, plano de contas, centros de custo, local de estoque e garantias pensados para a fábrica de elevadores. Os pacotes por perfil (PERF-04) **somam** o que é do Comércio, mas nada tira o que é da fábrica.
3. **Os módulos comuns** (Estoque, Compras, Patrimônio, Configurações, RH, Painel, Cadastros) **têm telas, abas e textos de fábrica** que aparecem para Comércio, Serviços e E-commerce: "OS", "BOM", "Fabricado", "Capacidade de produzir", "Aparelhos da fábrica", "Instalador".
4. **O módulo Painel da TV (`kiosk`) está no perfil Comércio**, mas só serve à produção, que o Comércio não tem.

Números da varredura (termos de fábrica: Fábrica, OS, ordem de serviço, BOM, roteiro, instalador, elevador, apontamento, Engenharia, Kanban, fabricação, fabricado):

| Onde | Resultado |
|---|---|
| Telas dos módulos comuns (`src/Web/src/pages`: estoque, compras, financeiro, fiscal, configurações, RH, patrimônio, precificação, catálogo, loja, conta) | 238 linhas com termo de fábrica em 70 arquivos (inclui falsos positivos como "Produção" = ambiente fiscal) |
| Ajuda (`Ajuda/*.md`) dos módulos que Comércio, Serviços ou E-commerce enxergam | Estoque: 12 de 34 arquivos · Compras: 6 de 27 · Patrimônio: 15 de 20 · Configurações: 7 de 17 · RH: 9 de 33 · Financeiro: 7 de 49 · Painel: 3 de 4 · Painel da TV: 2 de 2 · Cadastros: 3 de 7 · Orçamentos: 4 de 10 · Projetos: 14 de 29 |
| Mensagens do backend (texto em aspas nos módulos comuns) | Estoque: 44 · Patrimônio: 38 · Compras: 23 · Financeiro: 8 · Fiscal: 6 · Identity: 6 · RH: 4 · Painel: 4 · Precificação: 3 · Cadastros: 2 · Catálogo, Vendas e PDV: 0 |
| Dados iniciais básicos (`ITenantSeeder`) que olham o perfil | Nenhum |

Os módulos novos do varejo (Catálogo, Vendas, PDV) estão limpos. O que vaza é o que nasceu para a Konebras e virou núcleo de todos os perfis.

**Regra de ouro das correções:** a Konebras (perfil `factory`) não pode perceber nenhuma mudança. Toda correção é "o padrão continua igual; os outros perfis mudam", com teste de regressão do perfil Fábrica.

## 2. Como o perfil funciona hoje

| Peça | Arquivo | O que faz |
|---|---|---|
| Perfis e módulos | `src/BuildingBlocks/BemAqui.BuildingBlocks/Modules/BusinessProfileCatalog.cs` | `factory`, `retail` (6 segmentos), `services` (1 segmento), `ecommerce`. Núcleo comum (`Core`): dashboard, parties, finance, fiscal, identity, settings, inventory, purchasing, hr, assets, pricing |
| Recursos por perfil | mesmo arquivo, `Features` | 8 recursos: formas de pagamento, recebíveis de venda, primeiros passos, aparelhos do PDV, usuário de operação, divergências de estoque, projeto de serviço, cadastro de pessoas do RH. **Todos acrescentam para os outros perfis; nenhum esconde coisa de fábrica** |
| Vocabulário | `BusinessVocabulary.cs` | Teto de 30 chaves; hoje só `area.factory` ("Fábrica" ou "Retaguarda") |
| Front | `src/Web/src/navigation/vocabulary.ts`, `Term.tsx` | `useTerm`, `<Term>`, `useAreaLabel`. **Usado só em `pages/access/GroupMatrixTable.tsx` e no menu** |
| Ajuda | marca `{{chave\|Padrão}}` | **Usada só em `Ajuda/inicio.md:39`** |
| Dados iniciais por perfil | `BusinessProfileSeeds.cs` e `ProfileSeedPackages.cs` de cada módulo | `retail`: terceiro Maquininha, contas e formas de pagamento, locais Loja e Depósito, grupos da loja, tabela Balcão, loja e caixa. `services`: modelos de etapas. `ecommerce` e `factory`: nada |
| Dados iniciais básicos | `ITenantSeeder` de cada módulo | Rodam para todo tenant, sem olhar o perfil |

Módulos por perfil (✓ no perfil, — oculto):

| Módulo | Fábrica | Comércio | Serviços | E-commerce |
|---|---|---|---|---|
| Núcleo comum (11 módulos) | ✓ | ✓ | ✓ | ✓ |
| Orçamentos, Projetos, Assinaturas | ✓ | — | ✓ | — |
| Engenharia, Produção, App do operador | ✓ | — | — | — |
| **Painel da TV** | ✓ | **✓** | — | — |
| Catálogo, Vendas | — | ✓ | ✓ | ✓ |
| Caixa (PDV) | — | ✓ | — | — |

## 3. Matriz perfil × termo e cadastro

Legenda: **=** igual ao padrão · **troca** termo diferente · **some** não aparece.

### 3.1 Termos

| Termo padrão (Fábrica) | Comércio | Serviços | E-commerce | Como resolver |
|---|---|---|---|---|
| Área "Fábrica" | Retaguarda | Retaguarda | Retaguarda | Já feito (`area.factory`) |
| "a fábrica" como lugar ("tablet da fábrica", "rede da fábrica", "Caixa da fábrica", "necessário na fábrica") | a loja | a empresa | a empresa | Chave nova `place.plant` |
| Matéria-prima (tipo de item) | Insumo | Material | Insumo | Chave nova `item.raw_material` |
| Componente (tipo de item) | Peça | Peça | Peça | Chave nova `item.component` |
| Produto acabado (tipo de item) | Mercadoria | Produto | Mercadoria | Chave nova `item.finished` |
| Almoxarifado (local padrão e textos) | Depósito | Depósito | Depósito | Chave nova `stock.warehouse` e dado inicial por perfil |
| Instalador (papel de terceiro) | some | Prestador de serviço | some | Chave nova `party.installer` e filtro por perfil |
| Equipamento (tipo de item do orçamento) | — | Produto | — | Chave nova `quote.equipment` |
| "Em produção" (situação do projeto) | — | Em execução | — | Chave nova `project.in_production` |
| "A produzir" (carteira no Painel) | — | A entregar | — | Chave nova `dashboard.to_produce` |
| "custo das ordens de serviço" (custo-hora do cargo) | custo da mão de obra | custo dos projetos | custo da mão de obra | Chave nova `cost.work_orders` |
| OS, BOM, roteiro, apontamento, Kanban, estrutura padrão, centro de trabalho, Fabricado | some | some | some | **Não é vocabulário:** some por recurso de perfil ou texto neutro |
| "OS de manutenção" (Patrimônio) | = | = | = | Mantém: ordem de serviço de manutenção existe em qualquer empresa |
| "Produção" e "Homologação" (ambiente fiscal) | = | = | = | Mantém: é termo fiscal, não de fábrica |

### 3.2 Cadastros base

| Cadastro que todo tenant recebe | Fábrica | Comércio | Serviços | E-commerce |
|---|---|---|---|---|
| Grupos: Financeiro, Comercial, RH | = | = (Comercial só se houver orçamento) | = | = |
| Grupos: Engenharia, Supervisão de produção, Operadores | = | some | some | some |
| Grupo Almoxarifado | = | some (já tem Estoquista) | troca: Estoque | troca: Estoque |
| Plano de contas: 1.1 Venda de equipamentos | = | Venda de mercadorias | Venda de produtos | Venda de mercadorias |
| Plano de contas: 1.2 Serviços de instalação e assistência | = | Serviços prestados | Serviços prestados | Serviços prestados |
| Plano de contas: 2.1 Materiais | = | Custo das mercadorias vendidas | Materiais aplicados | Custo das mercadorias vendidas |
| Plano de contas: 2.2 Mão de obra direta | = | some | = | some |
| Plano de contas: 2.3 Instalação terceirizada | = | some | Serviços de terceiros | some |
| Centros de custo: Produção, Instalação | = | Loja | Operação | Loja virtual |
| Local de estoque: Almoxarifado principal (ALM) | = | some (já tem Loja e Depósito) | Depósito | Depósito |
| Garantia padrão por tipo de item | = | revisar com o PO | = | revisar com o PO |
| Roteiro de exemplo, modelo da OS de instalação, calendário da fábrica, centros de trabalho | = | some | some | some |
| Tipos de numeração: OS, NC, ROM, REQ, CFG | = | some | some | some |
| Modelos de termos: OS de instalação | = | some (já some: módulo oculto) | some | some |
| Unidades: UN, KG, M, M2, M3, L, PC | = | = (mais as do segmento) | = | = |
| Condições de pagamento | = | = | = | = |

## 4. Achados

Gravidade: **A** = o cliente vê função ou cadastro de fábrica que não pode usar · **B** = termo de fábrica em tela de uso diário · **C** = termo de fábrica em texto de apoio (dica, ajuda, exemplo).

### 4.1 Módulos e cadastros base

| # | Grav. | Arquivo e linha | Perfil afetado | Hoje | Deveria |
|---|---|---|---|---|---|
| T-01 | A | `src/BuildingBlocks/BemAqui.BuildingBlocks/Modules/BusinessProfileCatalog.cs:54` (`retail` lista `kiosk`); `ModuleCatalog.cs:185-187`; `src/Web/src/pages/kiosk/KioskScreensPage.tsx:31,61,79` | Comércio | O menu mostra "Painel da TV" ("Painéis de fábrica na TV"). Criar tela exige `production.view`, que o Comércio não tem: o vazio diz "Peça a quem cuida da produção para criar a tela da TV" | Tirar `kiosk` do perfil Comércio até existir painel de loja (ou KDS, Fase 15). Decisão do PO (pergunta T1) |
| T-02 | A | `src/Modules/Identity/BemAqui.Identity.Infrastructure/GroupSeeder.cs:18-25` | Comércio, Serviços, E-commerce | Todo tenant nasce com os grupos "Engenharia" ("Projetos, estrutura de produto e roteiros"), "Supervisão de produção" ("Ordens de serviço, qualidade e painéis da fábrica"), "Operadores" ("Apontamento das etapas no app do operador") e "Almoxarifado". O Comércio fica com 7 grupos de fábrica mais os 4 da loja | Grupos de fábrica só no perfil Fábrica; os comuns (Financeiro, RH) para todos |
| T-03 | A | `src/Modules/Finance/BemAqui.Finance.Infrastructure/ChartSeeders.cs:19-20,25-27` | Comércio, Serviços, E-commerce | Plano de contas com "Venda de equipamentos", "Serviços de instalação e assistência", "Mão de obra direta", "Instalação terceirizada" | Plano de contas base por perfil (matriz 3.2). O DRE lê o plano: com o plano errado, a visão financeira, que é o objetivo do produto, nasce errada |
| T-04 | A | `src/Modules/Finance/BemAqui.Finance.Infrastructure/ChartSeeders.cs:82` | Comércio, Serviços, E-commerce | Centros de custo "Produção" e "Instalação" | Por perfil (matriz 3.2) |
| T-05 | A | `src/Modules/Inventory/BemAqui.Inventory.Infrastructure/LocationSeeder.cs:31` + `ProfileSeedPackages.cs:16` | Comércio | O tenant nasce com **três** locais: "Almoxarifado principal" (padrão), "Loja" e "Depósito". Como o ALM nasce primeiro e já é padrão, "Loja" não vira o local padrão | No Comércio, não criar o ALM; "Loja" é o padrão. `src/Web/src/pages/inventory/LocationsPage.tsx:48` ("O Almoxarifado principal (ALM) já vem pronto") acompanha |
| T-06 | A | `src/Modules/Engineering/.../RoutingTemplateSeeder.cs:10`, `src/Modules/Production/.../InstallationTemplateSeeder.cs:10`, `CalendarSeeder.cs:10` | Comércio, Serviços, E-commerce | Roteiro de exemplo ("Roteiro padrão (exemplo)": Projeto, Corte, Montagem...), modelo da OS de instalação e calendário da fábrica são gravados no banco de quem nunca verá Engenharia nem Produção | Não gravar fora do perfil Fábrica. Hoje não aparece (módulo oculto), mas vira dado órfão se o módulo for liberado depois e contamina exportação e contagem |
| T-07 | A | `src/BuildingBlocks/BemAqui.BuildingBlocks/Persistence/Numbering/NumberFormats.cs:44-48` (sem filtro em `NumberFormatAdmin.cs`) | Comércio, Serviços, E-commerce | Configurações → Numeração lista "Ordem de serviço", "Não conformidade", "Romaneio de expedição", "Requisição de material", "Memorial de cálculo" | Listar só os tipos de módulo não oculto, como o `TermsTemplateService.cs:55` já faz com os termos |

### 4.2 Telas

| # | Grav. | Arquivo e linha | Perfil afetado | Hoje | Deveria |
|---|---|---|---|---|---|
| T-08 | A | `src/Web/src/navigation/modules.ts:122`; `src/Web/src/pages/inventory/stock/CapacityPage.tsx:62-176` | Comércio, Serviços, E-commerce | Aba "Capacidade de produzir" no Estoque: pede "BOM de referência" e "Número da OS" e tem o link "Ver as BOMs na Engenharia" (módulo oculto) | A aba some fora da Fábrica (recurso por perfil novo) |
| T-09 | A | `src/Web/src/navigation/modules.ts:119,123`; `pages/inventory/stock/ShortagesPage.tsx:62,75`; `RequisitionsPage.tsx:69,83` | Comércio, Serviços, E-commerce | Abas "Faltas" ("O que as OS abertas precisam...") e "Requisições" ("Material baixado para as OS, pedidos dos operadores..."), com links para `/app/producao/os` | Somem fora da Fábrica. No Comércio a falta de saldo já tem a aba "Divergências" |
| T-10 | A | `src/Web/src/pages/settings/parameters/ParametersPage.tsx:66,72`; `ProductionParametersSection.tsx:62-79`; `ConfigurationGateSection.tsx:39` | Comércio, Serviços, E-commerce | Configurações → Parâmetros mostra a seção "Produção" (custo-hora no apontamento, "Apontamento aberto vira alerta", "Prazo padrão de instalação") e "Orçamento com memorial de cálculo" (validação da Engenharia), sem condição | Seções só com o módulo `production` (ou `configurator`) liberado |
| T-11 | A | `src/Web/src/pages/settings/SecurityPage.tsx:48`; `ShopfloorDevicesSection.tsx:35,46,50`; `src/Web/src/pages/account/MyPinsSection.tsx:14,16` | Serviços, E-commerce (e Comércio em parte) | "Aparelhos da fábrica": "Tablets liberados para a entrada por PIN no app do operador... abra o app do operador (/fab)". Em Minha conta: "PIN ... abre o app do operador num tablet da fábrica" | Seção só com `shopfloor` liberado; no Comércio, só os caixas (já existe a variação `pos`) |
| T-12 | A | `src/Web/src/pages/inventory/item-labels.ts:30,53`; `supply-mode.ts:21-26`; `ItemsPage.tsx:36,60,79`; `src/Modules/Inventory/BemAqui.Inventory.Application/ItemService.SupplyMode.cs:94,108` | Comércio, Serviços, E-commerce | Coluna e filtro "Como é suprido" (Comprado ou Fabricado), ação em lote "Marcar como fabricado", com a dica "aparece em Produção, Fabricados em falta, para o PCP mandar fabricar" | Coluna, filtro e ação só na Fábrica; nos outros, todo item é comprado |
| T-13 | B | `src/Web/src/pages/parties/labels.ts:4`; `PartiesPage.tsx:45,63`; `NewPartyPage.tsx:52`; `role-options.ts:12`; `src/Web/src/pages/finance/payables/NewPayablePage.tsx:155` | Comércio, E-commerce (Serviços: troca) | Papel "Instalador" no cadastro e nos textos ("Clientes, fornecedores, instaladores e transportadoras"). O filtro por perfil só trata o papel Adquirente | Papel some no Comércio e no E-commerce; em Serviços vira "Prestador de serviço" (`party.installer`). Descrição do módulo em `ModuleCatalog.cs:114` acompanha |
| T-14 | B | `src/Web/src/pages/inventory/item-labels.ts:6,48,52`; `ItemsPage.tsx:55,85`; `stock/InventoryCountsPage.tsx:23` | Comércio, Serviços, E-commerce | Tipos de item "Matéria-prima", "Componente", "Produto acabado"; vazio "Cadastre o primeiro item: matéria-prima, componente ou produto acabado"; dica da série "Útil para o elevador" | Termos pelo vocabulário (`item.*`); a dica sem "elevador" (é exemplo do cliente piloto num texto de todos) |
| T-15 | B | `src/Web/src/pages/inventory/stock/stock.ts:30`; `adjustments.ts:116`; `Ajuda/estoque-saldos.md:10,32,34,38` | Comércio, Serviços, E-commerce | "Disponível é o físico menos o que já está reservado para OS abertas"; "abaixo do reservado ... para OS" | Texto neutro: "reservado" (no Comércio a reserva é do pedido de venda) |
| T-16 | B | `src/Web/src/pages/purchasing/PurchaseRequestsPage.tsx:21,66,71,103,114`; `purchasing.ts:7,20,21`; `settings/parameters/PurchasingParametersSection.tsx:19` | Comércio, Serviços, E-commerce | Compras → Solicitações: coluna "OS", origem "Falta da BOM", vazio "As faltas da BOM e o estoque mínimo abrem solicitações sozinhos", "data em que o material precisa estar na fábrica" | Coluna e origem só na Fábrica; texto neutro ("O estoque mínimo abre solicitações sozinho"); "na fábrica" pelo vocabulário (`place.plant`) |
| T-17 | B | `src/Web/src/pages/dashboard/DashboardPage.tsx:96`; `dashboard.ts:36-40`; `owner.ts:77-78`; `Ajuda/painel.md:10,23,24`; `ModuleCatalog.cs:85` | Comércio, Serviços, E-commerce | Painel: "o caixa, o faturamento, a inadimplência, o comercial, os projetos e a fábrica"; descrição do módulo "Indicadores de caixa, margem e produção"; "material baixado para as OS" | Texto pelo perfil: sem "fábrica" e "produção" fora da Fábrica; ajuda com `{{...}}` |
| T-18 | B | `src/Web/src/pages/hr/hr.ts:27`; `settings/parameters/ParametersPage.tsx:106`; `hr/EmployeeUser.tsx:49`; `access/InviteDialog.tsx:111`; `hr/timeclock/TimeEntriesPage.tsx:48`; `EmployeeTimeEntries.tsx:29`; `Ajuda/rh-cargos.md:11,34,36`; `Ajuda/meu-ponto.md:28,45` | Comércio, Serviços, E-commerce | "É o valor usado no custo das ordens de serviço"; "liga o login ao funcionário (ponto, apontamento, holerite)"; "tablet da fábrica" | Vocabulário (`cost.work_orders`, `place.plant`) e "apontamento" só na Fábrica. `rh-cargos.md` é aberta ao perfil Serviços pelo recurso `hr.people_registry`: é o caso mais visível |
| T-19 | B | `src/Web/src/pages/quotes/quotes.ts:15`; `ItemsTab.tsx:79`; `QuotesPage.tsx:39`; `src/Web/src/pages/contracts/contracts.ts:10,76`; `src/Web/src/pages/projects/projects.ts:5,6,11,35-67`; `quotes/milestones.ts:5` | Serviços | Orçamento: tipo "Equipamento", coluna "Cliente e equipamento", vazio "Adicione o equipamento ou serviço". Projeto: "Em produção", "Fabricado", "Instalando", "plano da fábrica", "Gerar OS", "Escolher roteiro"; receita sugerida "1.1 Venda de equipamentos" | Vocabulário (`quote.equipment`, `project.in_production`) e os textos de OS e roteiro só para projeto de fabricação. Parte já foi tratada na EXE-01b (gatilhos do serviço); falta o resto |
| T-20 | B | `src/Web/src/pages/finance/CostCentersPage.tsx:39`; `BankAccountFields.tsx:26`; `cash-flow/cash-flow.ts:26`; `dre/dre.ts:13`; `receivables/receivables.ts:80` | Comércio, Serviços, E-commerce | Exemplos: "Administrativo, Comercial, Produção e Instalação"; "Caixa da fábrica"; "pagamento do instalador antes da OS terminar"; "baixado para a OS"; canal "OS" | Exemplo por perfil ou neutro. O canal "OS" em `receivables.ts:80` é a OS de serviço da venda (fica, com o nome por extenso: "Ordem de serviço") |
| T-21 | C | `src/Web/src/pages/assets/assets.ts:24,123`; `AssetSitesPage.tsx:88`; `Ajuda/patrimonio-*.md` (15 de 20 arquivos) | Comércio, Serviços, E-commerce | "O centro de trabalho onde a máquina produz"; exemplo de local "Fábrica, Escritório, Almoxarifado" | Campo "centro de trabalho" só com `production` liberado; exemplos neutros. "OS de manutenção" fica |
| T-22 | C | `src/Web/src/pages/pricing/cost-sheet.ts:51,62`; `ItemCostSheet.tsx:145,277,314,319`; `PriceReviewsPage.tsx:136` | Comércio, Serviços, E-commerce | Ficha de custo: "Usar a estrutura padrão... liberada na Engenharia", linha "Instalador (opcional)" | Bloco da estrutura padrão só com `engineering` liberado; "Instalador" pelo vocabulário |
| T-23 | C | `src/Web/src/pages/fiscal/nfse.ts:21` | Comércio, Serviços, E-commerce | Dica do código de serviço: "A instalação de elevador usa o 7.02..." | Exemplo do cliente piloto num texto de todos: trocar por orientação geral ("confira o código com a contadora") |
| T-24 | C | `src/Web/src/components/terms/terms-copy.ts:9-10`; `src/BuildingBlocks/BemAqui.BuildingBlocks/Terms/TermsDocumentTypes.cs:88-91,116` | — | "OS de instalação" já some pelo módulo oculto (`TermsTemplateService.cs:55`) | Sem ação: é o exemplo de como fazer certo |

### 4.3 Ajuda

Os arquivos de ajuda são filtrados por módulo liberado e por `recurso:`, então a ajuda de Produção e de Engenharia não chega ao Comércio. O que chega é a ajuda dos módulos comuns, escrita para a fábrica:

| # | Grav. | Arquivo e linha | Hoje | Deveria |
|---|---|---|---|---|
| T-25 | B | `Ajuda/estoque-itens.md:14,15,22-32,46` | Exemplo inteiro "a folha do portão passa a ser fabricada", com "BOM liberada da OS-2026-00041" e "Gerar OS dos conjuntos" | Trecho sobre fabricado só para a Fábrica (bloco condicional por perfil, seção 6.3) |
| T-26 | B | `Ajuda/estoque-faltas.md`, `estoque-requisicoes.md`, `estoque-requisicao.md`, `estoque-capacidade.md`, `estoque-rastreabilidade.md`, `estoque-item-series.md`, `estoque-item-reservas.md` (4 a 8 linhas cada) | Telas de fábrica dentro do Estoque, com a ajuda aparecendo na busca e no "Pergunte ao BemAqui" | Cabeçalho `recurso:` do recurso de fábrica novo, para sumirem junto com as abas |
| T-27 | B | `Ajuda/compras-solicitacao.md`, `compras-solicitacoes.md`, `compras-solicitacao-nova.md` | "Falta da BOM", "OS" | Texto neutro e trecho condicional |
| T-28 | B | `Ajuda/configuracoes-parametros.md` (7 linhas), `configuracoes-seguranca.md:10,16` | Seção "Produção" e "Aparelhos da fábrica" | Trecho condicional |
| T-29 | C | `Ajuda/cadastros-terceiros.md:10`; `Ajuda/painel-tv.md:10,19,20,33`; `Ajuda/inicio.md:14,16` | "instaladores"; "Cadastrar cada TV da fábrica"; a pauta cita "qualidade para decidir" e "a OS aparece para você" | Vocabulário e trecho condicional |

### 4.4 Backend, PDFs e e-mails

| # | Grav. | Onde | Hoje | Deveria |
|---|---|---|---|---|
| T-30 | C | `src/Modules/Inventory/BemAqui.Inventory.Application/` (44 textos): `MaterialRequisitionService*.cs`, `ProductionCapacityService.cs:79-154`, `ManualPostingService.Reverse.cs:140`, `Documents/InventoryExports.cs:64`, `InventoryExportService.cs:48,89`, `RequisitionPdfDocument.cs:27` | Mensagens e colunas de exportação com "OS" e "BOM" | A maior parte só é alcançada por tela de fábrica: some com os achados T-08 e T-09. Sobra a coluna "OS" na exportação de movimentos: esconder quando vazia |
| T-31 | C | Modelos de e-mail (`src/BuildingBlocks/BemAqui.BuildingBlocks/Email/Templates`) | Nenhum termo de fábrica encontrado | Sem ação |
| T-32 | C | PDFs dos módulos comuns | Pedido de compra, recebimento, títulos: sem termo de fábrica. Requisição de material tem "OS" (só Fábrica) | Sem ação além do T-30 |
| T-33 | C | Texto de documento fiscal | Fora do vocabulário por decisão (ADR 0046 §6) | Sem ação |

## 5. Vocabulário: chaves propostas

Teto: 30. Hoje: 1. Proposta: **11 no total**, sobram 19.

| # | Chave | Padrão (Fábrica) | Comércio | Serviços | E-commerce | Resolve |
|---|---|---|---|---|---|---|
| 1 | `area.factory` (existe) | Fábrica | Retaguarda | Retaguarda | Retaguarda | menu |
| 2 | `place.plant` | fábrica | loja | empresa | empresa | T-11, T-16, T-17, T-18, T-20 |
| 3 | `item.raw_material` | Matéria-prima | Insumo | Material | Insumo | T-14 |
| 4 | `item.component` | Componente | Peça | Peça | Peça | T-14 |
| 5 | `item.finished` | Produto acabado | Mercadoria | Produto | Mercadoria | T-14 |
| 6 | `stock.warehouse` | Almoxarifado | Depósito | Depósito | Depósito | T-05, T-21 |
| 7 | `party.installer` | Instalador | (some) | Prestador de serviço | (some) | T-13, T-22 |
| 8 | `quote.equipment` | Equipamento | — | Produto | — | T-19 |
| 9 | `project.in_production` | Em produção | — | Em execução | — | T-19 |
| 10 | `dashboard.to_produce` | A produzir | — | A entregar | — | T-17 |
| 11 | `cost.work_orders` | ordens de serviço | mão de obra | projetos | mão de obra | T-18 |

Regras para não estourar o teto:
- **Vocabulário é só para troca de palavra.** O que precisa **sumir** (OS, BOM, roteiro, apontamento, Kanban, Fabricado) é recurso por perfil, não chave.
- **Texto neutro primeiro.** "Reservado para OS" vira "reservado": zero chave.
- **Uma chave por conceito, não por tela.** "tablet da fábrica", "rede da fábrica" e "Caixa da fábrica" usam a mesma `place.plant`.
- **Podem ser fundidas se o PO preferir menos termos:** `item.raw_material` e `item.component` num só "Insumo" fora da Fábrica (economiza 1); `dashboard.to_produce` em `project.in_production` (economiza 1).
- **Ficam de fora de propósito:** "Itens" → "Produtos" (colide com o produto do Catálogo, ponto em aberto da PERF-03) e "OS de manutenção".
- A combinação de perfis continua pela ordem fixa do catálogo (ADR 0046 §6): tenant com `factory` vê sempre o padrão.

## 6. Mecanismos a criar

### 6.1 Recurso por perfil "de fábrica"
Hoje os recursos por perfil só acrescentam. Falta o inverso: partes dos módulos comuns que só a Fábrica tem. Proposta de três recursos em `BusinessProfileCatalog.Features`, todos `[factory]`:

| Recurso | Cobre |
|---|---|
| `inventory.production_supply` | Abas Faltas, Capacidade de produzir e Requisições; "Como é suprido" (Fabricado); reservas por OS; série "da OS"; coluna OS |
| `purchasing.bom_shortage` | Origem "Falta da BOM" e coluna OS nas solicitações |
| `settings.production_parameters` | Seções Produção e memorial em Parâmetros; "Aparelhos da fábrica" |

Cuidado: tenant **sem perfil** (rede de segurança da ADR 0046 §3) hoje não tem recurso nenhum. Para a regra "sem perfil = como antes", esses três recursos valem também para o tenant sem perfil. Isso pede um adendo à ADR 0046 (pergunta T3).

### 6.2 Dados iniciais básicos por perfil
- Os `ITenantSeeder` de fábrica (grupos de fábrica, roteiro de exemplo, modelo de instalação, calendário, ALM) passam a rodar só quando o perfil tem o módulo dono.
- Plano de contas e centros de custo ganham **variante por perfil** (um pacote `finance.chart.<perfil>`), escolhida no provisionamento.
- **Tenant já provisionado não muda sozinho.** Nome, conta e grupo ficam como o tenant deixou (regra da PERF-04). Para os tenants de Comércio e Serviços que já existem, a correção é uma ação do super admin, "Ajustar cadastros base ao perfil", que mostra o que seria renomeado ou inativado e só toca o que nunca foi usado (pergunta T2).

### 6.3 Trecho de ajuda por perfil
A marca `{{chave|Padrão}}` troca palavra, não esconde parágrafo. Proposta: bloco condicional no `.md`, por exemplo `:::perfil factory` ... `:::`, resolvido pelo `HelpAccess` como o vocabulário. Sem isso, cada ajuda mista teria de virar dois arquivos, e o teste de cobertura exige uma ajuda por rota e aba. Pede adendo à ADR 0013 (pergunta T4).

### 6.4 Teste de varredura
Para não regredir: um teste de arquitetura que lê os textos dos módulos comuns (telas, ajuda sem `recurso:` de fábrica, mensagens) e falha quando acha termo da lista proibida (OS de fabricação, BOM, roteiro, apontamento, Kanban, elevador) fora de `<Term>`, de `{{...}}` ou de bloco condicional. Lista de exceções versionada, como a das rotas anônimas.

## 7. Backlog de correções

Os números PERF-01 a PERF-04 já existem (`docs/pdv/stories/`). As correções começam em PERF-10. Tamanhos na escala do repositório. As stories detalhadas são escritas depois das respostas do PO.

| Ordem | Story | Tam. | Resolve | Depende de |
|---|---|---|---|---|
| 1 | **PERF-10** Recursos de fábrica nos módulos comuns: três recursos, abas e seções somem fora da Fábrica; adendo à ADR 0046 | M | T-08, T-09, T-10, T-11, T-12, T-16 (parte), T-26 | T3 |
| 2 | **PERF-11** Painel da TV fora do perfil Comércio | P | T-01 | T1 |
| 3 | **PERF-12** Dados iniciais básicos por perfil: grupos, local padrão, roteiro, modelo de instalação e calendário só onde o módulo existe | M | T-02, T-05, T-06 | — |
| 4 | **PERF-13** Plano de contas e centros de custo por perfil | M | T-03, T-04 | T5 (contadora valida os planos) |
| 5 | **PERF-14** Vocabulário: as 10 chaves novas no servidor e nas telas (`useTerm`, `<Term>`), com textos neutros onde não precisa de chave | G | T-13, T-14, T-15, T-17, T-18, T-19, T-20, T-21, T-22, T-23 | T6 (PO valida os termos) |
| 6 | **PERF-15** Numeração e demais listas de Configurações filtradas por módulo não oculto | P | T-07 | — |
| 7 | **PERF-16** Ajuda por perfil: bloco condicional, `{{...}}` nos textos e `recurso:` nas ajudas de fábrica do Estoque e de Compras | M | T-25 a T-29 | PERF-10, PERF-14, T4 |
| 8 | **PERF-17** Ajuste dos tenants já provisionados (ação do super admin, com prévia) | M | T-02 a T-05 nos tenants existentes | PERF-12, PERF-13, T2 |
| 9 | **PERF-18** Teste de varredura de termos por perfil | P | regressão | PERF-14, PERF-16 |
| 10 | **PERF-19** Mensagens e exportações do backend dos módulos comuns | P | T-30 | PERF-10 |

Total: 10 stories (4 P, 5 M, 1 G), cerca de 21 sessões pela mesma conversão do plano de assinatura (estimativa).

Ordem pensada para o efeito: primeiro o que o cliente de Comércio **vê e não pode usar** (PERF-10 a PERF-13), depois as palavras (PERF-14 a PERF-16), depois os tenants que já existem e a trava contra regressão.

Critério de aceite comum a todas: **retrato do perfil Fábrica idêntico antes e depois** (menu, `/me/permissions` com a mesma versão, telas, ajuda e dados iniciais), como nos testes de regressão da PERF-01 e da PERF-04.

## 8. Perguntas para o PO

| # | Pergunta | Opções | Recomendação (premissa) |
|---|---|---|---|
| T1 | O Painel da TV sai do perfil Comércio? | (a) sai até existir painel de loja · (b) fica, e criamos um painel de vendas para a TV | **(a)**. O painel de loja entra no backlog do PDV quando for pedido |
| T2 | Tenants de Comércio e Serviços já provisionados: corrigir os cadastros base? | (a) só os novos · (b) ação do super admin com prévia, tocando só o que nunca foi usado · (c) migration automática | **(b)**. Migration automática fere a regra "nada que o tenant já tem é alterado" |
| T3 | Tenant sem perfil nenhum mantém as partes de fábrica? | (a) sim, como antes da ADR 0046 · (b) não | **(a)**, com adendo à ADR 0046 |
| T4 | Ajuda com trecho por perfil (bloco condicional)? | (a) bloco condicional · (b) dois arquivos por tela · (c) reescrever tudo neutro | **(a)**, com adendo à ADR 0013 |
| T5 | Quem valida o plano de contas e os centros de custo por perfil? | (a) a contadora · (b) o PO | **(a)**: o plano alimenta o DRE |
| T6 | Os termos da seção 5 estão certos? Em especial "Mercadoria", "Insumo", "Peça" e "Prestador de serviço" | aprovar, trocar ou fundir | Aprovar as 10 chaves; se quiser menos, fundir como indicado na seção 5 |
| T7 | Garantia padrão por tipo de item (3 e 12 meses) vale para Comércio e E-commerce? | (a) mantém · (b) sem padrão fora da Fábrica | **(b)**: a garantia do varejo é a legal, por produto |
| T8 | Segmentos (padaria, restaurante, oficina) pedem termos próprios? | (a) não agora · (b) sim | **(a)**. A ADR 0046 §4 diz que segmento só muda dado inicial e padrão de tela; termo por segmento gastaria o teto |
| T9 | "Itens" do Estoque vira "Produtos" fora da Fábrica? | (a) não · (b) sim | **(a)**: colide com o Produto do Catálogo (ponto em aberto da PERF-03) |

## 9. Limites desta revisão
- A varredura foi por busca de termos, com leitura das linhas dos módulos comuns. Os 238 pontos das telas não foram lidos um a um: a tabela da seção 4 cita os que foram conferidos; a lista completa por arquivo sai na PERF-14.
- Não foi aberto um tenant de Comércio em execução para conferir a tela (sem Docker nesta tarefa). Os achados vêm do código. A PERF-10 começa por um roteiro manual num tenant de Comércio de teste.
- Módulos de exceção manual (Canais de venda, Configurador, Conecta, aplicativos parceiros) ficaram fora: não pertencem a perfil.
