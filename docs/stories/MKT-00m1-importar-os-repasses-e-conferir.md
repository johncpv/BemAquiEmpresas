# MKT-00m1 — Repasses: importar e conferir

| Campo | Valor |
|---|---|
| ID | MKT-00m1 |
| Título | Os repasses do canal entram sozinhos (ou por arquivo enviado por uma pessoa), são casados pedido a pedido com o título contra o canal e aparecem por semana, com esperado, repassado e diferença; na importação o resultado do pedido passa a "realizado"; nada é baixado nem lançado aqui |
| Tamanho | M |
| Status | Em PR (12/12/2026) |
| Requisitos | [Revisão independente](../integracoes/marketplaces/05-revisao.md) §2.1, §2.2, §3 (S-7, S-10), §4 (A-7, A-13), §5 (U-6) e §6 · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §5 (Repasse), §7 e §8.1 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.5, §5.5, §7 e §9 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §13 · [telas](../integracoes/marketplaces/04-telas.md) §10 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §10 · [dúvidas](../integracoes/marketplaces/duvidas.md) D-04 e D-13 · FIN-10b, CX-03 |
| Dependências | MKT-000 (preparação) · MKT-00l (título contra o canal e tarifas esperadas) · MKT-00d1 (fila de chamadas) · MKT-00o (dado do comprador e eliminação) · MKT-00a (varredura "módulo desligado, nada muda"). **Sem dependência de BNK-04 nem de INT-14** (A-7) |
| Bloqueia | MKT-00m2, MKT-01h; o "realizado" da MKT-00n |
| Repositórios | ERP |
| Ordem / Marco | Entrega M5 — Repasse (1ª da entrega) |

> **Texto de tela.** Vocabulário da revisão §6: a aba se chama **Repasses** ("liberação" só no detalhe, como termo do canal); a conta de recebimento é **"Onde o dinheiro cai"**; a situação é **"Repasse ainda não conferido"**; a cobertura é **"62% já confirmado pelo repasse"**; **Tarifas do canal** incluem a comissão. No código: `payout_imports`, `payout_releases`.

## User story
Como **dono ou financeiro**, quero **ver, sem montar planilha, o que o canal repassou em cada semana contra o que eu esperava, pedido a pedido**, para **saber se o dinheiro que caiu é o que devia cair, sem virar trabalho de contador**.

## Contexto (conferido no código em 03/12/2026)
- **A decisão A-7 mudou o desenho.** A versão 0.1 fazia do repasse um lote de liquidação da API financeira (BNK-04, INT-14a, INT-14b, ADR 0058), que ainda não existe no código e foi desenhado para aplicativo parceiro. Isso saiu: a conta do lojista no canal é uma conta de recebimento comum, **"Onde o dinheiro cai"**, e os repasses são conferidos com o que o Financeiro já tem.
- **O que já existe e é reaproveitado:** um lançamento do extrato baixa vários títulos de uma vez. `ReconciliationService.SettleCardsAsync` baixa de 1 a 50 títulos de cartão de uma adquirente com uma linha do extrato, numa transação, e deixa a diferença em aberto no último título (`Finance.Application/Reconciliation/ReconciliationService.Cards.cs:45-135`); os candidatos saem de `CardCandidatesAsync` (`:27-43`). Hoje só aceita a origem `CardSettlement` (`:34` e `:79`); a abertura para o título contra o canal é da MKT-00m2.
- **Segregação e autoconfirmação já existem:** quem importou o extrato não baixa a partir da linha (`SegregationAsync`, `ReconciliationService.SelfConfirm.cs:282-291`), salvo o parâmetro de autoconfirmação da FIN-10b (`ReconciliationSelfConfirm`, com teto por par e por dia: `:139-146`), que avisa os outros Proprietários (`:297`).
- **O único leitor de arquivo financeiro de terceiro é o do extrato** (OFX: `Finance.Application/Statements/OfxParser.cs`). O relatório do canal é do módulo de canais e segue a mesma cautela.
- **O DRE lê o lançamento bancário pela data, conciliado ou não** (`DreService.cs:145-148`). Por isso nada desta história cria lançamento: importar e conferir são leitura.
- A MKT-00l entrega o título contra o canal, as tarifas esperadas e "Onde lançar cada tarifa" (`channel_fee_accounts`).

