# MKT-00m2 — Repasses: confirmar, baixar o título e lançar as despesas do canal

| Campo | Valor |
|---|---|
| ID | MKT-00m2 |
| Título | A pessoa com `marketplaces.approve` confirma os repasses conferidos, um a um ou "Confirmar N repasses sem diferença" com um 2FA; só na confirmação os títulos contra o canal são baixados, pela conciliação de vários títulos para um lançamento que já existe, e as tarifas viram despesa nas contas de "Onde lançar cada tarifa", por um contrato novo de despesa sem ordem de pagamento |
| Tamanho | M |
| Status | Concluída (12/12/2026; premissas de PO em "Implementação") |
| Requisitos | [Revisão independente](../integracoes/marketplaces/05-revisao.md) §2.1, §2.2, §3 (S-10), §4 (A-7, A-12, A-13), §5 (U-6) e §6 · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §5 (Repasse), §7 e §8.1 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.5, §5.5 e §7 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §13 · [telas](../integracoes/marketplaces/04-telas.md) §10 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §10 · ADR 0008 (adendo do 2FA no ato) · [dúvidas](../integracoes/marketplaces/duvidas.md) D-04 e D-13 · FIN-10b, CX-03, MKT-00l0 |
| Dependências | MKT-000 (preparação) · MKT-00m1 (repasses importados e conferidos) · MKT-00l e MKT-00l0 (título contra o canal e a linha da origem) · MKT-00a (varredura "módulo desligado, nada muda"). **Sem dependência de BNK-04 nem de INT-14** (A-7) |
| Bloqueia | MKT-01h, MKT-01z |
| Repositórios | ERP |
| Ordem / Marco | Entrega M5 — Repasse (2ª da entrega) |

> **Texto de tela.** "**Confirmar repasse**" → "Repasse confirmado"; no conjunto, "**Confirmar 8 repasses sem diferença**" → "8 repasses confirmados". "**Desfazer a confirmação**". **"Onde o dinheiro cai"**, **"Onde lançar cada tarifa"**, **"62% já confirmado pelo repasse"** (revisão §6). O selo da contadora só aparece nos parâmetros e aqui (U-13).

## User story
Como **dono ou financeiro**, quero **confirmar de uma vez os repasses que bateram e decidir, um a um, só os que têm diferença**, para **baixar os títulos, lançar as tarifas como despesa do canal e fechar o mês sem repetir trabalho**.

## Contexto (conferido no código em 03/12/2026)
- **A baixa de vários títulos por um lançamento já existe.** `ReconciliationService.SettleCardsAsync` (`Finance.Application/Reconciliation/ReconciliationService.Cards.cs:51-135`) recebe uma linha do extrato e de 1 a 50 títulos, confere a versão da linha, a segregação (`:72`), que os títulos são da origem certa (`:79`), estão em aberto (`:84`) e são de um terceiro só (`:89`); recusa depósito maior que o previsto (`:95-99`); baixa cada título pelo saldo, na data e na conta da linha, numa transação (`:101-133`); e deixa a diferença em aberto no último título (`:123-126`). **Só aceita `CardSettlement`**: a origem é comparada à mão em `:34` e `:79`, o que a MKT-00l0 troca pela característica `DepositSettlesMany`.
- **A conciliação nunca é apagada, só desfeita com motivo** (`BankReconciliation.cs:28-74`), e respeita o período fechado (`ReconciliationPeriodGuard.cs:25-33`).
- **Segregação e autoconfirmação (FIN-10b):** `SegregationAsync` (`ReconciliationService.SelfConfirm.cs:282-291`) recusa quem importou o extrato, salvo o parâmetro `ReconciliationSelfConfirm`, com teto por par e por dia (`:139-146`), e a confirmação por quem importou avisa os outros Proprietários (`:297`) e leva o selo "Confirmada por quem importou o extrato" (`:126`).
- **Não existe contrato para lançar despesa sem ordem de pagamento.** O lançamento sem OP é manual (`BankEntry`, `Finance.Domain/BankMovements.cs:49-101`), feito pela tela; `Finance.Contracts` não tem interface para outro módulo criá-lo (as interfaces de hoje são de títulos, formas, plano de contas e resumos). É **a única peça que falta** (A-7), e esta história a cria.
- **O DRE lê o lançamento bancário pela data** (`DreService.cs:145-148`) e ignora conta do grupo Fora da DRE (`Finance.Domain/Dre.cs:125`). **A tarifa do cartão não vira despesa hoje** (o título vale o líquido e nada lança a diferença: `DreService.cs:132-168`): não há molde a copiar.
- A MKT-00m1 entrega os repasses importados, casados e com o selo de origem; a MKT-00l, o título (que vale o líquido) e "Onde lançar cada tarifa".

