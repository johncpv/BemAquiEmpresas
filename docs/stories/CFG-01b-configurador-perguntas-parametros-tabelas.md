# CFG-01b — Configurador: perguntas e dados técnicos (constantes e tabelas)

| Campo | Valor |
|---|---|
| ID | CFG-01b |
| Título | Cadastro do configurador com revisão e liberação (`Draft` → `Released` → `Superseded`), a definição guardada como documento, as abas Perguntas e Dados técnicos (constantes técnicas e tabelas técnicas), liberação com 2FA recente, a entrada do módulo no menu, as rotas e a ajuda |
| Tamanho | G |
| Entrega | 1 |
| Status | Ready (revisada em 02/12/2026; decisões do PO confirmadas em 02/12/2026) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §2.3, §4 e §9 · [Modelo de dados](../produto/configurador/02-modelo-de-dados.md) §2.1, §6 e §7 · [Telas](../produto/configurador/04-telas.md) §1 a §3 · [Linguagem](../produto/configurador/03-linguagem-de-formulas.md) §3 e §9 · [Revisão](../produto/configurador/05-revisao.md) §2 (E-1, E-4, E-7), §4, §5 (A-1 a A-3) e §8 · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) · ADR 0008 (2FA recente) |
| Dependências | CFG-01a |
| Bloqueia | CFG-02a |
| Repositórios | ERP |
| Ordem | 2 da Entrega 1 (em paralelo com a CFG-01c) |

## User story
Como **responsável pela engenharia de uma fábrica sob encomenda**, quero **cadastrar o configurador de uma família de produto com as perguntas da obra, as constantes técnicas e as tabelas de seleção, com revisão e liberação**, para **parar de manter esses dados numa planilha e ter uma versão conferida que o resto do sistema usa**.

## Contexto (conferido no código em 02/12/2026)
- A estrutura padrão (`Engineering.Domain/StandardBom.cs`, ENG-03) é o padrão de revisão a seguir: `BomStatus` `Draft | Released | Superseded`, revisão 0, 1, …, índices únicos parciais (uma liberada e um rascunho), `Release(at, by)` e `Supersede()` na mesma transação, "Revisar" cria o rascunho com o conteúdo da liberada, "Descartar rascunho" com a ação `delete`, criar e revisar com chave de idempotência, concorrência pelo `xmin` (409 `concurrency_conflict`).
- O `xmin` é por linha (`BemAquiDbContext.cs:305-312`) e a auditoria é por entidade, com antes e depois (`AuditSaveChangesInterceptor.cs:56-98`). **Não existe "auditoria em bloco"**; o que há é `IAuditUpdatesOnly` e `RecordImportAsync`. Por isso a definição é um documento numa linha só, e a auditoria dela é por resumo (revisão A-1 e A-3).
- `RequireRecentTwoFactor` (`BuildingBlocks/Web/RecentTwoFactorEndpoints.cs:39`) já existe: janela de 15 min, claim `otp_at`, 403 `two_factor_required`, usado em 21 rotas; o front tem o diálogo padrão que pede o código e repete a chamada.
- Os grupos de endpoint usam `RequireModule("<módulo>")` e uma `RequirePermission("<módulo>.<ação>")` por rota (`EngineeringEndpoints.cs`); a varredura `EndpointAuthorizationTests` cobre as três camadas. Limite de taxa é por política nomeada (ex.: `dashboard-refresh`, por tenant, usuário e rota).
- O front declara o módulo em `src/Web/src/navigation/modules.ts` e as rotas em `router.tsx` com `gated('<módulo>', …)`. Já existe a área "Configurações" em `/app/configuracoes`, com "Parâmetros": daí o vocabulário da revisão §4.
- A ajuda fica em `Ajuda/<chave>.md` com o cabeçalho `titulo`, `rota`, `aba`, `padrao`, `modulo`; o teste de cobertura falha se uma rota ficar sem ajuda.
- O item do Estoque é lido por `Inventory.Contracts` (`IItems`): tipo, ativo, código e nome.

