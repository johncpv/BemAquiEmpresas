# CFG-06 — Roteiro pelo memorial de cálculo

| Campo | Valor |
|---|---|
| ID | CFG-06 |
| Título | Regras de roteiro no configurador: etapa com "quando entra" e horas padrão por regra; aplicadas pela Produção às etapas da OS que nasce de item com memorial de cálculo validado |
| Tamanho | M |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §3 e §9.2 · [Benchmark](../produto/configurador/01-benchmark.md) §2 e §3 item 1 (roteiro condicional é piso em SAP, Dynamics 365 e Datasul) · [Linguagem](../produto/configurador/03-linguagem-de-formulas.md) · [Revisão](../produto/configurador/05-revisao.md) A-1, A-2, A-12, M-4, §3.1 e §4 · ENG-01 (roteiros), PRD-01 (OS de fabricação) · [duvidas](../produto/configurador/duvidas.md) D-20 |
| Dependências | Entrega 1 (em especial CFG-04a: o memorial chega ao item do projeto e à OS) |
| Bloqueia | CFG-E2 |
| Repositórios | ERP |
| Ordem | Entrega 2, por último (o roteiro do tenant piloto é fixo) |

## User story
Como **engenheiro de processo**, quero **dizer no configurador quais etapas do roteiro entram e quantas horas cada uma leva conforme as respostas da obra**, para **a OS nascer com o roteiro e as horas certas, e a capacidade e o custo de mão de obra refletirem o produto configurado**.

## Contexto (conferido no código em 02/12/2026)
- O roteiro (`RoutingTemplate`) não tem revisão nem liberação: é editado no lugar. Cada etapa (`RoutingTemplateStep`) tem letra (`Code`, única no roteiro), nome, centro de trabalho, `StandardHours` fixas, `RequiresApproval`, `IsQualityStep` e o checklist.
- Ao criar a OS, `FabricationOrderService.CreateAsync` escolhe o roteiro sugerido (o do item do projeto, o do produto, o último usado, o único ativo) e `AddSteps` **copia** as etapas para a OS; nada aponta de volta para o roteiro. A primeira etapa nasce pronta e as demais aguardando.
- As etapas da OS só mudam enquanto a OS não começou (409 `production_order_started`).
- A Produção já referencia `Engineering.Contracts` (é ela quem lê o roteiro pelo `IRoutingTemplates`). O Configurador, pela revisão A-12, só referencia `Inventory.Contracts`.
- A OS não tem ligação com memorial hoje; a CFG-04a leva o memorial ao item do projeto e ao evento `ProjectItemCreated`.

## Glossário
- **Memorial de cálculo:** o resultado do configurador para uma obra (no código, `configuration`). É o termo de tela da revisão §4; substitui "configuração" nesse sentido.
- **Regra de roteiro:** par opcional "Quando entra" e "Horas" ligado à **letra** de uma etapa.

## Critérios de aceite

### Regras de roteiro no configurador
1. **Dado** um rascunho de revisão e `configurator.edit`, **quando** abro a aba nova "Roteiro", **então** vejo uma lista de regras por **letra de etapa**. Para montá-la, a tela busca as etapas do roteiro escolhido como referência direto na Engenharia (o front compõe; o servidor do Configurador não consulta a Engenharia) e me mostra letra e nome; cada etapa aceita dois campos opcionais: **Quando entra** (o bloco de condição das regras prontas, ou fórmula livre) e **Horas** (regra pronta "Quantidade fixa", "Uma por…", "Fixo mais proporcional", "Conta simples", ou fórmula livre); vazio quer dizer "sempre" e "as horas do roteiro" (teste: integração de salvar e ler; Vitest).
2. **Dado** as regras, **quando** salvo, **então** elas são gravadas **dentro da definição da revisão** (`definition`, jsonb), na seção `routingRules`, cada uma com `id` estável (preservado em "Revisar"), a letra, `rule_kind` e `rule_kind_version` de cada parte, os campos do formulário e a fórmula gerada no servidor; o Configurador guarda só a letra e o **nome da etapa como rótulo** informado pela tela, sem id de roteiro como chave (teste: integração; o `definition_hash` muda quando uma regra de roteiro muda).
3. **Dado** as regras, **quando** salvo, **então** valem as mesmas checagens das demais fórmulas (nome inexistente, tipo, ciclo, limites): "Quando entra" resulta em lógico e "Horas" em número; regra em erro grava "Com erro" e só a liberação exige zero erro; no máximo 26 regras (uma por letra) (teste: unidade).
4. **Dado** o Simular, **quando** calculo, **então** vejo a seção "Roteiro" com o resultado por letra: entra ou não, horas calculadas ou "as do roteiro", e o "Por quê?" (só com `configurator.view`); o total de horas aparece quando a tela consegue casar as letras com o roteiro de referência (teste: unidade do cálculo; Vitest).
5. **Dado** as regras, **quando** tento liberar a revisão, **então** é recusado (422) se alguma regra tiver erro, se a mesma letra tiver duas regras, ou se "Horas" puder resultar em negativo em algum cenário salvo; a tela avisa (sem impedir) quando uma letra com regra não existe no roteiro de referência (teste: unidade e integração).

