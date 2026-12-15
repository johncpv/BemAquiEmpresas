# CFG-02c — Promover cenário a caso de teste, trava na liberação e conferência na troca de versão do motor

| Campo | Valor |
|---|---|
| ID | CFG-02c |
| Título | O cenário do Simular (Entrega 1) pode ser promovido a **caso de teste**: passa a ter resultado esperado completo e conferido, e a revisão só é liberada com todos os casos passando. Mais o job por tenant que roda os casos dos configuradores liberados quando a versão do motor muda |
| Tamanho | M |
| Entrega | 2 |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §4, §4.2 e §9.2 · [Revisão](../produto/configurador/05-revisao.md) §2 (E-3), §5 (A-1) e §6 (M-7) · [Telas](../produto/configurador/04-telas.md) §3 e §4 · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) §5 e §8 |
| Dependências | Entrega 1, em especial a CFG-02b (cenários, lista esperada, diferença linha a linha, "Rodar todos") e a CFG-01b (liberação) |
| Bloqueia | CFG-E2 |
| Repositórios | ERP |
| Ordem | Entrega 2, independente das demais |

## User story
Como **responsável pela Engenharia**, quero **marcar as obras de referência do Simular como casos de teste, com a lista de materiais que eu sei que está certa, e que o sistema confira todas antes de liberar uma revisão**, para **mudar uma regra sem medo de estragar, sem perceber, o cálculo das outras obras**.

## Contexto (conferido no código em 02/12/2026)
- O módulo `configurator` ainda não existe no código; esta história parte do que a Entrega 1 entrega: revisão `Draft`/`Released`/`Superseded`, definição como documento jsonb, **cenários** guardados na definição, com respostas e lista esperada opcional, diferença linha a linha e "Rodar todos" **sem trava** (CFG-02b), e a liberação com 2FA recente que exige zero erro (CFG-01b, CFG-02a).
- O padrão de liberação a seguir é o da estrutura padrão: `StandardBomService.ReleaseAsync` valida tudo, troca a liberada anterior para `Superseded` e publica o evento na mesma transação; conflito responde 409.
- **O CI não tem dado de tenant.** "Rodar os casos de teste dos tenants no CI" não é possível (revisão, arquitetura 9). O que existe para rodar algo por tenant é job Hangfire com `tenantId` (regra do `CLAUDE.md`), que abre o escopo do tenant e confere o módulo liberado antes de rodar.
- O deploy roda o `migrator` antes de subir a API (catálogo e todos os tenants).

## Glossário
- **Cenário:** respostas com nome e lista esperada opcional (CFG-02b). Não trava nada.
- **Caso de teste:** cenário **promovido**: tem o resultado esperado completo (produto, linhas e pendências), conferido por uma pessoa, e entra na trava da liberação.
- **Conferência do motor:** a execução dos casos de teste das revisões liberadas quando `engine_version` muda.

## Critérios de aceite

### Promover
1. **Dado** um cenário num rascunho e `configurator.edit`, **quando** clico "Promover a caso de teste", **então** o sistema calcula o cenário, mostra o resultado (produto, linhas com quantidade a 4 casas decimais e pendências) ao lado da lista esperada colada, se houver, com a diferença, e pede a confirmação "Conferi esta lista". Confirmado, o cenário ganha `isTestCase = true`, o **resultado esperado completo** e quem conferiu e quando (teste: integração).
2. **Dado** um cenário com diferença entre a lista colada e o calculado, **quando** promovo, **então** escolho explicitamente qual vale como esperado ("a lista que colei" ou "o resultado calculado agora"); não há promoção silenciosa (teste: integração).
3. **Dado** um caso de teste, **quando** clico "Gravar o resultado atual como esperado", **então** o sistema mostra antes a diferença entre o esperado gravado e o calculado agora e só troca depois da confirmação; a troca fica na auditoria (resumo: caso, quantas linhas mudaram, hash anterior e novo) (teste: integração, auditoria).
4. **Dado** um caso de teste, **quando** uso "Voltar a cenário", **então** ele deixa de travar a liberação e mantém respostas e lista; fica na auditoria.
5. **[D-24]** **Dado** um caso cujo esperado inclui **pendência** numa linha (por exemplo, "Fora das regras" acima do limite da tabela), **então** o caso passa quando a pendência aparece na mesma linha com o mesmo tipo; pendência esperada é parte legítima do resultado.

