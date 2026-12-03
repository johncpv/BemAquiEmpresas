# CFG-01a — Módulo Configurador e motor

| Campo | Valor |
|---|---|
| ID | CFG-01a |
| Título | Módulo novo `configurator` (desligado por padrão, fora de todos os perfis), esqueleto do projeto nas 5 camadas e a biblioteca do motor: linguagem de fórmulas fechada, checagem estática, cálculo com limites, normalização numérica e explicação. Sem tela e sem os geradores das regras prontas (CFG-01c) |
| Tamanho | G |
| Entrega | 1 |
| Status | Concluída (02/12/2026; commits locais, sem PR) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §2.2, §7 e §9 · [Linguagem de fórmulas](../produto/configurador/03-linguagem-de-formulas.md) (inteiro) · [Modelo de dados](../produto/configurador/02-modelo-de-dados.md) §1 e §6 · [Revisão](../produto/configurador/05-revisao.md) §5 (A-12), §6 (M-1 a M-8) e §7 (S-10) · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) · ADR 0003 · ADR 0006 · ADR 0046 |
| Dependências | — |
| Bloqueia | CFG-01b, CFG-01c e, por elas, toda a Entrega 1 |
| Repositórios | ERP |
| Ordem | 1 da Entrega 1 |

## User story
Como **dono do produto BemAqui**, quero **um módulo de configurador que nasce desligado e um motor de cálculo pequeno, fechado e testado sozinho**, para **ligar o configurador só nas fábricas de produto variável e ter certeza de que nenhuma regra escrita por usuário executa código nem derruba o sistema**.

## Contexto (conferido no código em 02/12/2026)
- `ModuleCatalog.All` (`src/BuildingBlocks/BemAqui.BuildingBlocks/Modules/ModuleCatalog.cs`) declara cada módulo com código, nome, área, ações padrão e específicas (`ModuleDefinition`). A área da Fábrica é `ModuleAreas.Factory`; `engineering` usa `CrudApprove` sem ação específica. Ação específica é snake_case (`SnakeCase()`).
- O precedente de módulo **fora de todos os perfis** já em código é o `conecta` (INT-01, `ModuleCatalog.cs:167-172`): está no `ModuleCatalog` e não aparece em nenhuma lista do `BusinessProfileCatalog`; é liberado por empresa por exceção manual (ADR 0046). O `partner_apps` da ADR 0058 segue a mesma regra, mas ainda não foi codado.
- O perfil `factory` lista `quotes`, `projects`, `engineering`, `production`, `kiosk`, `shopfloor` e `subscriptions` além do núcleo; o comentário do catálogo diz "módulo novo só entra aqui por decisão explícita".
- Tenant sem perfil não tem o filtro de perfil (ADR 0046 §3): para ele vale só o plano. Por isso o `configurator` também não pode entrar em `plan_modules`.
- Quem tem qualquer `*.approve` precisa de 2FA **no login** (`ApproverRequiresTwoFactorRule`, `Identity.Application/TwoFactorRequirement.cs`). A regra só roda no login; não é garantia para o ato. O 2FA recente no ato entra nas histórias que têm o ato (CFG-01b, CFG-03a; revisão E-1).
- Não existe avaliador de expressões no repositório (nenhuma dependência NCalc, Jint, DynamicExpresso; nenhuma classe `*Formula*` ou `*Expression*` de domínio).
- Cada módulo tem cinco projetos (`Domain`, `Application`, `Infrastructure`, `Endpoints`, `Contracts`), como `src/Modules/Engineering/`. As regras de referência entre módulos estão em **três listas fixas** dos testes de arquitetura: `SolutionArchitectureTests.cs:16-20`, `PermissionRulesTests.cs:35-38` e `EngineeringRulesTests.cs:17` (ADR 0006).
- **Não existe** varredura de APIs proibidas num projeto de domínio (`Rules.cs:11` só barra pacotes no Domain). O padrão a copiar é o de `CompositionRules.cs:16-17`.
- Nenhum teste do front exige entrada em `navigation/modules.ts` para todo módulo do catálogo (`src/Web/src/navigation/modules.ts:91`).

