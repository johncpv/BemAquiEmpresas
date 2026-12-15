# Configurador de produto: modelo de dados, contratos e eventos

Parte do [plano do configurador](00-plano.md). Proposta, já com as decisões da [revisão independente](05-revisao.md) (A-1 a A-13); os nomes fecham nas histórias. Tudo é **aditivo** (tabelas novas e colunas anuláveis ou com padrão): nenhuma migration destrutiva. A única exceção conhecida é a CFG-05b, que pede ADR própria (seção 3).

Na tela, o resultado de uma obra se chama **memorial de cálculo** e o valor técnico editável, **constante técnica**. No código, nos contratos e nas tabelas os nomes continuam em inglês (`configuration`, `constants`).

## 1. Dono e fronteiras

- **Dono: módulo novo `Configurator`** (`src/Modules/Configurator/`, as 5 camadas, código de módulo `configurator` no `ModuleCatalog`, fora de todos os perfis e nunca em `plan_modules`). Todas as tabelas novas ficam no schema `configurator` e só ele grava nelas. O motor de fórmulas e os geradores das regras prontas são uma biblioteca pura em `Configurator.Domain` (sem EF, sem I/O, sem relógio), para serem testados sozinhos.
- **Desligável, e fecha quando desligado.** Com o módulo não liberado no tenant: nenhum endpoint dele atende (403 `module_not_released`); os contratos de **leitura** respondem vazio; os de **escrita** recusam com `module_not_released`; e, na trava do orçamento, item com memorial conta como **não validado**. As colunas novas nos outros módulos são anuláveis e ficam nulas em quem nunca usou.
- **Mão única.** `Commercial.Application → Configurator.Contracts`, `Engineering.Application → Configurator.Contracts`, `Configurator.Application → Inventory.Contracts`. O Configurador não referencia Comercial, Engenharia nem Produção. A tela do memorial compõe no front o que é do orçamento, do projeto e da BOM. As três listas fixas dos testes de arquitetura (`SolutionArchitectureTests`, `PermissionRulesTests`, `EngineeringRulesTests`) são atualizadas na CFG-01a.
- **Comercial** guarda no item do orçamento a raiz do memorial e o que foi aplicado (revisão e hash), e conversa pelo contrato `IProductConfigurations`. **Engenharia** lê o memorial validado pelo mesmo contrato para criar a BOM.
- **Configurador** lê item, unidade e conversão pelo `Inventory.Contracts` e **não lê custo**. O custo da lista é calculado no Comercial, pelo `IItemPricing` da Precificação, a partir das linhas que o Configurador devolve.
- **Produção** não muda na Entrega 1. Na CFG-06, quem aplica as regras de roteiro é a Produção, que passa as etapas ao Configurador pelo contrato. A BOM da OS continua da Engenharia (ENG-02).
- **Estoque** ganha uma coluna no item (CFG-05a). **Compras** passa a ler essa coluna pelo contrato de itens.

## 2. Tabelas novas (schema `configurator`)

### 2.1 Configurador: a definição é um documento

Salvar inteiro, copiar inteiro na revisão, liberada imutável, hash do conteúdo e exportação em JSON são operações de documento. Por isso a definição de cada revisão fica num jsonb, e não em uma tabela por parte.

| Tabela | Colunas | Regras |
|---|---|---|
| **configurators** | code (até 20, único entre os não excluídos), name (até 100), description (até 500), responsibility_notice (até 500), is_active, is_deleted, deleted_at, created_at, created_by, `xmin` | `IAuditable`, soft delete. Com revisão liberada, é inativado em vez de excluído |
| **configurator_revisions** | configurator_id, revision (0, 1, …), status (`Draft`/`Released`/`Superseded`, `CHECK`), **definition** (jsonb), schema_version (int), definition_hash (SHA-256, recalculado a cada gravação e fixado na liberação), engine_version, released_at, released_by, copied_from_revision_id, created_at, created_by, `xmin` | Únicos: `(configurator_id, revision)`; parcial uma `Released` e parcial um `Draft` por configurador. Liberada nunca muda nem é regerada. Corpo de gravação de até 2 MB, com limite de taxa |
| **configurator_tables** | revision_id, table_id (id estável dentro da revisão e entre revisões), key, name (até 80), kind (`Exact`/`Range`), columns (jsonb), **rows** (jsonb: todas as linhas da tabela), row_count, notes | Único `(revision_id, key)`. Até 50 tabelas por revisão, 30 colunas e 2.000 linhas cada. `Exact`: "Procurar por" composto único. `Range`: coluna "até" crescente. Conferido no domínio |