### Execução
6. **Dado** uma revisão com casos, **quando** clico "Rodar todos" (ou "Rodar" num caso), **então** cada caso roda com o motor na revisão gravada, sem gravar memorial, e mostra **Passou** ou **Falhou**; a comparação é item a item (pelo id), com quantidade a 4 casas decimais, e considera produto, linhas e pendências (teste: unidade do comparador, com linha a mais, a menos, item trocado, quantidade diferente e pendência diferente). O comparador é o da CFG-02b, estendido a produto e pendências.
7. **Dado** um caso que falhou, **quando** abro o detalhe, **então** vejo a diferença linha a linha (Esperado, Calculado, Diferença, com a situação em texto) e o "Por quê?" da linha calculada (reuso da CFG-02b).
8. **Dado** uma pergunta removida ou com tipo trocado depois de o caso ser gravado, **quando** o caso roda, **então** ele falha com a mensagem "As respostas deste caso não servem mais para as perguntas atuais" e aponta a pergunta, em vez de erro genérico (teste: unidade).

### Trava na liberação
9. **Dado** um rascunho com algum caso de teste falhando, ou **sem nenhum caso de teste**, **quando** tento liberar, **então** recebo 422 `test_cases_failing` (ou `test_cases_missing`) com a lista dos casos, e nada muda. Cenários não promovidos não contam (teste: integração). A partir desta história vale o item 5.2 da ADR 0059.
10. **Dado** um rascunho com todos os casos passando, **quando** libero (com `configurator.approve` e 2FA recente), **então** os casos rodam de novo **dentro da liberação** (o resultado mostrado na tela não é aceito do cliente), passando pelos semáforos de cálculo, e a revisão guarda quantos casos passaram (teste: integração, com um caso alterado entre a tela e a liberação).
11. **Dado** "Revisar" numa revisão liberada, **quando** o rascunho da próxima nasce, **então** cenários e casos de teste são copiados junto, com os ids (já é assim desde a CFG-02b; teste de regressão).
12. **[Regressão]** **Dado** um configurador liberado na Entrega 1, sem casos de teste, **quando** esta história sobe, **então** a revisão liberada continua valendo e calculando; a exigência vale para a **próxima** liberação, e a tela avisa "Esta revisão foi liberada sem casos de teste", com o atalho "Promover cenários" (teste: integração sobre revisão criada antes).

### Conferência na troca de versão do motor (M-7)
13. **Dado** um deploy que sobe `engine_version` (constante do motor maior que a gravada em `catalog` como última conferida), **quando** a API sobe, **então** é enfileirado **um job por tenant com o módulo `configurator` liberado** (`ConfiguratorEngineCheckJob(tenantId, fromVersion, toVersion)`), que abre o escopo do tenant, confere o módulo e roda os casos de teste das revisões **liberadas vigentes**. Sem mudança de versão, nenhum job é enfileirado (teste: integração com dois tenants, um com o módulo e um sem).
14. **Dado** o job, **quando** termina, **então** grava um relatório por configurador (casos que passaram, que falharam e a diferença resumida) em `configurator.engine_checks` e, se houver falha, avisa quem tem `configurator.approve` no tenant ("O cálculo de 2 casos de teste mudou com a atualização do sistema"), com o atalho para o relatório. O job **não** recalcula memorial gravado, **não** altera revisão e **não** bloqueia o deploy.
15. **Dado** o job, **então** respeita os semáforos de cálculo por tenant e global, é idempotente por `(tenantId, toVersion)` e pode ser reexecutado pelo relatório ("Rodar de novo"), com `configurator.edit`.
16. **Dado** a suíte do produto, **então** o que roda no CI são os casos do exemplo fictício "Portão sob medida" contra a semântica congelada da versão do motor (`EngineV1SemanticsTests`, CFG-01a); nenhum caso de tenant entra no repositório.

