# CFG-02b — Simular e cenários

| Campo | Valor |
|---|---|
| ID | CFG-02b |
| Título | "Simular" no editor do configurador: responder às perguntas e ver produto, especificação, verificações, lista de materiais e pendências, com o "Por quê?" de cada linha, sem gravar memorial; e os **cenários**: salvar as respostas com nome e colar a lista esperada para ver a diferença |
| Tamanho | M |
| Entrega | 1 |
| Status | Done (implementada em 03/12/2026; antes: Ready, revisada em 02/12/2026; decisões do PO confirmadas em 02/12/2026) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §4.2, §5.2 e §9 · [Telas](../produto/configurador/04-telas.md) §4 · [Linguagem](../produto/configurador/03-linguagem-de-formulas.md) §2, §8 e §9 · [Revisão](../produto/configurador/05-revisao.md) §2 (E-3), §4, §6 (M-6), §7 (S-1, S-9) e §8 · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) |
| Dependências | CFG-02a |
| Bloqueia | CFG-03a; a CFG-02c (Entrega 2) parte dos cenários |
| Repositórios | ERP |
| Ordem | 4 da Entrega 1 |

## User story
Como **responsável pela engenharia**, quero **testar o configurador com os dados de uma obra antes de liberar, vendo de onde saiu cada quantidade, e guardar essas obras de teste com a lista que eu espero**, para **conferir contra a minha planilha, repetir a conferência a cada regra corrigida sem redigitar, e só liberar o que eu confio**.

## Contexto (conferido no código em 02/12/2026)
- O motor (CFG-01a) calcula uma definição com entradas e devolve cálculos, produto, linhas, verificações, pendências e, em estrutura separada, a explicação de cada resultado, com limite de passos, prazo por `CancellationToken` e os semáforos por tenant e global (`ConfiguratorCalculationGate`). Não grava nada.
- A CFG-01b guarda a definição da revisão como documento (jsonb) e tem o cache da revisão liberada; a CFG-02a acrescenta cálculos, regras e verificações ao documento.
- O limite de uso por política nomeada já existe no Host (`UseRateLimiter` depois de `UseAuthentication`; exemplo: `dashboard-refresh`, por tenant, usuário e rota, e a simulação de prazo da PLN-05).
- Nome, código e unidade do item vêm do `Inventory.Contracts`; o custo médio não é lido por esta história.
- A conferência do gabarito do tenant piloto são 15 combinações de cerca de 15 respostas, com 43 linhas cada. Sem cenário salvo, cada correção de regra obrigaria a redigitar tudo (revisão, UX 4). A trava de liberação por caso de teste continua na Entrega 2 (CFG-02c).

## Glossário
- **Simulação:** um cálculo de teste que não vira memorial de cálculo.
- **Cenário:** um conjunto de respostas com nome, guardado na definição do rascunho, com a **lista esperada** opcional (código do item e quantidade).
- **Pendência:** linha ou valor "Fora das regras" (no motor, `Consultar`) ou "Valor não cadastrado" (`A definir`), ou com erro de cálculo.
- **"Por quê?":** a explicação de um resultado: a regra em frase, a fórmula, os valores usados e, em busca, a tabela e a linha escolhida.

## Critérios de aceite

### Abrir e responder
1. **Dado** o editor de um configurador (rascunho ou liberada) e `configurator.view`, **quando** clico "Simular", **então** abre o painel de duas colunas: à esquerda as perguntas, na ordem e nos grupos do configurador, com os valores iniciais preenchidos; à direita o resultado.
2. **[M-6]** **Dado** o rascunho com alterações não salvas, **quando** clico "Simular", **então** a tela pede "Salvar rascunho para simular" (um botão só: salva e simula). A simulação roda **sempre a revisão gravada**; o corpo da chamada leva só as respostas, nunca o conteúdo do configurador.
3. **Dado** uma pergunta opcional vazia cujo valor é usado por "Usar o informado ou o sugerido", **então** o campo mostra "Sugerido: {valor} {unidade}" depois do primeiro cálculo, com contraste de texto normal (não cinza claro) e o rótulo "Sugerido" lido pelo leitor de tela.
4. **Dado** que mudo uma resposta, **então** o resultado recalcula sozinho, com espera de 400 ms depois da última tecla, e mostra "Calculando…" sem apagar o resultado anterior; resposta inválida (fora da faixa, tipo errado) mostra o erro no campo e não dispara o cálculo.
5. **Dado** um rascunho com regra "Com erro", **quando** simulo, **então** o painel avisa "Há N regras com erro; o resultado pode estar incompleto", as regras com erro aparecem como pendência com a mensagem, e o restante é calculado.

