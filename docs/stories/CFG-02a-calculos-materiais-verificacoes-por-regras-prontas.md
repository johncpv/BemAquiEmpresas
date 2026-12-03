# CFG-02a — Cálculos, regras de material e verificações por regras prontas

| Campo | Valor |
|---|---|
| ID | CFG-02a |
| Título | As abas Cálculos, Regras de material (com a regra do Produto) e Verificações do configurador, montadas por regras prontas, com a fórmula livre em campo simples, a conferência ao salvar e as exigências de conteúdo para liberar |
| Tamanho | G (em duas partes que podem andar em paralelo: Parte A, API; Parte B, telas) |
| Entrega | 1 |
| Status | Done (implementada em 03/12/2026, aguardando revisão de segurança e merge) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §4, §4.1, §4.2 e §9 · [Linguagem](../produto/configurador/03-linguagem-de-formulas.md) §0, §5, §7 e §9 · [Modelo de dados](../produto/configurador/02-modelo-de-dados.md) §2.1 · [Telas](../produto/configurador/04-telas.md) §3 · [Revisão](../produto/configurador/05-revisao.md) §3, §4, §6 (M-3, M-4) e §8 · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) |
| Dependências | CFG-01b (definição e salvar) e CFG-01c (geradores e `rule-kinds`); o motor é da CFG-01a |
| Bloqueia | CFG-02b, CFG-02e |
| Repositórios | ERP |
| Ordem | 3 da Entrega 1 |

## User story
Como **responsável pela engenharia**, quero **dizer ao sistema, escolhendo regras prontas em português claro, qual item entra, quanto e quando**, para **a lista de materiais de cada obra sair calculada sem eu escrever fórmula, e com a fórmula livre à mão só para a exceção**.

## Contexto (conferido no código em 02/12/2026)
- A CFG-01a entrega o motor e a conferência estática; a **CFG-01c** entrega os geradores de todos os tipos de regra pronta, a tabela de lugares e `GET /configurator/rule-kinds`; a CFG-01b entrega o configurador com perguntas, constantes técnicas e tabelas, a definição como documento (jsonb), os ids estáveis e o "salvar inteiro" da revisão. Esta história **não cria tabela**: cálculos, regra do produto, regras de material e verificações são partes novas do mesmo documento.
- O editor de linhas reutilizável do front é o `RowsEditor` da BOM (cartões a 400 px), usado na BOM da OS e na estrutura padrão (`pages/engineering/boms/BomEditor`, `pages/engineering/standard/`).
- A linha de BOM tem item, quantidade `numeric(18,4)`, unidade (a de estoque por padrão; outra só com conversão do item, pelo `IUnitConversion`), perda % de 0 a 100 e observação até 200 (`Engineering.Domain/Bom.cs`); a BOM tem único `(BomId, ItemId)` (`EngineeringConfigurations.cs:80-81`) e teto de 200 linhas (`BomRules.cs:35`). A regra de material segue os mesmos campos, para a CFG-04a copiar sem conversão.
- O item do Estoque tem `ItemType` `RawMaterial`, `Component`, `Finished`, `Consumable`, `Service`, `Merchandise` (`Inventory.Contracts/Items.cs`). A BOM recusa Serviço.

## Glossário
- **Cálculo:** valor intermediário usado por outras regras (área, peso). Tem rótulo, chave (em "Avançado") e id estável.
- **Regra do Produto:** a regra que diz qual item acabado o memorial resulta.
- **Regra de material:** três blocos, cada um com a sua regra pronta: **Qual item**, **Quanto** e **Quando entra**.
- **Verificação:** regra lógica que **Bloqueia** ou **Alerta**, com mensagem.
- **Frase da regra:** o resumo em português ("1 por folha · só com abertura automática").
- **Operando:** campo que aceita número digitado ou um valor do configurador escolhido numa lista (guardado pelo id estável).

## Critérios de aceite

## Parte A (API)

