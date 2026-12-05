# CFG-04c — Checklist de Qualidade "conforme contrato"

| Campo | Valor |
|---|---|
| ID | CFG-04c |
| Título | A etapa de qualidade da OS nascida de item com memorial de cálculo ganha itens de conferência gerados da especificação, marcados com a origem "Conforme contrato" |
| Tamanho | P |
| Entrega | 2 |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §6 e §9.2 · [revisão](../produto/configurador/05-revisao.md) §2 (E-7), §4, §5 (A-4, A-12) e §7 (S-5, S-9) · [Modelo de dados](../produto/configurador/02-modelo-de-dados.md) §2.1 (`check_on_quality`) e §3 · [Telas](../produto/configurador/04-telas.md) §8 · requisito "Checklist conforme o contrato assinado" do plano de implantação do piloto |
| Dependências | Entrega 1 (CFG-03d: especificação no contrato e `project_item_id` no memorial; CFG-04a: leitura do memorial validado pelo item do projeto) |
| Bloqueia | CFG-E2 |
| Repositórios | ERP |
| Ordem | Entrega 2, independente das demais |

> **Texto de tela.** No código o nome continua `configuration`. Na interface vale o vocabulário da revisão §4 ("Memorial de cálculo").

## User story
Como **inspetor de qualidade**, quero **que o checklist da etapa de qualidade já traga o que foi vendido naquela obra**, para **conferir o produto contra o contrato sem depender de alguém copiar a especificação à mão**.

## Contexto (conferido no código em 02/12/2026)
- O checklist da OS é a tabela de `ProductionOrderChecklistItem` (`OrderId`, `StepId`, `Sequence`, `Text`, `Result`, `MarkedAt`…), **uma linha por item**, e não um campo jsonb. O jsonb é o do roteiro (`routing_template_steps.checklist`).
- Ao criar a OS, `FabricationOrderService.AddSteps` copia as etapas do roteiro e grava o checklist linha a linha; nada aponta de volta para o roteiro.
- Limites de hoje (`FabricationRules`): até 30 itens por etapa e 120 caracteres por item.
- As etapas e o checklist só mudam enquanto a OS não começou (`production_order_started`); trocar o roteiro apaga e regrava o checklist das etapas.
- A etapa de qualidade é a que tem `IsQualityStep`. A cada nova tentativa de inspeção o checklist da etapa é regravado para a tentativa (`FabricationOrderService.Completion`).
- O item do checklist não tem origem: entra **coluna nova** na tabela (o modelo de dados §3 já foi corrigido).
- O memorial tem `project_item_id` desde a aprovação (CFG-03d), e o contrato `ValidatedForProjectItemAsync(projectItemId)` já existe (CFG-04a). A revisão marcada `commercial_changed` identifica memorial que difere do vendido (CFG-04a CA 13).
- O campo "Conferir na Qualidade" das perguntas e dos cálculos existe no modelo desde a Entrega 1, **oculto na tela** (revisão E-7); esta história o mostra.

## Critérios de aceite

