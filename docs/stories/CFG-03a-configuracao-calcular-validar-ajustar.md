# CFG-03a — Memorial de cálculo: calcular, salvar, ajustar e validar

| Campo | Valor |
|---|---|
| ID | CFG-03a |
| Título | O memorial de cálculo de uma obra como documento do módulo `configurator`: responder às perguntas, calcular a sugestão sem gravar, salvar e numerar, ajustar à mão com motivo, definir o produto, pedir validação e validar com responsável registrado e 2FA no ato; lista "A validar" |
| Tamanho | G |
| Entrega | 1 |
| Status | Done (em produção no SaaS e na Konebras em 04/12/2026, 69970c17) |
| Requisitos | [Plano do configurador](../produto/configurador/00-plano.md) §2.2, §5 e §7 · [revisão](../produto/configurador/05-revisao.md) §2 (E-1, E-5, E-6), §4, §5 (A-4, A-5, A-8), §6 (M-3, M-6), §7 (S-1, S-3, S-4, S-6, S-7, S-8) e §8 · [modelo de dados](../produto/configurador/02-modelo-de-dados.md) §2.2, §4, §5 e §6 · [telas](../produto/configurador/04-telas.md) §6 e §7 · [linguagem](../produto/configurador/03-linguagem-de-formulas.md) §8 · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) §4, §5 e §6 · ADR 0003 · ADR 0006 · ADR 0008 |
| Dependências | CFG-02b (configurador liberado e "Simular"), CFG-01b (filtro de 2FA recente já aplicado em liberar revisão) |
| Bloqueia | CFG-03b, CFG-03d, CFG-04a |
| Repositórios | ERP |
| Ordem | 7 da Entrega 1 (depois de 01a, 01c, 01b, 02a, 02b e 02e) |

> **Texto de tela.** No código, nos contratos e nas tabelas o nome continua `configuration`. Na interface e na ajuda vale o vocabulário da revisão §4: **Memorial de cálculo** (aba "Memoriais", rota `/app/configurador/memoriais`), **Constante técnica**, **"Depende da Engenharia"** e **"Não pode seguir"** para o vendedor, **"Fora das regras"** e **"Valor não cadastrado"** para o engenheiro.

## User story
Como **responsável técnico de uma fábrica sob encomenda**, quero **ver a lista de materiais que o sistema calculou para uma obra, corrigir o que for preciso dizendo o motivo e validar com o meu nome**, para que **o orçamento e a fábrica trabalhem sobre uma lista conferida por mim, e não sobre uma conta que ninguém assinou**.

## Contexto (conferido no código em 02/12/2026)
- Não existe hoje nenhum documento com dado técnico calculado: a BOM (`engineering.boms`) é digitada ou copiada, e o orçamento só tem `Description` e `Notes` no item.
- O padrão de documento com revisão já existe: `Quote` tem `Number`, `Revision` e `IsCurrent`, com único `(number, revision)` e único parcial `(number) WHERE is_current`; `Bom` e `StandardBom` têm `Draft`/`Released`/`Superseded`, liberada imutável e "Revisar" criando a próxima.
- A numeração é do `INumberSequence.NextAsync(docType)`, na transação; os tipos ficam em `NumberFormats`. Não há tipo `CFG`, e incluí-lo não pede migration.
- **O 2FA do login não é garantia.** A regra `ApproverRequiresTwoFactorRule` só é avaliada no login; `RequirePermission` não confere 2FA, e quem recebe `configurator.approve` com a sessão aberta agiria sem nunca ter feito 2FA. O filtro `RequireRecentTwoFactor()` (janela de 15 min pelo claim `otp_at`, 403 `two_factor_required`) existe e já está em 21 rotas; é ele que esta história usa em validar (revisão E-1).
- O interceptor de auditoria (`AuditSaveChangesInterceptor`) grava uma linha por entidade alterada; não há "auditoria em bloco". Por isso as linhas do memorial só são auditadas em ajuste e validação (A-5).
- O `xmin` é por linha. Um ajuste em `configuration_lines` não muda a versão do cabeçalho se nada for feito: esta história força a subida da versão (S-3).
- O precedente de contrato com módulo desligado (`StandardBomsContract`) é só de leitura. Para escrita, a regra é nova: recusar (A-8).
- A BOM tem teto de 200 linhas (`BomRules.MaxLines`).
- A CFG-01a entrega o módulo e o motor; a CFG-01c, os geradores das regras prontas; a CFG-01b e a CFG-02a, o configurador com revisão liberada; a CFG-02b, o cálculo sem gravar ("Simular"), com a explicação de cada linha.