### Salvar e conferência
1. **Dado** o rascunho, **quando** salvo, **então** o corpo traz, no mesmo documento da CFG-01b, as partes `variables`, `productRule`, `lines` e `checks`; cada regra pronta vai como `ruleKind`, `ruleKindVersion` e `ruleParams`. O servidor chama o gerador (CFG-01c) de cada regra pronta, analisa as fórmulas livres, roda a conferência estática do motor sobre a definição inteira e grava o documento numa transação, com a **fórmula final em texto** de cada regra. A árvore não é gravada. Com erro em **campo de regra pronta**, nada é gravado (422 com `variables[i].ruleParams.<campo>`, `lines[i].quantity.ruleParams.<campo>` e assim por diante).
2. **[Segurança]** **Dado** um corpo com `formula` (ou qualquer árvore) numa **regra pronta**, **quando** salvo, **então** o servidor ignora o que veio e grava o que ele mesmo gerou (teste: enviar fórmula adulterada e conferir a gravada).
3. **Dado** uma fórmula livre com erro, ou uma regra que ficou quebrada porque outra parte mudou (pergunta excluída, tabela alterada), **quando** salvo, **então** o rascunho **é gravado** e a regra fica marcada "Com erro", com código, mensagem e posição; o roteiro de montagem conta os erros e leva a cada um. Rascunho com erro não libera.
4. **Dado** um ciclo entre cálculos, **então** o erro nomeia o caminho ("`a` usa `b`, que usa `a`") nas regras envolvidas.
5. **Dado** cada cálculo, regra e verificação nova, **então** recebe **id estável** no servidor, preservado em "Revisar" (A-2). A resposta de leitura traz, por cálculo, a lista "usa" (ids e rótulos do que ele usa) e "usado por" (quem depende dele), calculadas pelo motor.
6. **Dado** exclusão de pergunta, constante técnica, tabela, coluna ou cálculo que alguma regra usa, **quando** salvo, **então** nada é apagado em cascata: as regras que usavam ficam "Com erro" (CA 3). Excluir pelo endpoint dedicado de exclusão de cálculo sem confirmar o uso é recusado (422 `in_use`, com a lista).
7. **[M-4]** **Dado** um rascunho com regra gravada numa versão antiga do tipo, **quando** salvo, **então** ela é regerada pelo gerador **da versão gravada**; a tela pode oferecer "Atualizar para a versão nova do tipo", que é uma edição explícita. O `definition_hash` da liberação cobre a fórmula final, os campos do formulário, as tabelas e as constantes; liberada nunca é regerada.
8. **Dado** a mensagem de uma verificação com `{chave}`, **quando** salvo, **então** cada `{chave}` precisa ser pergunta, constante técnica ou cálculo do configurador (422 se não for); no cálculo, é só troca de texto pelo valor formatado, sem avaliar nada, e o texto sai escapado em tela e em PDF.

### Regra do Produto e regras de material
9. **Dado** a regra do Produto com item fixo, **quando** salvo, **então** o item precisa ser do tipo Produto acabado, ativo e do tenant (422 `productRule.ruleParams.itemId`). Por tabela, por condição ou por fórmula, o resultado precisa ser do tipo item; o tipo Produto acabado de cada item possível é conferido na liberação.
10. **Dado** o item fixo de uma regra de material, **quando** salvo, **então** vale o que vale na BOM: ativo, do tenant, não Serviço e diferente do item da regra do Produto quando ela é item fixo (422 no campo). A unidade é a de estoque do item por padrão; outra só se o item tem conversão para ela. Item por tabela, por condição ou por fórmula: a unidade é obrigatória na regra e conferida contra cada item possível na liberação.
11. **Dado** a perda % de uma regra de material, **então** é um número de 0 a 100 (4 casas) ou uma constante técnica.
12. **[M-3]** **Dado** duas regras que resultam no **mesmo item fixo**, **quando** salvo, **então** é permitido (elas somam no cálculo, na unidade de estoque) e a resposta marca "Este item aparece em N regras". **Dado** perda % **diferente** entre elas, **então** o rascunho grava com o aviso em cada uma e a **liberação recusa** (`scrap_mismatch`), com o atalho para as duas. Quando o item sai de tabela, condição ou fórmula, a divergência só aparece no cálculo, como pendência (CFG-01a, CA 27).
13. **Dado** os limites do documento 03 §9 (300 cálculos, 500 regras, 100 verificações, 1.000 caracteres, 300 nós, profundidade 32), `ruleKind` desconhecido, versão inexistente, tipo fora do lugar (CFG-01c, CA 29) ou campo desconhecido em `ruleParams`, **então** 422, sem gravar.

