# CFG-04b — Revisão do memorial depois da visita técnica e aviso de aditivo

| Campo | Valor |
|---|---|
| ID | CFG-04b |
| Título | "Revisar depois da visita técnica" a partir do projeto, com a comparação contra o que foi vendido; mudança no que foi vendido avisa o Comercial que pede aditivo e nunca altera o contrato; a BOM já criada é avisada da revisão nova |
| Tamanho | M |
| Entrega | 2 |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §5.1, §5.4 e §9.2 · [revisão](../produto/configurador/05-revisao.md) §4, §5 (A-4, A-12), §7 (S-4, S-5) · [Modelo de dados](../produto/configurador/02-modelo-de-dados.md) §2.2 e §5 (`ConfigurationRevised`) · [Telas](../produto/configurador/04-telas.md) §7 e §8 · COM-07 (aditivo de contrato) |
| Dependências | Entrega 1 (em especial CFG-03a, CFG-03d e CFG-04a) |
| Bloqueia | CFG-E2 |
| Repositórios | ERP |
| Ordem | Entrega 2, independente das demais |

> **Texto de tela.** No código o nome continua `configuration`. Na interface vale o vocabulário da revisão §4 ("Memorial de cálculo", "Muda o que foi vendido").

## User story
Como **engenheiro**, quero **refazer o memorial de uma obra com as medidas da visita técnica, sem mexer no que foi vendido**, para **a BOM sair com os números reais e o Comercial ser avisado quando a mudança altera o contrato**.

## Contexto (conferido no código em 02/12/2026)
- O contrato guarda um `snapshot` jsonb congelado na aprovação (`[AuditOnCreateOnly]`); ele só muda por aditivo.
- O aditivo (COM-07) é criado em `POST /contracts/{contractId}/amendments` como rascunho e segue submeter, aprovar ou rejeitar (`CommercialEndpoints.Amendments.cs`). Não há criação automática de aditivo em nenhum fluxo.
- A BOM da OS liberada nunca é editada: muda por "Revisar", que cria o rascunho da próxima (ENG-02).
- **O que a Entrega 1 já entrega (ponto de partida desta história, revisão S-5 e A-4):**
  - o snapshot do contrato guarda `rootId`, `revision`, `resultHash` e `validatedHash` do memorial vendido, com a especificação (CFG-03d);
  - o memorial tem raiz estável, `project_id` e `project_item_id` (CFG-03a, CFG-03d);
  - "Revisar memorial" simples: copia as respostas, recalcula com a revisão liberada vigente do configurador e cria a revisão seguinte na mesma raiz (CFG-03a CA 32);
  - depois do contrato, mudar resposta marcada "muda o que foi vendido" exige `configurator.approve` e marca a revisão com `commercial_changed` (CFG-04a CA 13);
  - a aba BOM compara o memorial validado vigente com o vendido e avisa quando diferem, **antes** de criar a BOM (CFG-04a CA 12).
- O que falta, e é esta história: o fluxo guiado a partir do projeto, a comparação linha a linha, o aviso ao Comercial com o atalho para o aditivo, e o que fazer com a BOM **já criada**.

## Critérios de aceite

### Revisar a partir do projeto
1. **Dado** um projeto com memorial validado e `configurator.approve`, **quando** clico "Revisar depois da visita técnica" no bloco "Especificação" do Projeto 360, **então** nasce a revisão N+1 (mesma raiz e mesmo número) em sugestão, com as respostas copiadas, e a tela abre nas perguntas de Engenharia marcadas "Estimado"; a revisão N continua valendo até a nova ser validada (teste: integração).
2. **Dado** a revisão calculada, **quando** vejo a tela, **então** ela mostra lado a lado o que mudou **em relação ao memorial vendido** (o do snapshot do contrato) e em relação à revisão anterior: respostas, especificação e lista de materiais (linhas novas, removidas e com quantidade diferente) (teste: unidade do comparador; Vitest).
3. **Dado** a revisão validada (`configurator.approve`, 2FA recente como na Entrega 1), **quando** a validação grava, **então** a revisão anterior fica `Superseded`, a nova fica vigente e o evento `ConfigurationRevised(RootId, ConfigurationId, PreviousId, CommercialChanged, ProjectId, ProjectItemId)` vai para o outbox (teste: integração).
4. **Dado** que o configurador tem revisão liberada mais nova que a usada na venda, **quando** a revisão do memorial é calculada, **então** ela usa **sempre as regras atuais** (revisão S-4), e a comparação separa o que mudou por causa das respostas do que mudou por causa das regras ("Regras do configurador: rev. N → rev. M") (teste: integração).