## Glossário
- **Memorial de cálculo** (`configuration`): o resultado gravado do cálculo para uma obra: respostas, produto recomendado, especificação, lista de materiais, verificações e pendências.
- **Raiz** (`root_id`): identidade do memorial em todas as revisões. É o que orçamento e projeto guardam.
- **Sugestão:** memorial calculado e ainda não validado. É o que o motor produz, sempre.
- **Pendência:** linha ou valor que o motor não resolveu: "Fora das regras" (`Consult`) ou "Valor não cadastrado" (`ToDefine`).
- **Bloqueio:** verificação de gravidade "Bloqueia" que não passou.
- **Ajuste manual:** troca de item, mudança de quantidade, inclusão ou exclusão de linha feita por uma pessoa, com motivo.
- **Estimado:** resposta de Engenharia que ficou no valor inicial, sem ninguém informar a medida.
- **Responsável técnico:** quem valida. Fica gravado com data, hora e o registro profissional do cadastro dele.

## Critérios de aceite

### Calcular sem gravar
1. **Dado** um configurador com revisão liberada e um usuário com `configurator.configure`, **quando** ele informa as respostas e pede o cálculo, **então** recebe o resultado (produto recomendado, especificação, linhas, verificações, pendências, `result_hash`) **sem que nada seja gravado**: nenhum memorial, nenhum número `CFG` consumido, nenhuma linha de auditoria (teste: integração com um configurador fictício de "portão sob medida", contando linhas das tabelas antes e depois).
2. **Dado** a mesma revisão do configurador e as mesmas respostas, **quando** o cálculo roda de novo, **então** o resultado e o `result_hash` são idênticos (teste: unidade do serviço, duas execuções).
3. **[Segurança]** **Dado** o pedido de cálculo, **quando** as respostas trazem chave que não é pergunta da revisão, valor de tipo errado, fora do mínimo e máximo ou opção inexistente, **então** responde 422 no campo; pergunta obrigatória ausente também é 422 (teste: integração).
4. **Dado** um configurador sem revisão liberada, inativo ou excluído, **quando** alguém pede o cálculo, **então** responde 409 `configurator_not_released`. O rascunho do configurador nunca é usado fora do Simular (teste: integração).
5. **[Segurança]** **Dado** o cálculo, **quando** roda, **então** respeita os limites do motor (M-6): semáforo de cálculos simultâneos por tenant e global, prazo cooperativo por `CancellationToken` vindo da aplicação, teto de 500 ms e limite de taxa por usuário; estourado, responde 429 ou 422 `calculation_limit`, sem derrubar outros pedidos (teste: integração com o semáforo no limite; unidade do cancelamento).

