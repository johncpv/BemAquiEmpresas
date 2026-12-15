# ADR 0059 — Configurador de produto: módulo próprio desligável, regras prontas sobre motor declarativo e sugestão a validar

| Campo | Valor |
|---|---|
| Status | **Aceita** (PO, 02/12/2026), depois da revisão independente de segurança, UX e arquitetura feita no mesmo dia e aplicada aqui ([05-revisao.md](../produto/configurador/05-revisao.md)) |
| Contexto de produto | [Plano do configurador](../produto/configurador/00-plano.md) |
| Relacionadas | ADR 0003 (ações), 0006 (módulos só por contratos), 0008 (2FA, adendo de 21/10/2026), 0023 §7 (campo novo em evento), 0046 (perfis e módulo oculto), 0055 (precificação), 0061 (OS do conjunto fabricado) |
| Atualizada | 06/12/2026, no fechamento da Entrega 2 ([CFG-E2](../stories/CFG-E2-fechamento-da-entrega-2.md)): §7.3 e §7.5 passam a valer; §10 registra o que entrou |

## Contexto

Fábricas sob encomenda calculam a lista de materiais de cada pedido a partir de poucos dados (dimensões, capacidade, opções). No tenant piloto isso é feito numa planilha, e o resultado é copiado à mão para o orçamento, para a BOM da OS e para o checklist de Qualidade. O ERP não tem quantidade por fórmula, tabela técnica nem avaliador de expressões.

Três forças moldam a decisão:

1. **Responsabilidade técnica.** Em produto regulado, o dimensionamento é de um profissional habilitado (Lei 6.496/1977; no piloto, ABNT NBR 16858). O sistema não pode se apresentar como autor.
2. **Segurança.** Regra escrita por usuário é a porta clássica de injeção de expressão, execução de código e negação de serviço (CWE-917; CVE-2023-32571). O benchmark cita também o CVE-2026-55254, no NCalc, que **a revisão não conseguiu confirmar**: conferir na fonte antes de esta ADR sair de Proposta. A decisão não depende dele.
3. **Produto genérico.** O ERP é multi-tenant; nenhuma regra de um cliente pode entrar no código.

Na tela, o resultado de uma obra se chama **memorial de cálculo** e o valor técnico editável, **constante técnica**. No código os nomes ficam em inglês (`configuration`, `constants`).

## Decisão

### 1. Dono e lugar

O configurador é um **módulo novo, `configurator`** ("Configurador de produto", área Fábrica), com projeto próprio em `src/Modules/Configurator/` e schema `configurator`. Fica **fora de todos os perfis de negócio**, nunca entra em `plan_modules` e é liberado por tenant, por exceção manual (ADR 0046). O precedente no código é o `conecta`, que já é declarado assim; o `partner_apps` da ADR 0058 seguirá o mesmo caminho. Decisão do PO em 02/12/2026: a fábrica de produto padronizado funciona sem ele, com a estrutura padrão e a BOM de hoje; ele só é ligado quando o produto do cliente varia a ponto de pedir configuração.

As dependências são de **mão única**: Commercial e Engineering → `Configurator.Contracts` → `Inventory.Contracts`. O Configurador não referencia Comercial, Engenharia nem Produção; o que a tela do memorial mostra do orçamento, do projeto e da BOM é composto no front. O Configurador não lê custo: o custo da lista é calculado no Comercial pelo `IItemPricing`.

**Módulo desligado fecha, não abre.** Contrato de leitura responde vazio; contrato de escrita recusa; item de orçamento com memorial e módulo não liberado conta como não validado. O precedente `StandardBomsContract` é só de leitura e não serve de modelo para trava nem para escrita.

### 2. Regras prontas na frente, motor declarativo próprio por trás

A pessoa monta o configurador com **regras prontas**: tipos de regra em português claro, cada um com um formulário curto. São eles: Quantidade fixa, Uma por…, Conta simples, Comprimento com folga, Peças por comprimento, Área, Fixo mais proporcional, O maior ou o menor entre, Escolher pela faixa, Escolher pela combinação, Valor conforme a condição e Usar o informado ou o sugerido; no bloco "Qual item", também Item conforme a condição; no bloco "Quando entra", até 3 condições; e três tipos de verificação. Os tipos vêm com o produto e servem a qualquer fábrica; o conteúdo técnico é do tenant. A **fórmula livre** é o modo avançado, para a exceção: no piloto, 2 dos cerca de 47 cálculos. Decisão do PO em 02/12/2026: intuitivo primeiro.

