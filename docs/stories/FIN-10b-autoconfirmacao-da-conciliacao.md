# FIN-10b — Autoconfirmação configurável da conciliação: quem importou o extrato pode confirmar a conciliação dele, conforme o parâmetro e dentro de limites

| Campo | Valor |
|---|---|
| ID | FIN-10b |
| Título | Parâmetro do Financeiro com três opções (Nunca / Só o Proprietário / Qualquer aprovador) para quem importou o OFX confirmar a própria conciliação, **desligado por padrão em todos os tenants**, só para o par exato e único até um valor máximo; selo "Confirmada por quem importou o extrato", auditoria, aviso aos outros Proprietários e desfazer |
| Tamanho | P |
| Status | Done (29/11/2026) |
| Requisitos | PRD R-FIN-8 (conciliação) · R-FIN-5 (nenhum pagamento sem OP) · R-SEC-5 · BNK-03b D13 (CA 5 e 6) · regra do produto "regras de controle de terceiros sempre configuráveis" · CLAUDE.md "o sistema sugere, mas não decide" · ADR 0008 (step-up) · ADR 0054 (modo de autoaprovação) |
| Dependências | FIN-10a (codificação do modo, step-up, concorrência e tela do parâmetro), BNK-03b |
| Bloqueia | — |
| Ordem de execução | Bloco "Pós-go-live: melhorias do produto" (nasceu da divisão da FIN-10 na revisão de 27/11/2026) |

## User story
Como **dono de uma empresa pequena**, quero **escolher se quem importou o extrato pode também confirmar a conciliação dele**, para **não ficar travado quando sou a única pessoa, sem esconder de ninguém que confirmei o que eu mesmo importei**.

## Contexto
- Hoje (`ReconciliationService.Commands.SegregationAsync`, BNK-03b D13/CA 5): quem importou o OFX não confirma a conciliação dele (403 `segregation_required`); "o Proprietário também não". Linhas vindas da API não têm a restrição. Não há parâmetro nem selo na conciliação.
- A segregação é chamada em cinco caminhos: `ReconcileAsync` (conciliar o par ou à mão), `AcceptHighAsync` (aceitar em lote as de confiança alta), `BankEntryAsync` (lançar tarifa/IOF/juros sem OP a partir da linha), `SettleAsync` (baixar título a receber a partir da linha) e `SettleCardsAsync` (baixar recebíveis de cartão pela linha).
- Risco que a regra existe para conter: **fraude de extrato**. Um OFX é um arquivo de texto; quem o importa pode editá-lo à mão. Se a mesma pessoa confirma, o extrato forjado "prova" um recebimento que não houve, uma saída que não foi para onde o sistema diz, ou serve de base para lançar despesa ou baixar título sem ninguém olhar.

## Benchmark de mercado (piso)
- **Conta Azul, Omie e Nibo:** quem importa o extrato (OFX ou integração) concilia com um clique, aceita sugestões em lote e cria lançamentos a partir da linha; nenhum dos três tem segregação entre quem importa e quem confirma, limite de valor ou selo. (Comparação feita pela experiência conhecida desses produtos, sem nova consulta às páginas dos fornecedores nesta revisão.)
- **Piso atendido:** com o parâmetro ligado, a empresa de uma pessoa importa o OFX e concilia sozinha os pares exatos, inclusive em lote, como nos três. **Acima do piso:** o padrão continua seguro (desligado), a confirmação própria tem limites, fica visível (selo, auditoria, aviso) e pode ser desfeita.
- **Abaixo do mercado, por decisão de segurança:** quem importou não lança nem baixa **a partir da linha** (os três permitem). O caminho continua possível em dois passos: lançar pelo Financeiro (FIN-04 / FIN-01, com os controles deles) e conciliar a linha com a transação criada (par exato).

## Revisão de 29/11/2026 (arquitetura, segurança, UX e mercado)
**Arquitetura**
- O dono é o **Finance**: parâmetro em `finance.parameters`, regra pura `SelfConfirmRules` (Application, sem banco), gravação em `finance.bank_reconciliations`. Nenhum outro módulo lê nem grava a conciliação; o Proprietário vem de `IUserDirectory.OwnerIdsAsync` (contrato do BuildingBlocks já usado na FIN-10a). Nada de novo em `*.Contracts` além dos campos no `FinanceLimits` (lido por quem já o lê).
- **Sem provisionamento:** diferente da FIN-10a, **todo** tenant (existente ou novo) nasce em "Nunca". O seeder `FinanceParametersSeeder` grava a chave nova com `0` sem sobrescrever; a Konebras não muda.