## Glossário
- **Configurador:** o modelo de uma família de produto. Tem código, nome, descrição e aviso de responsabilidade.
- **Revisão:** o conteúdo do configurador numa versão. Só o rascunho é editável.
- **Definição:** o documento (`configurator_revisions.definition`, jsonb com `schema_version`) que guarda perguntas, constantes técnicas e, nas histórias seguintes, cálculos, regra do produto, regras de material, verificações e cenários.
- **Pergunta:** dado que alguém informa por obra. Tem chave, tipo e "quem responde".
- **Constante técnica** (no código, `constants`): valor numérico da empresa usado nas regras (rendimento, folga, perda). Pode ficar vazia ("Valor não cadastrado").
- **Tabela técnica exata:** escolhe a linha pelas colunas "Procurar por". **Por faixa:** escolhe a primeira linha cujo "até" é maior ou igual ao valor.
- **Chave:** o nome curto usado nas fórmulas (`largura_mm`), único no configurador entre perguntas, constantes técnicas e cálculos. Na tela só aparece na fórmula livre e em "Ver a fórmula".
- **Id estável:** identificador de cada pergunta, constante, tabela e coluna dentro da definição, gerado no servidor e preservado em "Revisar" (revisão A-2).

## Critérios de aceite

### Menu, rotas e módulo desligado
1. **Dado** um tenant com o módulo `configurator` liberado e um usuário com `configurator.view`, **quando** abre o menu, **então** vê "Configurador de produto" na área Fábrica, com a aba "Configuradores" (`/app/configurador/modelos`). A aba "Memoriais" só chega na CFG-03a.
2. **[Regressão]** **Dado** um tenant sem o módulo liberado (todo tenant `factory` de hoje), **quando** o usuário abre o menu, a busca e a ajuda, **então** nada do configurador aparece; a rota direta mostra a tela padrão `ModuleNotReleased` e a API responde 403 `module_not_released` (teste: retrato do menu e da busca do perfil `factory` igual ao de antes).

### Lista e criação
3. **Dado** `configurator.view`, **quando** abro Configuradores, **então** vejo código, nome, situação (chip "Rascunho", "Liberado rev. N", "Rascunho da rev. N+1"), quantidade de perguntas e a data da liberação; busca por código ou nome; paginação no servidor.
4. **Dado** a lista vazia, **então** vejo "Nenhum configurador ainda. Um configurador transforma as respostas de uma obra em lista de materiais." e "Novo configurador" (só com `configurator.create`). As ações "Começar por um exemplo" e "Importar configurador" entram na CFG-02e, na mesma entrega.
5. **Dado** `configurator.create`, **quando** crio com código (até 20, letras maiúsculas, dígitos e hífen), nome (até 100), descrição (até 500) e aviso de responsabilidade (até 500, preenchido com o texto padrão sugerido), **então** nasce o configurador com a revisão 0 em rascunho e abro o editor. Código repetido entre os não excluídos: 409 `configurator_code_exists`. A criação aceita chave de idempotência.
6. **Dado** `configurator.edit`, **quando** altero nome, descrição ou aviso de responsabilidade, **então** grava com a versão aberta (409 `concurrency_conflict`); o código não muda depois de criado.