### Aplicação na OS (a Produção aplica)
6. **Dado** uma OS que nasce de item de projeto com memorial **validado** cuja revisão tem regras de roteiro, **quando** a Produção cria a OS (automática ou por "Gerar OS"), **então** ela escolhe o roteiro como hoje, lê as etapas na Engenharia e **passa ao Configurador as etapas** (letra, horas padrão, se é de qualidade, se exige aprovação) junto do item do projeto; o Configurador devolve, por letra, entra ou não e as horas; a Produção copia só as etapas que entram, com as horas devolvidas, renumeradas em sequência e com as letras preservadas, e guarda `routing_from_configuration_root_id` e a revisão do memorial aplicada (teste: integração nos dois caminhos).
7. **Dado** as etapas passadas pela Produção, **quando** o Configurador calcula, **então** valem as proteções: etapa de **qualidade** e etapa que **exige aprovação** nunca saem, mesmo com regra "Quando entra" falsa; se nenhuma etapa entrar, ou horas vierem negativas, acima de 9.999, "Fora das regras" ou "Valor não cadastrado", a etapa cai para o valor do roteiro, com aviso; a criação da OS nunca falha por causa da regra (teste: unidade e integração).
8. **Dado** a OS criada, **quando** abro as etapas, **então** vejo a faixa "Roteiro ajustado pelo memorial CFG-…, rev. N" com o que saiu e as horas que mudaram em relação ao roteiro; a edição manual das etapas continua permitida enquanto a OS não começou, como hoje (teste: Vitest e integração).
9. **Dado** uma OS que já existia quando o memorial foi validado e ainda não começou, **quando** abro as etapas, **então** existe a ação "Aplicar o roteiro do memorial", com prévia e confirmação; em OS já iniciada ela não aparece (teste: integração).
10. **Dado** o roteiro alterado ou trocado depois da liberação do configurador, **quando** a OS é criada, **então** as regras se aplicam às letras que existem nas etapas passadas; regra de letra ausente é ignorada, e quem tem `configurator.edit` recebe o aviso "O roteiro X não tem a etapa Y: revise as regras de roteiro do configurador Z" (teste: integração).

### Regressão, segurança e padrão
11. **[Regressão]** **Dado** uma OS de item sem memorial, com memorial não validado, de configurador sem regras de roteiro, ou com o módulo `configurator` desligado, **quando** a OS nasce, **então** as etapas são exatamente as de hoje; com o módulo desligado o contrato responde vazio e a Produção segue o caminho atual (teste: integração dos quatro casos, comparando com a cópia atual).
12. **[Segurança]** **Dado** o cálculo do roteiro, **quando** a Produção o pede, **então** recebe só letra, entra ou não, e horas; o Configurador confere que o item de projeto informado é o do memorial (não confia no id passado) e ignora letra que não esteja nas etapas enviadas; nenhuma explicação nem fórmula sai nessa resposta (teste: integração com item de outro projeto e letras forjadas).
13. **Dado** as horas calculadas, **quando** a capacidade e o custo previsto de mão de obra são lidos, **então** usam as horas da etapa da OS, como hoje: nenhuma mudança no planejamento além do número (teste: integração do `IFactoryLoad` com OS de item configurado).
14. Ajuda nova `configurador-modelo-roteiro.md` e atualização de `producao-os-etapas.md`; `<Dica>` em "quando entra" e "roteiro de referência"; aba com vazio ("Escolha um roteiro de referência para ajustar as etapas pelo memorial"), carregando e erro; editor só leitura abaixo de tablet, como o resto do configurador (revisão §8.6); próximo passo depois de salvar: "Simular".

## Regras de negócio e técnicas
- **Dependência de mão única (revisão A-12).** Commercial e Engineering → `Configurator.Contracts` → `Inventory.Contracts`. Nesta história entra `Production.Application → Configurator.Contracts`. O Configurador **não** referencia `Engineering.Contracts` nem `Production.Contracts`: quem conhece o roteiro é a Produção, que passa as etapas. Assim não nasce o par Configurator → Engineering e Engineering → Configurator.
- **As regras moram na definição (A-1).** Sem tabela nova: `routingRules` é mais uma seção do documento `configurator_revisions.definition`, com `schema_version` incrementado. A árvore não é persistida; a revisão liberada fica em cache pela chave `definition_hash`.
- **Ids estáveis (A-2).** Cada regra de roteiro tem `id` próprio dentro do documento, preservado em "Revisar"; a comparação entre revisões e os cenários do Simular se apoiam nele. A ligação com a etapa é a **letra** (`Code`), que é única no roteiro.
- **Regra pronta com versão (M-4).** `rule_kind_version` em cada parte; revisão liberada nunca é regerada.
- **O cálculo é feito na hora da criação da OS**, com as respostas e a revisão do configurador do memorial validado, e o resultado (letra, entra, horas) fica gravado na OS. O memorial validado é imutável e não é alterado por esta história: o roteiro calculado não entra no `result_hash` nem no `validated_hash`.
- O contrato novo (por exemplo `IProductConfigurations.RoutingAsync(projectItemId, steps)`) é de leitura: responde vazio com o módulo não liberado (revisão A-8).