Cada regra pronta gera uma fórmula. **O gerador monta a árvore e imprime o texto**, nunca concatena texto; campos recusam aspas e caracteres de controle. Cada regra guarda a versão do tipo (`rule_kind_version`), e revisão liberada nunca é regerada.

As fórmulas são uma linguagem de expressão **fechada**, descrita em [03-linguagem-de-formulas.md](../produto/configurador/03-linguagem-de-formulas.md): aritmética decimal, comparação, uma lista fixa de funções (condição, arredondamento, mínimo e máximo, busca em tabela exata e por faixa, valor padrão) e dois estados especiais ("Consultar" e "A definir"). Sem laço, recursão, função do usuário, texto dinâmico, data, acesso a dados fora do configurador, nem geração ou compilação de código.

O analisador e o interpretador são **código próprio** em `Configurator.Domain`, sem dependência externa e sem relógio. O cálculo percorre a árvore com limites de tamanho, profundidade e passos; o prazo (500 ms) chega por `CancellationToken` da aplicação; há semáforo de cálculos por tenant e global. A semântica numérica da versão 1 (normalização a 12 casas antes de teto, piso e comparação) fica congelada.

### 3. Alternativas consideradas

| Alternativa | Por que não |
|---|---|
| **NCalc** (MIT) | Atende a conta, mas a superfície é maior que o necessário (funções embutidas, extensões, cache de expressão compilada) e não declara limite de recurso. Trocar a lista de funções por uma lista fechada e pôr limites daria quase o mesmo trabalho do motor próprio, com dependência a acompanhar |
| **Google CEL** (Apache-2.0) | O modelo de segurança é o certo (termina sempre, sem mutação), mas os portes .NET são de terceiros, com pouca manutenção, e um deles compila para árvore de expressão. A sintaxe é de programador, não de quem vem da planilha |
| **DynamicExpresso, Jint, Roslyn** | Executam C# ou JavaScript. Isolamento cooperativo; o próprio Jint diz não ser fronteira de segurança. Contraria a regra "sem executar código" |
| **DMN / FEEL** | Tabela de decisão cobre a seleção, não a conta; sem motor FEEL completo em .NET |
| **Motor de planilha** (HyperFormula) | JavaScript, GPLv3 ou comercial; traria o modelo de célula e intervalo, que é justamente o que se quer deixar |
| **Resolvedor de restrições** (como SAP AVC e Dynamics 365) | Resolve "escolha em qualquer ordem", que não é o problema. Custo alto, limites com decimal e autor sem controle da ordem |
| **Regras em C# por tenant** | Viola o produto genérico e exige deploy para mudar regra |

A revisão de arquitetura confirmou a escolha e acrescentou o que nenhuma biblioteca entrega: os estados "Consultar" e "A definir", a explicação por linha e a tipagem estática. O custo assumido do motor próprio é manter cerca de uma dezena de funções, os geradores e a suíte de testes da linguagem (unidade, propriedade e segurança). Função nova só com versão nova do motor.

### 4. Armazenamento: a definição é um documento

A definição de cada revisão do configurador fica em `configurator_revisions.definition` (jsonb, com `schema_version`): perguntas, constantes, cálculos, regra do produto, regras de material, verificações e cenários, cada elemento com um **id estável** preservado entre revisões. As tabelas técnicas ficam à parte, com um jsonb de linhas por tabela. Unicidade e limites são conferidos no domínio.

Motivo: salvar inteiro, copiar inteiro, liberada imutável, hash do conteúdo e exportação em JSON são operações de documento. Em doze tabelas relacionais isso custaria um diff de milhares de linhas a cada gravação, uma linha de auditoria por entidade e uma migration em todos os tenants a cada história da Entrega 2.

A **árvore não é persistida**: deriva-se ao carregar, com cache em memória da revisão liberada pela chave `definition_hash`. A auditoria do rascunho grava o hash anterior, o novo e o **resumo** do que mudou. Detalhe em [02-modelo-de-dados.md](../produto/configurador/02-modelo-de-dados.md) §2.

### 5. Sugestão a validar