### Aviso de aditivo
5. **Dado** uma revisão com `commercial_changed`, **quando** ela é calculada, **então** a tela mostra **"Esta mudança altera o que foi vendido"** com a lista (pergunta, valor vendido, valor novo) e o botão "Criar aditivo"; a validação continua permitida, mas pede a confirmação "Sei que esta mudança pede aditivo" (teste: integração).
6. **[Segurança]** **Dado** qualquer revisão de memorial, **quando** ela é gravada ou validada, **então** o contrato, o snapshot, os marcos e os títulos **não mudam**; o sistema nunca cria nem aprova aditivo sozinho (teste: integração que compara contrato, marcos e recebíveis antes e depois).
7. **Dado** `CommercialChanged`, **quando** o Comercial consome o evento, **então** o Projeto 360 mostra a faixa "O memorial mudou o que foi vendido. Aditivo pendente." até existir um aditivo aprovado criado depois da revisão, e o gerente do projeto recebe a notificação (teste: integração do consumidor).
8. **Dado** "Criar aditivo" e a permissão que o COM-07 já exige, **quando** clico, **então** abre o rascunho do aditivo com a descrição preenchida com as mudanças comerciais; valor e prazo ficam para a pessoa informar (teste: integração; quem não tem a permissão não vê o botão).
9. **Dado** uma revisão que só muda perguntas de Engenharia, **quando** é validada, **então** não há aviso de aditivo, e a diferença de custo aparece no orçado × realizado do projeto pelo caminho de sempre (teste: integração).

### BOM já criada
10. **Dado** uma BOM em rascunho criada da revisão anterior, **quando** a nova revisão é validada, **então** a aba BOM mostra "Há uma revisão mais nova do memorial" com "Comparar" e "Atualizar o rascunho", que substitui as linhas depois da confirmação (teste: integração).
11. **Dado** uma BOM **liberada** criada da revisão anterior, **quando** a nova revisão é validada, **então** nada muda na BOM; a aba oferece "Revisar a BOM pelo memorial rev. N+1", que cria o rascunho da próxima revisão da BOM (ENG-02), e quem tem `engineering.edit` recebe o aviso (teste: integração).

### Padrão
12. **[Segurança]** Revisar memorial com projeto exige `configurator.approve` e acesso ao projeto; memorial de outro projeto ou inexistente responde 404; a comparação não leva custo, e a diferença de custo só aparece para quem tem `projects.view_cost`, calculada no Comercial (teste: integração).
13. **[Regressão]** Com o módulo desligado, o Projeto 360, o aditivo e a aba BOM são os de hoje (teste: integração do retrato do projeto).
14. Ajuda atualizada (`configurador-memorial.md`, `comercial-projeto.md`, `producao-os-bom.md`); `<Dica>` em "muda o que foi vendido"; estados de carregando e erro na comparação; próximos passos depois de validar: "Criar aditivo" (quando couber) e "Atualizar a BOM". O campo "Muda o que foi vendido" da pergunta, oculto na tela desde a Entrega 1 (revisão E-7), **passa a aparecer** no editor do configurador (teste: cobertura de ajuda; Vitest).

## Regras de negócio e técnicas
- "Muda o que foi vendido" é atributo da pergunta no configurador (`is_commercial`), dado do tenant.
- A comparação é sempre com o **memorial vendido** (snapshot do contrato), e não só com a revisão anterior, para o aviso não sumir depois de duas revisões.
- **Composição no front (A-12):** a tela do memorial lê o vendido pelo Comercial e o vigente pelo Configurador; o Configurador não referencia o Comercial. O consumidor do `ConfigurationRevised` fica no Comercial (`Commercial.Application → Configurator.Contracts`, referência que já existe).
- A faixa do projeto é calculada na leitura (existe aditivo aprovado depois de `validated_at` da revisão?), sem coluna de estado.

## O que muda
- **Sem coluna nova:** `commercial_changed` já existe desde a CFG-04a.
- Evento `ConfigurationRevised`; consumidor no Comercial; ação "Revisar depois da visita técnica" no Projeto 360; comparador de revisões; avisos na aba BOM.

## Telas e estados
Projeto 360 (bloco "Especificação"), memorial (comparação) e aba BOM ([Telas](../produto/configurador/04-telas.md) §7 e §8).

## Plano de testes
- **Unidade:** comparador de revisões do memorial, separação resposta × regra, detecção de mudança comercial contra o vendido.
- **Integração (Testcontainers):** revisar pelo projeto, validar, evento, consumidor, contrato intocado, BOM em rascunho e liberada, regressão com o módulo desligado.
- **Vitest:** tela de comparação.