### Liberação (acréscimos à CFG-01b)
14. **Dado** o rascunho, **quando** libero (com `configurator.approve` e 2FA recente, como na CFG-01b), **então** além do que a CFG-01b exige: zero regra "Com erro"; existe a regra do Produto; existe ao menos uma regra de material; todo item referido (fixo, em tabela, em condição ou em `ITEM`) está ativo; todo item que a regra do Produto pode resultar é Produto acabado; toda célula de item usada em regra de material não é Serviço e aceita a unidade da regra; nenhuma divergência de perda em item fixo (CA 12). Cada falha vem na lista, com o atalho para a regra ou a célula.
15. **Dado** constante técnica vazia ("Valor não cadastrado") ou "A validar" usada em alguma regra, **então** a liberação é permitida e a confirmação avisa quantas são e onde são usadas.
16. **Dado** mais de 200 regras de material que **sempre entram** (sem condição), **então** a liberação avisa (não bloqueia): "A BOM da OS aceita até 200 linhas; este configurador pode passar disso". O aviso por obra é da validação do memorial (CFG-03a).

### Segurança e auditoria
17. **[Segurança]** **Dado** um item de outro tenant ou inexistente em item fixo ou em caso de "Item conforme a condição", **então** 422 no campo, igual ao de inexistente. Nenhuma resposta destas rotas leva custo de item.
18. **Dado** uma gravação do rascunho, **então** a auditoria é a **por resumo** da CFG-01b (A-3), com o resumo ganhando cálculos, regra do Produto, regras de material e verificações (incluídos, alterados, excluídos, com o rótulo de cada um) e os hashes anterior e novo.
19. **[Regressão]** **Dado** o módulo não liberado, **então** nada desta história aparece nem atende (coberto pela varredura; sem teste próprio).

## Parte B (telas)

### Cálculos
20. **Dado** o rascunho, **quando** clico "Novo cálculo", **então** vejo a lista das regras prontas que servem a cálculo (vinda de `rule-kinds`), cada uma com nome, uma linha de explicação e um exemplo; escolho uma e preencho o formulário curto dela. Informo ainda rótulo (até 80), unidade, casas decimais (0 a 6, opcional) e "Aparece na especificação". A chave é sugerida do rótulo e fica em "Avançado". O campo "Conferir na Qualidade" não aparece nesta entrega (E-7).
21. **Dado** um campo operando, **então** ele oferece digitar um número ou escolher, por busca, entre perguntas, constantes técnicas e cálculos numéricos do configurador, mostrando rótulo e unidade.
22. **[UX §8.1] Criar no lugar.** **Dado** um campo operando ou de referência, **quando** o valor que preciso ainda não existe, **então** a própria lista oferece "+ Criar cálculo", "+ Criar constante técnica" e "+ Criar pergunta": abre um formulário curto por cima, e ao concluir o novo valor já vem escolhido no campo, sem eu sair da regra que estava montando.
23. **Dado** um cálculo salvo, **então** a lista mostra rótulo, o nome do tipo, a **frase da regra** e os chips **"usa: percurso, folga"** (os valores de que ele depende, cada chip leva ao valor); "Ver a fórmula" mostra o texto gerado, só leitura. A visão completa de dependências (quem usa quem, em árvore) é da CFG-02d.
24. **Dado** um cálculo de regra pronta, **quando** escolho "Trocar para fórmula livre", **então** o campo de fórmula abre preenchido com o texto gerado e o cálculo passa a fórmula livre; voltar a uma regra pronta descarta o texto, com confirmação.
25. **Dado** excluir um cálculo, pergunta, constante ou tabela usados, **então** a tela avisa antes ("Usado em 3 regras", com a lista) e, confirmada a exclusão, as regras ficam "Com erro".

### Os tipos na tela
Cada tipo tem formulário próprio, montado a partir de `rule-kinds`, com validação nos campos; a fórmula é gerada no servidor (CFG-01c). Esta história **não repete** os critérios de cada gerador: confere que cada tipo tem formulário, frase e "Ver a fórmula".