### Salvar e numerar
6. **Dado** um resultado calculado, **quando** o usuário escolhe **"Salvar memorial"** (tela do módulo) ou o Comercial aplica ao item (CFG-03b), **então** o servidor **recalcula** com as respostas recebidas (nunca aceita linhas, valores ou hash do cliente) e grava o memorial `CFG-AAAA-NNNN`, revisão 0, `root_id` próprio, em `Suggested`, com a revisão do configurador, a versão do motor, as respostas, os cálculos, as linhas, as verificações, as pendências e o `result_hash` (teste: integração; corpo com linhas adulteradas é ignorado).
7. **Dado** duas gravações com a mesma chave de idempotência, **quando** chegam juntas, **então** nasce um memorial só e a segunda recebe a mesma resposta (teste: integração).
8. **Dado** um memorial em `Suggested`, **quando** uma resposta muda e peço **"Recalcular"**, **então** ele continua o mesmo memorial (mesmo número, raiz e revisão), as linhas são regravadas, a versão do cabeçalho sobe e o cálculo usa **sempre a revisão liberada vigente** do configurador (teste: integração).
9. **Dado** as linhas gravadas, **quando** duas regras resultam no mesmo item, **então** viram **uma linha**, com as quantidades convertidas para a unidade de estoque e somadas e com a lista das regras de origem (`rule_ids`); perda diferente entre as regras, com item vindo de fórmula, vira pendência na linha (M-3) (teste: unidade).

### Resultado
10. **Dado** um memorial, **quando** quem tem `configurator.view` abre a tela, **então** vê o chip **"Sugestão a validar"**, o produto recomendado (ou "Fora das regras"), a especificação, as verificações, a lista por grupo e as pendências, cada linha com **"Por quê?"** (fórmula, valores usados e linha da tabela consultada) (teste: integração; Vitest).
11. **[Segurança]** **Dado** um usuário só com `configurator.configure`, **quando** lê um memorial ou o resultado de um cálculo, **então** recebe produto, especificação, problemas e situação, e **não** recebe a explicação, os cálculos intermediários nem as constantes técnicas: eles não saem do servidor (S-1) (teste: varredura do JSON de resposta nos dois perfis).
12. **[Segurança]** **Dado** qualquer leitura do memorial, **quando** a resposta sai, **então** não leva custo, preço nem dado pessoal além do nome de quem calculou e validou: nem nas linhas, nem em `values`, nem na explicação (teste: varredura do JSON por nomes de campo de custo).
13. **Dado** um memorial calculado com constante técnica "A validar", **quando** abro, **então** aparece o chip "Usa valor a validar" com a lista das constantes (teste: integração).
14. **Dado** respostas de Engenharia que ficaram no valor inicial, **quando** vejo o memorial, **então** cada uma traz o chip **"Estimado"** na resposta e na especificação (S-7); informar a medida e recalcular tira o chip (teste: unidade da marcação; integração).
15. **Dado** um memorial em `Suggested` calculado com revisão do configurador que já foi substituída por outra liberada, **quando** abro, **então** aparece o chip **"Regras desatualizadas"** e "Validar" fica indisponível até **recalcular** (S-4) (teste: integração liberando uma revisão nova depois do cálculo).

### Ajuste manual e produto
16. **Dado** um memorial `Suggested` e `configurator.approve`, **quando** troco o item de uma linha, mudo a quantidade, excluo a linha ou incluo uma nova, **então** o motivo é obrigatório (até 200 caracteres), a linha fica marcada "Ajuste manual", guarda o item e a quantidade originais do motor, **a versão do cabeçalho sobe** e a linha é auditada (antes e depois) (teste: integração).
17. **Dado** um ajuste, **quando** o item escolhido é inexistente, inativo, de tipo Serviço, repetido na lista ou a quantidade é zero ou negativa, **então** responde 422 no campo da linha (teste: integração).
18. **Dado** uma pendência "Fora das regras" ou "Valor não cadastrado", **quando** faço o ajuste manual da linha (item e quantidade), **então** a pendência é resolvida e a linha fica marcada como ajuste (teste: integração).
19. **Dado** o produto em "Fora das regras" (a regra do produto não resolveu), **quando** quem tem `configurator.approve` usa **"Definir produto"**, escolhe um item do tipo Produto acabado e informa o motivo, **então** o produto do memorial fica definido, marcado "Definido pela Engenharia", com o motivo na auditoria (E-6); item de outro tipo ou inativo é 422 (teste: integração).
20. **Dado** um memorial com ajustes, **quando** peço para recalcular, **então** a tela avisa "Recalcular descarta N ajustes manuais" e só segue com a confirmação; os ajustes descartados ficam na auditoria (teste: integração).
21. **[Segurança]** **Dado** uma verificação de gravidade "Bloqueia" que não passou, **quando** tento validar, ajustar para contornar ou usar qualquer rota, **então** **não existe "Validar mesmo assim"**: o bloqueio só sai mudando as respostas, ajustando a linha que o causa (com motivo, e a verificação é reavaliada) ou corrigindo a regra no configurador (S-8) (teste: integração).

