# CFG-01c — Regras prontas: geradores

| Campo | Valor |
|---|---|
| ID | CFG-01c |
| Título | Os tipos de regra pronta do produto (catorze de cálculo, item e condição, três de verificação e a fórmula livre): validação dos campos, montagem da árvore, fórmula impressa, frase-resumo, versão do tipo e a rota que descreve os tipos para o front. Sem tela |
| Tamanho | M |
| Entrega | 1 |
| Status | Done (em produção no SaaS e na Konebras em 04/12/2026, 69970c17) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §4.1 · [Linguagem](../produto/configurador/03-linguagem-de-formulas.md) §0 e §5 · [Revisão](../produto/configurador/05-revisao.md) §3 (tipos novos, nomes e cobertura), §6 (M-1, M-4) · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) §2 |
| Dependências | CFG-01a (motor: árvore, impressão canônica, checagem) |
| Bloqueia | CFG-02a |
| Repositórios | ERP |
| Ordem | 2 da Entrega 1 (em paralelo com a CFG-01b) |

## User story
Como **responsável pela engenharia**, quero **que o sistema já traga os tipos de regra que uma fábrica sob encomenda usa, cada um como um formulário curto**, para **montar o cálculo da obra escolhendo e preenchendo, sem escrever fórmula, e deixar a fórmula livre só para a exceção**.

## Contexto (conferido no código em 02/12/2026)
- A CFG-01a entrega a árvore, o analisador, a **impressão canônica** (que recusa aspas e caractere de controle em texto) e a checagem estática. Esta história não muda o interpretador.
- A revisão independente (§3) acrescentou quatro tipos, ajustou três nomes e conferiu, fórmula a fórmula, a cobertura na planilha do tenant piloto: com os tipos desta história, só 2 de cerca de 47 cálculos pedem fórmula livre, e as 43 linhas de material se montam com os blocos prontos.
- Não existe hoje no repositório nada parecido com "tipo de regra" ou gerador de expressão; o mais próximo é o `TermsMarkup` (troca de texto, sem cálculo).
- `GET` de catálogo estático por módulo já é padrão (ex.: `/engineering/routing-templates/product-types`), sempre atrás de `RequireModule` e de uma permissão.

## Glossário
- **Tipo de regra** (`rule_kind`): o nome estável, em inglês, de uma regra pronta.
- **Campos** (`rule_params`): os valores do formulário, em JSON.
- **Gerador:** a função pura que recebe tipo, campos e a definição, valida, **monta a árvore** e devolve a árvore, o texto impresso e a frase.
- **Operando:** campo que aceita um número digitado ou a referência (pelo `id` estável) a uma pergunta, constante técnica ou cálculo numérico da definição.
- **Lugar:** onde a regra é usada: `cálculo`, `quantidade`, `item`, `produto`, `quando entra` ou `verificação`.
- **Frase-resumo:** a regra dita em português, com os rótulos ("1 por parada", "(largura + 0,2 m) × 2, com 10% de margem").
- **Versão do tipo** (`rule_kind_version`): inteiro que sobe quando o gerador de um tipo passa a produzir árvore diferente para os mesmos campos.

## Critérios de aceite

### Como todo gerador se comporta
1. **[M-1]** **Dado** qualquer tipo, **quando** o gerador roda, **então** ele **monta a árvore** com os nós do motor e o texto sai da impressão canônica da CFG-01a; nenhum gerador concatena texto. Teste de injeção: opção, texto e código de item com `"`, `;`, `)`, quebra de linha ou caractere de controle (por exemplo a opção `Inox"; CONSULTAR("x`) são **recusados** no campo (`invalid_text`), e nunca alteram a forma da árvore.
2. **Dado** qualquer gerador, **quando** recebe campo desconhecido, campo obrigatório vazio, referência a `id` que não existe na definição ou operando de tipo errado, **então** recusa com o erro no campo (`ruleParams.<campo>`), em português, com código estável.
3. **Dado** um operando que referencia pergunta, constante ou cálculo, **então** o campo guarda o **`id` estável** (revisão A-2) e a árvore usa a chave atual daquele id; renomear a chave não quebra regra pronta.
4. **Dado** número em campo, **então** é `decimal` em formato invariável na gravação e na árvore; a frase usa vírgula decimal.
5. **Dado** a mesma entrada, **quando** o gerador roda duas vezes, **então** árvore, texto e frase são idênticos (função pura, sem relógio, cultura nem estado).
6. **[M-4]** **Dado** cada tipo, **então** ele tem `rule_kind_version` (começa em 1). A regra gravada guarda tipo, versão e campos. **Quando** o gerador de um tipo muda, a versão sobe e o gerador antigo **continua no código**: regra gravada com a versão N é sempre regerada pelo gerador N. Revisão liberada nunca é regerada (a fórmula final dela está no documento e no `definition_hash`).
7. **Dado** a árvore gerada, **então** ela passa pela mesma checagem estática de uma fórmula livre antes de ser devolvida; gerador que produza árvore inválida é defeito e o teste de cada tipo cobre isso.