## O que muda
- **Sem tabela nova no Configurador.** Seção `routingRules` na definição em jsonb (`schema_version` novo) e o rótulo do roteiro de referência, também no documento.
- **Colunas novas, anuláveis,** em `production.production_orders`: `routing_from_configuration_root_id` (uuid) e `routing_configuration_revision` (int). Migration só aditiva.
- Método novo em `Configurator.Contracts`; `FabricationOrderService` passa as etapas e aplica o retorno; a lista de referências permitidas da Produção nos testes de arquitetura ganha `Configurator.Contracts`.
- Aba "Roteiro" no editor; seção "Roteiro" no Simular; faixa nas etapas da OS.

## Telas e estados
Editor do configurador (aba nova, depois de "Regras de material"), Simular, etapas da OS. Termos de tela conforme a revisão §4: **Memorial de cálculo** (não "configuração"), **Constante técnica**, **"Fora das regras"** e **"Valor não cadastrado"** para o engenheiro.

## Plano de testes
- **Unidade:** cálculo do roteiro por letra, proteções (qualidade, aprovação, nenhuma etapa), quedas para o valor do roteiro, limites.
- **Integração (Testcontainers):** salvar e liberar, OS automática e manual, OS preexistente, roteiro alterado, item de outro projeto, os quatro casos de regressão, capacidade.
- **Arquitetura:** o Configurador continua sem referência à Engenharia e à Produção.
- **Vitest:** aba "Roteiro" e faixa na OS.

## Fora do escopo
Escolher entre roteiros diferentes por regra. Trocar o centro de trabalho por regra. Incluir etapa que não existe no roteiro. Checklist da etapa por regra (o da qualidade é a CFG-04c). Roteiro das OS dos conjuntos pelo memorial do produto pai. Dar revisão ao roteiro da Engenharia. E2E (CFG-E2).

## Pontos em aberto
- **D-20** (a história fica no épico). Premissa: sim, na Entrega 2, por último.
- **Roteiro de referência.** Como a regra é por letra e a Produção passa as etapas do roteiro que ela escolheu, o configurador não fica preso a um roteiro: as regras valem para as letras em comum. Fechado pela revisão A-12; o roteiro de referência é só apoio de tela.
- **Roteiro sem revisão.** Como o roteiro da Engenharia muda no lugar, a regra pode ficar órfã (CA 10). Premissa: avisar, sem travar.
- **Horas na validação.** O engenheiro valida o memorial sem ver o roteiro resultante, porque ele depende do roteiro que a Produção escolher. Premissa: o Simular e a faixa na OS bastam; se o PO quiser as horas no memorial, o memorial precisa conhecer o roteiro, o que reabre a A-12.

## Notas da implementação (revisão de 05/12/2026)
- **Leitura com só `production.view`.** O GET da faixa mostra número e revisão do memorial a quem só tem `production.view`. Decisão consciente: o número identifica o memorial, sem expor perguntas, valores ou regras.
- **CA 13 (capacidade)** não tem teste próprio: o cálculo de capacidade lê as etapas e as horas gravadas na OS, que já são as do memorial; a cobertura é a do planejamento existente.
- **Faixa em erro.** Se a leitura da faixa falhar, ela some em vez de mostrar erro (aceito: a faixa é apoio, não bloqueia a OS).
- **Falha do Configurador.** A captura de falha na criação da OS (a OS nasce com o roteiro como ele é) não cobre erro SQL dentro da transação do Configurador; esse erro derruba a transação, como qualquer outro.
- **Repetir "Aplicar".** Aplicar de novo com o mesmo memorial (mesma raiz e revisão) responde 409 `memorial_routing_unchanged`.
- **Versão do documento.** `schemaVersion` 2 só quando há regras de roteiro; a referência sozinha não muda o formato nem o `definition_hash`.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do benchmark (§3 item 1), do plano (§9.2) e do código dos roteiros e da OS. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): **A-12** (a Produção aplica as regras e passa as etapas; o Configurador não referencia a Engenharia; a tela compõe o roteiro de referência no front), **A-1** (regras na definição em jsonb, sem a tabela `configurator_routing_rules` nem `configurations.routing`), **A-2** (id estável por regra, ligação pela letra), **M-4** (`rule_kind_version`), **A-8** (contrato de leitura vazio com o módulo desligado), **§3.1** (nomes das regras prontas) e **§4** (Memorial de cálculo, "Fora das regras", "Valor não cadastrado"). O roteiro calculado saiu do `result_hash`: é calculado na criação da OS e gravado nela. A trava de liberação por caso de teste virou checagem sobre os cenários salvos. | Claude |
