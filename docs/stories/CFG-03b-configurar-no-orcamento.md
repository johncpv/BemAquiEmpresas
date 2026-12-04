# CFG-03b — "Configurar" no item do orçamento: aplicar, custo, preço e trava

| Campo | Valor |
|---|---|
| ID | CFG-03b |
| Título | O item do orçamento ganha "Configurar": o vendedor responde às perguntas do Comercial, vê a sugestão e aplica ao item o produto, a composição de material com custo vivo e o preço sugerido; o item guarda exatamente o que foi aplicado, e o tenant escolhe quando a validação da Engenharia é exigida |
| Tamanho | G |
| Entrega | 1 |
| Status | Ready (revisada em 02/12/2026; decisões do PO confirmadas em 02/12/2026) |
| Requisitos | [Plano do configurador](../produto/configurador/00-plano.md) §5.5, §6 e §7 · [revisão](../produto/configurador/05-revisao.md) §2 (E-5, E-8), §4, §5 (A-5 a A-9, A-11), §7 (S-1, S-2, S-7) e §8.3 · [modelo de dados](../produto/configurador/02-modelo-de-dados.md) §1, §3 e §4 · [telas](../produto/configurador/04-telas.md) §5 · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) §1, §4 e §6 · ADR 0055 (precificação) · ADR 0006 · stories COM-01a, COM-01b, COM-02, COM-03, COM-04a, PRC-03 |
| Dependências | CFG-03a |
| Bloqueia | CFG-03d, CFG-04a |
| Repositórios | ERP |
| Ordem | 8 da Entrega 1 |

> **Texto de tela.** No código o nome continua `configuration`. Na interface vale o vocabulário da revisão §4: **Memorial de cálculo**, **"Depende da Engenharia"** (com o motivo) e **"Não pode seguir"** (com o que mudar). O vendedor não vê "Fora das regras" nem "Valor não cadastrado".

## User story
Como **vendedor de uma fábrica sob encomenda**, quero **responder a poucas perguntas sobre a obra dentro do orçamento e receber o produto, o custo e o preço sugeridos**, para **orçar na hora, sem esperar a planilha da Engenharia e sem redigitar a especificação**.

## Contexto (conferido no código em 02/12/2026)
- `QuoteItem` tem `Kind`, `ItemId?`, `Description`, `Quantity`, `UnitCost`, `Pct`, `UnitPrice`, `PriceOverridden`, `PriceSource`, `CostOrigin` (`CostSheet`/`OwnItem`) e `CostSheetRevision`. A composição fica em `QuoteItemCost`, por natureza (`CostType`), com `ItemId`, `Quantity`, `UnitCost` e `CostSource`; o teto é de 100 linhas de composição por item (`QuoteService.Costs`).
- O custo e o preço vêm do `QuotePricingSource`, que chama a Precificação pelo `IItemPricing` (`ForItemAsync`, `LiveUnitCostsAsync`). Custo, composição e margem só saem com `quotes.view_cost`.
- **Orçamento enviado é imutável** (`QuoteService`), e **a revisão do orçamento cria `QuoteItem` com id novo, sem mapa de origem** (`QuoteService.Copy`). Enviar e aprovar **não** atualizam custo (`QuoteDocumentService.Send`). Por isso o item precisa guardar o que foi aplicado e a revisão do orçamento precisa herdar o memorial (A-6, A-7).
- **`commercial.parameters` só guarda decimal** (`CommercialParameter.Value` é `decimal?`). A opção da trava é texto: precisa de armazenamento próprio (A-9). Parâmetro de texto por tenant já existe em `tenant_settings` (`TenantParametersService`, chave `pricing.mode`).
- O precedente de contrato com módulo desligado (`StandardBomsContract`) é só de leitura; para a trava, "vazio" abriria a porta. A regra aqui é fechar (A-8).
- As referências entre módulos são três listas fixas nos testes de arquitetura (`SolutionArchitectureTests`, `PermissionRulesTests`, `EngineeringRulesTests`), atualizadas na CFG-01a. Hoje o Comercial não referencia nenhum contrato de configurador.
- A CFG-03a entrega o cálculo sem gravar, o "Salvar" que recalcula no servidor, a raiz estável do memorial (`root_id`), o `result_hash`, o `validated_hash` e a validação com 2FA no ato.

