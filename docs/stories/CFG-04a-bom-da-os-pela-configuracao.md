# CFG-04a — BOM da OS pelo memorial de cálculo validado

| Campo | Valor |
|---|---|
| ID | CFG-04a |
| Título | A aba BOM da OS ganha "Criar pelo memorial": a BOM nasce em rascunho com as linhas do memorial validado do item do projeto, marca as linhas de ajuste manual, avisa quando o memorial difere do vendido e segue a liberação de hoje; o evento `ProjectItemCreated` passa a levar a raiz do memorial |
| Tamanho | M |
| Entrega | 1 |
| Status | Done (em produção no SaaS e na Konebras em 04/12/2026, 69970c17) |
| Requisitos | [Plano do configurador](../produto/configurador/00-plano.md) §2.2, §6 e §7 · [revisão](../produto/configurador/05-revisao.md) §4, §5 (A-4, A-8, A-12), §6 (M-3), §7 (S-5) e §8.7 · [modelo de dados](../produto/configurador/02-modelo-de-dados.md) §3, §4 e §5 · [telas](../produto/configurador/04-telas.md) §8 · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) §4 · ADR 0023 §7 (campo novo em evento) · ADR 0006 · stories ENG-02, ENG-03, COM-04a |
| Dependências | CFG-03d (snapshot com o memorial vendido e `project_item_id` no memorial) |
| Bloqueia | CFG-E1 |
| Repositórios | ERP |
| Ordem | 10 da Entrega 1 |

> **Texto de tela.** No código o nome continua `configuration`. Na interface vale o vocabulário da revisão §4 ("Memorial de cálculo", "Criar pelo memorial CFG-…").

## User story
Como **engenheiro que prepara a OS de uma obra**, quero **criar a BOM a partir do memorial que eu validei**, para **não copiar à mão dezenas de linhas e liberar a lista que foi conferida**.

## Contexto (conferido no código em 02/12/2026)
- A OS de fabricação nasce na Produção, do evento `ProjectItemCreated(ProjectId, ProjectItemId, QuoteItemId, ItemId?, Quantity, Kind = null, IsOnboarding = null, RoutingTemplateId = null)` (`Commercial.Contracts`). Os três últimos campos já foram acrescentados com padrão nulo (ADR 0023 §7). A OS copia as etapas do roteiro e **não cria BOM**.
- A OS lida pela Engenharia (`IProductionOrders`) traz `ProjectId`, `ProjectItemId`, `ProductId` e `Quantity`.
- **A Engenharia não pode perguntar ao Comercial:** `EngineeringRulesTests` fixa as referências da Engenharia em Produção e Estoque. Por isso o memorial é resolvido direto no Configurador pelo `project_item_id`, que a CFG-03d grava na aprovação (A-4).
- A BOM é criada à mão: `POST /engineering/boms` vazia, com `CopyFromBomId` ou com `CopyFromStandardBomId` (`BomService.Draft`); dentro do rascunho, "Copiar da estrutura padrão" (`BomService.Standard`). A aba é o `BomTab.tsx`.
- Cada linha da BOM tem `Quantity` por unidade do produto, `UnitId`, `ScrapPct` e `RequiredQuantity`. A BOM tem **único `(BomId, ItemId)`** e teto de **200 linhas** (`BomRules.MaxLines`); item repetido, Serviço, inativo ou o próprio produto são recusados.
- A liberação (`engineering.approve`) faz a anterior virar `Superseded`, publica `BomReleased` e dispara reserva e falta; `EngineeringBomGate` impede a OS de passar da primeira etapa sem BOM liberada.
- O `StandardBomsContract` responde vazio com o módulo não liberado: serve de modelo para o contrato **de leitura** que a Engenharia usa aqui.

## Glossário
- **Memorial vigente do item:** a revisão `Validated` e corrente do memorial cuja raiz está ligada ao item do projeto.
- **Memorial vendido:** raiz, revisão e hash gravados no snapshot do contrato (CFG-03d).
- **Linha de ajuste manual:** linha que o responsável técnico trocou, incluiu ou alterou na validação (CFG-03a).