**Segurança (sempre a opção mais segura)**
1. **Opt-in explícito:** padrão "Nunca" em todos os tenants. Ligar, trocar o modo ou mudar o valor máximo: `settings.edit` **e** grupo Proprietário **e** código do autenticador (uso único), com concorrência (`xmin` + modo visto, 409 `parameters_changed`), auditoria antes/depois e aviso aos outros Proprietários — a mesma porta da FIN-10a, com o código validado uma vez quando as duas regras mudam no mesmo PUT.
2. **Permissão:** quem confirma o próprio extrato precisa de **`finance.approve`** nos dois modos (não basta `finance.edit`); em "Só o Proprietário", também ser do grupo Proprietário.
3. **Limites (todos obrigatórios):** (a) **só vincular**, nunca criar — os caminhos que criam dinheiro a partir da linha (`BankEntryAsync`, `SettleAsync`, `SettleCardsAsync`) continuam com 403 `segregation_required` em **todos** os modos; (b) **um par 1×1**; (c) **exato**: valor igual e o par é a sugestão de **confiança Alta** vigente (linha "não verificada pelo banco" nunca é Alta, então o OFX de contingência em conta **com** API nunca é autoconfirmado; **em conta sem API, o OFX manual é tratado como "verificado"** e pode ser Alta, por isso ali a proteção vem dos demais limites: segunda pessoa, origem conhecida e tetos por par e por dia); (d) **único**: só uma transação aberta com aquele valor na janela de ±3 dias da linha, e só uma linha pendente com aquele valor na janela da transação; (e) **valor máximo** `finance.reconciliation_self_confirm_cap` (padrão R$ 1.000,00, até R$ 10.000,00; acima, 403) e **teto diário por usuário** `finance.reconciliation_self_confirm_daily_cap` (padrão R$ 5.000,00, 5× o teto por par, até R$ 50.000,00, mesma porta de troca com código; conta também o que foi desfeito; no lote, o par que passa volta recusado com o motivo); (f) **origem autorizada**: na saída, pagamento de OP (R-FIN-5), lançamento sem OP já feito pelo Financeiro ou transferência; na entrada, título, boleto ou liquidação — nunca sem origem nem um estorno; (g) **segunda pessoa**: quem criou a transação, fez a baixa, o lançamento sem OP ou a transferência, ou pagou a OP não autoconfirma (usa `created_by` da transação, da baixa, do lançamento e da transferência e `paid_by` da OP, já gravados); (h) linha com autoconfirmação **desfeita** só é confirmada por outra pessoa.
4. **Achado 1 resolvido (cinco caminhos):** `ReconcileAsync` e `AcceptHighAsync` gravam o selo e o modo **por par** (cada `bank_reconciliation` com `self_confirmed` e `self_confirm_mode`); no lote, o par que não passa nos limites volta como recusado com o motivo (os demais seguem). Os três caminhos que criam ficam bloqueados (item 3a). O teto `ofx_bank_entry_cap` (BNK-03b CA 6) continua igual, porque esses caminhos não mudam.
5. **Achado 2 resolvido:** "Qualquer aprovador" exige `finance.approve`; CA de fraude de extrato (CA 7).
6. **Auditoria e visibilidade:** `bank_reconciliations` já é `IAuditable` (antes/depois com `self_confirmed` e o modo); selo na tela, no histórico da linha e da transação; **aviso aos outros Proprietários** a cada operação de autoconfirmação (um aviso por chamada, com a quantidade de pares; nenhum quando quem confirma é o único Proprietário).
7. **Desfazer:** a conciliação autoconfirmada se desfaz pelo "Desfazer conciliação" de sempre (motivo obrigatório; período fechado pede `finance.approve`), e a linha volta a pendente para outra pessoa conferir. Voltar o parâmetro para "Nunca" vale na hora para as próximas confirmações; as já feitas mantêm o selo.