## Glossário
- **Item configurado:** item do orçamento com um memorial ligado.
- **Perguntas do Comercial:** as perguntas do configurador marcadas "Quem responde: Comercial". As de Engenharia ficam com o valor inicial ("Estimado") até a Engenharia informar.
- **Produto recomendado:** o item acabado que a regra de produto do configurador escolheu.
- **Aplicado:** a revisão e o `result_hash` do memorial cujos produto, composição e preço estão no item.
- **Trava de validação:** a regra do tenant que diz em que momento o orçamento exige o memorial validado.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem o módulo `configurator` liberado e **sem item configurado**, **quando** uso o orçamento, envio e aprovo, **então** as respostas da API e a tela são idênticas às de antes desta história: sem botão "Configurar", sem chip, sem campo novo no JSON além de nulos aditivos (teste: retrato das respostas antes e depois, no perfil `factory`).
2. **Dado** um tenant com o módulo liberado e nenhum configurador com revisão liberada, **quando** abro o orçamento, **então** o botão "Configurar" não aparece (teste: integração).
3. **Dado** todos os tenants, **quando** a migration roda, **então** só colunas anuláveis ou com padrão entram em `commercial.quote_items`; nenhum dado muda (teste: migration sobre cópia).

### Configurar
4. **Dado** o módulo liberado, um configurador com revisão liberada e um usuário com `quotes.edit` e `configurator.configure`, **quando** abro um item do orçamento em rascunho (ou "Novo item"), **então** vejo "Configurar", que abre o painel em três passos: Dados da obra, Resultado e Aplicar ao item (teste: Vitest).
5. **Dado** o passo 1, **quando** ele abre, **então** mostra só as perguntas do Comercial, com os valores iniciais preenchidos; as de Engenharia ficam recolhidas em "Dados da visita técnica (opcional agora)", com o aviso "Sem esses dados, o cálculo usa estimativas" (teste: Vitest).
6. **Dado** as respostas, **quando** avanço, **então** o Comercial chama `IProductConfigurations.CalculateAsync` e **nada é gravado**: nenhum memorial, nenhum número `CFG`, nenhum registro na lista "A validar"; fechar o painel não deixa rastro (A-5) (teste: integração contando memoriais antes e depois).
7. **Dado** o passo 2, **quando** abre, **então** mostra o chip **"Sugestão a validar"** com uma linha do aviso e "Saiba mais", o produto recomendado, a especificação (com "Estimado" nas medidas não informadas), os problemas e o preço sugerido; **não** mostra a explicação nem os cálculos intermediários (S-1) (teste: resposta da API sem esses campos para quem só tem `configure`).
8. **[Segurança]** **Dado** um usuário **sem** `quotes.view_cost`, **quando** vê o passo 2 e o passo 3, **então** **não recebe a lista de materiais**: nem itens, nem quantidades, nem custo, nem margem; só produto, especificação, problemas e preço (S-2). **Com** `quotes.view_cost`, a lista vem recolhida em "Ver lista de materiais (N itens)", com custo (teste: resposta da API nos dois perfis).
9. **Dado** um bloqueio, **quando** estou no passo 2, **então** vejo **"Não pode seguir"** com o que mudar, e o botão de avançar fica indisponível; **"Depende da Engenharia"** (com o motivo) e alerta deixam seguir, com o item marcado (teste: Vitest; integração).
10. **[Segurança]** **Dado** um usuário com `quotes.edit` e sem `configurator.configure`, **quando** chama a rota de configurar, **então** recebe 403 `forbidden`, e a tela não mostra o botão (teste: integração).