1. O resultado do motor é sempre **sugestão**. Ele nunca libera BOM, reserva estoque, gera compra nem muda preço sem confirmação.
2. O memorial só serve de base à BOM da OS depois de **validado** por uma pessoa com `configurator.approve`, com 2FA no ato. A validação grava quem, quando, a revisão do configurador, a versão do motor, as entradas, o resultado, os ajustes manuais com motivo e o **hash do que foi validado**. O registro profissional vem do cadastro do usuário, não é digitado no ato.
3. A BOM nascida do memorial é rascunho e segue a liberação que já existe (ENG-02).
4. Toda tela com resultado do motor mostra o chip "Sugestão a validar" (ou "Validado por…"). O texto completo do aviso de responsabilidade, que é do tenant, aparece em três atos: liberar a revisão, validar e PDF.
5. Verificação que bloqueia continua bloqueando: não há "validar mesmo assim".
6. Quando a validação é exigida no fluxo comercial é parâmetro do Comercial (`quotes.configuration_gate`), padrão **antes de enviar o orçamento**.

### 6. Identidade do memorial e "o que foi aplicado é o que vale"

1. **Calcular não grava.** O painel do orçamento e o Simular calculam em memória; o memorial é gravado e numerado em "Aplicar ao item".
2. **Raiz estável.** O memorial tem `root_id` e número únicos para todas as revisões. Orçamento e projeto apontam para a raiz; a revisão exata vendida fica no snapshot do contrato.
3. **O item do orçamento guarda a revisão e o hash aplicados.** A trava de envio e de aprovação exige que sejam os do memorial validado vigente, e a aprovação refaz a comparação. Assim o custo e o preço do contrato não nascem de uma lista diferente da validada.
4. **Revisão do orçamento herda o memorial** (validado continua validado se as respostas não mudaram); só "Copiar orçamento" clona. Memorial de origem orçamento só muda com o orçamento em rascunho.
5. **Depois do contrato**, a aba BOM compara o validado vigente com o vendido e avisa; mudar resposta que altera o que foi vendido exige `configurator.approve` e fica marcado.
6. O evento `ConfigurationValidated` só avisa o Comercial; nada de custo ou preço muda sozinho.
7. A especificação é um bloco próprio do PDF do orçamento e do contrato, não um campo dos termos.

### 7. Versão, imutabilidade e teste

1. O configurador tem revisões `Draft` → `Released` → `Superseded`, como a estrutura padrão. Liberada nunca muda.
2. **Entrega 1:** liberar exige zero erro estático, itens ativos, a regra do produto, ao menos uma regra de material e 2FA no ato. A conferência é por **cenários** salvos no Simular, com a lista esperada colada para comparar.
3. **Entrega 2:** cenário promovido a **caso de teste** trava a liberação quando falha. **Vale desde 06/12/2026** (CFG-02c, fechada na CFG-E2): liberar roda de novo, no servidor, todos os casos de teste da revisão e recusa sem nenhum caso (`test_cases_missing`) ou com algum falhando (`test_cases_failing`). Para a próxima liberação de um configurador já liberado, o tenant promove os cenários a casos de teste antes (roteiro de implantação).
4. Cada memorial guarda a revisão do configurador e a versão do motor. Memorial validado é imutável; mudar é criar revisão. Memorial em sugestão calculado com revisão já substituída pede recálculo antes de validar.
5. **`engine_version`.** A semântica da versão 1 fica congelada. Mudança de semântica sobe a versão e nunca recalcula memorial gravado. Os casos de teste dos tenants não rodam no CI (não há dado de tenant lá): um job por tenant, disparado no deploy, roda os casos e relata diferenças (CFG-02c). **Vale desde 06/12/2026**: `ConfiguratorEngineCheckJob`, com `tenantId`, idempotente por versão, relatório em `engine_checks`.

### 8. Acesso e 2FA

1. Ações do módulo: `configurator.view/create/edit/approve/delete` e a específica `configurator.configure` (responder às perguntas e calcular, sem mexer nas regras). Configurar pelo orçamento exige também `quotes.edit` e só alcança as perguntas marcadas para o Comercial.
2. **2FA no ato** (`RequireRecentTwoFactor`) em liberar revisão, em validar memorial e em exportar o configurador, **já na Entrega 1** (vale desde 04/12/2026, CFG-E1). Este item é adendo à lista da ADR 0008, também valendo desde a Entrega 1. O 2FA do login não basta: a regra só é avaliada no login, e quem recebe a permissão com a sessão aberta agiria sem nunca ter feito 2FA. A liberação da BOM da OS e da estrutura padrão não muda nesta ADR.
3. **"Por quê?" só com `configurator.view`.** Quem tem só `configure` vê produto, especificação, problemas e preço; explicação, cálculos intermediários e constantes não saem do servidor.
4. **Lista de materiais do painel do orçamento só com `quotes.view_cost`.** Sem ela, o vendedor não vê itens nem quantidades. Custo sempre fora para quem não tem `quotes.view_cost` ou `projects.view_cost`; a explicação nunca leva custo.
5. **Exportar** exige `configurator.approve` e 2FA no ato, e é auditado: o arquivo é segredo industrial do tenant.