**O que mora em `definition`** (cada elemento tem um `id` estável, preservado em "Revisar", e a sua `key`):

| Parte | Campos |
|---|---|
| `questions` | id, key, label (até 80), kind (`Integer`/`Decimal`/`Option`/`Boolean`), unitLabel, isRequired, min, max, options (`[{ value, label }]`, até 50, sem aspas nem caracteres de controle), defaultValue, groupName, answeredBy (`Sales`/`Engineering`), isCommercial, inSpecification, checkOnQuality, helpText |
| `constants` | id, key, label, value (decimal, nulo = "Valor não cadastrado"), unitLabel, notes, validationStatus (`ToValidate`/`Validated`), validatedAt, validatedBy |
| `variables` (cálculos) | id, key, label, ruleKind (o tipo de regra pronta, ou `Free`), ruleKindVersion, ruleParams (os campos do formulário), formula (texto, até 1.000), unitLabel, decimals (0 a 6), inSpecification, checkOnQuality |
| `productRule` | ruleKind, ruleKindVersion, ruleParams, formula |
| `lines` (regras de material) | id, groupName, item / quantity / condition (cada um com ruleKind, ruleKindVersion, ruleParams e formula; condição ausente = sempre), unitId, scrap (número de 0 a 100 ou fórmula), notes. Até 500 |
| `checks` (verificações) | id, ruleKind, ruleKindVersion, ruleParams, formula, severity (`Block`/`Warn`), message (até 200; aceita `{chave}` de valor do configurador, só troca de texto) |
| `scenarios` (Entrega 1) | id, name (até 80), inputs, expectedLines (opcional: `[{ itemId, quantity }]`), notes. Na Entrega 2 ganham `isTestCase`, `expectedProductItemId` e `expectedPending` (CFG-02c) |

Regras do documento:

- **Fonte de verdade.** Em regra pronta, a fonte são o tipo, a versão do tipo e os campos (`ruleKind`, `ruleKindVersion`, `ruleParams`); a fórmula é **gerada no servidor**: o gerador monta a árvore e imprime o texto, nunca concatena texto. Em "Fórmula livre", a fonte é o texto. Fórmula de regra pronta e árvore nunca são aceitas do cliente nem de arquivo importado.
- **A árvore não é persistida.** Deriva-se ao carregar. A revisão liberada analisada fica em cache de memória, pela chave `definition_hash`.
- **`definition_hash`** cobre a fórmula final, os campos do formulário, as constantes e as tabelas, com números normalizados (1,0 e 1,00 dão o mesmo hash).
- **Unicidade e limites** (chave única entre perguntas, constantes e cálculos; os limites de `03-linguagem-de-formulas.md` §9) são conferidos no domínio, ao salvar.
- **Evolução.** Campo novo entra no documento com `schema_version` maior e leitura tolerante do anterior, sem migration. É assim que a Entrega 2 acrescenta casos de teste, regras de roteiro e o resto.

### 2.2 Memorial de cálculo (resultado por obra)

**Calcular não grava.** O painel do orçamento e o Simular calculam em memória. A linha em `configurations` nasce em "Aplicar ao item" ou em "Salvar memorial", já numerada e em `Suggested`.