### Aplicar ao item
11. **Dado** o passo 3, **quando** ele abre, **então** mostra o que vai mudar no item, antes e depois: produto, descrição e preço sugerido (e a composição de material, com `quotes.view_cost`); nada é gravado no orçamento até "Aplicar ao item" (teste: Vitest).
12. **Dado** a confirmação, **quando** aplico, **então**, numa transação: o Configurador **recalcula e grava** o memorial (`SaveAsync`, origem `Quote` com o id do item; se o item já tem memorial `Suggested`, recalcula o mesmo) e o item recebe `ItemId` do produto recomendado, a descrição, as linhas de **Material** da composição (uma por linha do memorial, com o custo vivo pelo `IItemPricing.LiveUnitCostsAsync`), o preço sugerido pela política (ADR 0055), `configuration_root_id`, o número, a **revisão aplicada** e o **`result_hash` aplicado** (A-7) (teste: integração).
13. **Dado** linhas de composição que não são Material (mão de obra, instalação, frete, imposto, outros), **quando** aplico, **então** elas continuam como estavam; só as de Material vindas de um memorial anterior são trocadas (teste: unidade e integração).
14. **Dado** o preço do item digitado à mão (`PriceOverridden`), **quando** aplico, **então** o preço digitado fica, e a tela mostra o sugerido ao lado com "Usar o sugerido" (teste: unidade).
15. **Dado** linha do memorial sem custo (item sem custo médio nem ficha), **quando** aplico, **então** a linha entra marcada "Sem custo" e o item mostra o aviso, como o orçamento já faz (teste: integração).
16. **Dado** um memorial com mais linhas que o teto de composição do item (100), **quando** aplico, **então** responde 422 com a mensagem do teto e nada é gravado (teste: integração).
17. **Dado** o produto recomendado, **quando** o vendedor escolhe outro produto acabado, **então** a confirmação diz a consequência (**"A lista e o custo continuam os do produto recomendado"**), o item fica marcado "Produto trocado pelo vendedor" (`configured_product_overridden`) e a marca aparece na tela do memorial, composta no front (teste: integração; Vitest).
18. **Dado** o produto em "Depende da Engenharia", **quando** aplico, **então** o item fica sem `ItemId`, com a descrição "A definir pela Engenharia" e o chip "Depende da Engenharia", e o orçamento não pode ser enviado nem aprovado enquanto a Engenharia não usar "Definir produto" (CFG-03a) e o item não for atualizado (422 `item_needs_engineering`), em qualquer opção da trava (teste: integração).
19. **Dado** a quantidade do item do orçamento maior que 1, **quando** aplico, **então** a composição é por unidade do produto e o total segue a regra de hoje (teste: unidade).
20. **Dado** o item já configurado, **quando** abro, **então** vejo o chip (**Sugestão a validar** / **Validado por {nome}** / **Depende da Engenharia**), o número `CFG-…`, "Estimado: N medidas" quando houver e as ações "Ver memorial", "Reconfigurar" e **"Pedir validação"** (marcação da CFG-03a; sem notificação nesta entrega) (E-5) (teste: Vitest; integração).
21. **Dado** "Reconfigurar" num orçamento em rascunho, **quando** o memorial está `Suggested`, **então** o mesmo memorial é recalculado; **quando** está `Validated`, **então** nasce a revisão seguinte (mesma raiz), e a validada continua sendo a vigente até a nova ser validada. Em orçamento enviado ou aprovado, "Reconfigurar" não existe (teste: integração).

### O que foi aplicado é o que vale
22. **[Segurança]** **Dado** um memorial de origem `Quote`, **quando** alguém tenta recalculá-lo, cancelá-lo ou revisá-lo pela rota do próprio módulo com o orçamento **fora de rascunho**, **então** responde 409 `quote_not_draft`: memorial de orçamento só muda pelo orçamento em rascunho (A-7) (teste: integração com `configure` e orçamento enviado).
23. **Dado** que a Engenharia ajustou, definiu o produto ou revisou o memorial depois de aplicado, **quando** abro o item em rascunho, **então** vejo a faixa **"O memorial mudou depois de aplicado"** com "Atualizar o item", que mostra antes e depois de produto, composição e preço e só grava com a confirmação; **nada muda sozinho** (A-7, A-11) (teste: integração).
24. **Dado** o mesmo caso com o orçamento **enviado**, **quando** abro, **então** a faixa oferece **"Criar revisão do orçamento"** (COM-02), e a nova revisão abre com "Atualizar o item" pendente (teste: integração).
25. **Dado** o evento `ConfigurationValidated`, **quando** o Comercial o consome, **então** só marca o item para a faixa aparecer; não altera custo, preço, composição nem estado do orçamento (A-11) (teste: integração do consumidor).