## Glossário
- **Motor:** a biblioteca pura em `Configurator.Domain` que analisa, confere e calcula fórmulas. Não conhece banco, HTTP, relógio nem tenant.
- **Fórmula:** texto na linguagem do documento `03-linguagem-de-formulas.md`. Vira uma árvore ao ser analisada. A árvore **não é persistida** (revisão A-1): deriva-se do texto ao carregar.
- **Estado especial:** "Consultar" (com motivo) ou "A definir" (com origem), no lugar de um valor. Na tela, o vendedor lê "Depende da Engenharia"; o engenheiro lê "Fora das regras" e "Valor não cadastrado" (revisão §4).
- **Definição:** o conjunto que o motor recebe para calcular: perguntas, constantes técnicas, tabelas, cálculos, regra do produto, regras de material e verificações. Nesta história ela é montada em memória pelos testes.
- **Passo:** a unidade de custo do interpretador. Cada nó avaliado cobra um passo; `BUSCAR` e `BUSCAR_FAIXA` cobram um passo por linha lida, ou um passo fixo quando há índice montado para a revisão.

## Critérios de aceite

### Módulo desligado por padrão
1. **Dado** o `ModuleCatalog`, **quando** o seed roda, **então** existe o módulo `configurator` ("Configurador de produto", área Fábrica), com as ações `view`, `create`, `edit`, `approve`, `delete` e a específica `configure` ("Configurar", descrição: "Responder às perguntas de um configurador e calcular o memorial, sem alterar as regras."), e `ApproveMeaning` "liberar a revisão do configurador e validar o memorial de cálculo" (teste: catálogo e seed de permissões).
2. **Dado** o `BusinessProfileCatalog`, **quando** os perfis são aplicados a um tenant novo ou existente, **então** `configurator` não está em nenhum perfil e não é gravado em `tenant_modules`; só a exceção manual o libera (teste: os quatro perfis sem o módulo; tenant `factory` recalculado sem mudança).
3. **[S-10]** **Dado** o catálogo de planos e o seed de `plan_modules`, **quando** o teste roda, **então** `configurator` não está em nenhum plano; **dado** um tenant sem perfil (para o qual vale só o plano), **então** o módulo continua não liberado (teste próprio: `Configurator_fora_de_plano_e_de_perfil`).
4. **[Regressão `factory`]** **Dado** um tenant do perfil `factory` sem a exceção, **quando** esta história sobe, **então** o retrato de `GET /me/permissions` de um usuário de cada grupo do seed é idêntico ao de antes, inclusive a versão, e o módulo vem como oculto (`hidden`) (teste: retrato antes e depois, como na ADR 0046).
5. **Dado** um tenant com a exceção manual do `configurator`, **quando** o seed patch roda, **então** o grupo Proprietário recebe o módulo e as seis ações; nenhum outro grupo recebe nada.
6. **Dado** um usuário com `configurator.approve`, **quando** faz login sem 2FA ativo, **então** vale a regra que já existe para todo `*.approve` (sem código novo; coberto pela varredura existente). `configurator.configure` **não** entra em `TwoFactorActions`. O 2FA recente no ato não é desta história (não há ato aqui).
7. **[A-12]** **Dado** a solução, **quando** os testes de arquitetura rodam, **então** os cinco projetos `BemAqui.Configurator.*` existem e as **três listas** (`SolutionArchitectureTests`, `PermissionRulesTests`, `EngineeringRulesTests`) estão atualizadas: `Configurator.Contracts` não referencia outro módulo; `Configurator.Domain` não referencia EF, ASP.NET nem outro módulo; `Configurator.Application` só referencia `Inventory.Contracts` de fora; `Commercial.Application` e `Engineering.Application` podem referenciar `Configurator.Contracts`; o Configurador **não** referencia Engenharia, Comercial nem Produção (dependência de mão única).

