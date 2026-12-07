# CFG-E2 — Fechamento da Entrega 2

| Campo | Valor |
|---|---|
| ID | CFG-E2 |
| Título | E2E dos fluxos novos da Entrega 2, rodada completa do CI, revisão da ajuda e do "Pergunte ao BemAqui", ADR 0059 atualizada e roteiro de implantação |
| Tamanho | P |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §9.2 · `CLAUDE.md` ("E2E é por feature, não por story"; rodada completa antes do deploy do marco) · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) §8 · [Revisão](../produto/configurador/05-revisao.md) §2 (E-1 a E-5), M-7 e A-13 |
| Dependências | CFG-02c, CFG-02d, CFG-03c, CFG-04b, CFG-04c, CFG-05a, CFG-05b, CFG-06 (as que tiverem entrado; ver CA 1). A CFG-05b Parte B só entra com a ADR dela aceita |
| Bloqueia | Deploy da Entrega 2 |
| Repositórios | ERP |
| Ordem | Última da Entrega 2 |

## User story
Como **PO**, quero **a Entrega 2 provada de ponta a ponta antes de ir para os clientes**, para **ligar as novidades sem quebrar quem já usa a Entrega 1 nem quem não usa o configurador**.

## Contexto (conferido no código em 02/12/2026)
- A regra do repositório é E2E por feature: a história prova os critérios com unidade, integração e Vitest; o Playwright é escrito no fechamento, um por fluxo principal, e a rodada completa do CI (`workflow_dispatch`: E2E e carga) precisa estar verde antes do deploy.
- A Entrega 1 fecha com a CFG-E1, que já deixa o E2E do fluxo principal (configurar, validar, BOM em rascunho).
- **Saíram da Entrega 2 para a Entrega 1 na revisão independente** e já chegam provados pela CFG-E1: o 2FA no ato em liberar a revisão e em validar o memorial (E-1), importar e exportar o configurador com o exemplo genérico (E-2, CFG-02e), os cenários salvos no Simular com "Colar a lista esperada" (E-3), "Marcar como validado" da constante técnica (E-4) e "Pedir validação" como marcação com o filtro "Pedidas" (E-5). Esta história não os testa de novo; só confere que não regrediram (CA 4).
- **O que ficou na Entrega 2:** promover cenário a caso de teste com trava na liberação e o job por tenant no deploy (CFG-02c), editor avançado e comparar revisões (CFG-02d), fila na Minha pauta e avisos de validação (CFG-03c), revisão do memorial depois da visita com aviso de aditivo (CFG-04b), checklist de Qualidade (CFG-04c), fabricado × comprado (CFG-05a), estrutura de componente e OS dos conjuntos (CFG-05b) e roteiro pelo memorial (CFG-06).
- As histórias da Entrega 2 são independentes e podem ser priorizadas uma a uma (plano §9.2): esta história fecha o conjunto que de fato entrou.

## Critérios de aceite

1. **Dado** a lista de histórias da Entrega 2 concluídas, **quando** esta história começa, **então** o escopo do fechamento é registrado no Change Log (quais entraram e quais ficaram para depois), e os critérios abaixo valem só para as que entraram.
2. **E2E, um por fluxo principal** (Playwright, em tenant de teste com o módulo ligado e um configurador de exemplo genérico e fictício):
   - promover um cenário do Simular a caso de teste, quebrar uma regra, ver a liberação travada, corrigir e liberar (CFG-02c);
   - editar uma fórmula livre no editor avançado, ver o erro na posição e comparar a revisão com a anterior (CFG-02d);
   - pedir validação pelo orçamento, ver o memorial na Minha pauta de quem valida, validar e ver o aviso de volta (CFG-03c);
   - revisar o memorial depois da visita, ver o aviso de aditivo e atualizar o rascunho da BOM (CFG-04b);
   - criar a OS de item com memorial validado e ver o checklist "Conforme contrato" e o roteiro ajustado (CFG-04c, CFG-06);
   - marcar um item como Fabricado, ver o aviso ao comprador, liberar a BOM e ver a solicitação de compra sem ele (CFG-05a); com a CFG-05b Parte B dentro do escopo, gerar a OS do conjunto.