### Definição como documento (A-1, A-2)
7. **Dado** uma revisão, **então** o conteúdo dela está em `configurator_revisions.definition` (jsonb), com `schema_version = 1`; as **tabelas técnicas** ficam à parte, em `configurator_tables` (uma linha por tabela: chave, nome, tipo, colunas em jsonb e **um jsonb com todas as linhas**). Não há tabela por pergunta, constante, coluna nem linha. A árvore das fórmulas **não é gravada**.
8. **Dado** uma pergunta, constante, tabela ou coluna nova no corpo de salvar, **quando** grava, **então** o servidor atribui o `id` estável (o cliente manda `null` ou um id que já existe naquela revisão; id desconhecido é 422). **Dado** "Revisar", **então** todos os ids são preservados na revisão seguinte.
9. **Dado** o salvar, **quando** o servidor valida, **então** unicidade (chaves, ids, combinação "Procurar por"), limites e tipos são conferidos **no domínio**, antes de gravar; documento com `schema_version` desconhecido ou campo desconhecido é 422. Nada é aceito por confiança no que veio do cliente.
10. **Dado** a revisão liberada vigente de um configurador, **quando** é lida para cálculo, **então** a definição compilada (árvores, ordem e índices das tabelas, da CFG-01a) vem de um **cache em memória** com chave `definition_hash` e teto de entradas; a primeira leitura monta, as seguintes reutilizam; liberar outra revisão não precisa invalidar nada (o hash muda). Rascunho nunca entra no cache.

### Perguntas
11. **Dado** o rascunho, **quando** incluo uma pergunta, **então** informo rótulo (até 80), tipo (número inteiro, número decimal, opção, sim/não), unidade (até 12), obrigatória ou opcional, mínimo e máximo (números), opções (valor e rótulo, até 50; só no tipo opção), valor inicial, grupo (até 40), "Quem responde" (Comercial ou Engenharia), "Aparece na especificação" e texto de ajuda (até 200). A **chave** é sugerida do rótulo (sem acento, minúsculas com `_`; formato `[a-z][a-z0-9_]{0,39}`) e fica recolhida em "Avançado".
12. **[E-7]** **Dado** o formulário da pergunta nesta entrega, **então** os campos "Muda o que foi vendido" (`is_commercial`) e "Conferir na Qualidade" (`check_on_quality`) **não aparecem na tela**; o documento os guarda com o padrão `false` e a API os aceita. Eles aparecem com as histórias que os usam (CFG-04b e CFG-04c).
13. **[M-1]** **Dado** o valor de uma opção, **quando** salvo, **então** são recusados aspas, quebra de linha e caractere de controle (422 no campo); o mesmo vale para o texto de qualquer campo que possa virar literal de fórmula.
14. **Dado** uma pergunta, **quando** salvo com mínimo maior que máximo, valor inicial fora da faixa ou fora das opções, opção repetida, tipo opção sem opção ou chave repetida (entre perguntas, constantes técnicas e cálculos), **então** recebo 422 com o erro no campo (`questions[i].<campo>`).
15. **Dado** as perguntas, **quando** arrasto para reordenar ou mudo o grupo, **então** a ordem e o grupo salvos são os da tela; há também "Mover para cima" e "Mover para baixo" pelo teclado.
16. **Dado** uma revisão N ≥ 1 em rascunho, **quando** tento mudar a **chave** ou o **tipo** de uma pergunta que existia na revisão liberada, **então** é recusado (422 `key_locked`); rótulo, faixa, opções e os demais campos mudam à vontade. Excluir a pergunta é permitido.

### Dados técnicos: constantes técnicas
17. **Dado** o rascunho, na aba **Dados técnicos**, seção "Constantes técnicas", **quando** edito, **então** cada constante tem rótulo, valor (decimal até 6 casas, pode ficar vazio), unidade e observação (até 300); a chave segue as regras da pergunta e fica em "Avançado". Valor vazio aparece com o ícone e o rótulo "Valor não cadastrado" (não só a cor âmbar).
18. **[E-4]** **Dado** uma constante nova ou com o valor alterado, **então** ela fica com o chip **"A validar"** (`validation_status = ToValidate`). **Quando** quem tem `configurator.approve` usa "Marcar como validado" (uma ou várias de uma vez), **então** o chip vira "Validado por {nome} em {data}", o ato fica na auditoria (quem, quando, valor) e mudar o valor depois volta a "A validar". Constante vazia não pode ser marcada como validada.
19. **Dado** a faixa de saúde, **então** ela conta as constantes "A validar" e as vazias, cada contagem com o atalho para a linha.