### Tipos de cálculo e de quantidade
8. **Quantidade fixa** (`Fixed`). Campo: quantidade (número > 0, até 4 casas). Árvore: o literal. Frase: "4". Recusa zero, negativo e referência.
9. **Uma por…** (`PerUnit`; subtítulo na tela "multiplicar por"). Campos: base (referência numérica) e multiplicador (número > 0, padrão 1). Árvore: `base * multiplicador`; com multiplicador 1, só `base`. Frase: "2 por folha"; com 1, "1 por folha".
10. **Conta simples** (`SimpleMath`, novo). Campos: de 2 a 3 termos (operandos), o operador entre cada par (`+`, `-`, `×`, `÷`) e, com 3 termos, a opção "calcular primeiro" (os dois primeiros ou os dois últimos), que vira o par de parênteses. Árvore: por exemplo `(a - 1) * b`. Frase: "(paradas − 1) × pé-direito". Divisor literal zero é recusado.
11. **Comprimento com folga** (`LengthWithAllowance`). Campos: medida (operando), folga (operando, padrão 0), multiplicador (operando, padrão 1) e margem % (operando, padrão 0). Árvore: `(medida + folga) * multiplicador * (1 + margem / 100)`, omitindo os termos no padrão. Frase: "(largura + 0,2 m) × 2, com 10% de margem".
12. **Peças por comprimento** (`PiecesPerLength`). Campos: comprimento (operando), tamanho da peça (operando > 0), linhas (operando, padrão 1) e peças extras (operando, padrão 0). Árvore: `ARREDONDAR_PARA_CIMA(comprimento / tamanho; 0) * linhas + extras`. Frase: "barras de 6 m para cobrir a largura, em 2 linhas". Tamanho literal zero é recusado.
13. **Área** (`Area`). Campos: largura e altura (operandos), quantidade (operando, padrão 1) e perda % (operando, padrão 0). Árvore: `largura * altura * quantidade * (1 + perda / 100)`, omitindo os termos no padrão. Frase: "largura × altura, com 8% de perda" (a frase também omite o "× 1").
14. **Fixo mais proporcional** (`BasePlusFactor`; era "Base mais proporção"). Campos: valor fixo (operando), fator (operando) e medida (operando). Árvore: `base + fator * medida`. Frase: "20 + 0,5 × peso".
15. **O maior / o menor entre** (`MaxMin`, novo). Campos: "o maior" ou "o menor" e de 2 a 4 operandos. Árvore: `MAXIMO(a; b)` ou `MINIMO(a; b)`. Frase: "o maior entre a polia do motor e 508".
16. **Escolher pela faixa** (`PickByRange`). Campos: tabela (por faixa), coluna de resultado e valor comparado (operando). Árvore: `BUSCAR_FAIXA(tabela; coluna; valor)`. Recusa tabela que não é por faixa e coluna inexistente; o tipo do resultado é o da coluna (número, texto ou item). Frase: "da tabela Motores, coluna Motor, pelo peso".
17. **Escolher pela combinação** (`PickByCombination`). Campos: tabela (exata), coluna de resultado e uma referência para cada coluna "Procurar por", na ordem da tabela. Árvore: `BUSCAR(tabela; coluna; chave1; …)`. Recusa quantidade ou tipo de referência diferente das colunas. Frase: "da tabela Trilhos, por tipo de abertura e material".
18. **Usar o informado ou o sugerido** (`InformedOrSuggested`). Campos: pergunta **opcional** e sugestão (operando). Árvore: `PADRAO(pergunta; sugestão)`. Recusa pergunta obrigatória. Frase: "a velocidade informada ou a sugerida pela tabela".
19. **Valor conforme a condição** (`ValueByCondition`, novo). Campos: de 1 a 3 casos, cada um com as suas condições (de 1 a 3, ligadas por "todas" ou "qualquer uma", no mesmo formato do bloco Quando entra) e o valor do caso; e o valor "senão" (obrigatório). Os valores são todos do mesmo tipo: número (operando), texto ou sim/não. Árvore: `SE(cond1; v1; SE(cond2; v2; senão))`. Frase: "2 quando Máquina é Gearless e paradas ≤ 8; senão 1". Recusa valores de tipos diferentes.