## Glossário
- **Confirmar:** aceitar o efeito financeiro de um repasse conferido. Baixa os títulos e lança as despesas.
- **Sem diferença:** repasse em que toda liberação está `Matched` (dentro da tolerância por pedido da MKT-00m1) e não há movimentação sem pedido.
- **Despesa sem ordem de pagamento:** lançamento de despesa que não nasce de título a pagar nem passa pela ordem de pagamento, porque o canal já descontou o valor antes de repassar.
- **Linha do extrato:** a entrada, na conta "Onde o dinheiro cai", que corresponde ao repasse.

## A saída adotada (A-7): o que cada efeito usa

| Efeito | Entra por | Quando |
|---|---|---|
| **Cobrança** | Título contra o canal (MKT-00l), que vale o líquido | Ao virar venda |
| **Resultado gerencial** | Tarifas finais do repasse (MKT-00m1) | Na importação: "Realizado" |
| **Caixa** | Baixa dos títulos do repasse pela conciliação de vários títulos para um lançamento (o serviço de `SettleCardsAsync`, aberto à origem `MarketplaceOrder`) | Só em "Confirmar repasse" |
| **Resultado contábil** | Contrato novo `IChannelExpenses`: uma despesa por tipo de tarifa, na conta de "Onde lançar cada tarifa" | Só em "Confirmar repasse", na mesma transação da baixa |

