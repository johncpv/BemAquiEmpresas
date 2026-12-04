# CFG-E1 — Fechamento da Entrega 1 do configurador

| Campo | Valor |
|---|---|
| ID | CFG-E1 |
| Título | E2E do fluxo principal do configurador com um produto fictício, rodada completa do CI e roteiro de implantação no tenant piloto (liberar o módulo, importar o configurador, conferir o gabarito pelos cenários do Simular e rodar em paralelo com a planilha) |
| Tamanho | P |
| Entrega | 1 |
| Status | Done (implementada em 04/12/2026; falta só a rodada completa do CI, E2E e carga, verde antes do deploy) |
| Requisitos | [Plano do configurador](../produto/configurador/00-plano.md) §8 e §9.1 · [revisão](../produto/configurador/05-revisao.md) §2 (E-1 a E-9), §3.2, §4, §6 (M-6, M-8) e §9 · [gabarito](../produto/configurador/gabarito.md) (só método e cobertura; o completo fica fora do repositório) · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) §7 e §8 · `CLAUDE.md` ("E2E é por feature") · ADR 0046 (módulo fora dos perfis) |
| Dependências | CFG-01a, CFG-01c, CFG-01b, CFG-02a, CFG-02b, CFG-02e, CFG-03a, CFG-03b, CFG-03d, CFG-04a |
| Bloqueia | Implantação no tenant piloto; Entrega 2 |
| Repositórios | ERP |
| Ordem | 11 da Entrega 1 (última) |

> **Texto de tela.** Na interface vale o vocabulário da revisão §4: **Memorial de cálculo**, **Constante técnica**, aba **Regras de material**, **"Depende da Engenharia"**, **"Não pode seguir"**, **"Fora das regras"** e **"Valor não cadastrado"**.

## User story
Como **PO**, quero **a prova de que o configurador funciona de ponta a ponta e um roteiro claro para ligá-lo no primeiro cliente**, para **aposentar a planilha com segurança e sem nada do cliente dentro do código nem do repositório**.