## Critérios de aceite

### Regressão: módulo desligado ou sem memorial, nada muda
1. **Dado** um tenant sem o módulo `configurator` liberado, **quando** abro a aba BOM de qualquer OS e uso `POST /engineering/boms`, **então** a resposta da aba, as ações e o corpo aceito são os de hoje (ENG-02 e ENG-03); `configuration` vem nulo na resposta da aba (teste: retrato antes e depois, perfil `factory`).
2. **Dado** o módulo liberado e uma OS cujo item do projeto não tem memorial, **quando** abro a aba, **então** ela é a de hoje (teste: integração).
3. **Dado** a migration, **quando** roda, **então** só entram colunas anuláveis ou com padrão em `engineering.boms` e `engineering.bom_lines`; nenhum dado de BOM existente muda (teste: migration sobre cópia).

### O evento leva a raiz do memorial
4. **Dado** um orçamento com item configurado, **quando** é aprovado, **então** o `ProjectItemCreated` sai com `ConfigurationRootId` (campo novo, opcional, padrão nulo, no fim do registro); mensagem antiga sem o campo continua sendo consumida como hoje. A Produção não usa o campo nesta entrega (teste: consumidor com a mensagem no formato antigo).

### Criar pelo memorial
5. **Dado** uma OS sem BOM cujo item do projeto tem memorial `Validated` vigente, e um usuário com `engineering.create` e `configurator.view`, **quando** abro a aba BOM, **então** a ação principal é **"Criar pelo memorial CFG-… (rev. N)"**; "Criar BOM" vazia, "Copiar de outra OS" e "Criar pela estrutura padrão" continuam (teste: Vitest; integração).
6. **Dado** essa ação, **quando** confirmo, **então** a Engenharia lê o memorial pelo contrato `ValidatedForProjectItemAsync(projectItemId)` (o id vem da própria OS, e não do cliente) e a BOM nasce em **rascunho**, com uma linha por linha do memorial: item, quantidade por unidade do produto, unidade, perda % e, nas linhas de ajuste manual, o chip "Ajuste manual" com o motivo na observação; `copied_from_configuration_id` (a revisão exata) gravado; a tela mostra "Criada do memorial CFG-…, rev. N" (teste: integração).
7. **Dado** que o memorial já tem **uma linha por item**, com as quantidades somadas na unidade de estoque (M-3, CFG-03a CA 9), **quando** a BOM é criada, **então** não há item repetido e o único `(BomId, ItemId)` não é violado (teste: unidade do mapeamento com duas regras do mesmo item).
8. **Dado** a BOM criada, **quando** vejo a necessidade, **então** ela é a **desta OS** (quantidade por unidade × quantidade da OS × (1 + perda %), na unidade de estoque), pela mesma regra do ENG-02 (teste: integração).
9. **Dado** um rascunho de BOM existente, **quando** uso "Copiar do memorial", **então** as linhas são substituídas pelas do memorial, com confirmação ("Substitui as N linhas do rascunho") (teste: integração).
10. **Dado** a BOM em rascunho criada do memorial, **quando** edito, incluo ou excluo linhas, **então** posso, como em qualquer rascunho; a liberação continua a de hoje (`engineering.approve`), com a mesma prévia de faltas. **Nada desta história libera BOM** (teste: integração).
11. **Dado** um memorial com mais de 200 linhas (o teto da BOM), **quando** tento criar, **então** responde 422 com a mensagem do teto; o aviso já apareceu na validação do memorial (CFG-03a CA 30), para o problema não surgir só depois da venda (teste: integração).