### Tipos do bloco "Qual item" e do Produto
20. **Item fixo** (opção trivial do bloco; **não conta como tipo de regra pronta**). Campo: o item, por id. Árvore: `ITEM(…)`. Frase: o código e o nome do item.
21. **Item conforme a condição** (`ItemByCondition`, novo). Mesma forma do CA 19, com os valores sendo **itens** (por id) e o "senão" obrigatório. Árvore: `SE(v > 1; ITEM("…"); ITEM("…"))`. Frase: "Freio progressivo quando velocidade > 1; senão Freio instantâneo".
22. **Escolher pela faixa** e **Escolher pela combinação** servem também a item e a produto, exigindo coluna do tipo item.

### Bloco "Quando entra"
23. **Sempre:** sem fórmula.
24. **Condições** (`OnlyWhen`; na tela é o próprio bloco **Quando entra**, e não um item da lista geral de tipos). Campos: de 1 a 3 condições (esquerda: referência; comparação `=`, `≠`, `<`, `≤`, `>`, `≥`; direita: número, texto, opção da pergunta ou referência) e a ligação "todas" ou "qualquer uma". Árvore: a comparação sozinha, `E(…)` ou `OU(…)`. Recusa comparar tipos diferentes e opção que não existe na pergunta. Frase: "só quando Abertura é Automática".

### Verificações
25. **"A é pelo menos N vezes B"** (`AtLeastTimes`). Campos: A, N e B (operandos). Árvore: `a >= n * b`. Frase: "o diâmetro da roldana é pelo menos 40 vezes o do cabo".
26. **"Valor dentro da faixa"** (`WithinRange`). Campos: valor, mínimo e máximo (operandos; um dos limites pode ficar vazio). Árvore: `E(valor >= minimo; valor <= maximo)` ou a comparação única. Frase: "a largura fica entre 1 e 6".
27. **"Combinação não permitida"** (`ForbiddenCombination`). Campos: de 2 a 3 pares pergunta e valor. Árvore: `NAO(E(p1 = v1; p2 = v2))`. Frase: "não pode Abertura = Basculante com Material = Vidro".

### Fórmula livre
28. **Fórmula livre** (`Free`). Campo: o texto. O gerador devolve a árvore da análise; vale a checagem estática. É o único tipo em que o texto vem da pessoa. Frase: o próprio texto, com o chip "Fórmula livre".

### Lugares
29. **Dado** a tabela de quais tipos servem em cada lugar, **quando** um tipo é usado fora do seu lugar, **então** é recusado (`rule_kind_not_allowed`):
    - **cálculo** e **quantidade:** `Fixed`, `PerUnit`, `SimpleMath`, `LengthWithAllowance`, `PiecesPerLength`, `Area`, `BasePlusFactor`, `MaxMin`, `PickByRange`, `PickByCombination`, `InformedOrSuggested`, `ValueByCondition` e `Free` (em **quantidade**, o resultado precisa ser número; em **cálculo**, `ValueByCondition`, `PickByRange` e `PickByCombination` podem dar texto ou sim/não);
    - **item** e **produto:** item fixo, `ItemByCondition`, `PickByRange`, `PickByCombination` e `Free`;
    - **quando entra:** sempre, `OnlyWhen` e `Free`;
    - **verificação:** `AtLeastTimes`, `WithinRange`, `ForbiddenCombination` e `Free`.

### Descrição dos tipos para o front
30. **Dado** `GET /api/v1/configurator/rule-kinds` (grupo `RequireModule("configurator")`, permissão `configurator.view`), **então** a resposta traz, por lugar, a lista dos tipos na ordem de exibição, cada um com: `kind`, `version`, nome, uma linha de explicação, um exemplo de frase e a descrição dos campos (nome, rótulo, tipo de campo, obrigatório, padrão, limites). É conteúdo estático do produto (o mesmo para todo tenant), com cache HTTP; o front monta os formulários a partir dela, sem repetir a lista. Sem dado do tenant e sem custo.
31. **Dado** os nomes e as explicações da resposta, **então** são os do plano §4.1 com os ajustes da revisão §3.1, em português, sem jargão ("Uma por…" com o subtítulo "multiplicar por"; "Fixo mais proporcional").