### Segurança e padrão
17. **[Segurança]** Casos e resultados não levam custo; ler exige `configurator.view`, promover, alterar e rodar `configurator.edit`; caso de revisão de outro configurador ou inexistente responde 404 `test_case_not_found`. "Rodar todos" tem limite de uso por usuário (o da CFG-02b) e passa pelos semáforos, porque dispara até 100 cálculos; o relatório do job só é lido com `configurator.view` (teste: integração do limite e do 404).
18. Lista de cenários e casos com estados de carregando, vazio ("Nenhum caso de teste. Promova os cenários das obras de referência para liberar com segurança.", com "Ver cenários") e erro; abaixo de tablet, só leitura; ajuda `configurador-modelo-casos-de-teste.md` e `<Dica>` em "caso de teste", "cenário" e "resultado esperado"; depois de "Rodar todos" com tudo passando, o próximo passo é "Liberar revisão". O passo 4 do roteiro de montagem passa a "N de M casos de teste passando".

## Regras de negócio e técnicas
- **Sem tabela para os casos:** o caso de teste é o cenário da definição com a marca `isTestCase`, o esperado completo e a conferência (A-1). A exportação (CFG-02e) já leva os cenários; a marca entra no arquivo de forma aditiva (`formatVersion` não sobe).
- O esperado guarda o **id** do item; a tela mostra código e nome atuais.
- Um caso passa quando produto, conjunto de linhas (item e quantidade) e pendências são iguais. Perda %, grupo e explicação não entram na comparação.
- A execução reusa o cálculo do Simular; nenhum caminho novo de cálculo.
- **Política da versão do motor:** a semântica de cada `engine_version` é congelada; mudar resultado para as mesmas entradas sobe a versão; cada memorial guarda a versão com que foi calculado e nunca é recalculado pelo job.

## O que muda
- **Documento:** os cenários ganham `isTestCase`, `expected` (produto, linhas, pendências), `checkedBy`, `checkedAt` (sem migration).
- **Tabela nova** `configurator.engine_checks` (tenant implícito pelo banco: configurator_id, revision_id, from_version, to_version, passed, failed, summary jsonb, ran_at) e `configurator_revisions.test_cases_passed` (int, anulável). Coluna nova no catálogo ou em parâmetro do módulo para a última versão conferida. Migration só aditiva.
- **Endpoints** no grupo do módulo: promover, voltar a cenário, aceitar o atual como esperado, relatório da conferência, rodar de novo.
- **Job:** `ConfiguratorEngineCheckJob`, sempre com `tenantId`.
- **Liberação** (CFG-01b) passa a chamar o executor.

## Telas e estados
Lista de cenários do Simular com o chip "Caso de teste" e as ações "Promover a caso de teste" e "Voltar a cenário" ([Telas](../produto/configurador/04-telas.md) §3 e §4). Relatório "Conferência da atualização" no editor, quando houver.

## Plano de testes
- **Unidade:** comparador estendido (produto e pendências), promoção com escolha do esperado, respostas obsoletas, idempotência do job.
- **Integração (Testcontainers):** promover, aceitar o atual, voltar a cenário, rodar, travar e liberar, copiar no "Revisar", regressão da revisão sem casos; job por tenant (com e sem o módulo, com e sem mudança de versão, relatório, aviso, sem alterar memorial).
- **Vitest:** diálogo de promoção, chip e passo do roteiro.
- Dados de teste fictícios ("Portão sob medida"); nada do tenant piloto.

## Fora do escopo
Cenários, lista esperada colada, diferença linha a linha e "Rodar todos" (já na Entrega 1, CFG-02b). Importar e exportar (Entrega 1, CFG-02e). Rodar casos contra a revisão liberada de outro ambiente. Recalcular memoriais antigos numa versão nova do motor. E2E (CFG-E2).

## Pontos em aberto
- **Tolerância numérica.** Premissa: igualdade exata a 4 casas decimais, sem tolerância configurável (o motor é decimal, com a normalização de 12 casas da versão 1).
- **Trava sempre ou parâmetro do tenant.** Premissa: a trava vale sempre; quem não quer manter gabarito promove ao menos um cenário. Se o PO preferir, vira parâmetro do tenant.
- **Onde fica "a última versão do motor conferida":** premissa de um parâmetro por tenant no próprio schema do módulo (o job grava ao terminar); evita coluna no catálogo.
- **Disparo do job:** premissa de que a API enfileira na subida, comparando a constante do motor com o parâmetro; alternativa é o `migrator` enfileirar. A história decide conferindo o runbook de deploy.