| Tabela | Colunas | Regras |
|---|---|---|
| **configurations** | **root_id** (o mesmo em todas as revisões do memorial), number (`CFG-AAAA-NNNN`, serviço de numeração, tipo novo `CFG`; um por raiz), revision (0, 1, …), is_current, configurator_revision_id, engine_version, status (`Suggested`/`Validated`/`Superseded`/`Cancelled`), inputs (jsonb), estimated_keys (jsonb: perguntas que ficaram no valor inicial), values (jsonb: cálculos com valor, unidade e explicação), product_item_id (anulável = "Depende da Engenharia"), product_override_reason (até 200, quando o produto foi definido na validação), uses_unvalidated (bool: usou constante "A validar"), has_pending (bool), **result_hash** (do cálculo), **validated_hash** (entradas, linhas finais, ajustes e `definition_hash`), origin (`Quote`/`Project`/`Standalone`), quote_item_id, project_id, **project_item_id** (anuláveis, sem FK entre módulos), validation_requested_at, validation_requested_by, calculated_at, calculated_by, validated_at, validated_by, validation_notes (até 500), responsible_register (até 40: copiado do cadastro do usuário na validação), commercial_changed_after_approval (bool), parent_configuration_id, created_at, created_by, `xmin` | Únicos: `(root_id, revision)` e parcial `(root_id) WHERE is_current`. `Validated` exige `validated_*` e `validated_hash` (`CHECK`). Validado nunca muda. Todo ajuste de linha sobe a versão do cabeçalho, e validar envia a versão lida |
| **configuration_lines** | configuration_id, sequence, group_name, item_id (anulável = pendência), quantity (`numeric(18,4)`, anulável = pendência; já na unidade de estoque quando somou regras), unit_id, scrap_pct (`numeric(7,4)`), source (`Rule`/`Manual`), **rule_ids** (jsonb: as regras de origem, porque duas regras podem somar numa linha), pending (`None`/`Consult`/`ToDefine`), pending_reason (até 200), explanation (jsonb), override_reason (até 200), original_item_id, original_quantity (o valor do motor, quando houve ajuste) | Item sem repetir entre as linhas sem pendência |
| **configuration_checks** | configuration_id, check_id (o id estável da verificação), severity, passed, message | Resultado de cada verificação |

`inputs`, `values` e `explanation` não levam custo nem dado pessoal. `explanation` e `values` só saem do servidor para quem tem `configurator.view`.

## 3. Colunas novas em tabelas existentes

| Tabela | Coluna | História |
|---|---|---|
| `commercial.quote_items` | configuration_root_id (uuid null), configuration_number, applied_revision (int null), applied_result_hash (texto null: o hash do memorial que o item aplicou; depois da validação, o `validated_hash`) | CFG-03b |
| `commercial.quote_items` | configuration_spec (jsonb null: cópia da especificação aplicada ao item, para o PDF e o contrato não dependerem de leitura ao módulo na hora de montar o documento) | CFG-03d |
| `commercial.contracts.snapshot` (jsonb `v1`) | `configuration` por item: raiz, número, revisão e hash do memorial vendido, revisão do configurador e a especificação (rótulo, valor, unidade, estimado). Aditivo; ausente sem memorial | CFG-03d |
| `commercial.project_items` | configuration_root_id (uuid null) | CFG-04a |
| Comercial, parâmetro da trava | `quotes.configuration_gate` (`BeforeSend` padrão / `BeforeApprove` / `BeforeBom`). `commercial.parameters` só guarda decimal: entra uma coluna de texto ou uma chave de `tenant_settings`, a decidir na história conferindo o código | CFG-03b |
| `engineering.boms` | copied_from_configuration_id (uuid null: a revisão exata do memorial de onde a BOM partiu) | CFG-04a |
| `engineering.bom_lines` | from_configuration_override (bool, padrão `false`) | CFG-04a |
| `identity` (cadastro do usuário) | professional_register (até 40, anulável, `[PersonalData]`), gravado por quem administra usuários | CFG-03a |
| `production` (checklist da etapa da OS, que é tabela com uma linha por item) | origin (`Routing`/`Manual`/`Contract`, padrão `Routing`) | CFG-04c |
| `inventory.items` | supply_mode (`Buy`/`Make`, `NOT NULL`, padrão `Buy` para todos os itens existentes, para nada mudar em quem já opera; o tipo só sugere o valor em item novo) | CFG-05a |
| `engineering.standard_boms` | sem coluna nova; a regra "só Produto acabado" passa a "Produto acabado ou item com `supply_mode = Make`" | CFG-05b |
| `production` (OS de fabricação) | **Não é só aditivo:** hoje um `CHECK` exige item de projeto na OS de fabricação e o planejamento descarta OS sem ele. A OS do conjunto pede ADR própria antes de codar | CFG-05b |