### Pedir validação
22. **Dado** um memorial `Suggested` e `configurator.configure`, **quando** clico **"Pedir validação"**, **então** ele fica marcado "Validação pedida por {nome} em {data}" (`validation_requested_at`, `validation_requested_by`), sem mudar de estado; pedir de novo só atualiza a data (E-5). Nesta entrega não há notificação nem Minha pauta (CFG-03c) (teste: integração).

### Validar
23. **[Segurança]** **Dado** um usuário com `configurator.approve` cujo último TOTP tem mais de 15 min, **quando** chama validar, **então** recebe 403 `two_factor_required` e nada muda; com TOTP dentro da janela, segue. Usuário sem 2FA ativado vê o estado único "Para validar, ative a verificação em duas etapas", com o atalho (E-1) (teste: integração antes e depois da janela e sem 2FA).
24. **Dado** a recusa por 2FA, **quando** estou na tela, **então** o diálogo pede o código ali mesmo, sem perder a observação preenchida, e repete a ação depois de confirmado (teste: Vitest do fluxo de reapresentação).
25. **Dado** um memorial `Suggested` sem pendência aberta, sem bloqueio, com produto definido e sem "Regras desatualizadas", **quando** quem tem `configurator.approve` confirma "Validar memorial" enviando **a versão que leu**, **então** ele fica `Validated` com quem, quando, a observação (até 500), o **registro profissional copiado do cadastro do usuário** (S-6; vazio se o cadastro não tiver) e o `validated_hash` (respostas, linhas finais, ajustes e `definition_hash`), gravado também na auditoria; sai o evento `ConfigurationValidated` (teste: integração).
26. **[Segurança]** **Dado** que outra pessoa ajustou uma linha depois de eu abrir a tela, **quando** valido com a versão antiga, **então** recebo 409 `concurrency_conflict`, e a tela mantém a minha observação e mostra "A lista mudou desde que você abriu" com "Ver o que mudou" (S-3) (teste: integração com ajuste entre a leitura e a validação).
27. **[Segurança]** **Dado** o registro profissional, **quando** valido, **então** não existe campo para digitá-lo no ato: o valor vem do perfil do usuário, gravado por quem administra usuários; o diálogo mostra o registro que será gravado ou "Sem registro profissional no cadastro" (teste: integração tentando enviar o campo no corpo, ignorado).
28. **Dado** pendência aberta, produto não definido ou bloqueio, **quando** tento validar, **então** responde 409 `configuration_has_pending` ou `configuration_blocked`, com a lista do que falta; a tela leva a cada item (teste: integração).
29. **Dado** alerta (verificação de gravidade "Alerta") que não passou, **quando** valido, **então** a validação segue, e a confirmação lista os alertas (teste: integração).
30. **Dado** a confirmação da validação, **quando** ela abre, **então** mostra o resumo dos ajustes manuais, a linha **"N medidas ainda são estimativas: …"** quando houver (S-7), o aviso **"Este memorial tem N linhas; a BOM da OS aceita até 200"** quando passar do teto, o aviso de responsabilidade completo e o texto **"Declaro que conferi este memorial. Ele não substitui o projeto nem a ART."**; confirma com "Memorial validado" e oferece o próximo passo ("Voltar ao orçamento", quando veio de um) (teste: Vitest).
31. **Dado** um memorial `Validated`, **quando** qualquer rota tenta mudar respostas, linhas, produto ou cabeçalho, **então** responde 409 `configuration_validated`. Ele é só leitura (teste: integração).