26. **Dado** cada tipo de cálculo e de quantidade (Quantidade fixa; Uma por…; Conta simples; Comprimento com folga; Peças por comprimento; Área; Fixo mais proporcional; O maior / o menor entre; Escolher pela faixa; Escolher pela combinação; Usar o informado ou o sugerido; Valor conforme a condição), **então** existe o formulário com os campos e os padrões da CFG-01c, e a frase aparece enquanto preencho (teste Vitest: um caso por tipo, formulário → frase).
27. **Dado** "Conta simples", **então** o formulário é uma linha: valor, operador, valor e, opcional, mais um operador e um valor, com a escolha "calcular primeiro" quando há três. **Dado** "Valor conforme a condição" e "Item conforme a condição", **então** o formulário é "quando … então …", até 3 casos, mais o "senão" obrigatório; as condições usam o mesmo componente do bloco Quando entra.
28. **Dado** "Escolher pela faixa" e "Escolher pela combinação", **então** a lista de tabelas mostra só as do tipo certo, a de colunas só as de Valor do tipo que o lugar pede, e cada coluna "Procurar por" pede a pergunta ou o cálculo correspondente (só os do mesmo tipo).
29. **Dado** uma condição cuja esquerda é pergunta de opção, **então** a direita é a lista das opções dela.
30. **Fórmula livre (avançado).** Campo de texto de várias linhas, com a lista das funções ao lado e o link para a ajuda da linguagem; aqui as **chaves** aparecem. Ao salvar, o erro aparece abaixo do campo com a mensagem e a posição ("coluna 14: o nome `largra` não existe"). Sem autocompletar nesta entrega (CFG-02d).
31. **Dado** qualquer formulário, **quando** deixo campo obrigatório vazio, escolho valor de tipo errado ou um nome que não existe mais, **então** o erro aparece no campo, em português, e nada é gravado.

### Regras de material
32. **Dado** a aba **Regras de material**, **então** no topo fica "Produto deste configurador", com as opções do lugar: **um item fixo**, **Item conforme a condição**, **Escolher pela faixa**, **Escolher pela combinação** ou **Fórmula livre**.
33. **Dado** "Nova regra de material", **então** preencho três blocos: **Qual item** (item fixo por busca, Item conforme a condição, Escolher pela faixa, Escolher pela combinação, Fórmula livre), **Quanto** (os tipos de quantidade) e **Quando entra** ("Sempre", condições, Fórmula livre), mais grupo (até 40, com sugestão dos já usados), unidade, perda % e observação (até 200).
34. **Dado** uma regra salva, **então** a lista a mostra como frase, agrupada: "**Trilho superior** (pela tabela Trilhos) · **barras de 6 m para cobrir a largura** · **sempre**", com o chip "Fórmula livre" no bloco que for livre e o aviso "Este item aparece em N regras" quando couber.
35. **Dado** as regras, **quando** reordeno por arraste (ou por "Mover para cima" e "Mover para baixo", pelo teclado) ou mudo o grupo, **então** a ordem salva é a da tela; duplicar uma regra cria a cópia logo abaixo. Até 500 regras.

### Verificações
36. **Dado** "Nova verificação", **então** escolho **"A é pelo menos N vezes B"**, **"Valor dentro da faixa"**, **"Combinação não permitida"** ou **Fórmula livre**, a gravidade (**Bloqueia** ou **Alerta**, cada uma com ícone e rótulo próprios, não só cor) e a mensagem (até 200), com a dica de que `{nome}` troca pelo valor.

### Rascunho, roteiro e estados
37. **[UX §8.1]** **Dado** alteração não salva em qualquer aba, **então** vale o aviso da CFG-01b ao sair; **dado** o conflito de gravação, **então** o conteúdo local é mantido e a tela oferece "Ver o que mudou" (o resumo do que a outra pessoa gravou).
38. **[UX §8.2]** **Dado** o roteiro de montagem da CFG-01b, **então** o passo 3 "Regras de material" passa a mostrar a situação real ("Produto definido · 18 regras · 2 com erro · 1 verificação") e leva a cada erro; a ordem sugerida dentro do passo é Produto → regras de material → cálculos que faltarem (criados no lugar) → verificações.
39. **Dado** cada aba, **então** tem vazio com a ação para começar ("Nenhuma regra de material. Comece pelo Produto deste configurador."), carregando e erro. Abaixo de tablet, o editor é só leitura (CFG-01b, CA 41): as regras aparecem como cartões com a frase.
40. **Dado** as abas novas, **então** `Ajuda/configurador-modelo.md` ganha as abas calculos, regras-de-material e verificacoes, e nascem `Ajuda/configurador-regras-prontas.md` (cada tipo com exemplo) e `Ajuda/configurador-formula-livre.md` (as funções e os estados "Fora das regras" e "Valor não cadastrado"), no mesmo commit; `<Dica>` em "regra pronta", "cálculo", "quando entra", "verificação", "bloqueia e alerta" e "fórmula livre".
41. **Dado** o fim de cada cadastro, **então** o próximo passo é oferecido: depois do Produto, "Adicionar a primeira regra de material"; com regras e sem verificação, "Adicionar uma verificação"; sem erro, "Simular" (CFG-02b) e "Liberar revisão".