### Linguagem: análise
8. **Dado** um texto de fórmula válido pela gramática do documento 03 §6, **quando** é analisado, **então** sai a árvore com a precedência unário, `*` `/`, `+` `-`, comparação; imprimir a árvore e analisar de novo dá a mesma árvore (teste de propriedade).
9. **[M-5]** **Dado** uma soma ou um produto com vários termos (`a + b + c + …`), **quando** é analisado, **então** vira **um nó n-ário** (não uma árvore inclinada): 300 termos somados têm profundidade 1. Existe **uma só** definição de profundidade, usada pelo analisador, pelo limite e pela serialização em JSON (que nunca passa do limite de profundidade do `System.Text.Json`).
10. **Dado** um número com vírgula ou com ponto decimal (`0,65` e `0.65`), **quando** é analisado, **então** os dois dão o mesmo `decimal`; separador de milhar, notação científica e sufixos são erro de sintaxe com a posição. **[M-5]** `1,0` e `1,00` são o mesmo número para a impressão e para o hash (número normalizado, sem zeros à direita).
11. **Dado** um texto com erro, **quando** é analisado, **então** o resultado é um erro com código, mensagem em português e a posição (início e fim no texto), nunca uma exceção não tratada (teste de propriedade com texto aleatório: o analisador sempre devolve árvore ou erro, dentro do tempo).
12. **Dado** nome de função em minúsculas, nome de valor em maiúsculas, comparação encadeada (`a < b < c`) ou texto com aspas simples, **quando** é analisado, **então** é erro de sintaxe.
13. **[M-1]** **Dado** uma árvore montada em memória (é o que os geradores da CFG-01c fazem), **quando** é impressa, **então** o texto sai sempre em forma canônica: texto entre aspas duplas, número em formato invariável, e a impressão **recusa** texto, opção ou código de item que contenha aspas, quebra de linha ou caractere de controle (erro `invalid_text`). Não existe API do motor que monte fórmula concatenando texto.

### Linguagem: checagem estática
14. **Dado** uma definição, **quando** é conferida, **então** cada um dos nove casos do documento 03 §7 é apontado com a regra (qual cálculo, linha ou verificação) e a posição: sintaxe; nome, tabela, coluna ou função inexistente; aridade ou tipo incompatível; ciclo entre cálculos (com o caminho do ciclo na mensagem); `BUSCAR` com chaves erradas ou `BUSCAR_FAIXA` em tabela que não é de faixa; `ITEM` inexistente; tipo do resultado diferente do esperado no lugar de uso; divisão por literal zero; limite ultrapassado (um teste por caso). A conferência devolve a **lista** de erros; quem decide gravar "Com erro" ou recusar é a aplicação (CFG-02a).
15. **Dado** uma definição sem erro, **quando** é conferida, **então** sai a ordem de cálculo (ordenação topológica) e, para cada fórmula, o tipo do resultado (número, texto, lógico ou item) e a lista dos nomes que ela usa (base dos chips "usa:" da CFG-02a).
16. **Dado** `ITEM("código")`, **quando** a definição é conferida, **então** o motor pergunta a existência por uma porta (`IItemLookup`, implementada na `Application` sobre o `Inventory.Contracts`) e resolve o id; item inativo é aviso, não erro.
17. **[M-3]** **Dado** duas regras de material com o **mesmo item fixo** e perda % diferente, **quando** a definição é conferida para liberação, **então** é erro (`scrap_mismatch`), com as duas regras apontadas.