### Memorial vigente × memorial vendido
12. **Dado** o memorial validado vigente com raiz, revisão ou `validated_hash` **diferentes** dos gravados no snapshot do contrato, **quando** abro a aba BOM, **então** vejo o aviso **"O memorial validado é diferente do que foi vendido (vendido: rev. N; vigente: rev. M)"**, com "Ver o que mudou" (respostas e especificação lado a lado); a criação segue com a confirmação. A comparação é composta no front, com o vendido lido do contrato e o vigente do Configurador (S-5, A-12) (teste: Vitest; integração das duas leituras).
13. **[Segurança]** **Dado** um memorial com `project_id` preenchido (depois da aprovação), **quando** alguém revisa e recalcula mudando resposta de pergunta marcada **"muda o que foi vendido"** (`is_commercial`), **então** a ação exige `configurator.approve` (com só `configure`, 403), a revisão fica marcada `commercial_changed` e o chip "Muda o que foi vendido" aparece no memorial e na aba BOM. O contrato **não muda**, e não há aviso de aditivo nesta entrega (S-5; o fluxo completo é da CFG-04b) (teste: integração nos dois perfis).

### O que a criação recusa
14. **[Segurança]** **Dado** `copyFromConfigurationId` de memorial que não é o vigente **do item do projeto daquela OS** (de outro projeto, outro item, `Suggested`, `Superseded` ou `Cancelled`), **quando** tento criar ou copiar, **então** responde 422 no campo; a conferência é feita no Configurador, pelo `project_item_id` gravado (teste: integração de IDOR entre projetos).
15. **Dado** o memorial com item inativo, excluído, do tipo Serviço ou igual ao produto da OS, **quando** crio, **então** a BOM nasce com as demais linhas e a tela lista as que ficaram de fora e por quê; a liberação já recusa item inativo, como hoje (teste: integração).
16. **Dado** o produto da OS diferente do produto do memorial (o vendedor trocou o produto recomendado), **quando** abro a aba, **então** a ação aparece com o aviso "O produto desta OS é diferente do recomendado no memorial" e pede confirmação (teste: integração).
17. **[Segurança]** **Dado** um usuário com `engineering.create` e sem `configurator.view`, **quando** abre a aba, **então** a ação não aparece e a rota com `copyFromConfigurationId` responde 403 `forbidden` (teste: integração).
18. **Dado** duas criações juntas para a mesma OS, **quando** chegam, **então** uma grava e a outra recebe 409, como no ENG-02 (índice único do rascunho e chave de idempotência) (teste: integração).

### Rastro
19. **Dado** a BOM liberada, **quando** vejo o detalhe, o PDF e o histórico, **então** aparece "Do memorial CFG-…, rev. N, validado por {nome} em {data}" (teste: integração).
20. **Dado** a tela do memorial, **quando** há BOM criada dele, **então** aparece o atalho "BOM da OS {número}", **composto no front** a partir da leitura da Engenharia (o Configurador não referencia a Engenharia); depois de validar o memorial de item que já tem OS, o próximo passo oferecido é "Criar a BOM da OS" (A-12) (teste: Vitest; arquitetura).
21. **Dado** a criação pelo memorial, **quando** acontece, **então** fica na auditoria da BOM (origem e linhas), como as outras formas de criar (teste: integração).

### Estados e ajuda
22. **Dado** a aba BOM, **então** os estados de carregando, vazio e erro continuam; `Ajuda/producao-os-bom.md` atualizada com "Criar pelo memorial" e com o aviso de memorial diferente do vendido; `<Dica>` em "Criar pelo memorial", "Ajuste manual" e "Muda o que foi vendido"; a 400 px as linhas continuam em cartões (teste: cobertura de ajuda; Vitest).

## Regras de negócio e técnicas
- **Só memorial validado vira BOM**, em qualquer opção da trava do orçamento (`quotes.configuration_gate`).
- **A BOM nunca nasce sozinha.** A ação é a principal da aba, e a pessoa escolhe.
- **Dependência de mão única (A-12):** `Engineering.Application → Configurator.Contracts`, só **leitura** (`ValidatedForProjectItemAsync`), respondendo "sem memorial" com o módulo não liberado. Nenhuma referência `Configurator → Engineering` nem `Engineering → Commercial`. As listas dos testes de arquitetura foram atualizadas na CFG-01a.
- **Resolução pelo item do projeto (A-4):** o memorial tem `project_item_id` desde a aprovação (CFG-03d). Não existe coluna de memorial em `project_items` lida pela Engenharia.
- **Cópia, não vínculo.** Depois de criada, a BOM é da Engenharia. Revisão posterior do memorial não muda a BOM.
- **Quantidade.** A linha do memorial já é por unidade do produto e somada por item; a perda vai para `ScrapPct` e a conversão é a do `BomRules`, sem regra nova.
- **Linhas com pendência não existem aqui:** memorial validado não tem pendência aberta (CFG-03a).
- **Evento:** `ProjectItemCreated` ganha `Guid? ConfigurationRootId = null` no fim do registro.