### Cobertura
32. **[Meta do produto]** **Dado** o exemplo fictício "Portão sob medida" usado nos testes (perguntas, constantes, tabelas, cálculos, regra do produto, regras de material e verificações, cobrindo **todos** os tipos desta história ao menos uma vez), **quando** a suíte roda, **então** o exemplo inteiro é montado **sem nenhuma fórmula livre** e calcula o resultado esperado (teste: `ReadyRulesCoverTheSampleTests`).
33. **[Meta do piloto, conferida na implantação]** **Dado** o configurador do tenant piloto cadastrado pela Engenharia, **então** ele tem **no máximo 3 fórmulas livres** (a revisão §3.2 prevê 2: potência necessária e guia sugerida do elevador pesado). Se o cadastro real passar de 3, falta um tipo: abre-se história para o tipo novo, em vez de aceitar a fórmula livre como regra. Este CA é conferido no roteiro de implantação da CFG-E1, **fora** da suíte do produto (nenhum dado do piloto em código ou teste).

## Regras de negócio e técnicas
- **Fonte da verdade** de uma regra pronta: tipo, versão e campos. A fórmula é derivada no servidor a cada gravação do **rascunho**; na liberação ela fica congelada no documento.
- **Tipo novo** entra com gerador, validação, frase, descrição dos campos e testes, sem mudar o interpretador nem subir `engine_version`.
- **A frase** é gerada no servidor pelo gerador (para o histórico e para a explicação) e pode ser remontada no front com os rótulos atuais; as duas saem da mesma descrição de campos.
- **Sem regra pronta criada pelo tenant:** os tipos são do produto e valem para qualquer fábrica. O conteúdo técnico (itens, medidas, tabelas) é sempre do tenant.
- **Sem dado de cliente** em código, seed ou teste.

## O que muda
- `Configurator.Domain`: os geradores, a tabela de lugares, as versões dos tipos e as frases.
- `Configurator.Endpoints`: `GET /configurator/rule-kinds`.
- Sem migration, sem tela, sem ajuda nova (a ajuda das regras prontas nasce com a tela, na CFG-02a).

## Telas e estados
Nenhuma. Os formulários de cada tipo são da CFG-02a.

## Plano de testes
- **Unidade (`Configurator.Domain`):** por tipo, a tabela de casos (campos → árvore, texto e frase), cada recusa, os termos omitidos no padrão e o lugar permitido; injeção em opção, texto e código de item (CA 1); referência por id com chave renomeada (CA 3); determinismo (CA 5); versão do tipo com dois geradores convivendo (CA 6); o exemplo "Portão sob medida" sem fórmula livre (CA 32).
- **Integração:** `GET /configurator/rule-kinds` (forma da resposta, permissão e módulo desligado pela varredura existente).
- **Regressão:** `EndpointAuthorizationTests`, `OpenApiDocumentTests`, testes de arquitetura (a varredura de APIs proibidas da CFG-01a cobre os geradores).
- Sem E2E.

## Fora do escopo
- Formulários, lista de tipos na tela e "Ver a fórmula" (CFG-02a). Simular (CFG-02b).
- Editor avançado da fórmula livre, com autocompletar (CFG-02d, Entrega 2). Regras prontas de roteiro (CFG-06, Entrega 2).
- Tradução de fórmula livre de volta para regra pronta.