## Regras de negócio e técnicas
- **Fonte da verdade:** em regra pronta, tipo, versão e campos; em fórmula livre, o texto. A fórmula final de cada regra fica no documento; a árvore é sempre derivada no servidor e nunca gravada.
- **A frase da regra** vem do gerador (CFG-01c) e é remontada no front com os rótulos atuais, não as chaves.
- **Referência por id:** regra pronta aponta para perguntas, constantes e cálculos pelo id estável; renomear a chave (permitido só no rascunho da revisão 0, CFG-01b CA 16) não quebra regra pronta e marca "Com erro" as fórmulas livres que usavam a chave antiga, sem reescrever texto digitado pela pessoa.
- **Vocabulário de tela** (revisão §4): aba "Regras de material" (não "Lista de materiais"), "Constante técnica", "Casas decimais", "Procurar por"; para o engenheiro, "Fora das regras" e "Valor não cadastrado". Nomes de código em inglês não mudam.
- **Perda %** segue a BOM: 0 a 100, 4 casas.
- **Sem dado de cliente:** testes e exemplos da ajuda com o produto fictício "Portão sob medida".

## O que muda
- **Sem migration.** O documento da revisão (`definition`, `schema_version = 1`) ganha as partes `variables`, `productRule`, `lines` e `checks` (A-1).
- **Endpoints:** o salvar e o ler da revisão passam a tratar as quatro partes; a leitura devolve "usa" e "usado por"; a liberação ganha as exigências do CA 14.
- **Front:** abas Cálculos, Regras de material e Verificações; formulários por tipo, montados de `rule-kinds`; campo operando com "criar no lugar"; chips "usa:"; roteiro atualizado.
- **Ajuda:** atualização de um arquivo e dois novos.

## Telas e estados
- **Cálculos:** lista com rótulo, tipo, frase, chips "usa:", unidade; "Novo cálculo"; "Ver a fórmula".
- **Regras de material:** "Produto deste configurador" no topo; regras por grupo, em frases; "Nova regra de material"; duplicar, reordenar.
- **Verificações:** lista com frase, gravidade e mensagem; "Nova verificação".
- Chips: "Fórmula livre", "Com erro", "Valor não cadastrado", "A validar".

## Plano de testes
- **Unidade:** montagem da definição a partir do documento; marcação "Com erro"; regras de liberação (CA 14 a 16); divergência de perda (CA 12); troca de `{chave}` na mensagem; "usa" e "usado por".
- **Integração (Testcontainers), `ConfiguratorRulesTests`:** salvar um exemplo com cada tipo em cada lugar e conferir a fórmula gravada (um caso por lugar, não por tipo: os tipos são da CFG-01c); fórmula adulterada (CA 2); rascunho com erro gravado e não liberável; ciclo; exclusão de valor usado; liberação com cada falha do CA 14; limites; IDOR de item; auditoria por resumo; versão antiga de tipo regerada pelo gerador certo.
- **Vitest:** formulário e frase de cada tipo; "Conta simples" e os tipos por condição; "Trocar para fórmula livre"; criar no lugar; chips "usa:"; aviso de não salvo e conflito.
- **Regressão:** `ConfiguratorDefinitionTests`, `EndpointAuthorizationTests`, cobertura da ajuda, `OpenApiDocumentTests`.
- Sem E2E.

## Fora do escopo
- Geradores e descrição dos tipos (CFG-01c). Simular e cenários (CFG-02b). Importar, exportar e o exemplo pronto (CFG-02e).
- Promover cenário a caso de teste e a trava na liberação (CFG-02c, Entrega 2). Editor avançado da fórmula livre (autocompletar, erro sublinhado), visão completa de dependências e comparar revisões (CFG-02d, Entrega 2). Regras para roteiro (CFG-06, Entrega 2).
- Regra pronta criada pelo tenant (tipo novo é do produto). Tradução automática de fórmula livre de volta para regra pronta.