### Revisão e cópia do orçamento
26. **Dado** a **revisão** de um orçamento (COM-02), **quando** o item configurado é recriado com id novo, **então** ele **herda o mesmo memorial**: mesma raiz, mesma revisão e mesmo hash aplicados; memorial validado continua validado se as respostas não mudaram; a origem do memorial passa a apontar o item da revisão corrente (A-6) (teste: integração: validar depois do envio, revisar o orçamento, atualizar o item, enviar sem laço).
27. **Dado** a **cópia** de um orçamento (COM-01b), **quando** o item é copiado, **então** o memorial é **clonado como novo** (número e raiz novos, respostas iguais, em `Suggested`), para o documento novo não dividir o memorial com o antigo (teste: integração).
28. **Dado** um item configurado removido do orçamento em rascunho, ou o orçamento perdido ou expirado, **quando** isso acontece, **então** o memorial não validado é cancelado pelo contrato `CancelAsync`; o validado fica (teste: integração).

### Trava de validação
29. **Dado** Configurações → Parâmetros com o módulo liberado, **quando** abro, **então** existe "Orçamento com memorial de cálculo: quando a validação da Engenharia é exigida" (`quotes.configuration_gate`), com **Antes de enviar o orçamento** (padrão), **Antes de aprovar o orçamento** e **Só antes da BOM**; a mudança é auditada e exige a permissão de editar parâmetros (E-8, A-9) (teste: integração).
30. **Dado** a trava em "Antes de enviar", **quando** envio um orçamento com item cujo memorial não está validado, **ou** cuja revisão e `result_hash` aplicados **não são os do validado vigente**, **então** responde 409 `configuration_not_validated` ou `configuration_not_applied`, com os itens; o diálogo diz "O item 1 tem memorial ainda não validado pela Engenharia" ou "O item 1 precisa ser atualizado com o memorial validado" e oferece "Pedir validação" ou "Atualizar o item" (teste: integração nos dois casos).
31. **Dado** a trava em "Antes de aprovar", **quando** envio com memorial não validado, **então** o envio segue, o diálogo de envio avisa **"Preço calculado sobre sugestão ainda não validada"** e o PDF leva a linha de preço sujeito à validação (CFG-03d); **quando** aprovo, vale a recusa do CA 30 (teste: integração).
32. **Dado** a trava em "Só antes da BOM", **quando** envio e aprovo, **então** os dois seguem, com o aviso do CA 31 no envio (teste: integração).
33. **[Segurança]** **Dado** a aprovação, **quando** ela confere a trava, **então** lê a situação **na fonte** (`ForQuoteItemsAsync`: situação, revisão vigente, `result_hash`, `validated_hash`) dentro da transação da aprovação e **refaz a comparação** com o que está aplicado no item; estado guardado no orçamento não basta (A-7) (teste: integração validando, ajustando por revisão e aprovando sem atualizar o item).
34. **[Segurança]** **Dado** um item com memorial e o módulo `configurator` **não liberado** (foi desligado depois), **quando** envio ou aprovo com a trava ativa, **então** o item conta como **não validado** e a operação é recusada com a mensagem "O módulo Configurador de produto está desligado; ligue-o ou remova o memorial do item"; os contratos de escrita recusam (A-8) (teste: integração desligando o módulo com item configurado).

### Segurança e isolamento
35. **[Segurança]** **Dado** uma chamada para aplicar ou ligar memorial a um item, **quando** o memorial não tem aquele item como origem (é de outro orçamento, outro item ou outro usuário), **então** responde 422; o Configurador confere a origem gravada, e não o id que o chamador passa (A-8) (teste: integração de IDOR entre orçamentos).
36. **[Segurança]** **Dado** um usuário com `quotes.view` e sem ação no `configurator`, **quando** abre o orçamento, **então** vê o chip e a especificação do item (que são do orçamento), e não a lista de materiais nem a explicação (teste: integração).
37. **Dado** duas aplicações juntas no mesmo item, **quando** chegam, **então** uma grava e a outra recebe 409 `concurrency_conflict` (teste: integração).
38. **Dado** aplicar, atualizar o item, trocar o produto e desvincular, **quando** acontecem, **então** ficam na auditoria do orçamento (antes e depois), com o número, a revisão e o hash do memorial (teste: integração).