O contrato novo é criado com **a opção mais segura**: só lança dentro de uma confirmação feita por pessoa; uma chave por repasse e tipo (repetir não lança de novo); a conta é conferida de novo pelo Financeiro; não aceita período fechado; nunca é apagado, só estornado com motivo; e **não muda o saldo** da conta "Onde o dinheiro cai", porque o que caiu foi o líquido, já contado na baixa do título. Receita (bruto, pela venda) menos despesa (tarifas) é igual ao que caiu: nada conta em dobro.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplaces`, **quando** a varredura única "módulo desligado, nada muda" da MKT-00a roda, **então** o caso desta história passa: a conciliação de cartões (`SettleCardsAsync`) aceita e recusa exatamente o que aceitava e recusava, o lançamento sem OP manual não muda e o DRE é o mesmo (teste: caso acrescentado à varredura da MKT-00a; `CardSettlementTests` sem edição; A-13).
2. **Dado** todos os tenants, **quando** a migration roda, **então** só entram colunas anuláveis de confirmação em `marketplaces.payout_imports` e a marca aditiva do lançamento de despesa de canal no Financeiro; nenhum lançamento, baixa ou conciliação existente muda (teste: migration sobre cópia).

### O que o Financeiro ganha
3. **Dado** a característica `DepositSettlesMany` da MKT-00l0, **quando** a origem `MarketplaceOrder` a recebe, **então** o serviço que hoje atende `SettleCardsAsync` aceita os títulos contra o canal com as **mesmas** conferências (versão, em aberto, um terceiro só, depósito não maior que o previsto, diferença em aberto no último título, período fechado) e é exposto ao módulo por `IChannelSettlements` em `Finance.Contracts`; títulos de cartão e de canal **não se misturam** no mesmo lançamento (teste: integração dos dois; equivalência do cartão).
4. **Dado** `IChannelExpenses.PostAsync`, **quando** é chamado com o repasse, a data, a conta "Onde o dinheiro cai" e as linhas (tipo, conta, centro de custo, valor), **então** lança uma despesa sem ordem de pagamento por tipo, na data do repasse, e devolve os ids; a mesma chave (repasse e tipo) chamada de novo devolve o que já existe; `ReverseAsync` estorna com motivo e nunca apaga (teste: integração, com chamada repetida e em paralelo).
5. **[Segurança]** **Dado** o contrato novo, **quando** recebe conta que não existe no tenant, inativa, que não aceita lançamento, de receita bruta ou do grupo Fora da DRE, valor zero ou negativo, data em período de conciliação fechado, ou é chamado **fora de uma requisição de usuário** (job, consumidor de evento), **então** recusa sem lançar nada; o autor do lançamento é a pessoa que confirmou, com a descrição "Tarifas do canal: repasse {número}" (teste: integração com cada recusa; teste de arquitetura: nenhum job referencia `IChannelExpenses`).
6. **Dado** as despesas lançadas pelo contrato, **quando** confiro o saldo da conta "Onde o dinheiro cai", **então** ele é igual à soma das baixas dos títulos (o líquido que caiu): a despesa entra no DRE e **não** no saldo (teste: integração: saldo antes e depois; conciliação da conta fecha com o extrato).

### Confirmar
7. **[Segurança]** **Dado** "Confirmar repasse", **quando** aciono, **então** exige `marketplaces.approve` e **2FA no ato**; a confirmação mostra antes o efeito ("Serão baixados N títulos contra o canal, no valor de R$ X, e lançadas despesas de R$ Y. Diferença aceita: R$ Z."); o foco inicial fica em "Cancelar" e o botão final repete o verbo (teste: integração sem a permissão e sem 2FA; Vitest).
8. **Dado** vários repasses "Sem diferença" (U-6), **quando** aciono **"Confirmar N repasses sem diferença"**, **então** o número vem da seleção, nada vem marcado ao abrir, a confirmação soma os efeitos e pede **um** 2FA para o conjunto; cada repasse é confirmado na sua transação e tem o seu resultado; a falha de um não impede os outros; repetir não confirma duas vezes; o resultado é anunciado em `aria-live` ("7 repasses confirmados. 1 com problema: ver") (teste: integração com um repasse que falha no meio; Vitest).
9. **Dado** um repasse com liberação `AmountDiffers`, movimentação `NoOrder` ou tipo de tarifa sem conta em "Onde lançar cada tarifa", **quando** tento incluí-lo em "Confirmar N repasses sem diferença", **então** ele fica fora, com o motivo e a ação ("Decidir a diferença", "Escolha a conta para lançar {tipo}"); **tolerância nunca confirma diferença acima dela** (teste: integração; Vitest).
10. **Dado** liberações `AmountDiffers`, **quando** vou confirmar o repasse, **então** escolho, por linha ou em conjunto, **"Aceitar como tarifa"** (tipo `Other`), **"Lançar ajuste"** ou **"Deixar em aberto"** (o título fica com saldo); **nenhuma diferença é resolvida sozinha**, e com diferença total diferente de zero a justificativa é obrigatória (teste: integração dos três caminhos).
11. **Dado** movimentações `NoOrder`, **quando** vou confirmar, **então** a confirmação as lista com o total e exige que a pessoa escolha, para o conjunto, "Lançar como ajuste" (na conta do tipo `Adjustment`) ou "Deixar fora deste repasse"; nunca entram caladas (teste: integração).
12. **Dado** a confirmação aceita, **quando** roda, **então**, **numa transação do Financeiro**: os títulos do repasse são baixados pelo líquido repassado, na data do repasse e na conta "Onde o dinheiro cai", ligados à linha do extrato quando há uma; as despesas das tarifas são lançadas pelas contas de "Onde lançar cada tarifa", no centro de custo da conta do canal; título `AlreadySettled` não é baixado de novo, mas as tarifas dele são lançadas; a importação vira `Confirmed`; o evento `ChannelPayoutConfirmed` sai no outbox, só com ids e valor (teste: integração).
13. **Dado** o repasse confirmado, **quando** abro o DRE, **então** as tarifas aparecem **uma vez**, na data do repasse, nas contas certas, e a receita do período não muda; antes da confirmação o DRE era idêntico ao de antes da importação (teste: integração: DRE antes de importar, depois de importar e depois de confirmar).
14. **Dado** o Resultado do canal (MKT-00n), **quando** o repasse é confirmado, **então** os números do pedido **não mudam** (já eram "Realizado" desde a importação); muda só o texto "N% já confirmado pelo repasse" e o batimento com o DRE (teste: integração comparando o resultado antes e depois de confirmar).
15. **Dado** liberações `Refund` ou `Chargeback` num repasse confirmado, **quando** entram, **então** reduzem o que é baixado, apontam o pedido e abrem a tarefa de devolução (MKT-00k2); **a venda não é estornada sozinha** e a receita só muda quando a pessoa conclui a devolução (teste: integração).

### Extrato, segregação e autoconfirmação
16. **[Segurança]** **Dado** um repasse com o selo **"arquivo enviado por {pessoa}"** (S-10), **quando** vou confirmar, **então** a ação **só existe** com o repasse ligado a uma linha do extrato da conta "Onde o dinheiro cai", de valor compatível; quem enviou o arquivo **não confirma** (403, com a mensagem da segregação), **mesmo com o parâmetro de autoconfirmação ligado**, e quem importou aquele extrato também não; o selo aparece na confirmação e na auditoria (teste: integração: sem linha, com o autor do arquivo, com o parâmetro ligado, com o autor do extrato).
17. **Dado** um repasse lido pelo sistema (origem `Api`), **quando** vou confirmar, **então** quem pode é decidido pelo parâmetro de autoconfirmação que a conciliação já tem (FIN-10b: modo, teto por confirmação e por dia): dentro dele, a pessoa confirma sozinha, o repasse leva o selo de autoconfirmado e os outros Proprietários são avisados; fora dele, vale a segregação; sem linha do extrato, o repasse é confirmado com o selo "Sem extrato" e fica na pendência de conciliação da conta (teste: integração nos modos do parâmetro e nos tetos).
18. **Dado** um repasse confirmado, **quando** quem tem `marketplaces.approve` aciona **"Desfazer a confirmação"** com motivo e 2FA no ato, **então** as baixas são estornadas, as despesas são estornadas pelo contrato, a conciliação é desfeita (nunca apagada) e a importação volta a conferida; com a data em período de conciliação fechado, a ação é recusada com a mensagem do Financeiro; as tarifas finais e o "Realizado" **ficam**, porque vêm da importação (teste: integração).

### Segurança e isolamento
19. **[Segurança]** **Dado** as rotas de confirmar e de desfazer, **quando** recebem id de repasse ou de conta do canal que não existe no tenant, ou um repasse cuja conta "Onde o dinheiro cai" não é a da conta do canal, **então** respondem 404; a confirmação **relê tudo na fonte** dentro da transação (situação do repasse, saldo e versão dos títulos, contas das tarifas, linha do extrato) e não confia no que a tela mostrou; duas confirmações juntas: uma grava, a outra recebe 409 `concurrency_conflict`; `marketplaces.approve` nunca é concedida a aplicativo conectado; confirmar, desfazer e cada escolha de diferença ficam na auditoria com quem e quando (teste: integração de IDOR e de corrida).

### Telas, estados e ajuda
20. **Dado** a aba Repasses e o detalhe do repasse, **então** a barra de ações mostra "Confirmar N repasses sem diferença" só quando há seleção, é alcançável por teclado e não tampa a última linha; o bloco **Despesas** leva o selo "A confirmar com a contadora" enquanto "Onde lançar cada tarifa" não foi confirmado, sem bloquear; estados de carregando, vazio ("Nenhum repasse para confirmar") e erro ("Não foi possível confirmar: nada foi baixado. Tentar de novo"); a 400 px tudo fica **só em leitura** ("Disponível no computador" no lugar de confirmar); `Ajuda/canais-repasse.md` no mesmo commit, com `<Dica>` em "Confirmar repasse", "Sem diferença" e "A confirmar com a contadora"; depois de confirmar, o próximo passo é "Ver o resultado do canal" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Nada é baixado nem lançado sem a confirmação de pessoa**, com `marketplaces.approve` e 2FA no ato (adendo à ADR 0008, A-12).
- **Um recebimento entra por um caminho só:** título baixado à mão é `AlreadySettled` e não é baixado de novo.
- **A confirmação não muda o resultado gerencial** (U-6): só a baixa do título e o resultado contábil.
- **Arquivo enviado por pessoa:** extrato e segregação sempre, sem autoconfirmação (S-10).
- **"Onde lançar cada tarifa" manda:** tipo sem conta bloqueia a confirmação. Conta e centro de custo são resolvidos no Marketplaces e conferidos de novo pelo Financeiro.
- **Reaproveitar, não copiar:** a baixa usa o serviço de `SettleCardsAsync`; o Financeiro não ganha um segundo caminho de "vários títulos para um lançamento".
- **Mão única:** `Marketplaces.Application → Finance.Contracts`. O Financeiro não conhece "canal": conhece títulos de uma origem e uma despesa sem OP com chave.

## O que muda
- **Contratos** (`Finance.Contracts`): `IChannelSettlements` (baixar vários títulos contra o canal por um lançamento; desfazer) e **`IChannelExpenses`** (`PostAsync`, `ReverseAsync`): o contrato novo de despesa sem ordem de pagamento.
- **Financeiro:** `MarketplaceOrder` com `DepositSettlesMany`; marca do lançamento de despesa de canal (com a chave do repasse).
- **Colunas** em `marketplaces.payout_imports`: `confirmed_by`, `confirmed_at`, `self_confirmed`, `statement_line_id`, `undo_reason`.
- **Endpoints** (`/api/v1/marketplaces/payouts`): confirmar (2FA), confirmar vários (2FA), decidir diferença, desfazer (2FA).
- **Evento:** `ChannelPayoutConfirmed`.
- **Front:** barra de ações e diálogos em `pages/channels/payouts`; OpenAPI e cliente gerado.

## Telas e estados
- **Repasses** (`/app/canais/repasses`) e **repasse** (`/app/canais/repasses/$id`): "Confirmar repasse", "Confirmar N repasses sem diferença", decisão das diferenças, "Desfazer a confirmação", conforme [telas](../integracoes/marketplaces/04-telas.md) §10.
- **Minha pauta:** "Repasses aguardando confirmação", para quem tem `marketplaces.approve`.

## Plano de testes
- **Unidade:** regra das diferenças; quem pode confirmar (origem do repasse × parâmetro × autor); o que entra em "sem diferença".
- **Integração (Testcontainers):** `ChannelPayoutConfirmTests` com o conector de teste e um extrato montado: contrato de despesa (chave, recusas, estorno, saldo intocado), baixa de vários títulos, confirmar um e vários com um 2FA, falha no meio, diferenças, sem pedido, já baixado à mão, estorno, arquivo enviado por pessoa (extrato e segregação), autoconfirmação, sem extrato, desfazer, período fechado, DRE nos três momentos, IDOR, corrida.
- **Regressão:** o caso na varredura da MKT-00a; `BankReconciliationTests`, `CardSettlementTests`, `DreTests`; equivalência da MKT-00l0.
- **Arquitetura:** nenhum job nem consumidor referencia `IChannelExpenses` ou `IChannelSettlements`.
- **Vitest:** barra de ações, diálogos, resultado em `aria-live`, selos, versão de leitura no celular.

## Fora do escopo
- Importar e conferir: **MKT-00m1**. Leitura real do relatório do Mercado Pago: **MKT-01h**.
- Entrada da mercadoria devolvida e nota de devolução: **MKT-00k2**.
- Lote de liquidação, conta de gateway e fechamento de competência da API financeira (BNK-04, INT-14): outra frente, sem relação com esta (A-7).
- Lançar como despesa a taxa do cartão, que hoje também não é lançada.
- Antecipação de recebíveis como operação financeira (só entra como tarifa do tipo `Advance`).
- E2E: **MKT-01z**.

## Pontos em aberto
- **Lote entra só por aplicativo parceiro; tarifa como despesa direta no lote (modelo §10 pontos 9 e 10; ADR 0060, pontos abertos 1 e 2).** **Decididos pela A-7 [PO]:** sem lote; o adendo pedido à ADR 0058 §10 deixa de ser necessário.
- **Como a frente A implementa a reclassificação.** **Decidido pela A-7:** não se aplica.
- **Divisão da história.** **Decidido pela revisão §2.2:** MKT-00m1 e MKT-00m2.
- **Segregação quando a importação é por job.** **Decidido pela U-6 e pela S-10** (CAs 16 e 17).
- **Diferença aceita "como tarifa" sem o canal dizer o tipo.** Premissa mantida: tipo `Other`, com a justificativa.
- **(novo) Forma do lançamento de despesa sem mexer no saldo.** O lançamento sem OP de hoje (`BankEntry`) movimenta a conta. Premissa: o contrato grava a despesa de modo que o DRE a leia e o saldo não mude (lançamento só de resultado, ou par de entrada e saída na mesma conta e data); a escolha é da implementação e o CA 6 é o que a prova. A confirmar com a contadora qual forma ela prefere ver no razão.
- **(novo) Mais de 50 títulos num repasse.** O serviço de hoje aceita de 1 a 50 títulos por lançamento. Premissa: o teto vira parâmetro para os títulos de canal, com o valor a medir na MKT-000; acima dele, a confirmação roda em blocos retomáveis.
- **(novo) Confirmar sem extrato um repasse lido pelo sistema [PO].** Premissa: permitido, com o selo "Sem extrato" e pendência de conciliação. Alternativa mais restrita: exigir a linha do extrato sempre.

- **Títulos contra o canal baixados à mão (vindo da MKT-00l, revisão M3).** Até esta história, o Financeiro aceita baixar o título contra o canal só pelo principal (sem desconto, juros, multa nem "Quitar o saldo com desconto"). A confirmação do repasse precisa reconhecer essas baixas manuais e reconciliá-las com a linha do repasse **sem lançar a tarifa em dobro**: a tarifa vira despesa uma vez só, pela linha do repasse, e a baixa manual conta como parte do líquido recebido. Ao entregar esta história, reavaliar a trava de desconto na baixa manual.

## Implementação (12/12/2026)

### Premissas de PO (opção mais conservadora, sem pergunta)
- **Confirmar sem extrato:** **não** permitido. Toda confirmação exige a linha do extrato pendente da conta "Onde o dinheiro cai", com o valor exato do repasse, entre o fim do período e alguns dias depois; sem ela, o bloqueio "Nenhuma linha do extrato…" com a ação "Ver a conciliação". O selo "Sem extrato" não existe (alternativa mais restrita do ponto em aberto).
- **A linha fecha exata:** dinheiro dos pedidos + recebimentos à mão ligados − saídas sem pedido = valor da linha, ao centavo; senão, "A linha do extrato não fecha com o repasse".
- **Teto de títulos por confirmação:** 500 (parâmetro do código); acima, o repasse fica bloqueado com a mensagem. Não há blocos retomáveis.
- **Dentro da tolerância sem decisão:** o que falta fica em aberto no título (nunca resolvido sozinho); a pessoa pode decidir no detalhe.
- **Entrada sem pedido** (valor positivo) bloqueia: lança-se pelo Financeiro. **Saída sem pedido** pede a decisão "Lançar como ajuste" ou "Deixar fora deste repasse".
- **Estorno ou contestação maior que o repasse do pedido** bloqueia; o que o estorno deixou de repassar fica em aberto mesmo com "Aceitar como tarifa" (a devolução da MKT-00k2 resolve).
- **Tarifa do título:** na confirmação, a tarifa prevista do título passa a ser a final do pedido (bruto − tarifa final = líquido), para que receita (pela venda) − despesas (as tarifas) = o que caiu, sem contar nada em dobro. "Desfazer" devolve os valores anteriores.
- **Motivo de baixa retroativa** automático: "Confirmação do repasse {número}".
- **Pedido pago à mão** (`AlreadySettled`): ligado à linha só quando a baixa à mão é do mesmo valor, na mesma conta e ainda não conciliada; senão, bloqueia com "Concilie pelo Financeiro". A trava de desconto na baixa manual continua (reavaliação fica para a MKT-01h).
- **Autoconfirmação (CA 17):** repasse lido pelo sistema segue o parâmetro da FIN-10b (modo, teto por confirmação e por dia, aviso aos Proprietários); repasse de arquivo nunca autoconfirma, e quem enviou o arquivo é recusado (403 `segregation_required`) antes de qualquer leitura do Financeiro.

### Desvios do texto da história
- **`DepositSettlesMany` não foi ligado para `MarketplaceOrder`.** Ligar mudaria os candidatos da conciliação de cartões e o resumo de vencidos (CA 1 exige cartão idêntico). A baixa contra o canal é um caminho próprio do Financeiro (`ReconciliationService.SettleChannelAsync`), com as mesmas conferências (versão, em aberto, um terceiro só, período fechado, autoconfirmação), exposto por `IChannelSettlements`; títulos de cartão e de canal não se misturam (só entram títulos cuja origem tem `ManualEdit = ByChannel`).
- **Despesa sem mexer no saldo:** tabela nova `finance.channel_expenses` (lançamento só de resultado, uma linha por repasse e tipo, índice único enquanto não estornada), lida pelo DRE (células, mudanças e razão) e contada no uso de conta e de centro de custo; não é `BankEntry`. A baixa e a conciliação ficam em `finance.channel_settlements` e `finance.channel_settlement_items` (com os valores anteriores do título, para desfazer). No lugar da "marca" de coluna da história.
- **Fonte da baixa `Channel`** (`SettlementSource`): o estorno pela tela de títulos é recusado (`settlement_from_channel_payout`); só "Desfazer a confirmação" estorna.
- **Evento extra** `ChannelPayoutUnconfirmed` ao desfazer (só ids).
- **2FA no ato** pela política de rota `RequireRecentTwoFactor` (confirmar, confirmar vários e desfazer); o diálogo de verificação do front abre sozinho no 403 `two_factor_required`.
- **"Decidir diferença"** não é rota própria: as decisões vão no corpo de "Confirmar repasse" e da prévia (`confirmation-preview`), relidas e reaplicadas na hora.
- **Minha pauta** ("Repasses aguardando confirmação") fica para depois.
- **Testes não escritos nesta entrega:** DRE nos três momentos (antes, confirmado, desfeito) e falha no meio do lote. Cobertos: unidade do planejador (diferenças, sem pedido, bloqueios, ligação da baixa à mão, estorno) e integração de confirmar e baixar, de novo e em corrida sem duplicar, saldo da conta antes e depois, 2FA e permissão, segregação do arquivo, prévia sem `finance.view`, diferença acima da tolerância com decisão e justificativa, escolha da linha entre duas do mesmo valor, desfazer com estorno e nova confirmação, desfazer em ordem com dois repasses no mesmo pedido, recusa do "Desfazer conciliação" comum, período fechado (confirmar e desfazer), modos e tetos da autoconfirmação, recusa dos contratos fora de requisição de pessoa, IDOR e a varredura do módulo desligado.

### Revisão do PR #455 (13/12/2026)
- **M1:** o "Desfazer conciliação" do Financeiro recusa (409 `reconciliation_from_channel_payout`) a conciliação de um repasse confirmado e manda usar "Desfazer a confirmação".
- **M2 (premissa conservadora):** desfazer é em ordem inversa. Se um repasse confirmado depois baixou um título do mesmo pedido, o mais antigo é recusado (409 `channel_payout_undo_order`, com o número do outro repasse) até que o posterior seja desfeito; assim o instantâneo do título (tarifa e saldo) restaurado é sempre o certo. Não se recalcula a tarifa.
- **M3:** a autoconfirmação do repasse segue a FIN-10b como a conciliação de cartões: "baixa de minha autoria" pelas baixas à mão ligadas e "par único" pela contagem de linhas pendentes do mesmo valor na janela de 3 dias. Na dúvida (outra linha igual), não autoconfirma.
- **M4:** a prévia devolve as linhas candidatas (até 10, a da data do saque primeiro); com mais de uma, a pessoa escolhe (`payout_statement_line_choice`) e a confirmação leva o `statementLineId`, que o servidor confere de novo (`payout_statement_line_changed` se deixou de ser candidata). "Confirmar vários" não escolhe: o repasse com mais de uma linha fica para o um a um.
- **B1:** quem enviou o arquivo recebe na prévia só o bloqueio de segregação, sem ler o Financeiro; sem `finance.view`, a prévia não traz a linha do extrato, as candidatas nem as contas contábeis.
- **B2:** conflito de concorrência na baixa vira resultado do item ("Recarregue") no "confirmar vários".
- **B3:** `IChannelExpenses.ReverseAsync` saiu do contrato público; o estorno da despesa é interno ao Financeiro e só corre por `IChannelSettlements.UndoAsync`, chamado só por "Desfazer a confirmação".
- **B4:** o teste de arquitetura restringe quem referencia `IChannelExpenses`, `IChannelSettlements` e `ChannelPayoutConfirmation` fora do Financeiro (confirmação, endpoints e registro do módulo).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História MKT-00m escrita a partir do plano de marketplaces (marco M5), com o repasse como lote de liquidação da frente A. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a MKT-00m foi dividida (esta é a segunda metade) e reescrita pela A-7: a baixa usa a conciliação de vários títulos para um lançamento que já existe (`SettleCardsAsync`) e a história cria o contrato de despesa sem ordem de pagamento, pela opção mais segura; U-6 ("Confirmar N repasses sem diferença" com um 2FA; a confirmação não muda o "realizado"; autoconfirmação pelo parâmetro da FIN-10b); S-10 (arquivo enviado por pessoa exige extrato e segregação); vocabulário §6; caso na varredura da MKT-00a (A-13); sem BNK-04 nem INT-14. | Claude |
| 12/12/2026 | 1.0 | Implementação: confirmar um e vários (2FA), decisões da diferença, baixa contra o canal e despesas pelos contratos do Financeiro, desfazer; premissas e desvios em "Implementação". | Claude |
| 13/12/2026 | 1.1 | Correções da revisão do PR #455 (M1 a M4, B1 a B5); ver "Revisão do PR #455". | Claude |