### Resultado
6. **Dado** um cálculo concluído, **então** vejo, nesta ordem: **Produto** (código e nome do item, ou "Fora das regras" com o motivo); **Especificação** (perguntas e cálculos marcados para aparecer, com rótulo, valor e unidade); **Verificações** (bloqueios primeiro, depois alertas, depois as aprovadas recolhidas); **Lista de materiais** por grupo (código, nome, quantidade com `tabular-nums`, unidade, perda %); **Pendências**.
7. **Dado** uma verificação que **Bloqueia** e falhou, **então** aparece com a mensagem (com os `{chave}` trocados pelos valores, como texto), ícone e rótulo "Bloqueio", e o topo do resultado diz "Esta combinação seria bloqueada"; a lista continua visível, para conferência. **Alerta** aparece com o rótulo "Alerta". Bloqueio, alerta, "Fora das regras" e "Valor não cadastrado" têm, cada um, ícone e rótulo próprios, e não se distinguem só por cor.
8. **Dado** uma linha "Fora das regras" ou com "Valor não cadastrado", **então** ela aparece na lista sem o valor que falta, com o chip do estado, e em Pendências com o motivo ("Tabela Motores: nenhuma faixa atende 950 kg"; "Tabela Trilhos, linha 4, coluna Trilho: valor não cadastrado").
9. **Dado** regra cuja condição deu falso ou cuja quantidade deu zero, **então** a linha não aparece na lista e fica em "Regras que não entraram" (recolhido), com o motivo.
10. **Dado** duas regras que resultaram no mesmo item, **então** vejo uma linha só, com a soma na unidade de estoque, e o "Por quê?" mostra as duas; perda divergente ou unidade sem conversão aparece como pendência (CFG-01a, CA 27).
11. **[S-1]** **Dado** qualquer cálculo, linha ou verificação, **quando** clico "Por quê?", **então** vejo a frase da regra, "Ver a fórmula", cada valor usado com rótulo, valor e unidade (clicável para o "Por quê?" dele) e, em busca, a tabela, o que foi procurado e a linha escolhida. O "Por quê?" nunca mostra custo. A explicação só sai do servidor para quem tem `configurator.view` (é o caso de todo mundo que chega a esta tela); o componente é o mesmo que a CFG-03a reutiliza, lá com a permissão conferida por usuário.
12. **[UX 12]** **Dado** o resultado, **então** o cabeçalho do painel mostra a revisão simulada ("Rascunho da rev. 2" ou "Liberada rev. 1") e o texto fixo "Simulação: nada vira memorial." O **aviso de responsabilidade do configurador não aparece no Simular** (ele fica nos três atos: liberar, validar e PDF).
13. **[S-9]** **Dado** a lista de materiais, **quando** clico "Copiar a lista", **então** código, nome, quantidade e unidade vão para a área de transferência em texto tabulado (para colar na planilha e comparar); célula que começa com `=`, `+`, `-` ou `@` é neutralizada com apóstrofo na frente; a confirmação é "Lista copiada".
14. **[Acessibilidade]** **Dado** o painel, **então** "Calculando…" e a chegada do resultado são anunciados numa região `aria-live="polite"` (com o resumo: "Resultado: produto X, 18 itens, 1 pendência"); o "Por quê?" abre com foco no título e devolve o foco ao fechar.