### Revisar e cancelar
32. **Dado** um memorial `Validated`, **quando** quem tem `configurator.approve` clica "Revisar memorial", **então** nasce a revisão seguinte (mesmo número e mesma raiz) em `Suggested`, com as respostas copiadas, recalculada com a revisão liberada vigente e sem os ajustes; a validada continua valendo até a nova ser validada, quando vira `Superseded` na mesma transação (teste: integração).
33. **Dado** um memorial `Suggested`, **quando** é cancelado (pela tela, com `configurator.configure`, ou pelo contrato `CancelAsync`), **então** fica `Cancelled` com o motivo; validado não é cancelado pela tela (teste: integração).

### Lista
34. **Dado** `configurator.view`, **quando** abro Configurador de produto → Memoriais, **então** vejo as abas **A validar** (padrão), Validados e Todos, com número, produto, origem, quem calculou, há quanto tempo, o filtro **"Pedidas"** e os chips "Com pendência", "Usa valor a validar", "Regras desatualizadas" e "Não pode seguir"; busca por número. A aba "A validar" só mostra memoriais **aplicados a item de orçamento ou salvos de propósito** (cálculo não gravado nunca aparece). Vazio: "Nada a validar. Os memoriais feitos nos orçamentos aparecem aqui." (teste: integração; Vitest).

### Acesso, auditoria e módulo desligado
35. **[Segurança]** **Dado** um id de memorial inexistente ou de outro tenant, **quando** é lido ou alterado, **então** responde 404 `configuration_not_found` (teste: integração).
36. **[Segurança]** **Dado** um usuário só com `configurator.configure`, **quando** tenta validar, ajustar linha, definir produto ou revisar, **então** responde 403 `forbidden`; e ele só lê os memoriais que ele mesmo salvou (os demais, 404), porque a lista geral é de `configurator.view` (teste: integração).
37. **Dado** salvar, recalcular, ajustar, definir produto, pedir validação, validar, revisar e cancelar, **quando** acontecem, **então** a auditoria guarda o cabeçalho (antes e depois) e as linhas **só em ajuste manual e na validação** (A-5); a tela mostra o "Histórico de alterações" (teste: integração contando linhas de auditoria num recálculo de memorial com 200 linhas).
38. **[Regressão]** **Dado** um tenant sem o módulo `configurator` liberado, **quando** os contratos são chamados por outro módulo, **então** os de **leitura** respondem vazio ou "sem memorial" e os de **escrita** (`SaveAsync`, `CancelAsync`, vincular projeto) recusam com `module_not_released`; nenhuma tela ou rota do módulo atende (403 `module_not_released`) (A-8) (teste: integração do contrato com o módulo desligado).
39. **[Segurança]** **Dado** uma chamada de contrato com `quoteItemId`, **quando** o Configurador grava ou lê por origem, **então** confere a origem gravada no memorial, e não confia no id de memorial que o chamador passa (A-8) (teste: integração com id de memorial de outro item).

### Estados, ajuda e acessibilidade
40. **Dado** as telas da lista e do memorial, **então** têm carregando, vazio e erro (o que houve e "Tentar de novo"); a 400 px as linhas viram cartões e **validar funciona no celular**; ajuda em `Ajuda/configurador-memoriais.md` e `Ajuda/configurador-memorial.md`; `<Dica>` em "sugestão a validar", "Fora das regras", "Valor não cadastrado", "ajuste manual" e "Estimado" (teste: cobertura de ajuda; Vitest).
41. **[Acessibilidade]** **Dado** a tela do memorial, **então** linha ajustada aparece como texto ("Calculado 12 → Ajustado 14"), e não só riscada; alerta, bloqueio e as duas pendências têm ícone e rótulo próprios, nunca só cor; o resultado do recálculo é anunciado em região `aria-live`; o foco vai para o primeiro problema depois de uma validação recusada; o chip curto "Sugestão a validar" troca para "Validado por {nome}", e o texto completo do aviso de responsabilidade aparece só na confirmação de validar (teste: Vitest com consulta por papel e nome acessível).