### 9. Configuração é dado do tenant

Nenhum configurador, tabela, constante ou texto de cliente entra em seed, migration, código ou teste. A carga é por importação na tela (JSON com esquema validado e limites), já na Entrega 1. O servidor não lê planilha, e nunca aceita árvore nem fórmula de regra pronta vindas do cliente ou do arquivo. O produto traz um exemplo genérico e fictício ("Portão sob medida"), o mesmo dos testes. Enquanto o repositório for público, o gabarito do tenant piloto fica fora dele.

### 10. Duas entregas sobre a mesma base

Decisão do PO em 02/12/2026, ajustada pela revisão independente.

- **Entrega 1 (6 a 8 semanas):** o módulo, o motor definitivo, os geradores das regras prontas, o configurador com dados técnicos, o Simular com cenários, importar e exportar com o exemplo, o memorial com validação e 2FA no ato, "Configurar" no orçamento com a trava, a especificação no PDF e no contrato e a BOM em rascunho.
- **Entrega 2 (3 a 4 semanas):** casos de teste com trava na liberação, editor avançado e comparação de revisões, fila na Minha pauta e avisos, revisão pós-visita com aviso de aditivo, checklist de Qualidade, fabricado × comprado, OS dos conjuntos e roteiro pela configuração.

**Fechamento da Entrega 2 (06/12/2026, CFG-E2):** entraram todas as histórias previstas: CFG-02c, CFG-02d, CFG-03c, CFG-04b, CFG-04c, CFG-05a, CFG-05b (Partes A e B, com a [ADR 0061](0061-os-do-conjunto-fabricado.md) aceita em 06/12/2026) e CFG-06. Nenhuma ficou para depois. O roteiro de implantação está em [configurador-implantacao.md](../operacao/configurador-implantacao.md).

O motor, os contratos e o modelo de dados da Entrega 1 são os finais: a Entrega 2 só acrescenta. A OS dos conjuntos (CFG-05b) não é só aditiva (a OS de fabricação exige item de projeto e o planejamento trata a OS sem ele de outro modo) e pede **ADR própria** antes de codar.

## Consequências

- **Positivas.** A digitação dupla some em três pontos (especificação, lista, checklist). A regra fica versionada, conferida e explicável. A superfície de ataque do motor é pequena e inteiramente nossa. O que o cliente recebe e o que a fábrica produz saem do mesmo memorial validado. Tenant sem o módulo liberado não percebe mudança.
- **Negativas.** Um analisador, um interpretador e os geradores a manter. O primeiro configurador é trabalho de engenharia (cerca de 47 cálculos e 43 regras no piloto), mitigado pelas regras prontas, pelo exemplo e pela importação. Sem resolvedor de restrições, o usuário recebe a mensagem do bloqueio em vez de ver as opções se fecharem sozinhas. A validação com 2FA no ato e a trava antes de enviar põem um passo da Engenharia antes de todo orçamento configurado sair.
- **Migração.** Só aditiva na Entrega 1: tabelas novas no schema `configurator`, colunas anuláveis em `quote_items`, `project_items`, `boms` e `bom_lines`, o registro profissional no cadastro do usuário e o parâmetro da trava no Comercial. Na Entrega 2, `items.supply_mode` (padrão `Buy` para todos), `engine_checks`, `engine_check_state` e `configurator_revisions.test_cases_passed` (CFG-02c), a origem do checklist da OS (CFG-04c), as colunas do roteiro pelo memorial na OS (CFG-06) e, com a ADR 0061, a OS do conjunto (única parte não aditiva: a troca do CHECK da OS de fabricação).

## Pontos em aberto

D-05, D-07 a D-10, D-13, D-14 e D-26 a D-30 em [duvidas.md](../produto/configurador/duvidas.md). As decisões marcadas **[PO]** na revisão foram tomadas pela opção mais segura e aguardam confirmação.