### Cenários (E-3)
15. **Dado** um rascunho e `configurator.edit`, **quando** clico "Salvar estas respostas", **então** dou um nome (até 80) e o cenário é guardado **na definição do rascunho** (parte `scenarios` do documento, com id estável): nome, respostas e observação (até 200). Até 100 cenários por configurador. A gravação é um salvar da revisão (mesma versão, mesmo limite de taxa, auditoria por resumo: "cenário incluído: {nome}").
16. **Dado** a lista "Cenários" no painel, **quando** escolho um, **então** as respostas dele preenchem as perguntas e o resultado é calculado; resposta de pergunta que não existe mais é ignorada, com o aviso "2 respostas deste cenário não existem mais no configurador".
17. **Dado** um cenário aberto, **quando** uso "Colar a lista esperada", **então** colo texto tabulado com código do item e quantidade (duas colunas, na ordem; vírgula ou ponto decimal), vejo a prévia com os erros por linha (código que não existe entre os itens do tenant, quantidade inválida, código repetido) e, sem erro, a lista esperada é guardada no cenário (itens por id). O servidor valida de novo; nada de ler planilha.
18. **Dado** um cenário com lista esperada, **quando** simulo, **então** o resultado ganha a seção **"Diferença para o esperado"**: linha a linha, **Esperado**, **Calculado** e **Diferença**, com a situação em texto e ícone ("Igual", "Quantidade diferente", "Falta no calculado", "Sobra no calculado", "Pendência"), comparando o item pelo id e a quantidade com 4 casas decimais. Linha esperada com quantidade zero equivale a "não entra". O topo resume: "41 de 43 linhas iguais".
19. **Dado** os cenários de um rascunho, **quando** clico "Rodar todos", **então** vejo a lista com a situação de cada um ("Igual ao esperado", "N diferenças", "Sem lista esperada", "Com pendência"); cada execução conta no limite de uso e passa pelos semáforos; a tela roda em sequência e mostra o progresso.
20. **Dado** os cenários nesta entrega, **então** eles **não travam** a liberação: a confirmação de liberar só informa "3 de 15 cenários com diferença" e segue. A trava, e o nome "caso de teste", são da CFG-02c.
21. **Dado** uma revisão **liberada**, **então** os cenários dela aparecem e podem ser rodados (com `configurator.view`), mas não incluídos, alterados nem excluídos: para isso, "Revisar". "Revisar" copia os cenários com os ids.
22. **Dado** um cenário, **quando** renomeio, troco as respostas ("Atualizar com as respostas atuais"), troco a lista esperada ou excluo (com confirmação), **então** o rascunho é gravado com a mudança.

### Servidor
23. **Dado** `POST /configurator/configurators/{id}/revisions/{revisionId}/simulate` com as respostas (ou o id de um cenário), **quando** calcula, **então** responde com o resultado completo e **não grava** nada: nenhuma linha em tabela do módulo, nenhum evento, nenhuma auditoria, nenhum número `CFG` consumido (teste: contagem de linhas, do outbox e da sequência antes e depois).
24. **Dado** entradas com chave que não é pergunta, valor de tipo errado, fora de mínimo e máximo ou opção inexistente, **então** 422 com o erro por chave (`inputs.<chave>`).
25. **[Segurança]** **Dado** a simulação, **então** exige `configurator.view` e roda só a revisão gravada (rascunho salvo ou liberada); a rota **não aceita** conteúdo de configurador no corpo (campo desconhecido é 422). Salvar, alterar e excluir cenário exigem `configurator.edit`, pelo salvar da revisão.
26. **[M-6]** **Dado** a política nomeada `configurator-simulate`, **então** vale 30 simulações por minuto por usuário (429 com `Retry-After`); além dela, o cálculo passa pelos semáforos por tenant e global (429 `calculation_busy` se não entrar em 1 s) e é abortado nos limites do motor (200.000 passos; prazo de **500 ms**) com 422 `calculation_limit_exceeded` e a mensagem "O cálculo ficou grande demais. Simplifique as regras ou as tabelas."
27. **Dado** a revisão liberada, **então** a simulação usa a definição compilada do cache (CFG-01b, CA 10); no rascunho, a definição é montada a cada chamada.
28. **[Segurança]** **Dado** id de configurador, revisão ou cenário inexistente ou de outro tenant, **então** 404. A resposta leva código, nome e unidade dos itens, e **nunca** custo, preço ou saldo.
29. **[Segurança]** **Dado** quem tem só `configurator.configure`, **quando** chama a simulação ou lê cenários, **então** 403 `forbidden`: simular expõe as regras e a explicação; quem configura usa o cálculo da CFG-03a.
30. **Dado** as mesmas entradas na mesma revisão liberada, **quando** simulo duas vezes, **então** o resultado e o `resultHash` são iguais.