### Linguagem: cálculo
18. **Dado** os operadores e cada função da lista fechada (03 §5), **quando** calculados, **então** dão o resultado da tabela de exemplos da suíte, com aritmética `decimal` (um teste por função: `SE`, `E`, `OU`, `NAO`, `ARREDONDAR`, `ARREDONDAR_PARA_CIMA`, `ARREDONDAR_PARA_BAIXO`, `MINIMO`, `MAXIMO`, `ABS`, `INFORMADO`, `PADRAO`, `BUSCAR`, `BUSCAR_FAIXA`, `ITEM`, `CONSULTAR`).
19. **Dado** arredondamento, **quando** o valor está no meio (`0,5`, `2,5`, `-0,5`), **então** `ARREDONDAR` vai para longe do zero, `ARREDONDAR_PARA_CIMA` sempre para longe do zero e `ARREDONDAR_PARA_BAIXO` sempre para perto, inclusive com negativos.
20. **[M-2] Normalização numérica da versão 1.** **Dado** o valor que entra em `ARREDONDAR_PARA_CIMA`, em `ARREDONDAR_PARA_BAIXO` ou em qualquer comparação, **quando** calculado, **então** ele é antes arredondado a **12 casas** (meio para longe do zero). **Dado** uma divisão que "deveria" ser exata (`55 / 5`, `(50 * 1,1) / 5`, `1 / 3 * 3`), **então** o teto não sobe um inteiro e a comparação `= 1` é verdadeira (testes de borda dedicados). Essa regra é parte da semântica congelada da versão 1.
21. **Dado** comparação de texto, **quando** os textos diferem só em maiúsculas, **então** são iguais; diferença de acento é diferença.
22. **Dado** `BUSCAR` sem linha correspondente ou `BUSCAR_FAIXA` com valor acima do último "até", **quando** calculado, **então** o resultado é o estado **Consultar**, com o nome da tabela e as chaves; **dado** a célula vazia, **então** é **A definir**, com tabela, linha e coluna; **dado** constante técnica sem valor, **então** é **A definir** com a chave dela.
23. **Dado** um estado especial como operando de conta, comparação ou condição de `SE`, **quando** calculado, **então** o resultado é o mesmo estado (o primeiro encontrado, na ordem de avaliação); só `PADRAO` e `INFORMADO` tratam pergunta não informada sem propagar.
24. **Dado** divisão por zero ou estouro do `decimal`, **quando** calculado, **então** o cálculo falha naquele ponto com erro de cálculo (código, mensagem e posição) e os que dependem dele ficam com o mesmo erro; os demais continuam.
25. **Dado** as entradas de um cálculo, **quando** há chave que não é pergunta da definição, valor de tipo errado, fora de mínimo e máximo ou opção inexistente, **então** o motor recusa antes de calcular, com a lista de erros por chave.
26. **Dado** regras de material, **quando** calculadas, **então** valem as regras do 03 §8.3: condição falsa tira a linha; quantidade zero ou negativa tira a linha, com o motivo na explicação; quantidade arredondada a 4 casas (meio para longe do zero); perda % fora de 0 a 100 é erro de cálculo.
27. **[M-3] Soma de regras do mesmo item.** **Dado** duas ou mais regras que resultam no mesmo item, **quando** calculadas, **então** cada quantidade é convertida para a **unidade de estoque** do item (por uma porta `IUnitConverter`, implementada na `Application` sobre o `Inventory.Contracts`) e somada numa linha só, com a lista das regras de origem (`rule_ids`) e as explicações de cada uma. **Dado** perda % diferente entre elas e o item vindo de fórmula (não detectável na conferência), **então** a linha vira **pendência** (`scrap_mismatch`), sem escolher uma das perdas. Sem conversão cadastrada entre as unidades: pendência (`unit_conversion_missing`).
28. **Dado** as mesmas entradas e a mesma definição, **quando** calculado duas vezes (inclusive com cultura do sistema diferente), **então** o resultado e o `result_hash` são idênticos; o hash usa números normalizados.
29. **Dado** um cálculo, **quando** termina, **então** cada cálculo, cada linha e cada verificação traz a **explicação**: a fórmula, os nomes usados com o valor de cada um e, em busca, a tabela e a linha escolhida. A explicação nunca tem custo (o motor não conhece custo). Quem pode **ler** a explicação é decisão da aplicação (S-1, nas CFG-02b e CFG-03a); o motor a devolve em estrutura separada do resultado, para ser omitida inteira.
30. **Dado** o motor, **quando** calcula, **então** o resultado leva `engine_version = 1`, constante do motor. A semântica da versão 1 (funções, arredondamento, normalização de 12 casas, soma por item, propagação de estados) está descrita num teste-contrato (`EngineV1SemanticsTests`) que só muda junto com a subida da versão.