## Glossário
- **Repasse:** o dinheiro que o canal entrega numa data, para uma conta "Onde o dinheiro cai". Reúne várias liberações.
- **Liberação:** termo do canal para cada movimentação do repasse (pedido, tarifa, estorno, saque, ajuste). Vira `payout_releases`. Só aparece no detalhe.
- **Conferido:** as liberações foram casadas com os títulos e a diferença, se houver, está à vista. É leitura. **Confirmado** é o efeito financeiro, da MKT-00m2.
- **Tolerância por pedido:** valor até o qual a diferença de um pedido não impede "sem diferença". Parâmetro da conta do canal, padrão zero.
- **Arquivo enviado por pessoa:** relatório do canal subido pela tela, e não lido pelo sistema com o acesso da conta.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplaces`, **quando** a varredura única "módulo desligado, nada muda" da MKT-00a roda, **então** o caso desta história passa: contas a receber, conciliação bancária e de cartões e DRE dão o mesmo resultado, e nenhum job de repasse roda (teste: caso acrescentado à varredura da MKT-00a; A-13).
2. **Dado** todos os tenants, **quando** a migration roda, **então** só entram `payout_imports`, `payout_releases`, o tipo de numeração `REP` e a coluna de tolerância da conta do canal; nenhum dado muda (teste: migration sobre cópia).

### Importar
3. **Dado** uma conta do canal sem "Onde o dinheiro cai" definida, ou um tenant sem o módulo `finance`, **quando** abro Repasses, **então** vejo só a aba "Previsão" (os títulos contra o canal por data) e o aviso com o link para o parâmetro ("Diga onde o dinheiro deste canal cai para conferir os repasses"); nenhuma importação é oferecida (teste: integração nos dois casos).
4. **Dado** uma conta do canal conectada, com "Onde o dinheiro cai" definida, **quando** o job diário `ImportPayouts` roda (com `tenantId`, conferindo módulos e situação da conta, no lote e no tempo máximos da fila, S-9) ou a pessoa com `marketplaces.edit` envia o arquivo do canal, **então** nasce um `payout_imports` com número `REP-AAAA-NNNN`, período, origem (`Api` ou `File`), quem enviou (quando `File`), totais e as linhas `payout_releases` com tipo neutro (teste: integração com o conector de teste, pelos dois caminhos).
5. **[Segurança]** **Dado** um arquivo enviado, **quando** é recebido, **então** passa por limite de tamanho e de linhas (configuração), tipo conferido pelo conteúdo, verificação do anexo, e o conector confirma que o relatório é daquela conta; arquivo de outro vendedor, ilegível ou de layout desconhecido fica `Rejected`, **nada é gravado** e a tela diz o motivo sem repetir o conteúdo (teste: integração com cada recusa).
6. **[Segurança]** **Dado** as linhas vindas do canal, **quando** são gravadas, **então** são tratadas como não confiáveis: valores em `decimal`, só `BRL`, sem negativo fora de `Adjustment`, data dentro da janela configurada, totais **recalculados** pelo ERP e comparados com os do relatório (diferença rejeita a importação), `external_ref` único por conta; nenhum campo de comprador do relatório é gravado em `payout_releases`; texto exportado que começa por `=`, `+`, `-` ou `@` é neutralizado (teste: integração; varredura das colunas).
7. **[Segurança]** **Dado** um repasse que veio de **arquivo enviado por pessoa** (S-10), **quando** aparece na lista, no detalhe, na exportação e na auditoria, **então** leva o selo **"arquivo enviado por {pessoa}"**, que não pode ser retirado nem trocado; a importação guarda que esse repasse **sempre** exigirá o extrato e a segregação na confirmação (MKT-00m2), sem autoconfirmação; reimportar o mesmo período pela API **não** apaga o selo de um repasse já conferido por arquivo (teste: integração; Vitest do selo).
8. **Dado** o mesmo arquivo ou o mesmo período importado de novo, **quando** entra, **então** não duplica: único por `file_sha256`, por período e por `(conta, external_ref)`; a tela diz "Este repasse já foi importado" e abre o existente; relatório corrigido pelo canal substitui as linhas de um repasse **ainda não confirmado**; depois de confirmado, movimentação nova da mesma data não o altera: abre a pendência "Movimentação depois da confirmação" (teste: integração dos três casos).

### Conferir
9. **Dado** cada liberação, **quando** é casada pelo id do pedido no canal, **então** recebe `Matched` (líquido igual ao do título, ou diferença dentro da **tolerância por pedido** da conta), `AmountDiffers` (achou, com diferença acima da tolerância), `NoOrder` (sem pedido no ERP) ou `AlreadySettled` (título já baixado à mão); diferença dentro da tolerância **continua visível**, com o valor e o texto "dentro da tolerância" (teste: unidade do casamento; integração com os quatro casos e com a tolerância em zero e acima de zero).
10. **Dado** a tolerância por pedido, **quando** edito, **então** exige `marketplaces.edit` e `finance.edit`, tem teto configurável pela plataforma, é auditada com antes e depois e só vale para os repasses importados **depois** da mudança (teste: integração).
11. **Dado** uma importação aceita (U-6), **quando** as liberações de um pedido são casadas, **então** as tarifas finais são gravadas (`stage = Final`, `fees_final` no espelho), o evento `ChannelPayoutImported` sai no outbox só com ids e valor, e o pedido passa a **"Realizado"** no Resultado do canal; **nenhum título é baixado e nenhuma despesa é lançada** (teste: integração).
12. **Dado** um repasse importado e não confirmado, **quando** abro o DRE, o contas a receber e o saldo da conta "Onde o dinheiro cai", **então** são idênticos aos de antes da importação (teste: integração comparando antes e depois).
13. **Dado** a aba **Repasses**, **quando** abro, **então** a visão padrão é **por semana**: uma linha por semana e conta do canal, com esperado, repassado, diferença, quantos repasses estão "sem diferença" e o texto "62% já confirmado pelo repasse"; abrir a semana lista os repasses dela; o filtro alterna para a lista por repasse (teste: integração do agrupamento por semana de `America/Sao_Paulo`; Vitest).
14. **Dado** o detalhe de um repasse, **quando** abro, **então** vejo esperado × repassado × diferença, as liberações por pedido, as diferenças com o motivo, as movimentações sem pedido, o bloco **Despesas** (tipo → conta de "Onde lançar cada tarifa" → valor, com "Escolha a conta para lançar {tipo}" quando falta) e a linha do extrato da conta "Onde o dinheiro cai" que corresponde ao repasse, lida do Financeiro, ou "Nenhuma linha do extrato encontrada" (teste: integração; Vitest).
15. **Dado** as situações de um repasse, **quando** aparecem, **então** são **"Repasse ainda não conferido"** (importado, com liberação sem decisão), **"Sem diferença"**, **"Com diferença"** e **"Confirmado"** (MKT-00m2), sempre em chip com texto; a diferença aparece com sinal e valor, nunca só por cor (teste: Vitest).
16. **Dado** liberações `Refund` ou `Chargeback`, **quando** são importadas, **então** apontam o pedido e abrem a pendência "Estorno no repasse", com o link do pedido; **a venda não é estornada sozinha** e o título não muda (o efeito é da MKT-00k2 e da MKT-00m2) (teste: integração).

### Segurança e isolamento
17. **[Segurança]** **Dado** o relatório bruto do canal (anexo marcado como dado pessoal), **quando** passam os dias do parâmetro de retenção **contados da importação** (S-7), **então** o job diário por tenant apaga o anexo e as linhas `payout_releases` ficam; o prazo não espera a confirmação; a eliminação roda mesmo com o módulo desligado; baixar o anexo exige `marketplaces.view_buyer_data` e grava a leitura (teste: integração do job com repasse confirmado e não confirmado, e com o módulo desligado).
18. **[Segurança]** **Dado** as rotas de importação e de repasse, **quando** recebem id de importação, de repasse ou de conta do canal que não existe no tenant, **então** respondem 404; nenhuma rota aceita no corpo valor, tipo de liberação ou id de título (o casamento é sempre refeito na fonte); importar, reimportar, mudar a tolerância e baixar o anexo ficam na auditoria com quem e quando; o `payload` da fila leva só ids (teste: integração de IDOR; varredura de payload).

### Telas, estados e ajuda
19. **Dado** `/app/canais/repasses` e o detalhe, **então** há as abas **Previsão** e **Repasses**; estados de carregando, vazio ("Nenhum repasse ainda. O canal repassa o dinheiro algum tempo depois da entrega.") e erro ("O relatório do canal não pôde ser lido: tentar de novo"); a 400 px a semana e o repasse aparecem em cartões e o envio de arquivo mostra "Disponível no computador"; `Ajuda/canais-repasse.md` no mesmo commit, com `<Dica>` em "Repasse", "Diferença", "Tolerância por pedido" e "arquivo enviado por"; depois de uma importação sem diferença, o próximo passo oferecido é "Confirmar N repasses sem diferença" (MKT-00m2) (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Nada é baixado nem lançado nesta história.** Importar e conferir são leitura e preparação; o efeito financeiro é da MKT-00m2.
- **"Realizado" vem da importação** (U-6): o que o canal repassou é fato, com ou sem a baixa do título. A confirmação só governa a baixa e o resultado contábil.
- **Sem lote de liquidação** (A-7): não há `ISettlementBatches`, conta de gateway nem linha Fora da DRE. A conta "Onde o dinheiro cai" é uma conta financeira comum do tenant.
- **Arquivo enviado por pessoa é menos confiável que a leitura pelo sistema** (S-10): o selo acompanha o repasse até o fim.
- **Tolerância nunca esconde diferença:** só decide em qual grupo o repasse aparece.
- **Tarifas, contas, janela de datas, limites de arquivo, tolerância e retenção são configuração** (D-13).
- **Data:** a liberação usa a data em que o dinheiro fica disponível (`released_on`), na data de negócio de `America/Sao_Paulo`.
- **Mão única:** `Marketplaces.Application → Finance.Contracts` (só leitura, nesta história).

## O que muda
- **Tabelas** (schema `marketplaces`): `payout_imports` (com `source`, `uploaded_by`), `payout_releases`. **Coluna** em `channel_accounts`: `payout_tolerance_per_order` (`numeric(18,2)`, padrão 0). Numeração `REP`.
- **Jobs:** `ImportPayouts` (diário, por conta) e a eliminação do anexo, ambos com `tenantId`.
- **Evento:** `ChannelPayoutImported`.
- **Contrato** (`Finance.Contracts`, leitura): linhas do extrato de uma conta numa data, para mostrar a correspondência.
- **Endpoints** (`/api/v1/marketplaces/payouts`): semanas, lista, detalhe, enviar arquivo, reimportar, tolerância.
- **Front:** `pages/channels/payouts`; OpenAPI e cliente gerado.

## Telas e estados
- **Repasses** (`/app/canais/repasses`), abas Previsão e Repasses, visão por semana, e **repasse** (`/app/canais/repasses/$id`), conforme [telas](../integracoes/marketplaces/04-telas.md) §10.
- **Conta do canal → Parâmetros:** "Onde o dinheiro cai", "Tolerância por pedido" e a retenção do relatório.
- **Minha pauta:** "Repasse com diferença", para quem tem `marketplaces.approve`.

## Plano de testes
- **Unidade:** casamento das liberações; tolerância; recálculo dos totais; agrupamento por semana.
- **Integração (Testcontainers):** `ChannelPayoutImportTests` com o conector de teste: importar por API e por arquivo, recusas do arquivo, selo do arquivo enviado, reimportar, substituição, "realizado" na importação, DRE e saldo intocados, estorno, retenção contada da importação, IDOR.
- **Regressão:** o caso na varredura da MKT-00a; `BankReconciliationTests`, `CardSettlementTests`, `DreTests`.
- **Vitest:** semana, lista, detalhe, selo, situações, estados, celular.

## Fora do escopo
- Baixar os títulos, lançar as despesas, desfazer: **MKT-00m2**.
- Leitura real do relatório do Mercado Pago: **MKT-01h**.
- Entrada da mercadoria devolvida e nota de devolução: **MKT-00k2**.
- Contestar diferença no canal: é feito no painel do canal ("… no Mercado Livre (abre em outra aba)" e depois "Já fiz").
- E2E: **MKT-01z**.

## Pontos em aberto
- **Reaproveitar o lote de liquidação (D-04; modelo §10 pontos 9 e 10; ADR 0060, pontos abertos 1 e 2).** **Decidido pela A-7 [PO]:** não. Sai a lista "O que esta história precisa da frente A".
- **Divisão da história.** **Decidido pela revisão §2.2 (UX 7):** MKT-00m1 e MKT-00m2.
- **Quando o resultado vira "realizado".** **Decidido pela U-6:** na importação.
- **Segregação quando a importação é por job.** **Decidido pela U-6 e pela S-10:** vale o parâmetro de autoconfirmação da FIN-10b; arquivo enviado por pessoa nunca se autoconfirma.
- **Retenção do anexo.** **Decidido pela S-7:** contada da importação.
- **Movimentação que chega depois do repasse confirmado.** Premissa mantida: não altera o repasse; vira pendência.
- **(novo) Semana de qual dia a qual dia.** Premissa: segunda a domingo, pela data do repasse.
- **(novo) Tolerância por pedido [PO].** Premissa: padrão zero, com teto da plataforma.

## Implementação (12/12/2026)

### Premissas de PO (opção mais conservadora, sem pergunta)
- **D-04 (lote de liquidação):** decidido pela A-7: não há lote. Repasse = uma linha de `payout_imports` por conta e período (o job lê um dia por vez), com número `REP-AAAA-NNNN`.
- **D-13 (tolerância por pedido):** padrão R$ 0,00, teto da plataforma `Marketplaces:Payouts:MaxTolerancePerOrder` = R$ 50,00. A tolerância é copiada para o repasse na importação (só vale para os importados depois da mudança).
- **Limites (configuração `Marketplaces:Payouts`):** arquivo até 5 MB, até 5.000 linhas, janela de 120 dias para trás, só CSV (tipo conferido pelo conteúdo e antivírus), linha do extrato procurada até 5 dias depois do repasse.
- **Semana:** segunda a domingo, pela data final do repasse (`period_to`), em `America/Sao_Paulo`.
- **Cobertura ("62% já confirmado pelo repasse"):** dos títulos contra o canal com data prevista na semana, a parte do líquido cujo pedido já apareceu num repasse.
- **Esperado × repassado:** esperado = líquido do título de cada pedido casado (uma vez por pedido); repassado = o que o canal moveu, menos os saques. O saque é o dinheiro que sai para "Onde o dinheiro cai" e é o valor procurado no extrato.
- **Pedido ainda sem título** (espelho que não virou venda): a liberação fica "Repasse ainda não conferido" (`Pending`), e o repasse também.
- **Tarifa de tipo desconhecido** no relatório vira "Outras tarifas".
- **Movimentação depois da confirmação:** não altera o repasse; conta em `late_movements` e aparece como "Movimentação depois da confirmação" (a confirmação e a pendência formal são da MKT-00m2).
- **Estorno e contestação:** pendência informativa "Estorno no repasse" no pedido (`PayoutRefund`, ações "Marcar como visto" e "Ver o pedido").
- **Anexo do relatório:** prazo = `BuyerDataRetentionDays` dos parâmetros de pedidos do canal, contado da importação. A eliminação roda dentro do job diário de eliminação do dado do comprador (roda com o módulo desligado e com a empresa suspensa). O relatório substituído por um corrigido é apagado na hora.
- **"Ler os repasses agora"** enfileira os últimos 7 dias (repasse igual não muda nada).

### Desvios
- **Colunas além do CA 2:** `channel_accounts.receiving_account_id` ("Onde o dinheiro cai" não existia na MKT-00l) e `channel_orders.fees_final` (CA 11). Migration `PayoutsMkt00m1`, só aditiva (inclui `uploaders` e `stale_attachment_ids` da revisão).
- **Relatório recusado não é gravado** (CA 5, "nada é gravado"): `Rejected` existe no enum, mas não é persistido. A recusa pela fila vai para a Saúde da integração (`payout_rejected`).
- **Fora desta entrega:** a exportação da lista de repasses (e a neutralização de `=`, `+`, `-` e `@` que viria com ela) e o item "Repasse com diferença" na Minha pauta. O próximo passo "Confirmar N repasses sem diferença" aparece desabilitado, com "A confirmação dos repasses chega na próxima etapa" (MKT-00m2).
- **Ajuda:** além de `Ajuda/canais-repasse.md`, há `Ajuda/canais-repasse-detalhe.md` para a rota do detalhe (o teste de cobertura exige ajuda por rota). As dicas ficam na tela (Repasse, Diferença, Tolerância por pedido, arquivo enviado por, Onde o dinheiro cai).
- **Conector:** só o contrato (`GetPayoutReportAsync`, `ParsePayoutFile`, capacidade `PayoutReport`) e o conector de teste; o do Mercado Livre é da MKT-01h.

### Correções da revisão (12/12/2026)
- **Quem enviou (decisão para a MKT-00m2):** `uploaded_by` continua sendo o selo (a primeira pessoa que enviou arquivo, nunca muda). A nova coluna `uploaders` (`uuid[]`) guarda todas as pessoas que enviaram arquivo para o repasse, inclusive o relatório corrigido. A 00m2 exige que quem confirma não esteja nesse conjunto (segregação de função).
- **Anexo do relatório corrigido:** anexar arquivo novo zera `attachment_purged_at` e volta a contar o prazo, então o corrigido enviado depois da eliminação também é eliminado.
- **Troca do anexo depois do commit:** o anexo substituído vai para `stale_attachment_ids` e só é apagado depois que a importação é gravada (na hora e, se falhar, na eliminação diária). Se a gravação não acontece, o arquivo recém-gravado no storage é removido.
- **Repasse lido pelo sistema depois de um arquivo:** o hash e o anexo do arquivo saem do repasse, para o mesmo arquivo não ser recusado como "já importado".
- **Estorno no repasse:** a pendência soma os estornos do pedido. Uma pendência aberta é atualizada; uma já vista só reabre se o total passar do que foi visto.
- **Tarifa final:** liberação casada sem tarifa grava `fees_final = 0` (não nulo).
- **Lista e semanas** só mostram contas liberadas, como o resto da tela.
- **Evento `ChannelPayoutImported`:** sai de novo a cada substituição. O consumidor deve ser idempotente por `ImportId` (documentado no contrato).
- **Prazo do anexo:** lido por `BuyerDataRetention.PurgeAfter`.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História MKT-00m escrita a partir do plano de marketplaces (marco M5), com o repasse como lote de liquidação da frente A. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a MKT-00m foi dividida (esta é a primeira metade) e reescrita pela A-7: sem lote de liquidação, sem BNK-04 e sem INT-14; conta "Onde o dinheiro cai"; U-6 ("realizado" na importação, visão por semana, tolerância por pedido); S-10 (selo "arquivo enviado por {pessoa}"); S-7 (anexo com prazo contado da importação); vocabulário §6 ("Repasses", "Repasse ainda não conferido"); caso na varredura da MKT-00a (A-13). | Claude |
| 12/12/2026 | 1.0 | Implementada: importação pela fila e por arquivo, casamento com tolerância, visão por semana, detalhe, parâmetros, eliminação do anexo e testes; premissas e desvios acima. | Claude |
| 12/12/2026 | 1.1 | Correções da revisão do PR: prazo do anexo corrigido, troca do anexo depois do commit, `uploaders` para a segregação da 00m2, pendência de estorno por soma, `fees_final = 0`, filtro de contas liberadas na lista e nas semanas, hash do arquivo ao ler pelo sistema. | Claude |