### Dados técnicos: tabelas técnicas
20. **Dado** o rascunho, na seção "Tabelas técnicas", **quando** crio uma tabela, **então** informo nome (até 80) e o tipo: **Exata** ou **Por faixa**. Depois defino as colunas: rótulo, tipo (número, texto, item), papel (**Procurar por**, **Até**, **Valor**) e a unidade. Chaves da tabela e das colunas sugeridas do nome, em "Avançado".
21. **Dado** as colunas, **quando** salvo, **então** vale: Exata tem ao menos uma coluna "Procurar por" e nenhuma "Até"; Por faixa tem exatamente uma coluna "Até", numérica, e nenhuma "Procurar por"; toda tabela tem ao menos uma coluna Valor; chave de coluna única na tabela; até 30 colunas. Violação: 422 no campo.
22. **Dado** as linhas, **quando** salvo, **então** vale: até 2.000 linhas; célula numérica aceita vírgula ou ponto; célula de item guarda o id do item, escolhido por busca de código ou nome entre os ativos do tenant; célula de texto recusa aspas e caractere de controle; em tabela Exata, a combinação "Procurar por" não se repete e não fica vazia; em tabela Por faixa, a coluna "Até" é preenchida e estritamente crescente (a tela oferece "Ordenar pela coluna Até"). Célula de Valor pode ficar vazia ("Valor não cadastrado", com ícone e rótulo).
23. **Dado** texto tabulado copiado de uma planilha, **quando** uso "Colar da planilha", **então** vejo a prévia com as colunas casadas pela ordem, os erros por célula (número inválido, item não encontrado pelo código, combinação repetida) e só gravo com zero erro; nada é enviado ao servidor antes de eu confirmar, e o servidor valida de novo. O servidor não lê arquivo de planilha.
24. **[Acessibilidade]** **Dado** a grade da tabela técnica, **então** ela tem `role="grid"`, cabeçalhos de coluna associados e navegação por teclado: setas movem a célula, Enter ou F2 edita, Esc cancela, Tab sai da grade, Ctrl+V cola a partir da célula em foco; o erro de uma célula é anunciado (`aria-invalid` e descrição), não só pintado.
25. **[Segurança]** **Dado** uma célula de item com id de item inexistente, excluído ou de outro tenant, **quando** salvo, **então** 422 na célula (`tables[t].rows[r].cells.<coluna>`), sem dizer se o id existe em outro tenant.