### Limites e segurança
31. **[Segurança]** **Dado** cada limite do documento 03 §9, **quando** é ultrapassado, **então** a definição é recusada na conferência (tamanho, profundidade, nós, quantidades de perguntas, constantes, cálculos, regras, verificações, tabelas, colunas e linhas) ou o cálculo é abortado com erro `calculation_limit_exceeded`, sem derrubar o processo (um teste por limite).
32. **[M-6] Custo da busca.** **Dado** `BUSCAR` ou `BUSCAR_FAIXA` numa tabela de 2.000 linhas, **quando** calculado sem índice, **então** cobra um passo por linha lida; **dado** o índice da tabela montado uma vez para a definição (dicionário pela chave composta; busca binária na faixa), **então** cobra custo fixo. Um cálculo completo nunca passa de 200.000 passos (teste: cadeia de buscas no limite aborta com `calculation_limit_exceeded`).
33. **[M-6] Prazo cooperativo.** **Dado** um `CancellationToken` recebido da aplicação, **quando** o interpretador avança, **então** confere o token a cada N passos e aborta com `calculation_limit_exceeded` se ele foi cancelado. O domínio **não lê relógio**: o teto de tempo (500 ms por cálculo) é um `CancellationTokenSource` com prazo criado na `Application` (teste: token já cancelado aborta no primeiro ponto de conferência; token com prazo curto aborta um cálculo artificialmente longo).
34. **[M-6] Concorrência.** **Dado** o serviço de cálculo da `Application` (`ConfiguratorCalculationGate`), **quando** chegam cálculos simultâneos, **então** valem dois semáforos: por tenant (padrão 2) e global do processo (padrão 8), configuráveis; quem não entra em 1 s recebe 429 `calculation_busy` com `Retry-After`. Esta história entrega o componente e o teste dele; as rotas que o usam chegam nas CFG-02b e CFG-03a, com as políticas de limite de taxa por usuário.
35. **[Segurança]** **Dado** entradas montadas para esgotar recurso (10.000 parênteses aninhados, texto de 1 MB, soma de 100.000 termos, cadeia de `BUSCAR` no limite de passos, tabelas no limite), **quando** analisadas ou calculadas, **então** o motor responde com erro em tempo limitado e sem estouro de pilha (a análise é limitada pela profundidade e pelo número de nós antes de recursar ou alocar).
36. **[M-8]** **Dado** o projeto `Configurator.Domain`, **quando** o teste de arquitetura **novo** (`ConfiguratorDomainForbiddenApiTests`, no padrão de `CompositionRules`) roda, **então** falha se houver uso de `System.Reflection.Emit`, `System.Linq.Expressions` com `Compile`, `Microsoft.CodeAnalysis`, `Activator`, `Type.GetType`, `DateTime.Now`/`UtcNow`, `Stopwatch`, `Random`, `Environment`, `File`, `HttpClient`, `Regex` sem tempo limite ou `DbContext`.
37. **[Segurança]** **Dado** um texto de fórmula com nome de tipo .NET, chamada de método (`a.ToString()`), indexador, atribuição ou ponto e vírgula fora de argumento, **quando** analisado, **então** é erro de sintaxe: a gramática não tem como expressar acesso a membro.
38. **[Segurança]** **Dado** o tokenizador, **quando** recebe texto adversarial (longas sequências de dígitos, de vírgulas, de aspas abertas), **então** o tempo é linear no tamanho: o tokenizador é escrito à mão, caractere a caractere, sem expressão regular com retrocesso.