A especificação **não** é campo dos termos: o valor de campo do `TermsMarkup` é texto de uma linha e a lista de campos é estática por documento. Ela é um bloco próprio do PDF do orçamento e do contrato, montado do memorial. Não existe `{especificacao}`.

## 4. Contratos (`Configurator.Contracts`)

```
IProductConfigurators                                          (leitura)
  ReleasedListAsync()                          → configuradores com revisão liberada (id, código, nome)
  QuestionsAsync(configuratorId, audience)     → perguntas da revisão liberada vigente (Sales ou todas)

IProductConfigurations
  -- cálculo, sem gravar
  PreviewAsync(configuratorId, inputs, audience)
        → produto, especificação, verificações, pendências e linhas (sem custo; sem explicação para quem
          não tem configurator.view)

  -- escrita (recusam com module_not_released quando o módulo não está liberado)
  ApplyAsync(configuratorId, inputs, origin, quoteItemId?)
        → grava e numera o memorial em Suggested; devolve raiz, revisão e result_hash
  RecalculateAsync(rootId, inputs, quoteItemId)
        → nova gravação em Suggested, com a revisão liberada vigente do configurador;
          só para memorial de origem Quote com o orçamento em rascunho (o Comercial garante)
  InheritForQuoteRevisionAsync(rootId, fromQuoteItemId, toQuoteItemId)
        → a nova revisão do orçamento passa a apontar para a mesma raiz; validado continua validado
  CloneForQuoteCopyAsync(rootId, toQuoteItemId)
        → memorial novo (raiz e número novos), em Suggested, com as mesmas respostas
  AttachProjectAsync(rootId, quoteItemId, projectId, projectItemId)
        → informado pelo Comercial na aprovação, na mesma transação
  RequestValidationAsync(rootId, quoteItemId)  → marca "validação pedida"
  CancelAsync(rootId, quoteItemId, reason)     → item removido ou orçamento perdido; desfaz o vínculo

  -- leitura (respondem vazio quando o módulo não está liberado)
  GetAsync(rootId, revision?)                  → cabeçalho, especificação, linhas (sem custo), verificações
  GateForQuoteItemsAsync(quoteItemIds)
        → por item: situação, revisão vigente, hash vigente, validado ou não, produto definido ou não
  ValidatedForProjectItemAsync(projectItemId)
        → o validado vigente do item do projeto (para a BOM e o checklist), com revisão, hash e linhas
```

Regras dos contratos:

- **A trava é do Comercial.** Ele compara `applied_revision` e `applied_result_hash` do item com o que `GateForQuoteItemsAsync` devolve. Resposta vazia (módulo desligado) para um item que tem `configuration_root_id` conta como **não validado**.
- **O Configurador confere a origem.** Toda escrita que recebe `quoteItemId` confere que o memorial pertence àquele item, em vez de confiar no id que o chamador passa.
- **Chamada por contrato compartilha a transação** de quem chama (ADR 0006). O que é reação segue por evento (seção 5).
- A validação, o ajuste manual, "Definir produto" e a revisão do memorial não saem em contrato: são do próprio módulo, pelos endpoints dele.
- Estes são os contratos finais da Entrega 1. A Entrega 2 acrescenta métodos (regras de roteiro, itens "conforme contrato"), sem mudar os existentes.

## 5. Eventos (outbox)

| Evento | Quando | Consumidor previsto |
|---|---|---|
| `ConfiguratorRevisionReleased(ConfiguratorId, RevisionId, Revision, DefinitionHash)` | Liberação | Nenhum no início (rastro; base do relatório "obras por revisão") |
| `ConfigurationValidated(RootId, Number, Revision, ValidatedHash, QuoteItemId?, ProjectItemId?)` | Validação | Comercial: **só marca o item** ("O memorial mudou depois de aplicado", quando o hash difere do aplicado). Nada de custo ou preço muda sozinho |
| `ConfigurationRevised(RootId, Revision, PreviousRevision, CommercialChanged)` | Revisão do memorial | Comercial (na Entrega 2, o aviso "pede aditivo" no projeto quando `CommercialChanged`) |
| `ProjectItemCreated` + `ConfigurationId` opcional | Aprovação do orçamento | Produção (já consome; campo novo com padrão nulo, ADR 0023 §7) |