### Estados, ajuda e celular
31. **Dado** o painel, **então** tem carregando ("Calculando…"), vazio (configurador sem regra de material: "Ainda não há regras. Defina o Produto e uma regra de material para simular.", com o atalho) e erro (o que houve e "Tentar de novo"). O Simular funciona a 400 px (as duas colunas empilham, com "Ver resultado" fixo no rodapé), mesmo com o editor só leitura no celular; colar a lista esperada é a partir do tablet.
32. **Dado** a rota do editor, **então** `Ajuda/configurador-modelo.md` ganha a parte "Simular" (com "Cenários") e `<Dica>` em "simulação", "cenário", "lista esperada", "pendência", "Fora das regras" e "Por quê?", no mesmo commit.
33. **Dado** o roteiro de montagem, **então** o passo 4 "Simular" mostra "nenhum cenário" ou "12 de 15 cenários iguais ao esperado". **Dado** uma simulação sem pendência e sem bloqueio num rascunho sem erro, **então** o próximo passo oferecido é "Salvar estas respostas" e, com cenários, "Liberar revisão"; com pendência, "Ver a regra" em cada uma.

## Regras de negócio e técnicas
- A simulação carrega a definição gravada, chama o motor em memória e não abre transação de escrita.
- **Cenário é parte da definição** (A-1): mora no documento da revisão, entra no arquivo de exportação (CFG-02e) e é a base do caso de teste da CFG-02c. A lista esperada guarda o item pelo id; na exportação vai pelo código.
- **Cenário não entra no `definition_hash` de cálculo:** o hash que os memoriais guardam cobre o que muda resultado (perguntas, constantes, tabelas, regras). Mudar cenário não muda resultado. A liberada continua imutável inteira, cenários inclusive.
- Os nomes dos itens são buscados em lote no `Inventory.Contracts` depois do cálculo; item inativo aparece com o chip "Inativo".
- A simulação não é auditada (não muda nada); o limite estourado e o cálculo abortado vão para o log estruturado, com tenant, usuário e revisão, sem as entradas.
- **Vocabulário de tela** (revisão §4): "Memorial de cálculo", "Fora das regras", "Valor não cadastrado", "Constante técnica". No código e na API os nomes em inglês não mudam (`Consult`, `ToDefine`).
- Sem dado de cliente nos testes: produto fictício "Portão sob medida".

## O que muda
- **Endpoint novo:** `simulate` na revisão, com a política `configurator-simulate` e os semáforos; validação da lista esperada colada.
- **Documento:** parte `scenarios` na definição (sem migration).
- **Front:** painel "Simular" no editor; componente "Por quê?" (reutilizado na CFG-03a); "Copiar a lista"; cenários ("Salvar estas respostas", "Colar a lista esperada", "Diferença para o esperado", "Rodar todos").
- **Sem migration.** Ajuda atualizada.

## Telas e estados
- **Simular** (painel do editor, `/app/configurador/modelos/$id`, sem rota própria): perguntas e lista de cenários à esquerda, resultado à direita, cabeçalho com a revisão.
- Ações: "Salvar estas respostas", "Colar a lista esperada", "Rodar todos", "Copiar a lista", "Por quê?", "Ver a regra" (leva à aba e à regra), "Limpar respostas".

## Plano de testes
- **Integração (Testcontainers), `ConfiguratorSimulateTests`:** simular rascunho salvo e liberada; nada gravado (CA 23); corpo com conteúdo de configurador recusado; entradas inválidas; rascunho com regra "Com erro"; pendências; bloqueio e alerta com a mensagem montada; soma de regras no mesmo item; permissões próprias (CA 25 e CA 29); limite de uso e semáforo (429); cálculo abortado; IDOR; resposta sem custo; cenário salvo, lista esperada validada, diferença calculada, cenário na liberada só leitura, cenários preservados em "Revisar".
- **Unidade:** montagem da resposta (ordem das seções, regras que não entraram, explicação encadeada); comparação esperado × calculado (4 casas, zero = não entra, pendência); neutralização da cópia.
- **Vitest:** espera de 400 ms, "Sugerido", "Copiar a lista" (formato tabulado e neutralização), componente "Por quê?" (foco), colar a lista esperada (prévia e erros), tabela de diferença, região `aria-live`.
- **Regressão:** `EndpointAuthorizationTests`, cobertura da ajuda, `OpenApiDocumentTests`.
- Sem teste de carga e sem E2E (o E2E do fluxo principal é da CFG-E1).