## Premissas adotadas na implementação (05/12/2026)
Onde a história deixava margem, valeu a premissa mais conservadora:
- **Onde mora o esperado.** O campo `expected` do cenário continua sendo a lista colada da CFG-02b (só linhas). O resultado esperado completo do caso vai em campos novos do cenário: `isTestCase`, `testExpected` (produto, linhas por item com quantidade a 4 casas ou pendência, e pendências sem item), `checkedBy` e `checkedAt`. São campos do servidor: o que o cliente manda neles ao salvar é descartado e o gravado volta (um "Salvar" da tela não promove nem despromove).
- **Promoção calculada no servidor.** A tela só mostra a prévia (`POST …/test-cases/run` com o id do cenário) e devolve a **assinatura** do calculado que a pessoa viu; o servidor recalcula ao promover ou gravar o atual e responde 409 `test_case_result_changed` se a assinatura não bate. Com lista colada igual ao calculado, a fonte é opcional; com diferença, a fonte (`pasted` ou `calculated`) é obrigatória (422). Com a lista colada valendo, o produto esperado é o calculado e o caso não tem pendência esperada (quem colou a lista disse o que espera).
- **Exportar e importar.** A marca de caso de teste **não** entra no arquivo da CFG-02e nesta história: o importado volta como cenário (um arquivo de fora não planta resultado "conferido"). A decisão de levar a marca aditivamente fica para a CFG-02e/E2, com a assinatura de quem conferiu.
- **Trava sempre.** Sem parâmetro do tenant: a liberação exige ao menos um caso e nenhum falhando (422 `test_cases_missing` e `test_cases_failing`, com a lista em `errors.testCases`). A conferência de `release-preview` só avisa que falta caso; quem roda os casos é a liberação.
- **Última versão do motor conferida.** Tabela de uma linha por tenant (`configurator.engine_check_state`), sem coluna no catálogo. O disparo é um recorrente global (`configurator-engine-check`, 04:20 e na subida da API) que enfileira um `ConfiguratorEngineCheckJob(tenantId, ToVersion)` por tenant com o módulo liberado e a versão ainda não conferida; sem mudança de versão, nada é enfileirado. O `fromVersion` é lido do estado do tenant dentro do job, e não passado como argumento (o recorrente não abre o banco do tenant para montar o argumento).
- **"Rodar de novo".** `POST …/engine-checks/rerun` roda na hora, só para a revisão liberada do configurador, com a cota do Simular e os semáforos de cálculo; troca o relatório da mesma versão (um por revisão e versão do motor).
- **Porta de cálculo cheia.** No job, interrompe e deixa o Hangfire tentar de novo (a marca de versão só avança ao terminar); na liberação e no "Rodar", devolve 429 `calculation_busy` e nada parcial.
- **Testes existentes.** Todo teste de integração que liberava revisão ganhou um cenário e a promoção antes de liberar (`CaseSupport`); nenhum caminho de liberação sem caso foi deixado no produto.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§9.2) e da ADR 0059. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): cenários, lista esperada, diferença linha a linha e "Rodar todos" foram para a Entrega 1, na CFG-02b (E-3); esta história passa a "promover cenário a caso de teste e travar a liberação", com o caso de teste morando na definição jsonb, sem tabela própria (A-1); entra o job por tenant que roda os casos das revisões liberadas quando `engine_version` muda, com relatório e aviso, sem recalcular memorial e sem bloquear o deploy, já que o CI não tem dado de tenant (M-7); a liberação que roda os casos exige 2FA recente pela CFG-01b (E-1) e passa pelos semáforos de cálculo (M-6); pendência esperada conta como resultado legítimo (D-24); vocabulário da revisão §4 ("memorial", "casas decimais", "Fora das regras"). | Claude |
| 05/12/2026 | 1.0 | Implementação: casos de teste na definição, comparador com produto e pendências, promover/voltar/gravar o atual, trava na liberação, conferência por tenant na troca de versão do motor, relatório e ajuda. Premissas registradas acima. | Claude |