## Regras de negócio e técnicas
- **O motor só sugere.** Nenhuma rota desta história libera BOM, reserva estoque, gera compra ou muda preço.
- **Dono:** só o módulo `Configurator` grava `configurations`, `configuration_lines` e `configuration_checks`.
- **Sem custo no módulo.** O Configurador lê item, unidade e conversão pelo `Inventory.Contracts`, e nunca custo.
- **Calcular não grava (A-5).** Cálculo é leitura. Memorial nasce em "Salvar memorial" ou em "Aplicar ao item", com recálculo no servidor.
- **Identidade (A-4).** `root_id` é estável entre revisões; os outros módulos guardam a raiz. O memorial tem `quote_item_id`, `project_id` e `project_item_id` anuláveis, sem FK entre módulos; os dois últimos são preenchidos pelo Comercial na aprovação (CFG-03d).
- **Imutabilidade:** `Validated`, `Superseded` e `Cancelled` nunca mudam.
- **Concorrência (S-3):** toda gravação de linha sobe a versão do cabeçalho; validar exige a versão lida.
- **Dois hashes:** `result_hash` é do cálculo; `validated_hash` é do que foi assinado (respostas, linhas finais, ajustes, produto e `definition_hash`), com número normalizado.
- **Revisão simples.** "Revisar" copia as respostas e recalcula. Comparação com o vendido e aviso de aditivo são da CFG-04a (aviso) e da CFG-04b (fluxo completo).
- **Registro profissional (S-6):** campo novo no perfil do usuário (Identity), editado por quem administra usuários; base legal de execução de contrato e exercício regular de direito; o memorial guarda a cópia e a mantém na anonimização do usuário.
- **Sem segregação obrigatória** entre quem salvou e quem valida (em fábrica pequena é a mesma pessoa); o memorial guarda os dois nomes.

## O que muda
- **Tabelas novas** (schema `configurator`): `configurations` (com `root_id`, `quote_item_id`, `project_id`, `project_item_id`, `validation_requested_at/by`, `validated_hash`, `product_defined_reason`), `configuration_lines` (com `rule_ids` jsonb) e `configuration_checks`, com os únicos e os `CHECK` do modelo de dados §2.2. Migration só aditiva.
- **Identity:** campo `professional_register` (até 40) no perfil do usuário, com a tela de edição de quem administra usuários; migration aditiva.
- **Numeração:** tipo `CFG` em `NumberFormats` (anual, 4 dígitos) e rótulo "Memorial de cálculo".
- **Contratos** (`Configurator.Contracts.IProductConfigurations`): `CalculateAsync` (sem gravar), `SaveAsync` (recalcula e grava, com a origem), `GetAsync`, `ForQuoteItemsAsync` (situação, raiz, revisão vigente, `result_hash` e `validated_hash`), `CancelAsync`. Leitura vazia e escrita recusada com o módulo não liberado.
- **Evento:** `ConfigurationValidated(ConfigurationId, RootId, Number, Revision, QuoteItemId?, ProjectId?)`, sem consumidor nesta história.
- **Endpoints** `/api/v1/configurator/configurations/*`: listar e ler (`view`, ou `configure` para as próprias e sem explicação), calcular, salvar, pedir validação e cancelar (`configure`), ajustar linha, definir produto, revisar (`approve`) e validar (`approve` + `RequireRecentTwoFactor`). A rota de validar entra na lista versionada das rotas com TOTP recente (adendo da ADR 0008 pela ADR 0059).
- **Front:** aba Memoriais do módulo e a tela do memorial; OpenAPI e cliente gerado.