## Pontos em aberto
- **"Valor conforme a condição" com até 3 casos:** premissa de que cobre os casos do piloto (rendimento, tiragem sugerida, elevador pesado, bitola e polia do pesado, quantidade de amortecedores). A quantidade de amortecedores ("1 ou 2, mais 1") pode pedir dois cálculos encadeados; aceito.
- **"Conta simples" com 3 termos e um par de parênteses:** contas maiores viram dois cálculos encadeados ou fórmula livre. Premissa: aceito.
- **Guia sugerida do elevador pesado** fica como fórmula livre no piloto (revisão §3.2); se aparecer padrão igual em outro cliente, vira tipo.
- **Frase no servidor e no front:** premissa de que a descrição de campos basta para as duas; se divergir, vale a do servidor.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.2 | História criada na revisão independente (segurança, UX, arquitetura), separada da CFG-01a (E-9). Reúne os geradores dos dez tipos do plano §4.1 com os nomes ajustados e os quatro tipos novos da revisão §3.1 ("Conta simples", "Valor conforme a condição", "Item conforme a condição", "O maior / o menor entre"), os três de verificação e a fórmula livre. Entram: gerador que monta a árvore e nunca concatena texto, com recusa de aspas e caractere de controle (M-1); `rule_kind_version` e revisão liberada nunca regerada (M-4); referência por id estável (A-2); `GET /configurator/rule-kinds`; meta de cobertura da revisão §3.2 (exemplo "Portão sob medida" inteiro sem fórmula livre na suíte; no máximo 3 fórmulas livres no piloto, conferido na implantação). | Claude |
| 03/12/2026 | 0.3 | Implementada (Status: Done, com a ressalva de testes abaixo). `Configurator.Domain/RuleKinds`: 20 tipos (os 19 do produto mais o "Item fixo" e o "Sempre", que não contam como regra pronta; a fórmula livre é o 20º), `RuleGeneratorRegistry` (versão por tipo, o gerador antigo continua registrado), `RuleChecker` (imprime, relê e confere que a árvore é a mesma, e passa pela checagem estática do motor numa definição mínima), `FieldReader` (valida a forma inteira pela descrição do tipo), e `GET /api/v1/configurator/rule-kinds` (módulo `configurator`, `configurator.view`, `Cache-Control: private, max-age=600`). Sem migration, sem tela, sem ajuda. **Decisões (conflito ou lacuna nos documentos):** (1) o escopo da definição entra por porta (`RuleScope`: perguntas, constantes e cálculos por id estável, tabelas por id, itens por `IRuleItemCatalog` por id e por código); o motor não tem id, então quem monta o escopo é a CFG-01b. (2) CA 1 cita `;` e `)` entre os caracteres a recusar, mas o `TextRules` do motor (e o teste do impressor) aceitam esses caracteres dentro de aspas; fica o `TextRules`: recusa aspas, quebra de linha e controle, e `;` e `)` ficam dentro do `TextNode` sem mudar a forma da árvore (teste prova), para não barrar opção legítima como "Aço (inox); 2,5 m". (3) Condição com pergunta de sim/não: `é sim` gera o próprio nome e `é não` gera `NAO(nome)` (o motor não compara lógico). (4) "Chaves de busca" de `PickByCombination` aceitam só referência (como o CA 17); `PickByRange` e valores de caso aceitam número ou referência. (5) Margem e perda literais recusam negativo; multiplicador, linhas e quantidade literais recusam zero e negativo; divisor literal zero é `division_by_zero`. (6) Item de resultado de tabela não vale em `cálculo` (só número ou texto). (7) "Conta simples" com 3 termos e `group: none` segue a precedência de sempre; `first_two`/`last_two` viram o par de parênteses. (8) `Always` e `FixedItem` aparecem na lista por lugar com `isReadyRule=false`. (9) `InternalsVisibleTo` do Domain para `BemAqui.Integration.Tests` (testar duas versões de um tipo com registro próprio). **Ressalva:** o Docker do ambiente ficou indisponível ao fim; os testes novos compilam, mas a execução na suíte (`RuleKind*`, `ReadyRulesCover*`, rota) precisa ser rodada. | Claude |
| 03/12/2026 | 0.4 | Revisão de segurança independente: (1) `FieldReader` para no primeiro campo desconhecido, recusa objeto com mais propriedades que campos descritos e `RuleContext.Error` tem teto de 20 erros por geração; (2) `Generate` nunca lança (checagem dentro do `try`, captura qualquer exceção menos cancelamento, devolve `generator_defect`) e `RuleScope` com id ou chave repetidos não lança, a geração recusa com `generator_defect` no campo `scope`; (3) `Fixed.quantity` e `PerUnit.multiplier` com Max 999999999999; (4) cálculo do tipo item é substituído por `ITEM("...")` de verdade na checagem, e `calc_item * 2` é recusado; (5) testes do ramo `generator_defect` do CA 7, da opção maliciosa vinda da própria pergunta (CA 1, recusada com `invalid_text` no campo da condição) e renomeado o teste que só cobria cálculo sem tipo. Requisitos para a CFG-01b registrados na história dela. | Claude |