3. **[Regressão] Dado** um tenant **sem** o módulo `configurator` e sem item marcado Fabricado, **quando** o E2E de regressão roda o fluxo da Fábrica (orçamento, contrato, OS, BOM, compra), **então** o resultado é o de antes da Entrega 2 (teste: E2E existente da Fábrica, sem alteração de expectativa).
4. **[Regressão] Dado** um configurador liberado na Entrega 1, **quando** a Entrega 2 sobe, **então** ele continua calculando com o mesmo `result_hash` para as entradas do E2E da CFG-E1, e os fluxos que vieram para a Entrega 1 (2FA no ato, importar o exemplo, cenários, "Pedir validação") seguem verdes (teste: E2E da CFG-E1 sem alteração).
5. **Dado** a rodada completa do CI (`workflow_dispatch`), **quando** ela roda na branch de fechamento, **então** unidade, integração, arquitetura, cobertura da ajuda, E2E e carga estão verdes; teste instável encontrado é corrigido ou registrado com causa, não silenciado.
6. **Carga:** um teste marcado `[Trait(LoadTest.Trait, LoadTest.Value)]` roda "Rodar todos" com 100 casos num configurador no limite (300 cálculos, 500 regras de material, tabela de 2.000 linhas) e o job de casos de teste por tenant (revisão M-7), com o tempo registrado; cada cálculo fica dentro do teto de 500 ms da revisão M-6. A carga da importação é da CFG-E1.
7. **[Segurança]** Revisão de segurança por agente independente sobre o conjunto da Entrega 2, com atenção a: o job por tenant de casos de teste (CFG-02c: recebe `tenantId`, confere o módulo liberado, não recalcula memorial gravado), avisos e Minha pauta sem vazar custo nem explicação (CFG-03c), contrato intocado na revisão pós-visita (CFG-04b), geração de OS com dados vindos do servidor (CFG-05b), a ação em lote do item com aviso ao comprador (CFG-05a, revisão S-11) e o contrato de roteiro que confere o item do projeto (CFG-06). Achados altos e médios corrigidos antes do merge; os demais registrados.
8. **Ajuda:** toda rota e aba novas têm ajuda (o teste de cobertura passa), o "Pergunte ao BemAqui" responde, citando a fonte, a seis perguntas de conferência (uma por fluxo do CA 2), a referência das funções na ajuda bate com a lista do motor, e os textos usam o vocabulário da revisão §4 (Memorial de cálculo, Constante técnica, Regras de material, "Depende da Engenharia").
9. **Documentação:** ADR 0059 atualizada (a trava de liberação por caso de teste, item 5.2, passa a valer, com a data; o 2FA no ato, item 6.2, e o adendo à ADR 0008 já valem desde a Entrega 1), ADR da CFG-05b Parte B aceita se ela entrou, `docs/03-modelo-dados.md` e `docs/04-fluxos-estados.md` com as tabelas, colunas e estados novos, e as histórias marcadas no backlog.
10. **Roteiro de implantação** em `docs/operacao/`: ordem (migration antes do código, pelo `migrator`), o que conferir depois do deploy (configurador da Entrega 1 calculando igual, solicitações de compra iguais), como ligar cada novidade no tenant (promover os cenários a casos de teste antes de a trava valer para a próxima liberação; marcar os itens Fabricados em lote, avisando Compras antes) e como desfazer.

## Regras de negócio e técnicas
- Os dados dos E2E são fictícios e genéricos (por exemplo, um "Portão sob medida"), criados pelo próprio teste. Nada do tenant piloto em teste, seed ou código.
- Nenhum E2E roda contra tenant real.
- O gabarito do tenant piloto está fora do repositório (revisão §9). Ele entra como cenários na Entrega 1 e é promovido a casos de teste **pelo próprio tenant, na tela**, depois do deploy.

## O que muda
Só testes, ajuda e documentação. Nenhuma tabela ou rota nova.

## Telas e estados
Nenhuma tela nova.

## Plano de testes
É o conteúdo da história: E2E (CA 2 a 4), rodada completa (CA 5), carga (CA 6) e revisão de segurança (CA 7).

## Fora do escopo
Deploy (é do terminal que faz deploy, depois desta história). Carga do configurador do tenant piloto. Treinamento.

## Pontos em aberto
- **Teto de tempo do teste de carga (CA 6).** Por cálculo, 500 ms (revisão M-6). O teto do "Rodar todos" e do job por tenant sai da medição da Entrega 1.
- **Fechamento parcial.** Se a Entrega 2 for liberada em partes, esta história roda uma vez por parte, com o escopo registrado (CA 1).

## Escopo do fechamento (CA 1, 06/12/2026)
Entraram todas as histórias da Entrega 2, já na `main` e no SaaS: **CFG-02c**, **CFG-02d**, **CFG-03c**, **CFG-04b**, **CFG-04c**, **CFG-05a**, **CFG-05b** (Parte A e Parte B, com a ADR 0061 aceita em 06/12/2026) e **CFG-06** (dc017f27). Nenhuma ficou para depois; o fechamento é único (não parcial).