## Telas e estados
- **Memoriais** (`/app/configurador/memoriais`): abas de situação, filtro "Pedidas", busca, chips; vazio, carregando e erro.
- **Memorial** (`/app/configurador/memoriais/$id`): cabeçalho (número, revisão, chip, configurador e revisão usados, quem calculou; a origem é link composto no front), Respostas (com "Estimado" e "Recalcular"), Especificação e cálculos, Verificações, Lista de materiais (com "Por quê?", "Ajustar" e "Incluir linha"), Pendências e Histórico. Ações: "Validar memorial", "Definir produto", "Pedir validação", "Revisar memorial", "Cancelar".
- **Nova simulação salva:** "Novo memorial" na lista abre as perguntas, calcula sem gravar e oferece "Salvar memorial".

## Plano de testes
- **Unidade:** transições de estado, ajuste manual (motivo, original guardado, pendência resolvida), soma de linhas do mesmo item com unidade e perda (M-3), `result_hash` e `validated_hash` estáveis, marcação "Estimado", "Regras desatualizadas".
- **Integração (Testcontainers):** `ConfigurationTests` com um configurador fictício: calcular sem gravar, salvar, recalcular, 422 das respostas, limites, ajustar, definir produto, pedir validação, 2FA recente (dentro, fora e sem 2FA), validar com versão antiga, 409 de pendência e de bloqueio, revisar e substituir, cancelar, idempotência, IDOR, `configure` sem `approve` e sem explicação, resposta sem custo, contratos de leitura e de escrita com o módulo desligado, volume de auditoria.
- **Arquitetura:** lista versionada das rotas com TOTP recente ganha a rota de validar.
- **Vitest:** agrupamento, resumo dos ajustes, estados de atenção, reapresentação do 2FA, acessibilidade.
- Sem teste de padrão repetido: as três camadas, as rotas e a ajuda já são varridas.

## Fora do escopo
- Notificação a quem valida, aviso de volta a quem pediu e a fila na Minha pauta: **CFG-03c** (Entrega 2).
- Comparação com o vendido e fluxo de revisão depois da visita técnica: **CFG-04b** (Entrega 2). O aviso mínimo na aba BOM é da **CFG-04a**.
- Promover cenário do Simular a caso de teste e travar a liberação: **CFG-02c** (Entrega 2).
- Configurar pelo orçamento: **CFG-03b**. Especificação no PDF e no contrato: **CFG-03d**. BOM da OS: **CFG-04a**.
- 2FA no ato para liberar a BOM e a estrutura padrão (decisão separada, fora desta ADR).
- E2E: **CFG-E1**.