### Rascunho, liberação e revisão
26. **Dado** o editor do rascunho, **quando** clico "Salvar rascunho", **então** o documento e as tabelas alteradas são gravados numa transação, com a versão da revisão aberta; toda gravação (inclusive a que só mexe em tabela) sobe a versão da revisão. A confirmação é "Rascunho salvo".
27. **[UX §8.1]** **Dado** o editor com alteração não salva, **quando** tento sair da tela, trocar de configurador ou fechar a aba do navegador, **então** recebo o aviso "Há alterações não salvas" com "Salvar rascunho", "Sair sem salvar" e "Continuar editando". **Dado** o 409 `concurrency_conflict` ao salvar, **então** o conteúdo que digitei é **mantido** na tela e a mensagem oferece "Ver o que mudou" (o resumo do que a outra pessoa gravou: quantas perguntas, constantes e tabelas) e "Recarregar e descartar o meu".
28. **[E-1]** **Dado** um rascunho com ao menos uma pergunta, sem erro de validação e com todo item referido ativo, **quando** libero, **então** a rota exige `configurator.approve` **e 2FA recente** (`RequireRecentTwoFactor`): sem TOTP nos últimos 15 min, 403 `two_factor_required` e o diálogo padrão pede o código e repete a chamada. Liberada, a revisão fica `Released` com quem e quando, grava o `definition_hash` e o `engine_version`, a liberada anterior fica `Superseded` na mesma transação, e o evento `ConfiguratorRevisionReleased` vai para o outbox. A confirmação mostra o resumo (perguntas, constantes "A validar", itens inativos) e o **texto completo do aviso de responsabilidade**; depois, "Revisão N liberada".
29. **Dado** o `definition_hash`, **então** é o SHA-256 da serialização canônica (chaves ordenadas, números normalizados) da definição **e** das tabelas técnicas; cobre perguntas, constantes e, a partir da CFG-02a, a fórmula final e os campos do formulário de cada regra (M-4). Revisão liberada nunca é regerada nem regravada.
30. **Dado** duas liberações ao mesmo tempo, **então** uma grava e a outra recebe 409.
31. **Dado** uma revisão liberada, **então** ela é só leitura em todas as abas. "Revisar" (`configurator.edit`, com chave de idempotência) cria a revisão N+1 em rascunho com a definição e as tabelas copiadas e os ids preservados; a liberada continua valendo até a nova ser liberada.
32. **Dado** um rascunho, **quando** uso "Descartar rascunho" (`configurator.delete`), **então** só o rascunho é apagado (a auditoria guarda quem). Configurador sem nenhuma revisão liberada pode ser excluído (exclusão lógica); com liberada, só inativado (`is_active = false`: some das escolhas novas, continua legível).
33. **[UX §8.2]** **Dado** o editor, **então** a faixa fixa é o **roteiro de montagem**, numerado: 1 Perguntas → 2 Dados técnicos → 3 Regras de material → 4 Simular → 5 Liberar. Cada passo mostra a situação ("12 perguntas", "2 valores não cadastrados", "3 a validar") e leva à aba e ao campo certos. Nesta história os passos 3 e 4 aparecem como "em breve nesta tela" até a CFG-02a e a CFG-02b subirem.

### Segurança, auditoria e limites
34. **[Segurança]** **Dado** um id de configurador ou de revisão inexistente ou de outro tenant, **então** 404 `configurator_not_found`. Revisão de um configurador pedida pela rota de outro: 404.
35. **[Segurança]** **Dado** os limites do documento 03 §9 (100 perguntas, 200 constantes técnicas, 50 tabelas, 30 colunas, 2.000 linhas) e os tamanhos de texto, **quando** são ultrapassados, **então** 422 antes de gravar; o corpo da requisição de salvar tem teto de **2 MB** (413 acima).
36. **[A-3]** **Dado** a rota de salvar, **então** ela tem **limite de taxa** por política nomeada (`configurator-save`: por tenant, usuário e rota; padrão 20 por minuto, 429 com `Retry-After`).
37. **[A-3] Auditoria por resumo.** **Dado** uma gravação do rascunho, **então** a auditoria registra **uma** entrada da revisão com o hash anterior, o hash novo e o **resumo** do que mudou (perguntas incluídas, alteradas e excluídas; constantes; por tabela, linhas incluídas, alteradas e excluídas), e **não** o antes e o depois inteiros. Cabeçalho do configurador, liberação, "Marcar como validado", revisar, descartar, inativar e excluir são auditados como atos, com quem e quando. "Histórico de alterações" no editor lê essas entradas.
38. **[Segurança]** **Dado** textos digitados (rótulo, opção, observação, aviso), **quando** aparecem na tela, **então** são sempre texto, nunca HTML; a varredura de cor literal e o lint continuam verdes.
39. **Dado** quem tem só `configurator.configure` (sem `view`), **quando** chama as rotas desta história, **então** recebe 403 `forbidden`: `configure` não dá leitura das regras (teste próprio, por ser regra do módulo).