### Independência da fábrica
39. **Dado** um tenant com `configurator` liberado e **sem** os módulos `engineering` e `production`, **quando** configuro, aplico, envio e aprovo, **então** tudo funciona; nenhuma parte desta história chama contrato da Engenharia ou da Produção (teste de arquitetura e integração num tenant de Serviços).

### Estados, ajuda e acessibilidade
40. **Dado** o painel, **então** cada passo tem carregando e erro ("Não deu para calcular agora" com "Tentar de novo"); a 400 px ocupa a tela inteira, com as perguntas em uma coluna, e funciona no celular; ao trocar de passo o foco vai para o título do passo; o resultado é anunciado em `aria-live`; o valor sugerido em cinza tem contraste suficiente; `Ajuda/comercial-orcamento-itens.md` atualizada e `<Dica>` em "Configurar", "Sugestão a validar", "Depende da Engenharia" e "Estimado"; depois de aplicar, o próximo passo oferecido é "Pedir validação" ou "Adicionar outro item" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Efeito de preço sempre confirmado.** Nada do passo 2 muda o orçamento; só "Aplicar ao item" e "Atualizar o item".
- **O Configurador não lê custo.** O custo da lista é calculado no Comercial, com as linhas (item e quantidade com perda) que o contrato devolve. A lista só chega ao navegador com `quotes.view_cost`.
- **Uma raiz por item.** O vínculo é `quote_items.configuration_root_id`, mais a revisão e o hash aplicados; a origem no memorial (`quote_item_id`) é a outra ponta, sem FK entre módulos.
- **Orçamento enviado ou aprovado não muda**, nem o memorial dele: mudança só pela revisão do orçamento, que herda o memorial.
- **A trava é do Comercial** (`quotes.configuration_gate`), em armazenamento de texto: a história escolhe, conferindo o código, entre uma coluna de texto nova em `commercial.parameters` e uma chave de `tenant_settings` lida pelo Comercial; recomendação: coluna de texto em `commercial.parameters`, para o parâmetro ficar no dono. "Só antes da BOM" não precisa de leitura em outro módulo, porque a BOM sempre exige o validado (CFG-04a).
- **Referência nova:** `Commercial.Application → Configurator.Contracts`, nas listas dos testes de arquitetura (já preparadas na CFG-01a). Nenhuma referência a `Engineering` ou `Production`.
- **Cálculo com limite:** o painel usa os limites de uso do motor (CFG-03a CA 5).

## O que muda
- **Colunas** (aditivas) em `commercial.quote_items`: `configuration_root_id` (uuid null), `configuration_number`, `applied_configuration_revision` (int null), `applied_result_hash` (texto null), `configuration_changed_at` (timestamptz null, a marca do consumidor), `configured_product_overridden` (bool, padrão `false`).
- **Parâmetro:** `quotes.configuration_gate` (`BeforeSend` padrão / `BeforeApprove` / `BeforeBom`), com o armazenamento de texto decidido acima.
- **Contrato** (`Configurator.Contracts`): `CloneAsync` (cópia do orçamento), `RebindQuoteItemAsync` (revisão do orçamento: troca a origem para o item novo) e os de CFG-03a.
- **Endpoints** no grupo de orçamentos: perguntas do Comercial de um configurador, calcular para o item (sem gravar), prévia da aplicação, aplicar, atualizar o item, desvincular.
- **Consumidor** de `ConfigurationValidated` no Comercial (só marca `configuration_changed_at`).
- **Front:** painel "Configurar" em `pages/quotes`, chip e ações no `ItemCard`, faixa "O memorial mudou depois de aplicado", opção em Parâmetros, aviso no diálogo de envio; OpenAPI e cliente gerado.

## Telas e estados
- **Painel "Configurar"** (lateral, três passos com progresso): conforme [telas](../produto/configurador/04-telas.md) §5, com a lista recolhida e só para `quotes.view_cost`.
- **Item do orçamento:** chip do memorial, número, "Estimado", "Ver memorial", "Reconfigurar", "Pedir validação" e a faixa "O memorial mudou depois de aplicado".
- **Enviar e Aprovar:** mensagem da trava com a lista de itens e o atalho certo ("Pedir validação" ou "Atualizar o item"); aviso de preço sobre sugestão quando a trava está afrouxada.
- **Parâmetros:** a opção da trava, só com o módulo liberado.