## Fora do escopo
Calcular o valor do aditivo pela diferença de custo. Revisão de memorial de orçamento ainda não aprovado (ali se reconfigura, Entrega 1). Escolher "regras da venda" em vez das atuais (descartado pela revisão S-4). Bloquear a BOM até o aditivo ser aprovado (ver ponto em aberto). E2E (CFG-E2).

## Pontos em aberto
- **Bloquear a liberação da BOM enquanto houver aditivo pendente?** Premissa: não; só avisa. Travar a fábrica por pendência comercial é regra do tenant e pode virar parâmetro depois.
- **Permissão de "Criar aditivo".** Premissa: a mesma do COM-07 hoje; conferir o código da ação na implementação.

## Implementação (05/12/2026): decisões e adaptações
Premissas conservadoras, sem decisão pendente do PO:
- **Bloquear a liberação da BOM com aditivo pendente:** não; só avisa (premissa do ponto em aberto).
- **Permissão de "Criar aditivo":** a do COM-07 hoje, `projects.edit` com contrato ativo; o botão só aparece para quem a tem.
- **CA 1:** "Revisar depois da visita técnica" usa a rota de sempre (`POST /configurator/configurations/{id}/revise`, `configurator.approve`). Para memorial ligado a projeto, a rota passou a exigir também `projects.view` e que o item seja daquele projeto ativo (senão 404, sem distinguir memorial de outro projeto de inexistente) e deixou de ser travada por "orçamento não está em rascunho" (o orçamento aprovado já não é o dono do memorial). "Abre nas perguntas de Engenharia marcadas Estimado" ficou como a nota "Informe as medidas da visita técnica" no topo da revisão, com o atalho **Recalcular**.
- **CA 2 e 4:** `GET /configurator/configurations/{id}/compare[?revision=N]` compara com outra revisão da mesma raiz (padrão: a de onde nasceu). A tela compõe o vendido pelo contrato (A-12): o Configurador não conhece o Comercial. Se o vigente é de outra raiz que o vendido (memorial novo pelo projeto), só a comparação com a anterior existe; a lista lado a lado do vendido segue como na aba BOM.
- **CA 3:** `ConfigurationRevised` sai quando a validação substitui uma revisão da mesma raiz.
- **CA 5:** a confirmação "Sei que esta mudança pede aditivo" é exigida na tela (a prévia da validação traz `amendmentWarning`); o servidor não a exige, para não quebrar a validação da CFG-04a e de chamadas diretas. A marca `commercial_changed` continua a da cadeia de revisões (CFG-04a, I-1): depois de um aditivo aprovado, uma revisão só de Engenharia herda a marca e o aviso volta a pedir confirmação (falso positivo conservador, nunca falso negativo).
- **CA 7:** a faixa é calculada na leitura (`GET /projects/{id}/specification`: marca do vigente e aditivo aprovado criado depois da validação), sem coluna; o consumidor do evento só notifica o gerente do projeto (chave de aviso curta).
- **CA 9 e 12 (custo):** a diferença de custo segue o caminho de sempre (orçado x realizado); a comparação e o bloco não levam custo e **não foi criado** um cálculo de diferença de custo no Comercial (fica para quando houver custo por revisão de memorial).
- **CA 10 e 11:** na aba BOM, "Atualizar o rascunho" reaproveita "Copiar do memorial"; "Revisar a BOM pelo memorial" encadeia o "Revisar BOM" (ENG-02) e a cópia do memorial. A Engenharia notifica quem tem `engineering.edit` quando a BOM liberada veio de revisão anterior.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§5.4, §9.2) e do COM-07. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a história passa a partir do que a Entrega 1 já entrega (snapshot com o memorial vendido, raiz estável, `commercial_changed` e aviso na aba BOM: S-5, A-4); revisar com projeto exige `configurator.approve`; a revisão usa sempre as regras atuais e a escolha "regras da venda" saiu, com a coluna `rules_choice` (S-4); comparação composta no front (A-12); o campo "Muda o que foi vendido" volta a aparecer no editor (E-7); vocabulário de tela (§4). | Claude |
| 05/12/2026 | 0.3 | Implementada: comparador, rota de comparação, evento, consumidores do Comercial e da Engenharia, bloco Especificação do Projeto 360, avisos na aba BOM, ajuda e testes. | Claude |
| 05/12/2026 | 0.4 | Revisão em lote: a checagem de acesso ao projeto (`projects.view` e item ativo do projeto, 404) vale em todas as rotas que passam pelo `QuoteGuardAsync` (recalcular, cancelar, revisar) e no `GET /configurations/{id}/compare` quando o memorial (ou a outra revisão) é de projeto. Ajustar linha, definir produto, pedir validação e validar seguem sem essa checagem, como na main. | Claude |