## 6. Permissões

Módulo `configurator`, com as ações padrão e uma específica (`configure`), registradas no `ModuleCatalog` e no seed de permissões:

| Ato | Permissão |
|---|---|
| Ver configuradores, memoriais, a lista "A validar" e o "Por quê?" (explicação, cálculos intermediários e constantes) | `configurator.view` |
| Criar configurador; importar; "Começar por um exemplo" | `configurator.create` |
| Editar rascunho, simular (só rascunho salvo), cenários | `configurator.edit` |
| Liberar revisão; validar memorial; ajuste manual; "Definir produto"; marcar constante como validada | `configurator.approve`. **Liberar e validar pedem 2FA no ato** (`RequireRecentTwoFactor`), já na Entrega 1 |
| Exportar configurador | `configurator.approve` + 2FA no ato (o arquivo é segredo industrial do tenant; a exportação é auditada) |
| Descartar rascunho; inativar ou excluir configurador | `configurator.delete` |
| Responder às perguntas e calcular (pelo orçamento ou pela tela do módulo) | `configurator.configure`; pelo orçamento, também `quotes.edit`. Vê produto, especificação, problemas e preço; **não** vê explicação, cálculos intermediários nem constantes |
| Ver a lista de materiais no painel do orçamento | `quotes.view_cost` (sem ela, nem itens nem quantidades) |
| Ver custo da lista | `quotes.view_cost` ou `projects.view_cost` |
| Criar a BOM da OS pelo memorial validado | `engineering.create` (como hoje) e `configurator.view` |
| Mudar, depois da aprovação, resposta marcada "muda o que foi vendido" | `configurator.approve`, e fica marcado |

`engineering.approve` não muda, e a liberação da BOM da OS e da estrutura padrão continuam como hoje. O `configurator.approve` também entra na regra que exige 2FA no login de quem aprova (`ApproverRequiresTwoFactorRule`), mas isso não substitui o 2FA no ato: a regra só é avaliada no login.

## 7. Numeração, auditoria, limites e retenção

- **Numeração.** Tipo novo `CFG` no serviço de numeração, por tenant: `CFG-2026-0001`, um por raiz, com revisão. Só consome número o que é gravado ("Aplicar ao item" ou "Salvar memorial").
- **Auditoria por resumo no configurador.** O interceptor de auditoria é por entidade e não tem gravação em bloco. Cada gravação do rascunho registra o hash anterior, o novo e o **resumo do que mudou** (quantas perguntas, constantes, cálculos, regras e linhas de tabela), e não o antes e o depois inteiros. Liberar, exportar, importar e marcar constante como validada são auditados com quem e quando.
- **Auditoria no memorial.** Cabeçalho `IAuditable`. Linha só é auditada em ajuste manual e na validação. A validação grava o `validated_hash` também na auditoria.
- **Limites de uso.** Limite de taxa em salvar, simular e calcular; semáforo de cálculos simultâneos por tenant e global; teto de 500 ms por cálculo (`03-linguagem-de-formulas.md` §9).
- **Registro profissional.** Fica no cadastro do usuário, gravado por quem administra usuários, e é copiado para o memorial na validação; não é digitado no ato. Base legal: execução de contrato e exercício regular de direito. Segue a retenção dos documentos do contrato. Na anonimização do usuário, o memorial mantém o registro copiado; o do cadastro é apagado. `validation_notes` é texto livre e segue a mesma retenção (D-13, com o jurídico do tenant).
- **Retenção.** Memorial validado e ligado a contrato é documento: nunca apagado, só substituído por revisão. Memorial de orçamento perdido fica `Cancelled`. Revisão liberada de configurador nunca é apagada enquanto existir memorial que a use.