## Plano de testes
- **Unidade:** montagem da composição de Material a partir das linhas; regra do preço digitado; regra da trava por opção; comparação aplicado × validado vigente.
- **Integração (Testcontainers):** `QuoteConfigurationTests` com um configurador fictício: calcular sem gravar, aplicar, reconfigurar, trocar produto, "Depende da Engenharia", atualizar o item depois de ajuste, trava nas três opções (enviar e aprovar) com memorial não validado e com aplicado desatualizado, revisão do orçamento herdando o memorial, cópia clonando, cancelamento ao remover o item, memorial de orçamento enviado imutável pela rota do módulo, IDOR entre orçamentos, sem `view_cost` (sem lista), sem `configure`, módulo desligado com item configurado, concorrência, tenant sem `engineering` e `production`.
- **Regressão:** retrato do orçamento com o módulo desligado; `QuoteTests`, `QuoteApprovalTests`, `PricingTests`, `OpenApiDocumentTests`.
- **Arquitetura:** referência do Comercial só ao `Configurator.Contracts`.
- **Vitest:** passos do painel, antes e depois do passo 3, chip, faixa, foco e `aria-live`.

## Fora do escopo
- Especificação no PDF do orçamento e do contrato, snapshot do contrato e vínculo do memorial com o projeto: **CFG-03d**.
- Notificação a quem valida e fila na Minha pauta: **CFG-03c** (Entrega 2).
- Revisão depois da visita técnica e fluxo de aditivo: **CFG-04b** (Entrega 2).
- Checklist de Qualidade pela especificação: **CFG-04c** (Entrega 2).
- Configurar no pedido de venda, no PDV ou pela API de integração.
- Mão de obra e horas pelo memorial (o roteiro é da **CFG-06**).
- E2E: **CFG-E1**.