## Como cada CA foi atendido
- **CA 2:** seis cenários Playwright com backend simulado, no padrão da CFG-E1 (`src/Web/e2e/configurator-e2-modelo.spec.ts`: CFG-02c, CFG-02d, CFG-03c; `src/Web/e2e/configurator-e2-fabrica.spec.ts`: CFG-04b, CFG-04c + CFG-06, CFG-05a + CFG-05b Parte B). Dados fictícios ("Portão sob medida", "Folha do portão").
- **CA 3 e 4:** os E2E da Fábrica e da CFG-E1 seguem sem alteração de expectativa. O `mock-api.ts` ganhou só a resposta vazia válida das rotas novas da OS (OS dos conjuntos e roteiro pelo memorial), que derrubavam a página da OS nos specs antigos.
- **CA 5:** rodada completa do CI (`workflow_dispatch`) na branch `feat/cfg-e2-fechamento` (link no PR).
- **CA 6:** `ConfiguratorTestCaseLoadTests` (100 casos, 300 cálculos, 500 regras, tabela de 2.000 linhas): cada cálculo e o p95 abaixo de 500 ms, "Rodar todos" pelo executor e pela rota, liberação e o job por tenant, com os tempos no log do teste.
- **CA 7:** revisão de segurança por agente independente (06/12/2026) sobre os nove commits da Entrega 2. Nenhum achado alto. Médios corrigidos neste PR:
  - **M-1:** "Gravar o resultado atual como esperado" e "Voltar a cenário" passam a exigir `configurator.approve` (antes `edit`): quem muda a regra não troca sozinho o esperado que a liberação confere. A tela só mostra as duas ações para quem aprova.
  - **M-2:** `GET`/`POST /production/production-orders/{id}/memorial-routing` calcula o configurador a cada leitura; ganhou limite de 30 por minuto por usuário e empresa (`production-memorial-routing`).
  - **Baixos registrados (não corrigidos aqui):** B-1 comparar memorial não aplica o filtro de autoria à outra revisão da mesma raiz (quem só tem `configure`; sem custo nem explicação); B-2 "Rodar todos" pela rota sem o orçamento total de 30 s; B-3 a análise da fórmula carrega as linhas de todas as tabelas a cada pausa na digitação; B-4 o job por tenant para no primeiro `calculation_busy` e não avança a marca das outras revisões; B-5 lote de "Como é suprido" sem token de concorrência ligado à prévia; B-6 o relatório do job leva a versão do argumento, não a do binário (cosmético). Conferidos e OK: tenantId e módulo no job, memorial gravado intocado, avisos e pauta sem custo, contrato intocado na revisão pós-visita, OS dos conjuntos com dados do servidor e teto de +20%, roteiro que confere o item do projeto, três camadas e 2FA nas rotas novas.
- **CA 8:** `ConfiguratorHelpAnswerTests`: seis perguntas de conferência, uma por fluxo, citam a ajuda certa entre os trechos da resposta. A referência das funções já é conferida por `EditorRulesTests` (ajuda da fórmula livre × `FormulaCatalog`). Ajudas com exemplo concreto e desenho em texto (casos de teste, revisões, fórmula livre, memoriais, memorial, roteiro, itens).
- **CA 9:** ADR 0059 (§7.3 e §7.5 valendo desde 06/12/2026; §8.2 desde a Entrega 1; §10 com o fechamento), ADR 0061 já aceita, `docs/03` e `docs/04` com as tabelas, colunas, estados e o evento `ConfigurationRevised`, backlog com as sete histórias marcadas.
- **CA 10:** `docs/operacao/configurador-implantacao.md`, seções 9 a 12.

## Decisões (pendentes de confirmação do PO)
- **Teto do job por tenant no teste de carga:** 2 × o orçamento de 30 s do "Rodar todos" (inclui ler e gravar o relatório). A história deixava o teto para depois da medição.
- **2FA no E2E da trava (CFG-02c):** o código é pedido na primeira tentativa de liberar (a que fica travada), porque o 2FA da rota vem antes da regra; a liberação depois da correção usa o 2FA ainda recente. É o comportamento do servidor.
- **"Rodar todos" pela tela não tem orçamento total:** só a liberação e o job aplicam os 30 s. Registrado; não muda nesta história.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§9.2) e das regras de teste do `CLAUDE.md`. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): lista da Entrega 2 atualizada (CFG-02c, 02d, 03c, 04b, 04c, 05a, 05b, 06). Saíram para a Entrega 1: 2FA no ato (**E-1**), importar e exportar (**E-2**, CFG-02e), cenários no Simular (**E-3**), "Marcar como validado" (**E-4**) e "Pedir validação" como marcação (**E-5**). E2E do CA 2 refeitos; carga com o job por tenant (**M-7**) e o teto de 500 ms (**M-6**); CFG-05b Parte B condicionada à ADR (**A-13**); gabarito fora do repositório (**§9**); vocabulário de tela (**§4**). | Claude |
| 06/12/2026 | 1.0 | Implementada: escopo (todas as histórias da Entrega 2), seis E2E, carga dos casos de teste, perguntas de conferência do Pergunte ao BemAqui, ajudas com exemplo, ADR 0059, docs 03 e 04, backlog e roteiro de implantação (seções 9 a 12). Correções de tela achadas pelos E2E: o grupo Conforme contrato visível na OS aberta ainda não iniciada e a comparação do memorial atualizada depois de Recalcular. | Claude |