### Estados, ajuda e próximo passo
40. **Dado** lista e editor, **então** têm carregando, vazio (com a ação para começar) e erro (o que houve e "Tentar de novo").
41. **[UX §8.6]** **Dado** uma tela abaixo da largura de tablet (768 px), **quando** abro o editor, **então** ele é **só leitura**, com o aviso "Para editar o configurador, use um tablet ou um computador"; a lista e a leitura funcionam a 400 px sem rolagem horizontal fora da grade, que rola dentro do próprio quadro.
42. **Dado** as rotas novas, **então** existem `Ajuda/configurador-modelos.md` e `Ajuda/configurador-modelo.md` (com a aba: perguntas, dados-tecnicos), no mesmo commit; `<Dica>` em "configurador", "pergunta", "constante técnica", "tabela exata", "tabela por faixa", "Procurar por", "Valor não cadastrado", "A validar" e "liberar".
43. **Dado** a criação e a liberação, **então** o próximo passo é oferecido: depois de criar, "Adicionar a primeira pergunta"; com perguntas e sem tabela, "Ir para Dados técnicos"; depois de liberar, "Revisar" e, quando existir a CFG-02b, "Simular".

## Regras de negócio e técnicas
- **Dono:** só o módulo `Configurator` grava no schema `configurator`. Item por `Inventory.Contracts`; nenhum custo é lido.
- **Salvar inteiro:** `PUT /configurator/configurators/{id}/revisions/{revisionId}` recebe a definição completa e só as tabelas que mudaram (cada uma com a sua versão). As partes das histórias seguintes (cálculos, regras, verificações, cenários) entram no mesmo documento, de forma aditiva, **sem migration nova**.
- **Versão do documento:** `schema_version` sobe quando o formato muda de forma incompatível; o leitor aceita as versões anteriores e grava na atual.
- **Chave travada:** a regra do CA 16 vale também para constante técnica, tabela e coluna que existiam na liberada, para a revisão seguinte não quebrar regra nem memorial antigo. A identidade lógica é o `id`; a chave travada protege as fórmulas livres.
- **Vocabulário de tela** (revisão §4): "Constante técnica", "Dados técnicos", "Procurar por", "Casas decimais", "Valor não cadastrado", "Memorial de cálculo". No código, nos contratos e nas tabelas os nomes em inglês não mudam.
- **Aviso de responsabilidade** (revisão §4, UX 12): o texto completo aparece na confirmação de liberar; no editor, só o campo onde ele é editado.
- **Sem dado de cliente:** nenhum configurador, tabela ou constante de exemplo no seed. Os testes usam o produto fictício "Portão sob medida". O exemplo importável é da CFG-02e.
- **Texto livre da definição (requisito vindo da revisão de segurança da CFG-01c, S-9):** rótulos de pergunta, constante, cálculo e tabela e nome de item são validados com `TextRules` no cadastro (a frase-resumo das regras prontas os usa; Trojan Source), e a tela e o PDF os escapam.
- **Checagem completa ao salvar (requisito, CFG-01c):** a checagem da definição inteira (ciclos e tipos) é obrigatória ao salvar, porque o gerador da regra pronta trata cálculos como valores fixos de tipo conhecido e não vê ciclo.
- **Custo da geração (requisito, CFG-01c, M-6):** a geração lê tabelas inteiras e consulta item por código; o catálogo de itens (`IRuleItemCatalog`) deve responder em lote e a geração fica dentro do limite de taxa do salvar.

## O que muda
- **Migration aditiva** (schema novo `configurator`): `configurators`, `configurator_revisions` (com `definition` jsonb, `schema_version`, `definition_hash`, `engine_version`) e `configurator_tables` (colunas e linhas em jsonb), com os `CHECK`s de situação e os índices únicos parciais. Três tabelas, e não doze.
- **Endpoints** (`/api/v1/configurator`, `RequireModule("configurator")`): lista, criar, ler, alterar cabeçalho, inativar e ativar, excluir; revisão: ler, salvar (com limite de taxa), liberar (com 2FA recente), revisar, descartar; "Marcar como validado"; busca de itens para a célula; histórico.
- **Evento:** `ConfiguratorRevisionReleased(ConfiguratorId, RevisionId, Revision)`, sem consumidor.
- **Cache:** definição compilada da revisão liberada, por `definition_hash`.
- **Front:** entrada em `navigation/modules.ts`, rotas `gated('configurator', …)`, páginas da lista e do editor (abas Perguntas e Dados técnicos, roteiro de montagem); OpenAPI e cliente gerado.
- **Ajuda:** dois arquivos novos.