## Pontos em aberto
- **Trava padrão (D-05, [PO]).** Premissa: "Antes de enviar o orçamento".
- **Vendedor vê a lista de materiais (D-09, [PO]).** Premissa: só com `quotes.view_cost`, recolhida; sem a permissão, não vê itens nem quantidades.
- **Motorização como resultado (D-08).** Premissa: o produto vem do memorial e pode ser trocado com confirmação e marca.
- **Onde o texto do parâmetro é gravado (A-9).** Premissa: coluna de texto nova em `commercial.parameters`; a alternativa é `tenant_settings`.
- **Teto de 100 linhas de composição por item.** Premissa: mantido, com recusa clara; o piloto tem cerca de 43 linhas.
- **Uso em Serviços (D-21).** Premissa: esta história não depende de `engineering` nem de `production`, e isso é testado; nada específico de Serviços é construído.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano do configurador (Entrega 1). O campo dos termos mudou de `{config.chave}` para `{especificacao}` depois da conferência do `TermsDocumentTypes`. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): história dividida, e a especificação em PDF, contrato e snapshot foi para a CFG-03d (E-9, A-10: não existe campo `{especificacao}`); calcular não grava e o memorial nasce em "Aplicar ao item" (A-5); revisão do orçamento herda o memorial e só a cópia clona (A-6); item guarda revisão e `result_hash` aplicados, faixa "O memorial mudou depois de aplicado", comparação refeita na aprovação e memorial de orçamento enviado imutável (A-7); módulo desligado conta como não validado (A-8); parâmetro `quotes.configuration_gate` com armazenamento de texto e padrão "Antes de enviar" (A-9, E-8); consumidor só marca (A-11); sem explicação para quem só tem `configure` (S-1); lista de materiais só com `quotes.view_cost` (S-2); "Estimado" (S-7); "Pedir validação" como marcação (E-5); consequência da troca de produto (§8.3); acessibilidade; vocabulário de tela (§4). | Claude |
| 03/12/2026 | 1.0 | Implementada (branch feat/cfg-03b-configurar-orcamento). Decisões onde a história e o código divergiam, pela opção mais segura: (1) o item guarda também o hash do conteúdo aplicado (`applied_content_hash`), porque o `result_hash` não cobre ajustes manuais da Engenharia e a faixa "O memorial mudou" precisa vê-los; (2) as linhas de Material vindas do memorial são marcadas pelo prefixo "Memorial" na descrição da linha de custo do item; (3) a porta `IQuoteItemOrigins` (definida em `Configurator.Contracts`, implementada no Comercial) resolve o CA 22, sem o Configurador acessar tabela do Comercial; (4) "Reconfigurar" com memorial sem linhas vivas cria memorial novo em vez de 404; (5) a trava lê o parâmetro `quotes.configuration_gate` na coluna nova `commercial.parameters.text_value` (A-9); (6) a migration `ConfiguratorCfg03b` só adiciona colunas anuláveis ou com padrão em `commercial.quote_items` e `commercial.parameters`, mais um índice parcial. Corrigido junto da revisão de segurança da CFG-03a: o Comercial não depende dos rótulos das verificações, do `CheckId`, do `ScrapPct` sem `view` nem de `GetAsync` sem a origem. Fora desta entrega (ficou como pendência de UI): trocar o produto recomendado pelo painel (a API aceita `productItemId` com `confirmProductOverride`), recuperação com atalho nos erros da trava e link direto do "Ver memorial" ao memorial do item (hoje abre a lista de memoriais). | Claude |
| 03/12/2026 | 1.1 | Correções da revisão de segurança. **B-1:** no item configurado, salvar o item com outro produto ou tipo é recusado (422 "Troque o produto pelo Configurar."); a trava e o chip decidem "Depende da Engenharia" pela fonte (produto do memorial aplicado e, se ele é o mais novo, `LatestProductPending`), e o produto gravado no item só conta para o lado mais seguro. **B-2:** o calcular do contrato monta as linhas pelo resultado bruto do motor (com a perda), como o aplicar; nunca pela tela mascarada. **B-3:** na cópia, o item recebe o memorial clonado sem hashes aplicados e com "O memorial mudou depois de aplicado" (pede "Atualizar o item"); sem clone possível, o item vem sem as linhas do memorial, com o chip "Reconfigurar", e a trava recusa enviar e aprovar em qualquer opção (422 `item_needs_reconfigure`) até reconfigurar ou desvincular. **I-1:** pendências saem para o Comercial em texto fixo por tipo ("medida fora do que está cadastrado", "valor a definir pela Engenharia"), nunca o motivo do motor. **I-2:** desvincular exige `configurator.configure` com o módulo liberado (com o módulo desligado basta `quotes.edit`, saída do CA 34), pede chave de idempotência e confirmação na tela; decisão: se o aplicado não é o memorial validado (ou não dá para saber, módulo desligado), as linhas de Material do memorial saem da composição e o sugerido é refeito (o digitado fica); com o validado aplicado, as linhas ficam como comuns. **I-3:** a marca da linha do memorial passa a ser a coluna `commercial.quote_item_costs.origin` (`Configuration`), na mesma migration `ConfiguratorCfg03b` (ainda só nesta branch; a decisão (2) da versão 1.0 fica substituída); no item configurado, a composição recusa (422) tirar ou mudar linha do memorial, e a tela as mostra à parte, só leitura. **M-1:** falha ao levar o memorial para a revisão do orçamento desfaz a revisão (409 `configuration_rebind_failed`). **M-2:** contagem de materiais só com `quotes.view_cost`. **M-3:** decisão: clonar e trocar a origem do memorial não exigem `configurator.configure`, são efeito do documento (copiar ou revisar o orçamento, com `quotes.edit`/`quotes.create`). **M-4:** "Pedir validação" só com `configurator.configure`. **M-5:** o detalhe do orçamento lê os memoriais aplicados em lote (`AppliedForQuoteItemsAsync`) e os nomes numa consulta (`IUserDirectory.DisplayNamesAsync`). **M-6:** afrouxar a trava avisa os Proprietários (notificação já usada nos parâmetros); a troca fica na auditoria do parâmetro. Junto: a tela tratava o problema `blocked` como aviso (esperava `block`); corrigido. | Claude |