## O que muda
- **Colunas** (aditivas): `engineering.boms.copied_from_configuration_id` (uuid null), `engineering.bom_lines.from_configuration_override` (bool, padrão `false`); `configurator.configurations.commercial_changed` (bool, padrão `false`).
- **Contrato** (`Configurator.Contracts`): `ValidatedForProjectItemAsync(projectItemId)` (cabeçalho, linhas sem custo, quem validou, `validated_hash`).
- **Engineering:** `BomCreateInput.CopyFromConfigurationId`, `POST /engineering/boms/{id}/copy-configuration`, `configuration` na resposta da aba e no detalhe da BOM.
- **Commercial:** `ProjectItemCreated.ConfigurationRootId`.
- **Configurator:** regra do CA 13 em revisar e recalcular memorial com projeto.
- **Front:** `BomTab.tsx`, diálogos e detalhe da BOM; comparação vendido × vigente; atalho na tela do memorial; OpenAPI e cliente gerado.

## Telas e estados
- **Aba BOM da OS, sem BOM:** "Criar pelo memorial CFG-… (rev. N)" como ação principal, com as outras três, e o aviso de memorial diferente do vendido.
- **Rascunho:** faixa "Criada do memorial CFG-…, rev. N", chip "Ajuste manual" nas linhas e "Copiar do memorial".
- **Detalhe e PDF da BOM:** linha de origem.
- **Memorial:** atalho para a BOM e próximo passo depois de validar.

## Plano de testes
- **Unidade:** mapeamento linha do memorial → linha da BOM (quantidade, perda, unidade, ajuste manual, item somado), linhas deixadas de fora e o motivo, regra do CA 13.
- **Integração (Testcontainers):** `FabricationConfigurationBomTests`: aprovar orçamento com item configurado e conferir o evento; criar pelo memorial; copiar sobre rascunho; recusas do CA 14; produto diferente; sem `configurator.view`; memorial revisado depois do contrato (aviso e CA 13); teto de 200; concorrência; liberar e conferir reserva e falta como hoje; **regressão** com o módulo desligado e com item sem memorial; mensagem antiga do evento.
- **Regressão:** `FabricationOrdersTests`, `FabricationStandardBomTests`, `BomRulesTests`, `QuoteApprovalTests`, `OpenApiDocumentTests`.
- **Arquitetura:** `EngineeringRulesTests` com a referência ao `Configurator.Contracts`; `Configurator` sem referência à Engenharia.
- **Vitest:** ações da aba conforme a situação; comparação vendido × vigente.

## Fora do escopo
- "Há uma revisão mais nova do memorial" sobre BOM já criada, atualizar o rascunho, revisar a BOM liberada, fluxo de revisão depois da visita técnica e aviso de aditivo no projeto: **CFG-04b** (Entrega 2).
- Checklist de Qualidade "conforme contrato": **CFG-04c** (Entrega 2).
- Roteiro pelo memorial: **CFG-06**. Falta de fabricado e OS dos conjuntos: **CFG-05a** e **CFG-05b**.
- 2FA no ato para liberar a BOM (decisão separada).
- E2E: **CFG-E1**.