**UX**
- Configurações → Parâmetros → Financeiro: rádios "Quem importou o extrato pode confirmar a conciliação dele?" e o valor máximo, só editáveis pelo Proprietário, com diálogo do código quando muda; `<Dica>` com os limites.
- Conciliação: no par que pode ser autoconfirmado, o botão "Conciliar" fica ativo com o aviso "Você importou este extrato. A conciliação ficará registrada como confirmada por quem importou."; "Aceitar todas de confiança alta" inclui esses pares. Na linha bloqueada, o motivo exato (fora do limite, sem `finance.approve`, não é par exato...) e, para o Proprietário com o modo em "Nunca", o atalho "Permitir que eu confirme o que importei" para Parâmetros.
- Selo "Confirmada por quem importou o extrato" (chip informativo com texto) nas conciliações do período e no histórico.
- Próximo passo: depois de autoconfirmar, a lista "Conciliadas" mostra o selo e o "Desfazer"; o aviso aos outros Proprietários leva à conciliação da conta.
- Estados: os da tela da conciliação e da tela de Parâmetros (carregando, vazio, erro) não mudam; erros novos com mensagem que diz o que fazer.
- Ajuda no mesmo commit: `Ajuda/financeiro-conciliacao.md` e `Ajuda/configuracoes-parametros.md`.

## Critérios de aceite
**Parâmetro**
1. **Dado** qualquer tenant (inclusive a Konebras e um tenant novo), **quando** o deploy roda, **então** `finance.reconciliation_self_confirm` é `0` ("Nunca") e `finance.reconciliation_self_confirm_cap` é `1000`; nenhuma linha existente muda e a conciliação se comporta como antes.
2. **Dado** Configurações → Parâmetros → Financeiro, **quando** abro, **então** vejo "Quem importou o extrato pode confirmar a conciliação dele?" com "Nunca", "Só o Proprietário" e "Qualquer aprovador", a atual marcada, o valor máximo e a `<Dica>` dos limites; quem não é Proprietário vê em leitura com "Só o Proprietário muda esta regra.".
3. **[Segurança]** **Dado** quem não é do Proprietário (mesmo com `settings.edit`), **quando** tenta mudar o modo ou o valor máximo, **então** 403 `forbidden` e nada é gravado; **dado** o Proprietário, sem 2FA ativo, sem código, ou com código errado/repetido, **então** 403 `two_factor_required`/`two_factor_invalid` e nada é gravado; com o código certo, grava, a auditoria guarda antes/depois e os outros Proprietários recebem "{usuário} mudou \"Quem importou o extrato pode confirmar a conciliação dele?\" de {antes} para {depois}."; modo visto desatualizado: 409 `parameters_changed`. "Salvar limites" sem mudar essas duas regras não pede código.

**Autoconfirmação**
4. **Dado** o modo "Nunca", **quando** quem importou o OFX tenta confirmar em qualquer um dos cinco caminhos, **então** 403 `segregation_required` como hoje (no lote, o par volta recusado).
5. **Dado** o modo "Só o Proprietário", **quando** quem importou é do Proprietário, tem `finance.approve` e o par passa nos limites, **então** concilia com `self_confirmed = true` e `self_confirm_mode = OwnerOnly`; quem importou e não é Proprietário recebe 403 `segregation_required`.
6. **Dado** o modo "Qualquer aprovador", **quando** quem importou tem `finance.approve` e o par passa nos limites, **então** concilia com o selo e o modo `AnyApprover`; sem `finance.approve`, 403 `segregation_required`.
7. **[Segurança — fraude de extrato]** **Dado** qualquer modo ligado e quem importou o OFX, **então** recebe 403 `segregation_required` (e, no lote, o par recusado com o motivo) quando: (a) tenta lançar sem OP, baixar título ou baixar recebíveis de cartão a partir da linha; (b) concilia mais de uma linha ou mais de uma transação; (c) o par não é a sugestão de confiança Alta vigente (inclusive linha não verificada pelo banco); (d) há outra transação aberta ou outra linha pendente do mesmo valor na janela de 3 dias; (e) o valor passa do máximo; (f) a linha é uma saída e a transação não é pagamento de OP, lançamento sem OP nem transferência. Nenhum desses casos grava nada.
8. **Dado** "Aceitar todas de confiança alta" com pares de linhas importadas por mim, **quando** o modo permite, **então** cada par que passa nos limites grava com o selo e o modo; os outros voltam recusados com o motivo; os Proprietários (menos eu) recebem um aviso com a quantidade autoconfirmada.
9. **[Segurança]** **Dado** uma conciliação autoconfirmada, **então** a auditoria registra quem, quando, `self_confirmed` e o modo; a tela e o histórico da linha e da transação mostram o selo "Confirmada por quem importou o extrato"; os outros Proprietários recebem "{usuário} confirmou N conciliação(ões) do extrato que importou." com o link da conciliação da conta.
10. **Dado** uma conciliação autoconfirmada, **quando** alguém a desfaz, **então** vale o "Desfazer" de sempre (motivo; período fechado com `finance.approve`), a linha volta a pendente e a conciliação desfeita mantém o selo no histórico; o fechamento do período não muda.
11. **Dado** a tela da conciliação com o modo ligado, **quando** o par pode ser autoconfirmado por mim, **então** "Conciliar" fica ativo com o aviso; quando não pode, a linha mostra o motivo; sendo Proprietário com o modo "Nunca", vejo o atalho "Permitir que eu confirme o que importei".