## Regras de negócio e técnicas
- O motor é código próprio, sem pacote novo. Analisador descendente recursivo com contador de profundidade e de nós; interpretador que percorre a árvore com contador de passos e conferência do `CancellationToken`.
- **A árvore não é guardada no banco** (revisão A-1). O texto é a única forma persistida da fórmula; a árvore é derivada ao carregar a definição. O motor oferece uma estrutura "definição compilada" (árvores, ordem de cálculo, índices das tabelas) pensada para cache em memória por `definition_hash`; o cache em si é da CFG-01b.
- Semântica da versão 1 congelada (CA 30). Qualquer mudança de resultado para as mesmas entradas sobe `engine_version`.
- Mensagens de erro em português, com código estável em inglês (`formula_syntax`, `unknown_name`, `type_mismatch`, `cycle`, `lookup_keys`, `unknown_item`, `result_type`, `division_by_zero`, `limit_exceeded`, `calculation_limit_exceeded`, `invalid_input`, `invalid_text`, `scrap_mismatch`, `unit_conversion_missing`, `calculation_busy`).
- Os limites são constantes do motor. Os tipos de regra pronta e os geradores são da CFG-01c e não mudam o interpretador.
- Nenhum nome, item ou valor de cliente no código, no seed ou nos testes. Os exemplos da suíte usam um produto fictício ("Portão sob medida": largura, altura, tipo de abertura, motor pela faixa de peso, trilho por comprimento).
- **Sem teste de paridade com planilha de cliente** na suíte do produto (revisão §10): a paridade com o piloto é a conferência do gabarito na implantação (CFG-E1).

## O que muda
- `ModuleCatalog`: módulo `configurator` e a ação `configure`. `BusinessProfileCatalog` e `plan_modules`: nada (o módulo fica fora, com teste).
- Solução: cinco projetos novos em `src/Modules/Configurator/`, registrados no `Host` (sem endpoint ainda) e nas três listas dos testes de arquitetura.
- Teste de arquitetura novo: varredura de APIs proibidas no `Configurator.Domain`.
- Sem migration, sem tabela, sem tela, sem ajuda nova, sem rota, sem entrada de menu.
- Seed patch do Proprietário para tenant que receber a exceção manual.

## Telas e estados
Nenhuma. O módulo fica oculto em todo tenant até a exceção manual, e a entrada de menu e as rotas chegam na CFG-01b.

## Plano de testes
- **Unidade (`Configurator.Domain`):** análise (gramática, precedência, nós n-ários, números normalizados, erros com posição), impressão canônica e recusa de texto inválido, checagem estática (os nove casos e a perda divergente), cálculo (cada operador e função, arredondamento, normalização de 12 casas nas bordas, texto, estados especiais e propagação, erros de cálculo, regras de material, soma por item com conversão de unidade), explicação separável, determinismo e hash, cada limite, custo da busca com e sem índice, prazo por token.
- **Propriedade** (gerador próprio com semente fixa, sem pacote novo): texto aleatório no analisador; imprimir e analisar de novo; árvore aleatória dentro dos limites sempre termina.
- **Segurança:** entradas de esgotamento (CA 35), tokenizador linear (CA 38) e a varredura de APIs proibidas (CA 36).
- **Unidade (`Application`):** semáforos por tenant e global (CA 34).
- **Integração (Testcontainers):** seed do módulo, perfis e planos sem o módulo, tenant sem perfil, retrato de `/me/permissions` do perfil `factory`, seed patch com a exceção manual.
- **Arquitetura:** as três listas e a varredura nova.
- Sem teste de acesso por endpoint (não há endpoint) e sem E2E.

## Fora do escopo
- Geradores das regras prontas e `GET /configurator/rule-kinds` (CFG-01c).
- Cadastro do configurador, definição em jsonb, cache da revisão liberada, tabelas e telas (CFG-01b); cálculos, regras de material e verificações na tela (CFG-02a); Simular e cenários (CFG-02b); importar, exportar e o exemplo embarcado (CFG-02e).
- Promover cenário a caso de teste, trava na liberação e o job por tenant do `engine_version` (CFG-02c, Entrega 2); editor avançado da fórmula livre (CFG-02d, Entrega 2).
- Regras prontas para roteiro (CFG-06, Entrega 2).