1. **Dado** o editor do configurador, **quando** esta história sobe, **então** o campo "Conferir na Qualidade" passa a aparecer em perguntas e cálculos (estava oculto desde a Entrega 1). **Dado** um configurador com perguntas e cálculos marcados, **quando** o memorial é calculado, **então** a especificação guarda, para cada um, o texto de conferência "{rótulo}: {valor} {unidade}" (opção pelo rótulo da opção; sim/não por extenso) (teste: unidade do gerador de texto).
2. **Dado** uma OS de fabricação criada de item de projeto com memorial validado vigente (automática pelo `ProjectItemCreated` ou por "Gerar OS"), **quando** as etapas são copiadas do roteiro, **então** a etapa de qualidade recebe, depois dos itens do roteiro, os itens da especificação, com a origem `Contract`; se o memorial vigente difere do vendido (`commercial_changed`), os itens das respostas alteradas levam a marca "difere do contrato: aditivo pendente" (S-5) (teste: integração nos dois caminhos de criação e com memorial revisado).
3. **Dado** uma OS que já existia quando o memorial foi validado e ainda não começou, **quando** abro a etapa de qualidade, **então** vejo a ação "Trazer a conferência do contrato", que inclui os itens depois da confirmação; em OS já iniciada a ação não aparece e a tela explica por quê (teste: integração).
4. **Dado** itens de origem `Contract`, **quando** vejo o checklist no backoffice e no app do operador, **então** eles aparecem agrupados sob "Conforme contrato", com o número do memorial, distintos dos itens do roteiro na forma, e não só na cor (teste: Vitest).
5. **Dado** a troca de roteiro ou a edição das etapas de uma OS não iniciada, **quando** o checklist é regravado, **então** os itens `Contract` são gerados de novo do memorial validado vigente, sem duplicar (teste: integração).
6. **Dado** uma nova tentativa de inspeção depois de reprovação, **quando** o checklist da etapa é regravado para a tentativa, **então** os itens `Contract` vão junto, com a origem preservada (teste: integração).
7. **Dado** que roteiro e especificação somam mais de 30 itens na etapa, ou um texto passa de 120 caracteres, **quando** a OS é criada, **então** a OS nasce normalmente, os itens do roteiro têm prioridade, o texto longo é cortado com reticências e quem edita a produção recebe o aviso "N itens da especificação não couberam no checklist da OS X" (teste: unidade e integração).
8. **Dado** uma OS sem etapa de qualidade no roteiro, **quando** ela nasce de item configurado, **então** nada é incluído e o aviso de "roteiro sem etapa de qualidade" aponta o memorial (teste: integração).
9. **[Segurança]** **Dado** o texto de conferência, **quando** ele é montado, **então** leva só rótulo, valor e unidade da especificação: sem custo, sem preço, sem nome do cliente; rótulos são texto puro, escapados na tela e no PDF da OS (S-9) (teste: unidade com rótulo contendo marcação).
10. **[Regressão]** **Dado** o módulo `configurator` desligado, ou uma OS de item sem memorial, **quando** a OS é criada, **então** o checklist é exatamente o do roteiro, e todo item existente tem origem `Routing` (teste: integração antes e depois da migration).
11. Ajuda atualizada (`producao-os-etapas.md` e a do app do operador); `<Dica>` em "Conforme contrato"; estado vazio da seção não aparece (sem itens, sem título).

## Regras de negócio e técnicas
- A Produção lê a especificação pelo `Configurator.Contracts.IProductConfigurations.ValidatedForProjectItemAsync(projectItemId)` (só leitura; responde vazio com o módulo desligado), com o `ProjectItemId` que a OS já tem (A-4). Referência nova `Production.Application → Configurator.Contracts`, a incluir nas listas dos testes de arquitetura; o Configurador não referencia a Produção (A-12).
- Item `Contract` não é editável nem removível na OS; quem precisa mudar revisa o memorial (CFG-03a ou CFG-04b) antes de a OS começar.
- O resultado marcado (`Result`, quem, quando) segue as regras de hoje; reprovar abre não conformidade como qualquer item.

## O que muda
- **Coluna nova** em `production` (tabela do checklist da OS): `origin` (`Routing`/`Manual`/`Contract`, `NOT NULL`, padrão `Routing`) e `configuration_id` (uuid, anulável). Migration só aditiva.
- `AddSteps` e a regravação por tentativa passam a levar a origem.

## Telas e estados
Etapa de qualidade da OS no backoffice e no app do operador ([Telas](../produto/configurador/04-telas.md) §8).

## Plano de testes
- **Unidade:** texto de conferência por tipo de pergunta, corte e limite.
- **Integração (Testcontainers):** OS automática e manual, OS preexistente, troca de roteiro, nova tentativa, sem etapa de qualidade, regressão sem módulo.
- **Vitest:** agrupamento no checklist.

## Fora do escopo
Checklist da expedição e da OS de instalação gerados do memorial. Conferência com medição (valor medido × valor contratado). Editar o texto de conferência por obra. E2E (CFG-E2).