## Telas e estados
- **Configuradores** (`/app/configurador/modelos`): lista, busca, chips, "Novo configurador".
- **Configurador** (`/app/configurador/modelos/$id`): cabeçalho (código, nome, chip, revisão, "Salvar rascunho", "Liberar revisão" ou "Revisar", menu com "Descartar rascunho" e "Histórico de alterações"), roteiro de montagem e as abas **Perguntas** e **Dados técnicos** (constantes técnicas e tabelas técnicas). As abas Cálculos, Regras de material e Verificações chegam na CFG-02a; Simular, na CFG-02b.
- Liberada: só leitura, com o chip "Liberado rev. N por {nome} em {data}".

## Plano de testes
- **Unidade:** validação de pergunta, constante técnica, tabela, colunas e linhas; ids estáveis e preservação em "Revisar"; chave travada; hash canônico (inclusive números equivalentes); resumo da auditoria; leitura de `schema_version`.
- **Integração (Testcontainers), `ConfiguratorDefinitionTests`:** criar, salvar, liberar, revisar, descartar, excluir e inativar; 409 de código e de concorrência (inclusive gravação só de tabela); 422 de cada regra; IDOR de configurador, revisão e item; auditoria por resumo (uma entrada por gravação, sem o documento inteiro); "Marcar como validado" e a volta a "A validar"; liberar sem 2FA recente dá 403 `two_factor_required` e com ele grava; limite de taxa do salvar; `configure` sem leitura (CA 39); cache por hash; módulo desligado (CA 2).
- **Vitest:** colar da planilha (casamento de colunas e erros), sugestão de chave a partir do rótulo, ordenação pela coluna Até, navegação da grade por teclado, aviso de alterações não salvas, conflito mantendo o conteúdo local.
- **Regressão:** `EndpointAuthorizationTests`, cobertura da ajuda, `OpenApiDocumentTests`, testes de arquitetura.
- Sem teste de carga (os limites são baixos) e sem E2E.

## Fora do escopo
- Geradores das regras prontas (CFG-01c); cálculos, produto, regras de material e verificações (CFG-02a); Simular e cenários (CFG-02b); importar, exportar e "Começar por um exemplo" (CFG-02e).
- Promover cenário a caso de teste e a trava na liberação (CFG-02c, Entrega 2); editor avançado e comparar revisões (CFG-02d, Entrega 2); fila na Minha pauta e avisos (CFG-03c, Entrega 2).
- Campos "Muda o que foi vendido" e "Conferir na Qualidade" na tela (CFG-04b e CFG-04c, Entrega 2).
- Biblioteca de tabelas compartilhadas entre configuradores; vigência por data.