## Pontos em aberto
- **Padrões dos semáforos** (2 por tenant, 8 no processo) e o ponto de conferência do token (a cada 256 passos): premissas, a calibrar no teste de carga da CFG-E1.
- **Conversão de unidade na soma por item:** premissa de que o `Inventory.Contracts` já expõe a conversão por item usada pela BOM (`IUnitConversion`); se o contrato não servir fora da Engenharia, a história acrescenta o método de leitura, sem tabela nova.
- D-07 (ação `configure`): premissa adotada, sim.
- *Fechado na revisão:* margem e perda sempre em % (03 §0 alinhado); entrada de menu não é exigida por teste, fica na CFG-01b; "item fixo" não conta como tipo de regra pronta (CFG-01c).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§4.1, §7, §9.1), do documento da linguagem, do modelo de dados e da ADR 0059. Aguarda a revisão independente de segurança, UX e arquitetura. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): história dividida, com os geradores das regras prontas indo para a CFG-01c (E-9); tamanho passa de M para G. Entram: impressão canônica a partir da árvore e recusa de aspas e controle (M-1); normalização de 12 casas antes de teto, piso e comparação, com a semântica da versão 1 congelada (M-2); soma de regras do mesmo item na unidade de estoque e perda divergente como erro ou pendência (M-3); nós n-ários, uma definição de profundidade e número normalizado no hash (M-5); custo da busca em passos, prazo cooperativo por `CancellationToken`, semáforos por tenant e global, teto de 500 ms (M-6); varredura de APIs proibidas como teste de arquitetura novo (M-8); as três listas dos testes de arquitetura e a dependência de mão única (A-12); teste de que o módulo não entra em plano nem em perfil (S-10). A árvore deixa de ser persistida (A-1). Vocabulário de tela da revisão §4 ("constante técnica", "memorial de cálculo"). Ponto do menu fechado. Sem teste de paridade com planilha de cliente (revisão §10). | Claude |
| 02/12/2026 | 0.3 | Concluída. Módulo `configurator` (`ManualOnly`: fora de perfis e de `plan_modules`, nunca gravado como liberado), cinco projetos, motor em `Configurator.Domain.Engine`, `ConfiguratorCalculationGate` e portas sobre o Inventário. **Decisões:** (1) "não é gravado em `tenant_modules`" foi lido como "nunca habilitado": `ApplyPlan` ainda cria a linha com `enabled=false`, como faz com qualquer módulo fora do plano; só a exceção manual liga. (2) Soma de 300 termos tem 301 nós (os termos mais o nó da soma) e passa do limite de 300; os testes usam 299 termos. (3) Número impresso e `Value.Describe` usam ponto decimal e, no resultado, a normalização de 12 casas; o literal de fórmula preserva as casas digitadas. (4) `casas` de `ARREDONDAR*` exige literal inteiro de 0 a 6. (5) Comparação só entre número e número ou texto e texto (`=` e `<>` para texto); lógico não se compara. (6) `E` e `OU` avaliam todos os argumentos (estado especial do segundo contamina); `SE` avalia só o ramo escolhido. (7) Pergunta opcional sem resposta é "A definir" com `IsUnanswered`; só `PADRAO` e `INFORMADO` a tratam sem propagar. (8) Limite de argumentos de função (8) é conferido na checagem estática, não no analisador. (9) Número com mais de 29 dígitos não cabe no `decimal` e é recusado com `limit_exceeded`. (10) `NodeEquality` é limitada (1.200 nós) e devolve falso acima disso. (11) `PlanEligible` também alimenta o backfill histórico de `plan_modules`. (12) A conferência recusa definição com nulo onde precisa de texto ou lista (`invalid_definition`), em vez de lançar. Sem rota nesta história: OpenAPI, ajuda e front não mudam. Backlog não marcado. | Claude |