## Pontos em aberto
- **Itens `Contract` dentro ou fora do limite de 30.** Premissa: dentro, com prioridade para o roteiro (CA 7). Alternativa: subir o limite da etapa de qualidade.
- **Quando o memorial é revisado depois de a OS começar.** Premissa: o checklist não muda; a tela da OS avisa "O memorial tem revisão mais nova que o checklist".
- **Vendido ou vigente.** Premissa: o checklist nasce do memorial validado vigente, com a marca "difere do contrato" quando houver mudança no que foi vendido; a alternativa é gerar do snapshot do contrato, o que exigiria a Produção ler o Comercial.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§6, §9.2) e do código do checklist da OS. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): leitura do memorial pelo `project_item_id` (A-4), dependência de mão única (A-12); marca "difere do contrato" quando o memorial vigente não é o vendido (S-5); o campo "Conferir na Qualidade" passa a aparecer no editor (E-7); texto puro (S-9); dependência passa a CFG-03d; vocabulário de tela (§4). | Claude |

## Notas de implementação (05/12/2026)
Decisões tomadas pela premissa mais conservadora, sem nova decisão do PO:
- **Itens dentro do limite de 30** (CA 7): itens do roteiro têm prioridade, o resto é contado e avisado (premissa do ponto em aberto mantida).
- **Memorial revisado depois de a OS começar**: o checklist não muda; a tela mostra "O memorial tem revisão mais nova que o checklist.".
- **Vendido ou vigente**: o checklist nasce do memorial validado vigente. A marca "difere do contrato: aditivo pendente" compara o valor da especificação vigente com o da **revisão vendida** (a mesma noção do CFG-04b: a última revisão validada sem a marca da mesma raiz, ou seja, a do snapshot do contrato; raiz nova pelo projeto já marcada compara com o último memorial validado sem a marca do item; ajuste da revisão em lote de 05/12, que antes comparava com a revisão 0), só quando o memorial está marcado `commercial_changed`; item novo na revisão também leva a marca. A Produção não lê o Comercial.
- **Etapa que recebe a conferência**: a **última** etapa de qualidade do roteiro (a inspeção final).
- **Cálculos** (CA 1): `VariableDoc` ganhou `checkOnQuality` (no documento, sem migration por tabela); só entra no hash da definição quando marcado, para não mudar o hash das revisões já liberadas. Pergunta ou cálculo só vira item de conferência se também estiver em "Aparece na especificação" (a conferência sai da especificação gravada); a tela avisa na Dica. Valor pendente (Consultar, A definir, Erro) não gera item.
- **Memorial já validado antes desta história** não tem o texto de conferência gravado na especificação; ele passa a gerar itens só em memorial calculado de novo (nova revisão).
- **Coluna extra** `differs_from_contract` (boolean, padrão false) além de `origin` e `configuration_id`, para guardar a marca por item. Migration só aditiva (`ProductionCfg04cChecklistOrigin`).
- **Origem `Manual`** existe no enum mas nenhum fluxo a grava ainda (o salvar etapas não distingue item digitado de item do roteiro).
- **Ação** "Trazer a conferência do contrato": `POST /production-orders/{id}/contract-checklist` com `production.edit`, só OS não iniciada, com etapa de qualidade e memorial com itens; troca os itens `Contract` que já existiam (sem duplicar). Troca de roteiro e "Salvar etapas" regravam os itens `Contract` apenas se a OS já os tinha.
- **Avisos** (CA 7 e 8): notificação "production.contract_checklist" para quem tem `production.edit`, uma vez por OS e tipo.
- **PDF da ficha da OS**: os itens "Conforme contrato" saem junto do checklist da etapa (texto puro).
- **Referência nova** `Production.Application -> Configurator.Contracts` (só leitura), incluída na lista do teste de arquitetura.
- **Revisão em lote (05/12)**: a marca "difere do contrato" compara com a revisão vendida (não mais com a revisão 0); `CheckOnQuality` do cálculo só entra no hash da definição quando marcado; editar etapas e trocar roteiro avisam (sem etapa de qualidade, não coube) só depois do commit, como na criação da OS.