## Pontos em aberto
- **Liberar sem regra.** Nesta história a liberação exige só uma pergunta; a CFG-02a acrescenta "regra do produto e ao menos uma regra de material". Como as duas sobem na mesma entrega e o módulo nasce desligado, nenhum tenant libera um configurador vazio. Premissa: aceito.
- **Inativar configurador** (em vez de excluir quando há liberada) não está no plano. Premissa: segue o padrão dos cadastros (soft delete só sem uso).
- **Padrão do limite de taxa do salvar** (20 por minuto) e teto do cache (200 definições): premissas, a calibrar.
- **Tabela grande num jsonb só** (2.000 linhas × 30 colunas): premissa de que cabe no teto de 2 MB do corpo quando só a tabela alterada é enviada; se não couber, a tabela é salva em rota própria, sem mudar o modelo.
- D-11 e D-19 (valores "a definir" e textos de norma do piloto): são dados do configurador do tenant, não desta história.
- *Fechado na revisão:* "Marcar como validado" entra aqui (E-4); 2FA recente ao liberar entra aqui (E-1); teto do corpo de 2 MB (A-3).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§4, §9.1), do modelo de dados (§2.1), das telas (§2 e §3) e do padrão da ENG-03. Aguarda a revisão independente de segurança, UX e arquitetura. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a definição vira documento jsonb com `schema_version`, tabelas técnicas à parte com um jsonb de linhas, árvore não persistida e cache da liberada por `definition_hash` (A-1); ids estáveis preservados em "Revisar" (A-2); auditoria por resumo, limite de taxa no salvar e corpo de 2 MB (A-3); 2FA recente no ato de liberar (E-1); "Marcar como validado" de constante técnica (E-4); campos sem efeito ocultos na tela (E-7); recusa de aspas e caractere de controle em opção e texto (M-1); escopo do hash (M-4); vocabulário da revisão §4 ("Constante técnica", aba "Dados técnicos", "Procurar por", "Valor não cadastrado", "Memoriais"); aviso de não salvo e conflito com "Ver o que mudou" (§8.1); roteiro de montagem no lugar da faixa de saúde (§8.2); grade com teclado e `role="grid"` (§8.5); editor só leitura abaixo de tablet (§8.6). Tamanho passa de M para G. Importar e exportar passam a ser da mesma entrega (E-2). | Claude |
| 03/12/2026 | 0.3 | Requisitos da revisão de segurança da CFG-01c acrescentados em "Regras de negócio e técnicas": texto livre validado com `TextRules` e escapado (S-9), checagem completa ao salvar e custo da geração (M-6). | Claude |
| 03/12/2026 | 1.0 | Implementação concluída (backend, migration `ConfiguratorCfg01b`, ajuda, front e testes). Decisões da implementação: o hash do documento exclui o status de validação das constantes; a constante só mantém "validada" se o valor não mudou; a auditoria grava um resumo por salvamento; campo ou `schemaVersion` desconhecido é 422; item inativo é tolerado se já estava na tabela e não mudou; excluir só é possível sem revisão liberada (depois só inativa); 2FA recente só para liberar; a calculadora das regras prontas toma o tenant do `ITenantContext`. Correções do fechamento: salvar com versão de tabela velha agora devolve 409 mesmo sem mudar o conteúdo; o corpo do salvar é lido com teto de 2 MB antes de desserializar (413); o item da busca virou `ConfiguratorItemChoice` para não colidir com o do Catálogo no OpenAPI. Fora do front desta entrega: ver a revisão liberada junto do rascunho e a trava visual de chave/tipo (o servidor recusa com 422 `key_locked`). | Claude |
| 03/12/2026 | 1.1 | Correções da revisão de segurança: (1) limite de taxa do salvar particionado por tenant, usuário e padrão da rota (não o caminho cru), com política `configurator-lookup` (60 por minuto) na busca de item; (2) constante validada só mantém a validação se valor, chave e unidade forem iguais; (3) pergunta ou coluna nova que reaproveita a chave de uma liberada com outro tipo dá 422 `key_locked`; (4) tabela em `tables` e em `removedTableIds` ao mesmo tempo dá 422; (5) a liberação copia o aviso de responsabilidade aceito para a revisão (`responsibility_notice_accepted`, ajuste na migration `ConfiguratorCfg01b`); (6) busca de item exige 2 caracteres e a colagem usa `POST /configurator/items/resolve` (até 100 códigos exatos por chamada, em lotes), conferindo o limite de 2.000 linhas antes; (7) ativar exige `configurator.delete`, inativar, ativar e excluir conferem a versão aberta (409), e 413 e 400 do corpo do salvar saem como ProblemDetails. Também: `Detail` do editor tipado com `ConfiguratorDetail` (o `tsc -b` falhava no HEAD). | Claude |