## Contexto (conferido no código em 02/12/2026)
- E2E (Playwright) é por feature: escrito no fechamento do marco, com a rodada completa do CI (`workflow_dispatch`: E2E e carga) verde antes do deploy.
- O módulo `configurator` fica fora de todos os perfis (`BusinessProfileCatalog`), como o `conecta`, e é liberado por exceção manual em `tenant_modules` (ADR 0046). Módulo fora dos perfis fica oculto no menu, na busca e na ajuda.
- **A Entrega 1 tem importação** (CFG-02e, revisão E-2) e traz um exemplo genérico importável, "Portão sob medida", o mesmo dos testes. Tem também **cenários salvos no Simular** com "Colar a lista esperada" (CFG-02b, revisão E-3) e **2FA recente** em liberar revisão e em validar (CFG-01b e CFG-03a, revisão E-1).
- **O repositório está público.** O gabarito completo (lista de materiais do produto do piloto por combinação) é segredo industrial do tenant e **não está no repositório**: fica em `D:\LEVAR-PARA-O-OUTRO-PC\3-Konebras\gabarito-configurador\` (`gabarito.json`, `gabarito-completo.md` e os scripts que o geraram). No repositório, `docs/produto/configurador/gabarito.md` traz só o método, a regra de comparação e a cobertura das combinações (revisão §9).
- Não existe hoje varredura de APIs proibidas no domínio (os testes de arquitetura só barram pacotes no Domain); ela é teste novo da CFG-01a (revisão M-8), conferido aqui.
- Deploy e qualquer mudança em banco são do terminal de deploy, com dump antes.

## Glossário
- **Configurador fictício:** um produto inventado, genérico ("portão sob medida"), usado em E2E, em testes e como exemplo importável. Não tem relação com nenhum cliente.
- **Arquivo do configurador do piloto:** o JSON de importação com as perguntas, constantes, tabelas e regras do tenant piloto. É montado **fora do repositório**, a partir da planilha, e guardado com o gabarito.
- **Gabarito:** combinações de entradas com a lista de materiais esperada, tiradas da planilha do tenant piloto. Não entra em código, seed, teste automatizado nem documento do repositório.
- **Rodada em paralelo:** obra real calculada no sistema e na planilha, lado a lado.

## Critérios de aceite

### E2E (um por fluxo principal, com o configurador fictício)
1. **Montar e liberar.** **Dado** um tenant de teste com o módulo liberado, **quando** a Engenharia usa "Começar por um exemplo", ajusta o configurador "Portão sob medida" pela tela (uma pergunta, uma tabela por faixa, um cálculo e uma regra de material com regras prontas, uma fórmula livre e uma verificação que bloqueia), simula, salva um cenário e libera **informando o código de 2FA**, **então** a revisão fica liberada e o Simular mostra a lista esperada.
2. **Configurar no orçamento.** **Dado** o configurador liberado, **quando** o vendedor cria um orçamento, usa "Configurar", responde e aplica ao item, **então** o item fica com o produto, o preço sugerido e o chip "Sugestão a validar"; **nenhum memorial existe antes de "Aplicar ao item"**; sem `quotes.view_cost` o vendedor não vê a lista de materiais.
3. **Trava.** **Dado** a trava padrão "Antes de enviar", **quando** tento enviar com o memorial não validado, **então** vejo a mensagem da trava e "Pedir validação".
4. **Validar.** **Dado** o memorial na lista "A validar" (filtro "Pedidas"), **quando** o responsável técnico faz um ajuste manual com motivo e valida **com o código de 2FA**, **então** o item do orçamento mostra a faixa "O memorial mudou depois de aplicado"; depois de "Atualizar o item", mostra "Validado por {nome}" e o orçamento é enviado, com o bloco "Especificação técnica" no PDF.
5. **Aprovar e criar a BOM.** **Dado** o orçamento enviado, **quando** é aprovado e a OS nasce, **então** a aba BOM oferece "Criar pelo memorial", a BOM nasce em rascunho com as linhas (a ajustada marcada) e é liberada como hoje.
6. **Módulo desligado.** **Dado** um tenant de teste sem o módulo, **quando** percorro orçamento, aprovação e aba BOM, **então** nenhum elemento do configurador aparece e o fluxo de hoje funciona.

### Qualidade da entrega
7. **Dado** a rodada completa do CI (`workflow_dispatch`), **quando** roda na branch do fechamento, **então** unidade, integração, arquitetura, cobertura de ajuda, Vitest, E2E e carga estão verdes.
8. **Dado** o repositório, **quando** o teste de varredura roda, **então** falha se algum nome de cliente, código de item de cliente ou norma técnica de um segmento aparecer em `src/` ou em `tests/` do módulo `Configurator`, **e também** se `docs/produto/configurador/` contiver lista de materiais do piloto (arquivo `gabarito.json` ou tabela de quantidades por item do piloto). A lista de termos e de padrões fica no teste. Nada do tenant piloto está em código, seed, migration, teste, texto de tela nem no exemplo importável.
9. **Dado** a suíte da linguagem (CFG-01a), **quando** roda, **então** inclui os testes de segurança (texto que tenta estourar pilha, memória e tempo; injeção por opção com aspas) e a varredura de APIs proibidas no domínio do motor, e todos passam dentro dos limites.
10. **Dado** um teste de carga marcado `[Trait(LoadTest.Trait, LoadTest.Value)]`, **quando** calcula 200 memoriais de um configurador fictício no teto (300 cálculos, 500 regras, tabelas de 2.000 linhas), em paralelo por dois tenants de teste, **então** cada cálculo respeita o teto de 500 ms, o percentil 95 fica abaixo dele, o semáforo por tenant impede que um tenant ocupe todos os cálculos e o outro tenant continua sendo atendido (revisão M-6).
11. **Dado** a ajuda, **quando** o teste de cobertura roda, **então** todas as rotas e abas novas têm ajuda (`configurador-*.md`), e a ajuda do módulo só aparece para tenant com o módulo liberado.
12. **Dado** `docs/03-modelo-dados.md` e `docs/04-fluxos-estados.md`, **quando** a entrega fecha, **então** trazem o schema `configurator`, os estados do memorial e as colunas novas; o backlog marca as dez histórias da Entrega 1 (01a, 01c, 01b, 02a, 02b, 02e, 03a, 03b, 03d, 04a) e esta.
13. **Dado** a lista versionada das rotas com 2FA recente, **quando** o teste de arquitetura roda, **então** ela tem exatamente as rotas novas previstas (liberar revisão, validar memorial e exportar configurador), e liberar BOM e estrutura padrão continuam fora.

### Roteiro de implantação (documento; executado pelo terminal de deploy)
14. **Dado** o fechamento, **quando** a história termina, **então** existe `docs/operacao/configurador-implantacao.md` com os passos abaixo, cada um com quem faz, como conferir e como desfazer. O roteiro é genérico (vale para qualquer tenant) e não traz dado do piloto.
15. O roteiro pede, **antes de tudo**, o dump do banco do tenant e a conferência de que a versão em produção é a da Entrega 1 com a rodada completa verde.
16. O roteiro descreve **liberar o módulo** `configurator` no tenant por exceção manual, pela tela da plataforma, e conferir que nenhum outro tenant passou a vê-lo e que o módulo não entrou em plano nem em perfil.
17. O roteiro descreve os **grupos**: quem recebe `configurator.view`, `create`, `edit`, `approve` e `delete` (Engenharia) e quem recebe `configurator.configure` (Comercial); quem tem `approve` precisa ter o 2FA ativado, porque liberar, validar e exportar pedem o código no ato; o **registro profissional** de quem valida é gravado no cadastro do usuário por quem administra usuários; a escolha das pessoas é do tenant (D-17). Descreve também a opção da trava (`quotes.configuration_gate`, padrão "Antes de enviar").
18. O roteiro descreve a **carga por importação**: o arquivo do configurador do tenant é montado fora do repositório, a partir da planilha, e importado pela tela ("Importar configurador"), por quem tem a permissão, nunca por script no banco. O relatório da importação (itens casados por código e os que não casaram) é conferido antes de salvar. Depois da importação, a área técnica revisa pela tela, marca as constantes técnicas conferidas como validadas e confere a **meta de no máximo 3 fórmulas livres** (revisão §3.2); passando disso, registra qual tipo de regra pronta faltou.
19. O roteiro descreve a **conferência do gabarito pelos cenários do Simular**: cada combinação do gabarito (arquivo fora do repositório) vira um cenário salvo, com as respostas e a lista esperada colada; o Simular mostra a diferença linha a linha (item igual; quantidade igual a 4 casas; pendência na mesma linha). O resultado fica numa tabela **guardada com o gabarito, fora do repositório** (combinação, bateu ou não, diferença, quem conferiu, data). A revisão só é liberada com todas batendo ou com cada diferença explicada e aceita pela área técnica; como os cenários ficam salvos, a conferência é repetida a cada correção de regra.
20. O roteiro descreve a **rodada em paralelo**: uma ou duas obras reais calculadas no sistema e na planilha, com a comparação registrada; a decisão de aposentar a planilha é da área técnica do tenant e fica registrada com nome e data.
21. O roteiro lista o que a Entrega 1 **não faz** e como se trabalha sem (plano §9.3): sem casos de teste que travam a liberação (os cenários são conferidos por quem libera), sem notificação nem Minha pauta (a Engenharia usa o filtro "Pedidas"), medida da visita técnica por "Revisar memorial" e recálculo, sem fluxo de aditivo (só o aviso na aba BOM), checklist de Qualidade copiado à mão, falta de fabricado pelo processo atual do PCP.
22. O roteiro diz como **desligar**: tirar a exceção manual do módulo oculta tudo e não apaga dado; contratos e BOMs já feitos continuam íntegros, com a especificação congelada no snapshot; **orçamento em aberto com memorial fica travado** para enviar e aprovar até o módulo voltar ou o memorial ser removido do item (revisão A-8).

## Regras de negócio e técnicas
- **Nenhum código de produto nesta história** além de testes (E2E, carga, varredura) e documentos.
- **O gabarito não vira teste automatizado nem documento do repositório**, porque é dado de um cliente e o repositório está público. Ele vira cenário salvo no configurador do próprio tenant (Entrega 1) e caso de teste com trava na CFG-02c (Entrega 2). O teste de paridade com as fórmulas do piloto saiu da suíte do produto (revisão §10).
- **O E2E cria os seus dados** num tenant de teste e nunca roda no tenant do cliente. O 2FA do E2E usa o segredo TOTP de teste do ambiente.
- **O deploy não é desta história nem deste terminal:** o roteiro é entregue ao terminal de deploy.

## O que muda
- `src/Web` (ou a pasta de E2E do projeto): seis cenários de Playwright sobre o exemplo "Portão sob medida".
- `tests`: teste de carga do cálculo com dois tenants e a varredura de dado de cliente (código, testes e `docs/produto/configurador/`).
- `docs/operacao/configurador-implantacao.md` (novo), `docs/03`, `docs/04` e o backlog.

## Telas e estados
Nenhuma tela nova. O E2E confere, nas telas das histórias anteriores, os estados de vazio (lista de configuradores com "Começar por um exemplo" e lista de memoriais), o erro de cálculo com "Tentar de novo", o diálogo de 2FA e o layout a 400 px do painel "Configurar" e da validação.

## Plano de testes
- **E2E (Playwright):** os seis cenários dos CAs 1 a 6.
- **Carga:** CA 10, só na rodada completa.
- **Arquitetura:** CAs 8, 9 e 13.
- **Conferência manual:** o roteiro, lido e seguido uma vez num tenant de teste com o configurador fictício (importar, cenários, liberar, validar), antes de ir para o cliente.

## Fora do escopo
- Casos de teste com trava na liberação e job por tenant na troca de versão do motor: **CFG-02c**. Editor avançado e comparar revisões: **CFG-02d**. Notificação e Minha pauta: **CFG-03c**. Revisão pós-visita e aditivo: **CFG-04b**. Checklist de Qualidade: **CFG-04c**. Fabricado × comprado e OS dos conjuntos: **CFG-05a** e **CFG-05b**. Roteiro pelo memorial: **CFG-06**. Fechamento da Entrega 2: **CFG-E2**.
- O deploy, a liberação do módulo, a montagem do arquivo do piloto e a importação no tenant do cliente (execução do roteiro).

## Pontos em aberto
- **Gabarito fora do repositório (revisão §9, [PO]).** Premissa: fica fora enquanto o repositório estiver público; quando voltar a privado, o PO decide se entra.
- **Conferência do gabarito no Excel (D-03).** Premissa: três combinações conferidas por uma pessoa da área técnica antes de usar o gabarito como critério.
- **Obras reais do gabarito (D-02).** Premissa: as combinações nascem cobrindo as variações da planilha, e a área técnica troca pelas reais.
- **Quem monta o arquivo do configurador do piloto.** Premissa: o terminal que cuida da implantação, com a área técnica do tenant revisando pela tela depois de importar.
- **Meta de tempo do cálculo (CA 10).** Premissa: teto de 500 ms no cálculo do teto; ajustar depois da primeira medição.
- **Lista de termos e padrões proibidos (CA 8).** Premissa: nome do tenant piloto, prefixos dos códigos de item dele, os termos do segmento e o padrão de tabela de quantidades; a lista exata fecha na implementação.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano do configurador (Entrega 1, §9.1 e §9.3). | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): lista de histórias da Entrega 1 atualizada (01a, 01c, 01b, 02a, 02b, 02e, 03a, 03b, 03d, 04a: E-9); carga do piloto por importação e exemplo "Portão sob medida" (E-2); conferência do gabarito pelos cenários do Simular (E-3); gabarito completo fora do repositório e varredura estendida a `docs/produto/configurador/` (§9); E2E com 2FA no ato e lista versionada das rotas (E-1); trava padrão "Antes de enviar" (E-8); memorial só nasce em "Aplicar ao item" (A-5) e faixa "O memorial mudou depois de aplicado" (A-7); carga com dois tenants e semáforo (M-6); varredura de APIs proibidas (M-8); meta de no máximo 3 fórmulas livres (§3.2); efeito de desligar o módulo sobre orçamento em aberto (A-8); teste de paridade com o piloto fora da suíte (§10); vocabulário de tela (§4). | Claude |
| 04/12/2026 | 1.0 | Implementada. E2E (6 cenários mais a variante com custo) sobre o "Portão sob medida", com backend simulado; teste de varredura de dado de cliente (termos só em SHA-256, padrão de código de item e `docs/produto/configurador/`) e lista versionada das rotas com 2FA recente no teste de arquitetura; teste de carga com dois tenants; exemplos sem termo do segmento em `RuleKindDefinitions`, na ajuda, num teste e nas fórmulas do plano; `docs/03` e `docs/04` com o schema `configurator` e os estados do memorial; roteiro `docs/operacao/configurador-implantacao.md`. | Claude |