**Permissões**
12. Sem permissão nova: confirmar usa `finance.edit` (rota) e `finance.approve` (regra); mudar o parâmetro usa `settings.edit` + Proprietário + código. Sem seed patch.

## Regras de negócio e técnicas
- **Modo:** reusa o enum `SelfApprovalMode` (`Never`, `OwnerOnly`, `AnyApprover`) do `BemAqui.Finance.Contracts`; valor fora de 0 a 2 vale "Nunca" (falha fechada, `PaymentOrderRules.ModeOf`).
- **Regra pura** `SelfConfirmRules.Refusal(mode, isOwner, canApprove, cap, SelfConfirmPair?)` → nulo quando pode, ou o motivo em português; `SelfConfirmPair(Lines, Transactions, Amount, HighSuggestion, Unique, OutflowOriginAllowed)`. Testes de unidade da tabela.
- **Parâmetros:** chaves `finance.reconciliation_self_confirm` (padrão 0) e `finance.reconciliation_self_confirm_cap` (padrão 1000, `decimal(18,2)`, ≥ 0). `FinanceLimits` ganha `ReconciliationSelfConfirm` e `ReconciliationSelfConfirmCap`; `FinanceLimitsInput` ganha os dois (opcionais, ausente = não muda) e `ReconciliationSelfConfirmSeen`.
- **Migration aditiva** (`FinanceReconciliationSelfConfirm`): `bank_reconciliations.self_confirmed boolean not null default false` e `self_confirm_mode smallint null`. Sem UPDATE.
- **View:** `ReconPair.SelfConfirm` (o par pode ser confirmado por mim agora, como o servidor vai checar), `ReconLine.BlockedReason` com o motivo, `ReconDone.SelfConfirmed`, `ReconHistoryEntry.SelfConfirmed`, `ReconciliationView.SelfConfirmMode`.

## Permissões, eventos e tabelas
- **Permissões:** nenhuma nova.
- **Eventos:** nenhum novo; avisos pelo `INotificationService` no mesmo `SaveChanges`.
- **Tabelas:** `finance.parameters` (duas chaves novas), `finance.bank_reconciliations` (duas colunas). Atualizar `docs/03-modelo-dados.md` e `docs/04-fluxos-estados.md`.

## Fora do escopo
- Ordem de pagamento (FIN-10a).
- Autoconfirmação nos caminhos que criam lançamento ou baixa a partir da linha (decisão de segurança desta revisão).
- Conciliação automática sem clique (o sistema sugere, a pessoa confirma).

## Plano de testes
- **Unidade:** tabela de `SelfConfirmRules` (modo × Proprietário × `approve` × limites).
- **Integração (Testcontainers):** CA 1 (padrões), 3 (troca com Proprietário/código/aviso), 4 a 8 (modos, cinco caminhos, limites, lote), 9 (selo, histórico, aviso), 10 (desfazer).
- **Front (Vitest):** rádios e valor máximo só para o Proprietário, diálogo do código quando muda; regra de "Conciliar" ativo no par autoconfirmável.
- **Sem E2E** (por feature).