## Pontos em aberto
- **Divisão em duas partes.** A história continua G; a Parte A (API) e a Parte B (telas) podem ser feitas por agentes diferentes, com o contrato do documento e de `rule-kinds` fechado antes. Sem arquivo novo.
- **"Atualizar para a versão nova do tipo"** só faz sentido quando existir um tipo com versão 2; nesta entrega todos nascem na versão 1 e o botão não aparece.
- D-04 e D-16 (margem e perda somadas; margem como pergunta ou constante): são escolhas do configurador do tenant; "Comprimento com folga" e a perda da regra cobrem as duas formas.
- *Fechado na revisão:* rascunho com erro grava "Com erro" e só a liberação exige zero erro (03 §7 alinhado); `GET /configurator/rule-kinds` é da CFG-01c; os chips "usa:" são desta história e a visão completa é da CFG-02d.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§4.1, §4.2, §9.1), do documento da linguagem (§0, §7), das telas (§3) e da CFG-01a. Aguarda a revisão independente de segurança, UX e arquitetura. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): os critérios de cada gerador saíram para a CFG-01c e aqui ficam os da tela e do salvar (E-9); entram na tela os quatro tipos novos e os nomes ajustados (revisão §3.1); sem migration, as partes novas entram no documento jsonb, sem árvore gravada (A-1), com ids estáveis e referência por id (A-2) e auditoria por resumo (A-3); soma de regras do mesmo item e perda divergente recusada na liberação (M-3); `rule_kind_version` e hash (M-4); liberação com 2FA recente pela CFG-01b (E-1); campo "Conferir na Qualidade" oculto (E-7); "criar no lugar", aviso de não salvo e conflito com "Ver o que mudou" (§8.1); roteiro de montagem e chips "usa:" (§8.2); aviso do teto de 200 linhas da BOM (§8.7); editor só leitura abaixo de tablet (§8.6); vocabulário da revisão §4 (aba "Regras de material", "Constante técnica", "Casas decimais", "Fora das regras", "Valor não cadastrado"). Dividida em Parte A (API) e Parte B (telas), no mesmo arquivo. | Claude |
| 03/12/2026 | 0.3 | Implementada. Escolhas e desvios: (1) o modelo é aditivo no documento jsonb (`variables`, `productRule`, `lines`, `checks`), sem migration; o hash só inclui a seção das regras quando ela existe, para o hash de uma definição sem regras continuar o mesmo; frase, problemas e tipo do resultado não entram no hash. (2) Só erro de forma (tipo ou campo desconhecido, valor inválido, campo obrigatório, limite, defeito de gerador) recusa o salvar com 422; erro de conferência do motor (nome desconhecido, tipo errado, ciclo) grava a regra "Com erro", seja ela nova ou antiga, porque a CFG-01b já fechou que o rascunho com erro grava e só a liberação exige zero erro (a opção mais segura para quem perde dado digitado). (3) A liberação passou a exigir o Produto e ao menos uma regra de material; o teste de liberação da CFG-01b foi ajustado com um Produto e uma regra. (4) Excluir cálculo em uso é uma rota própria (`POST .../variables/{id}/delete`, com `confirmUse`), que salva o rascunho no mesmo ato e deixa as regras que o usavam "Com erro". (5) O "+ Criar…" no próprio campo grava o rascunho para a pergunta, a constante ou o cálculo ganhar o id estável que a regra guarda. (6) Fórmula livre: ajuda própria na aba `formula-livre` (sem autocompletar, CFG-02d). Fora desta entrega: "Ver o que mudou" em cartões na tela (o resumo já vai na auditoria e no histórico), simulação (CFG-02b) e arrastar para reordenar (setas e Duplicar entregues). | Claude |
| 03/12/2026 | 0.4 | Correções da revisão de segurança. (1) A forma de cada cálculo (tipo, versão, lugar, campo desconhecido) é conferida antes de ordenar: recusa a gravação (422) mesmo no ciclo, e a dependência vem só dos campos de valor declarados pelo tipo (`RuleGeneratorRegistry.CheckShape`), não de qualquer id do JSON. (2) A liberação segue os nomes de cálculo até a fórmula deles (com proteção contra ciclo) ao conferir Serviço, Produto acabado e unidade sem conversão. (3) Excluir cálculo, pergunta ou constante citado em `{chave}` na mensagem de uma verificação que o servidor já tinha deixa a verificação "Com erro" (CA 6); só mensagem alterada para um nome inexistente recusa o salvar. (4) A leitura de itens no Estoque antes do salvar só vale para regra de forma válida e só para os campos de item declarados. (5) `POST .../variables/{id}/delete` ganha teto de corpo de 4 KB (413) e divide a cota de taxa do salvar (mesma partição por tenant e usuário). | Claude |