## Pontos em aberto
- **Registro profissional (D-13, [PO] com o jurídico do tenant).** Premissa: vem do cadastro do usuário, não é digitado no ato.
- **"Validar mesmo assim" sobre bloqueio (S-8, [PO]).** Premissa: não existe.
- **Memorial salvo sem orçamento.** Premissa: existe ("Salvar memorial" na tela do módulo, origem `Standalone`), porque a Engenharia precisa conferir uma obra antes de haver orçamento.
- **Quem só tem `configure` lê o quê.** Premissa: só os memoriais que salvou, sem explicação; a CFG-03b acrescenta a leitura pelo orçamento.
- **Limite de cálculos simultâneos por tenant e global.** Premissa: valores na configuração da aplicação, medidos no teste de carga da CFG-E1.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano do configurador (Entrega 1), do modelo de dados e da ADR 0059. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): tamanho M → G; calcular não grava e o memorial é numerado ao salvar ou aplicar (A-5); raiz estável e `project_item_id` (A-4); 2FA recente em validar, trazido da CFG-03c (E-1); "Pedir validação" como marcação e filtro (E-5); "Definir produto" (E-6); explicação só com `configurator.view` (S-1); versão do cabeçalho sobe a cada ajuste e `validated_hash` (S-3); "Regras desatualizadas" (S-4); registro profissional do cadastro (S-6); chip "Estimado" (S-7); bloqueio não superável (S-8); soma de linhas com unidade e perda (M-3); limites de uso (M-6); contratos de escrita recusam com o módulo desligado (A-8); auditoria de linha só em ajuste e validação; aviso do teto de 200 linhas; acessibilidade; vocabulário de tela (revisão §4). | Claude |
| 03/12/2026 | 0.3 | Implementação. Decisões: (1) as linhas do memorial não são auditadas por entidade; cada ajuste grava um evento `LineAdjusted` (antes e depois), o recálculo que descarta ajustes grava `AdjustmentsDiscarded` e a validação grava `Validated` com o hash e as linhas finais (A-5, volume de auditoria); (2) concorrência pela versão lida conferida no servidor e pelo `xmin` do cabeçalho, que sobe a cada mudança de linha (S-3); (3) o vigente é marcado por `is_current` com índice único filtrado; na validação de uma revisão, o validado anterior vira substituído na mesma transação; (4) a revisão criada por "Revisar memorial" nasce fora do vigente até ser validada (o validado segue valendo para o orçamento); (5) o registro profissional entrou como campo do usuário (`identity.users.professional_register`, dado pessoal, até 40 caracteres, apagado na anonimização), editado em Acessos → Usuários com `identity.edit`; (6) "Novo memorial" ganhou duas leituras próprias (`GET /configurator/configurations/configurators` e `/{id}`) que devolvem só as perguntas da revisão liberada, para quem tem só `configure` (o editor pede `view`); (7) a busca de itens do configurador passou a aceitar `configurator.approve` além de `edit`, porque o ajuste de linha é da Engenharia que aprova; (8) a cota de cálculo (30/min por usuário) é uma política própria (`configurator-calculate`), separada da do Simular; (9) as respostas da Engenharia ficam em branco no formulário para virarem "Estimado" quando ninguém informa; (10) o 2FA recente da validação usa o pedido global do cliente da API (a observação não se perde). | Claude |
| 03/12/2026 | 0.4 | Correções da revisão de segurança. **S-1 (B-1, I-2, M1):** `configuration_checks.label` grava a mensagem do autor, nunca a frase da regra; a frase é montada na leitura só para quem tem `configurator.view`. Sem `view`: `checks[].id` nulo, rótulo e mensagem da verificação sem as marcas `{chave}` (viram "…"), verificação não avaliada, notas de cálculo, de verificação e de regra com erro, motivo de linha e do produto, valor de especificação com pendência e problemas de validação com textos genéricos ("… avise a Engenharia."); `lines[].scrapPct` nulo. O contrato usa sempre essa visão (também no `CalculateAsync`). **I-1:** a próxima revisão é a maior da raiz + 1 (`Configuration.Revise(int revision, …)`), e revisar de novo depois de cancelar a revisão funciona. **M2:** `validated_hash` inclui `root_id` e `revision`. **M3:** `CancelAsync` do contrato devolve 409 `concurrency_conflict` em vez de exceção. **M4 (contrato mudou):** `IProductConfigurations.GetAsync(Guid rootId, Guid quoteItemId, int? revision, …)`: o item do orçamento passou a ser obrigatório e conferido na consulta; memorial salvo no módulo não sai pelo contrato; a leitura pelo projeto entra com a CFG-03d. **M5:** `SaveAsync` com `ConfigurationSource.Project` é recusado (422 no campo `source`) até a CFG-03d trazer o id do projeto, e `quoteItemId` vazio também (nenhum memorial órfão). **M6:** `ConfiguratorPersonalDataProvider` exporta ao titular os memoriais que ele validou (número, revisão, data e a cópia do registro); a anonimização mantém a cópia (`Keep`); `responsible_register` marcado como dado pessoal (mascarado na auditoria). **M7:** nomes de pessoas da lista numa consulta só (`IUserDirectory.DisplayNamesAsync`). API: `ConfigurationCheckView.id` e `ConfigurationLineView.scrapPct` anuláveis. | Claude |