## Fora do escopo
- Promover cenário a caso de teste, trava na liberação e o job do `engine_version` (CFG-02c, Entrega 2). Comparar o resultado de duas revisões (CFG-02d, Entrega 2). Exportar a simulação em arquivo (os cenários vão no arquivo do configurador, CFG-02e).
- Calcular e gravar um memorial de verdade, validar e ajustar (CFG-03a). Custo e preço da lista (CFG-03b).

## Pontos em aberto
- **Cenário só no rascunho.** Para incluir um cenário depois de liberar é preciso "Revisar". Premissa: aceito, porque a conferência acontece antes de liberar; a alternativa (cenários fora da definição, numa tabela própria) quebraria a regra "liberada é imutável inteira" e a exportação num arquivo só.
- **30 por minuto por usuário:** valor inicial; "Rodar todos" com 100 cenários leva alguns minutos, e a tela mostra o progresso. Ajustar com o uso.
- **Pendência na comparação:** linha esperada com item, calculada como pendência, conta como diferença ("Pendência"). A CFG-02c decide se um caso de teste pode esperar pendência de propósito (D-24).
- D-03 (conferência do gabarito no Excel): a conferência do tenant usa esta tela, os cenários e "Copiar a lista".
- *Fechado na revisão:* simular só rascunho salvo (M-6); `configurator.view` basta para simular; aviso de responsabilidade fora do Simular (UX 12).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§4.2, §5.2, §9.1), das telas (§4) e do documento da linguagem (§8, §9). Aguarda a revisão independente de segurança, UX e arquitetura. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): entram os cenários na Entrega 1, com "Salvar estas respostas", "Colar a lista esperada", diferença linha a linha e "Rodar todos", guardados na definição e sem travar a liberação (E-3, A-1); simula só o rascunho salvo, sem conteúdo no corpo, com semáforos por tenant e global e prazo de 500 ms (M-6); "Por quê?" só para quem tem `configurator.view` e componente preparado para a CFG-03a (S-1); "Copiar a lista" neutraliza fórmulas de planilha (S-9); aviso de responsabilidade sai do rodapé do Simular (UX 12, revisão §4); `aria-live`, foco e contraste do "Sugerido" (§8.5); vocabulário da revisão §4 ("Fora das regras", "Valor não cadastrado", "memorial"). Tamanho passa de P para M. A CFG-02c passa a "promover cenário a caso de teste". | Claude |
| 03/12/2026 | 1.0 | Implementação. Decisões onde a história deixava margem, sempre pela opção mais segura: (1) a comparação com a lista esperada é feita no servidor (`Answers` + `ScenarioId` calculam com as respostas mandadas e comparam com o esperado do cenário); (2) o corpo do simulate é limitado a 16 KB e a política de taxa própria `configurator-simulate` dá 30 por minuto por usuário (`Configurator:Simulate:PermitPerMinute`), além dos semáforos e do prazo de 500 ms do motor; estouro vira 422 `calculation_limit_exceeded`, semáforo ocupado vira 429 com `Retry-After`; (3) cenários ficam em `DefinitionDoc.Scenarios` (jsonb, sem migration), fora do `definition_hash`, e "Revisar" os copia com os mesmos ids; (4) o item esperado aceita item inativo e só recusa inexistente ou excluído; (5) nome de cenário repetido é permitido; (6) a nota "N de M cenários com diferença" na liberação e a dica do roteiro usam o resultado do último "Rodar todos" da sessão, sem rodar tudo no servidor ao abrir a liberação (evita custo no preview); (7) rascunho simula com regras "Com erro" viradas pendência; revisão substituída simula sem cache; (8) o compile para simulação lê também os itens citados por código nas fórmulas. | Claude |
| 03/12/2026 | 1.1 | Correções da revisão de segurança. (1) A simulação monta a definição de rascunho e de substituída DENTRO da porta de cálculo (semáforos por tenant e global; `ConfiguratorCalculator.CalculateAsync` com função de preparo) e agora cacheia essas montagens pela chave `tenant:revisionId:version(xmin):EngineVersion`, que muda a cada gravação; o prazo de 500 ms continua só no motor, a montagem sem acerto fica protegida pela porta. (2) "Copiar a lista" neutraliza também célula que começa com aspas. (3) Premissa registrada: a definição liberada em cache resolve `ITEM("código")` na montagem e não percebe a inativação ou a troca do item; por isso toda entrada do cache expira em 10 min (`Configurator:Cache:Expiration`), limitando o atraso. | Claude |