## Pontos em aberto
- **Linha fora da BOM (CA 15).** Premissa: a BOM nasce com as linhas válidas e a tela lista as excluídas; a alternativa é recusar a criação inteira.
- **Produto da OS diferente do recomendado (CA 16).** Premissa: avisa e deixa seguir com confirmação.
- **Permissão para criar.** Premissa: `engineering.create` e `configurator.view`. Quem só tem a Engenharia não cria pelo memorial.
- **Teto de 200 linhas da BOM.** Premissa: mantido, com aviso já na validação do memorial.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano do configurador (Entrega 1), da ENG-02 e da ENG-03. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): o memorial é resolvido pelo `project_item_id`, gravado na aprovação pela CFG-03d, e o evento leva a raiz (A-4); aviso de memorial vigente diferente do vendido e exigência de `configurator.approve` para mudar resposta "muda o que foi vendido" depois do contrato (S-5); linhas já somadas por item (M-3); tela compõe no front e a Engenharia só lê o `Configurator.Contracts` (A-12); teto de 200 linhas avisado na validação (§8.7); dependência passa a CFG-03d; vocabulário de tela (§4). Fechados os pontos em aberto "quem informa o projeto" (o Comercial, por contrato, na transação da aprovação) e a coluna em `project_items` lida pela Engenharia (não existe). | Claude |
| 04/12/2026 | 1.0 | Implementada. Contrato `IProductConfigurations.ValidatedForProjectItemAsync` (memorial validado vigente do item do projeto, pelo `project_item_id` gravado; linhas somadas por item; só o motivo das linhas ajustadas, nada de fórmula, constante ou id de regra) e `OriginsAsync`; `ProjectItemCreated` leva `ConfigurationRootId`. Engenharia: oferta do memorial na aba (só com `configurator.view`), `POST /engineering/boms` com `copyFromConfigurationId`, `POST /engineering/boms/{id}/copy-configuration`, `GET /engineering/boms/memorial-links`; recusas 403 sem `configurator.view` e 422 no campo para memorial de outro item, sugestão, substituído, cancelado ou acima de 200 linhas; linhas fora da BOM (inativo, excluído, serviço, produto da OS) listadas com o motivo; mesmo item com perdas diferentes vira uma linha com perda 0 e a quantidade com a perda de cada regra; `boms.copied_from_configuration_id` e `bom_lines.from_configuration_override` (revisão da BOM carrega os dois); origem no detalhe e no PDF. Configurador: `configurations.commercial_changed`; depois do contrato, mudar resposta de pergunta "muda o que foi vendido" pede `configurator.approve` (403 com só `configure`). Front: "Criar pelo memorial" e "Copiar do memorial" com confirmação, aviso de vendido × vigente composto no front (contrato pelo projeto, com `projects.view`) com "Ver o que mudou", produto diferente, teto, linhas de fora, chips "Ajuste manual" e "Muda o que foi vendido", atalho para a BOM da OS no memorial. Migration `ConfiguratorCfg04a`, só aditiva. Ajuda da aba BOM e do memorial atualizada. | Claude |
| 04/12/2026 | 1.1 | Correções da revisão de segurança. I-1: a marca `commercial_changed` é persistente na cadeia de revisões (a revisão herda a da anterior ao ser criada e o recálculo mantém `mudou na mãe OU mãe marcada`); a oferta da aba continua com o chip depois de uma revisão sem mudança comercial. I-2: raiz nova de origem Projeto, quando o item já tem memorial validado vigente, compara as respostas "muda o que foi vendido" com as dele e nasce marcada se diferirem (ou se a validada já era marcada). Decisão: o contrato `IProductConfigurations.SaveAsync` não recebe quem chama, então só marca; a exigência de `configurator.approve` para criar essa raiz fica com a story que expuser a rota (CFG-04b). M-1: o teto de 200 conta as linhas depois do mapeamento (itens deixados de fora não contam), na oferta e na criação. M-2: quantidade e perda arredondam a 4 casas antes da conferência; linha que arredonda para 0 vai para "de fora" com o motivo. M-3: decisão consciente: a perda % do memorial passa para a BOM (documento de produção, criada só por quem tem `configurator.view`) e aparece a quem tem `engineering.view`. M-4: a oferta do memorial só aparece para OS de fabricação (`ProductionOrderInfo.Type`, filtro defensivo; o contrato da Produção já entrega só fabricação); o aviso de produto diferente (CA 16) continua. | Claude |