## Definition of Done
- [x] Critérios de aceite atendidos.
- [x] Testes de unidade, integração e front passando.
- [x] Migration aditiva; nenhum dado existente alterado; Konebras em "Nunca".
- [x] Ajudas, `docs/03`, `docs/04` e ADR 0054 (adendo) atualizados.
- [x] OpenAPI e cliente regenerados.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 27/11/2026 | 0.1 | Criada na revisão de 27/11/2026 da FIN-10, que foi dividida: a parte da conciliação veio para cá (Draft), com os achados 1 (cinco chamadas de `SegregationAsync`: `ReconcileAsync`, `BankEntryAsync`, `SettleAsync`/`SettleFromLine`, `SettleCardsAsync` e `AcceptHighAsync` em lote; selo/modo em todas e confirmação individual ou selo por par) e 2 ("Qualquer aprovador" exige `finance.approve`, mantém o teto `ofx_bank_entry_cap` e ganha CA de segurança contra fraude de extrato). Revisar antes de Ready | @po |
| 29/11/2026 | 0.2 | **Revisão de 29/11/2026 → Ready.** Arquitetura: Finance é o dono, regra pura, sem contrato novo além do `FinanceLimits`, sem provisionamento. Segurança (opção mais segura em cada ponto): **desligado por padrão em todos os tenants** (inclusive os novos, diferente da FIN-10a); ligar/trocar/mudar o máximo só pelo Proprietário com código do autenticador, concorrência, auditoria e aviso; `finance.approve` obrigatório nos dois modos; limites: só vincular (os três caminhos que criam lançamento ou baixa continuam bloqueados para quem importou, em todos os modos — resolve o achado 1 sem selo nesses caminhos), par 1×1, sugestão Alta vigente, único na janela, valor máximo (padrão R$ 1.000,00) e saída só com OP paga, lançamento sem OP ou transferência (achado 2 e R-FIN-5); selo por par no lote; aviso aos outros Proprietários a cada autoconfirmação; desfazer pelo fluxo existente. UX: rádios e valor máximo em Parâmetros, "Conciliar" ativo com aviso no par autoconfirmável, motivo exato na linha bloqueada, atalho para o Proprietário, selo na tela e no histórico, ajudas. Benchmark: Conta Azul, Omie e Nibo (piso atendido para a empresa de uma pessoa; lançar/baixar a partir da linha fica abaixo, por segurança, com caminho em dois passos). Decisões tomadas sem o PO registradas como recomendação aceita (PO 24/10). | @po |
| 29/11/2026 | 1.0 | **Done.** Implementada: chaves `finance.reconciliation_self_confirm` (0) e `finance.reconciliation_self_confirm_cap` (1000) pelo seeder (Konebras e tenants novos em "Nunca"); troca pelo Proprietário com código único, modo visto, `xmin`, auditoria e aviso (um código para as duas regras); regra pura `SelfConfirmRules`; `ReconcileAsync` e `AcceptHighAsync` gravam selo e modo por par; `BankEntryAsync`, `SettleAsync` e `SettleCardsAsync` seguem bloqueados para quem importou; aviso aos outros Proprietários por operação; view com `ReconPair.SelfConfirm`, motivo exato na linha, `ReconDone`/`ReconHistoryEntry.SelfConfirmed` e o modo; migration aditiva `FinanceReconciliationSelfConfirm` (escrita à mão porque o Docker caiu durante o `dotnet ef`: snapshot e Designer derivados do snapshot; conferir `has-pending-model-changes` no CI); telas (rádios e valor máximo em Parâmetros, "Conciliar" ativo com aviso, selo, atalho do Proprietário), ajudas, docs 03/04 e adendo da ADR 0054. **Desvio:** a `<Dica>` dos limites fica numa linha abaixo da pergunta (dentro da `legend` ela quebrava o nome acessível do grupo). Testes: SelfConfirmRulesTests, ReconciliationTests, ReconciliationUnitTests e PaymentOrderTests (47/47); OpenAPIDocumentTests e EndpointAuthorizationTests (11/11); Vitest de settings e finance (113/113); lint, tsc e build ok. | @dev |
| 29/11/2026 | 1.1 | **Revisão de segurança (achados).** A1: segunda pessoa (quem criou, baixou ou lançou a transação, ou pagou a OP, não autoconfirma; autores já gravados, sem coluna nova), mensagem em PT-BR; item 3(c) corrigido (em conta sem API, o OFX manual é "verificado"). A2: teto diário por usuário `finance.reconciliation_self_confirm_daily_cap` (padrão R$ 5.000,00, mesma porta com código; no lote, recusa com motivo). M1: linha com autoconfirmação desfeita só por outra pessoa. M2: entrada só com título, boleto ou liquidação e nunca estorno. M3: salvar limites só grava as chaves das regras do Proprietário quando mudaram (teste da corrida). B1: teto por par até R$ 10.000,00. B2/B3: lote relê o modo e avisa a cada 50 pares. B4: ajuda diz que, com um único Proprietário, só a auditoria registra. B6: Designer da migration regenerado no container Linux a partir do snapshot da main (sem colunas novas: A1 e A2 usam dados já gravados). | @dev |
