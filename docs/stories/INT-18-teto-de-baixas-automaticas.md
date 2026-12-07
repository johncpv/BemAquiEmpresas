# INT-18 — Teto de baixas automáticas por aplicativo (aguardando aprovação acima do limite)

| Campo | Valor |
|---|---|
| ID | INT-18 |
| Título | Teto de baixas automáticas por aplicativo (aguardando aprovação acima do limite) |
| Tamanho | G |
| Status | Ready (revisada 07/12/2026); decisões D8, D9, D12 e P1 a P5 pendentes de confirmação do PO |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) · [plano](../integracoes/api-financeira/00-plano.md) §4.3 · [INT-08a](INT-08a-titulo-a-receber-pela-api.md) (D19, cancelamento) · [INT-08b](INT-08b-titulo-ja-liquidado-pela-api.md) (D13 e D14, M1b) · [INT-10](INT-10-avisos-de-titulo.md) (avisos ao parceiro) · [INT-15](INT-15-saude-da-integracao.md) · ADR 0003 (ação específica) · FIN-01 |
| Dependências | INT-08a, INT-08b, INT-10 e INT-15 (na main) |
| Bloqueia | INT-99 (a rodada E2E inclui o fluxo "acima do teto") |
| Repositórios | ERP |
| Ordem | 20b (marco M5, antes da INT-99) |

## Contexto e risco
Um aplicativo parceiro comprometido pode informar títulos como pagos em massa (INT-08b) ou cancelar títulos em massa (INT-08a). Hoje a barreira é só o aviso ao Proprietário acima de 10 baixas ou R$ 50.000,00 no dia (INT-08b M1b). O PO decidiu (07/12/2026) trocar o aviso por **teto com aprovação**: nada é recusado, mas o que passa do limite espera uma pessoa.

## User story
Como **Proprietário**, quero **limitar quanto cada aplicativo parceiro baixa sozinho por dia**, para **um aplicativo comprometido ou com defeito não esvaziar a cobrança nem criar caixa fictício sem ninguém ver**.

## Critérios de aceite
1. **Tela.** Dado `partner_apps.view`, quando abro o aplicativo, então há a seção **"Limites de baixa automática"** com a chave liga/desliga e, ligada, três limites: **baixas por dia** (quantidade), **valor total por dia** e **valor máximo de uma baixa**. Sem `partner_apps.set_limits` a seção é só leitura.
2. **Operações cobertas.** Dado o limite ligado, então ele vale para: baixa de título pela API (`settlement` em título existente, INT-08b CA 3), criação de título já liquidado (INT-08b CA 1) e cancelamento de título pela API (INT-08a D19) **abaixo da alçada por valor do tenant** e **redução de valor** de título (a redução conta a **diferença**). Cada uma entra na contagem e no valor do dia. O cancelamento **acima da alçada** não consome o teto (CA 3). Demais alterações não entram.
3. **[Segurança] Cancelamento acima da alçada, com teto ligado ou não.** Dado que o aplicativo cancela título acima de `finance.cancel_approval_amount`, então o cancelamento **sempre** fica **Aguardando aprovação** (`reason: "approval_threshold"`), com o teto ligado ou desligado, e **não consome** o teto (a alçada do tenant vale sempre).
4. **Estatística.** Dado o app com histórico, então a seção mostra, dos últimos 3 meses, **média diária, maior dia e p95**, em quantidade e em valor, e a **sugestão de teto ≈ 2 × p95**, arredondada (quantidade para cima ao inteiro; valores para cima ao múltiplo de R$ 100,00; valor máximo de uma baixa: 2 × p95 das baixas individuais, arredondado igual). Posso **aceitar a sugestão** (preenche os campos) ou digitar.
5. **Sem histórico.** Dado app com menos de 30 dias de uso, então a tela diz "A sugestão aparece depois de 30 dias de uso." e não mostra estatística.
6. **App novo.** Dado aplicativo novo (Rascunho ou conexão nova), então o teto nasce **ligado** com os valores iniciais do tenant (D8) e o Proprietário é avisado de que pode ajustar. O teto nasce na **primeira conexão**; reconectar o aplicativo **mantém** limites e consumo do dia; aplicativo sem configuração é tratado como **ligado com os padrões** (falha fechada).
7. **Acima do teto.** Dado uma baixa que levaria a contagem do dia, o valor do dia ou o valor da própria baixa acima do limite, quando o aplicativo envia, então **nada é recusado**: a operação é gravada como **Aguardando aprovação**, a API responde **202** com o **próprio título** no corpo (situação real `open`), `result: "pending_approval"` (valor novo de campo existente) e o `pendingOperationId`; o título não muda (boleto não é cancelado no banco e o título continua na régua) e nenhum efeito financeiro, fiscal ou de estoque acontece.
8. **Aprovar ou recusar.** Dado operação aguardando, quando alguém com `finance.approve` aprova (individual ou **em lote**; a aprovação individual **e** a em lote pedem **2FA**), então a operação é executada **como se tivesse chegado agora**, com as mesmas regras da rota (valor, conta, período fechado, título ainda aberto). Se uma regra não vale mais, a operação fica **Não executada** com o motivo e o aprovador vê o erro. Ao **recusar** (motivo obrigatório), a operação é descartada e o título não muda.
9. **Aviso ao parceiro.** Dado operação aprovada ou recusada, então o parceiro recebe um aviso (D12: nomes pendentes de confirmação) com `pendingOperationId`, `externalId`, resultado e, na recusa, um **código** de motivo (`not_recognized`, `duplicate`, `wrong_amount`, `other`; sem nome da pessoa). O texto livre do motivo fica **interno** e não vai ao parceiro. O parceiro também pode reler a situação por `GET /api/v1/integration/pending-operations/{id}`.
10. **Idempotência.** Dado a mesma `Idempotency-Key`, então a resposta é a mesma (o mesmo 202 e o mesmo `pendingOperationId`) e nada duplica; reenviar o mesmo corpo com chave nova enquanto a operação aguarda responde 202 com a **mesma** operação pendente (não cria outra nem soma ao teto). Depois de aprovada, o reenvio igual responde 200 `unchanged`. Depois de recusada, vale o CA 23.
11. **Quem altera.** Dado a ação nova `partner_apps.set_limits`, quando alguém liga, desliga ou muda os limites, então exige a ação, o **2FA** de novo, grava **auditoria antes/depois** e **avisa os Proprietários** (sino) com o resumo ("Limite de baixa do aplicativo X: de 20 baixas para 50 baixas por dia"). Desligar o teto também exige 2FA e avisa.
12. **Contagem por dia de São Paulo.** Dado a virada do dia em `America/Sao_Paulo`, então a contagem e o valor do dia zeram nessa virada (não à meia-noite UTC).
13. **[Segurança] Corrida entre baixas simultâneas.** Dado várias baixas ao mesmo tempo do mesmo aplicativo, então a soma que passa direto **nunca ultrapassa** o teto: a conferência e a reserva do consumo são feitas por **contador transacional** (linha `partner_app_limit_usage (client_id, day)` atualizada com `UPDATE … WHERE consumido + novo <= limite` ou trava `SELECT … FOR UPDATE`, na mesma transação da gravação da operação), nunca por leitura seguida de escrita. O consumo é reservado **na mesma transação** da gravação: se a gravação falhar (422/409), a reserva **volta**. Teste de integração com 20 envios paralelos, incluindo falha no meio.
14. **[Segurança] Consumo e estorno.** Dado uma baixa que passou direto e depois é estornada, então o consumo do dia **não é devolvido** (o teto mede o que o aplicativo fez, não o saldo). Dado operação aprovada pelo ERP, então ela **não** conta no teto do dia (já passou por pessoa).
15. **[Segurança] Fronteira do limite.** Dado limite igual ao consumo + valor da baixa, então passa (limite inclusivo); um centavo a mais fica aguardando. Dado valor total ou contagem do dia já no limite, toda baixa nova do dia fica aguardando.
16. **[Segurança] Quem aprova.** Dado operação aguardando, então aprovar ou recusar exige `finance.approve` e a pessoa **não** pode ser quem alterou o limite **daquele aplicativo** nas últimas 24 h (D13, regra objetiva: não aprova nem recusa operações daquele aplicativo); a ação é auditada com o ator. O aplicativo (token de integração) **nunca** aprova nem consulta a fila de outros aplicativos (IDOR: 404).
17. **[Segurança] Alteração do teto pelo parceiro.** Dado token de aplicativo, então não existe rota de integração para ler ou mudar o teto. A seção só aparece e só grava pela API de pessoas do ERP.
18. **Fila de aprovação.** Dado `finance.approve`, quando abro **Financeiro > Aprovações > Baixas de aplicativos**, então vejo a lista (aplicativo, título, tipo, valor, data do pedido, quanto falta do teto), filtros por aplicativo e situação, seleção em lote e os botões "Aprovar" e "Recusar". Estados de carregando, vazio ("Nenhuma baixa aguardando.") e erro.
19. **Propositivo (80 %).** Dado que o uso do aplicativo passou de 80% do teto (contagem ou valor) em **5 dias do mesmo mês**, então o sistema avisa (sino e **Minha pauta**, categoria `finance.partner_limit_near`, uma vez por mês e aplicativo) com a sugestão de novo teto (a mesma regra do CA 4), a **tendência** (média dos últimos 3 meses e crescimento, não só "ajuste") e o botão **"Ajustar limite"**, que leva direto à seção com os campos preenchidos (a gravação continua exigindo 2FA e `partner_apps.set_limits`).
20. **Aviso por operação acima do teto.** Dado a primeira operação aguardando no dia de um aplicativo, então quem tem `finance.approve` recebe aviso (sino e pauta) com link para a fila; as seguintes do dia entram num resumo (uma vez por hora), como o resumo da INT-08a.
21. **Saúde (INT-15).** Dado operações aguardando há mais de 2 dias úteis, então a aba **Saúde** do aplicativo mostra "N baixas aguardando aprovação" com link para a fila; o alerta antigo `partner_daily_settlements` (INT-08b M1b) fica no lugar do consumo do teto quando o teto está ligado e continua valendo quando está desligado.
22. **[Segurança] Cancelamento e redução no teto.** Dado cancelamento acima da alçada aguardando, então ele não consome o teto (CA 3); dado cancelamento abaixo da alçada ou redução de valor, então contam como no CA 2 e, acima do teto, ficam aguardando.
23. **[Segurança] Reenvio após recusa.** Dado operação recusada, quando o aplicativo reenvia o mesmo corpo, então a API devolve a **mesma operação `rejected`** e **não executa** (como INT-08b D7). Dado `settlement` **diferente** no mesmo título, então vai **sempre para aprovação**, sem olhar o teto.
24. **[Segurança] Aprovar re-checa o aplicativo e o aprovador.** Dado operação aguardando, quando é aprovada, então a execução confere de novo: aplicativo desconectado ou suspenso, escopo ausente ou módulo não liberado deixam a operação **Não executada** com o motivo. O aprovador precisa de `finance.edit` (e `finance.create` se a operação cria título). A auditoria registra "Aplicativo X, aprovado por Y".
25. **[Segurança] Aprovar e recusar são atômicos.** Dado aprovação ou recusa, então a mudança de situação é feita com `UPDATE … WHERE status = 'pending'` e `Idempotency-Key`; duas decisões concorrentes sobre a mesma operação: a segunda recebe **409**. Teste com decisões paralelas.
26. **[Segurança] Uma operação pendente por título e tipo.** Dado **índice único parcial** `(client_id, external_id, tipo) WHERE status = 'pending'`, gravado sob a trava do título (`LockAsync`), então não existem duas pendentes iguais; outra baixa, cancelamento ou redução num título que já tem operação pendente **também vai para a fila**.
27. **Enquanto aguarda, o título fica em pausa.** Dado título com operação pendente, então os lembretes da régua e o aviso `receivable.overdue` daquele título ficam **pausados** (o boleto continua válido) e o título mostra a faixa **"Recebimento informado pelo aplicativo aguardando aprovação"**. Ao aprovar, recusar ou não executar, a régua volta ao normal (P1).
28. **Fechamento e conciliação.** Dado operações aguardando na competência, então o aceite do fechamento (INT-09b) mostra **"N operações aguardando"** e pede resolver antes; o mesmo vale para a conciliação fechada (BNK-03b).
29. **Eventos de sempre na execução.** Dado operação aprovada e executada, então emite os `receivable.settled` / `receivable.cancelled` de sempre, como se tivesse chegado agora; os tipos novos existem **só** para recusa e "não executada" (D12).
30. **[Segurança] Afrouxar o teto exige aprovar.** Dado alguém que sobe qualquer limite ou desliga o teto, então precisa também de `finance.approve` (além de `partner_apps.set_limits` e 2FA); apertar limites exige só `partner_apps.set_limits`. Editar valores exige `finance.view` (sem ele, os valores ficam ocultos e não editáveis).
31. **Implantação em apps já conectados.** Dado aplicativo já conectado antes desta story, então o teto nasce **ligado** com o **maior** entre D8 e 2 × p95 do histórico, só **15 dias depois** do aviso no `CHANGELOG` do contrato; o cenário "acima do teto" existe no **sandbox (INT-12b)** com teto baixo e é item do **checklist da homologação (INT-17)**.

- **Escopos e permissões:**
  - Ver a seção e as estatísticas: `partner_apps.view`; valores só com `finance.view` (sem ele, a seção mostra as quantidades e oculta os valores; editar valores exige `finance.view`).
  - Alterar limites: **ação nova `partner_apps.set_limits`** (ação específica, ADR 0003), no `ModuleCatalog` do módulo `partner_apps` por seed; o grupo Proprietário a recebe. **Afrouxar** (subir limite ou desligar) exige também `finance.approve` (CA 30). Ninguém concede o que não tem (ADR 0008).
  - Aprovar e recusar: `finance.approve`, mais `finance.edit` para executar (e `finance.create` se a operação cria título); aprovação individual e em lote com 2FA.
  - API de integração: escopos reais `finance.create` (criação de título já liquidado) e `finance.edit` (baixa, cancelamento, redução). `GET /api/v1/integration/pending-operations/{id}` usa `finance.view`; a rota entra no `partner-finance-v1` e no OpenAPI. Nenhum escopo novo.
- **Auditoria:** alteração do limite (antes/depois, ator, 2FA), operação pendente criada, aprovada, recusada e não executada (entidade `PartnerPendingOperation`, `IAuditable`; texto "Aplicativo X, aprovado por Y"; decisão com `Idempotency-Key`); contador de uso não é auditado linha a linha (alto volume), mas o resumo do dia é gravado.
- **Migration:** `PartnerAutoSettleLimitsInt18`, aditiva: colunas de limite em `finance.partner_account_settings` (ligado, baixas por dia, valor por dia, valor máximo da baixa); tabelas `finance.partner_limit_usage (client_id, day_sp, count, amount)` e `finance.partner_pending_operations`; parâmetros do tenant por seed (D8).
- **Ajuda:** `Ajuda/configuracoes-integracoes-limites-de-baixa.md` (seção na página do aplicativo), `Ajuda/financeiro-aprovacoes-baixas-de-aplicativos.md` (fila nova) e acréscimo em `Ajuda/financeiro-receber-titulo.md` ("Aguardando aprovação"). Termos com `<Dica>`: p95, teto, alçada.
- **Contrato (`partner-finance-v1`, aditivo; também `openapi-integration-v1`):** nova resposta **202** nas rotas `PUT /receivables/{externalId}` (com `settlement`) e no cancelamento, com corpo = **o próprio título** (situação real `open`) acrescido de `result: "pending_approval"` (valor novo de campo existente), `pendingOperationId` e `reason: "daily_count" | "daily_amount" | "single_amount" | "approval_threshold"`; `GET /api/v1/integration/pending-operations/{id}` (situação `pending_approval`, `approved`, `rejected`, `not_executed`); novos avisos só para recusa e "não executada" (D12; a aprovação usa os eventos de sempre, CA 29); recusa com código `not_recognized | duplicate | wrong_amount | other`; código de erro nenhum novo. **Aviso prévio** de 15 dias no `CHANGELOG` antes de ligar o teto para quem já está conectado (CA 31). O `CHANGELOG` do contrato ganha a linha e o teste de compatibilidade (INT-16 CA 3) continua verde, pois só cresce.

## Decisões a confirmar (opção conservadora; o PO decidiu o desenho, não estes pontos)

| # | Dúvida | Decisão proposta | Alternativa |
|---|---|---|---|
| D1 | Operações acima do teto | Ficam **Aguardando aprovação**; nada é recusado (decisão do PO, 07/12/2026) | Recusar com 429 |
| D2 | O que conta no teto | Baixa (existente ou já liquidada), cancelamento **abaixo** da alçada e redução de valor (a diferença). Cancelamento acima da alçada vai sempre para aprovação e **não** consome o teto | Contar qualquer alteração |
| D3 | Cancelamento acima da alçada | Aguarda aprovação com o teto ligado ou desligado (decisão do PO, item 21; CA 3) | Passar direto |
| D4 | Estimativa | p95 dos últimos 3 meses, teto sugerido = 2 × p95 arredondado | Média + 3 desvios |
| D5 | Dia | Dia de São Paulo | UTC |
| D6 | Estorno | Não devolve consumo (CA 14) | Devolver ao estornar |
| D7 | Operação aprovada | Não conta no teto (CA 14) | Contar |
| D8 | **Valores iniciais do app novo (pendente de confirmação)** | Parâmetros do tenant `finance.partner_limit_default_count` = **10 baixas/dia**, `finance.partner_limit_default_daily_amount` = **R$ 20.000,00/dia** e `finance.partner_limit_default_single_amount` = **R$ 5.000,00 por baixa** (coerentes com os avisos de 10 baixas e R$ 50.000,00 da INT-08b, mais apertados) | Copiar os avisos da INT-08b (10 e R$ 50.000,00) |
| D9 | Expiração da operação aguardando | **Não expira**; aparece na Saúde após 2 dias úteis (CA 21); o parceiro é avisado do atraso a cada 7 dias (pendente de confirmação) | Expirar em 7 dias com recusa automática |
| D10 | Mudança de limite com operações aguardando | Não reavalia as já aguardando (continuam na fila) | Liberar sozinhas as que passaram a caber |
| D11 | Teto desligado | Pode ser desligado com 2FA, aviso aos Proprietários e auditoria; o desligamento não libera as operações aguardando | Proibir desligar |
| D12 | **Nomes dos avisos ao parceiro (pendentes de confirmação)** | `receivable.operation_approved` e `receivable.operation_rejected` (assinam-se como os demais tipos, INT-10; entram em "tipos de aviso" do aplicativo) | `partner_operation.approved` e `partner_operation.rejected` |
| D13 | Segregação | Regra objetiva: quem alterou o limite **daquele aplicativo** nas últimas 24 h não aprova nem recusa operações **daquele aplicativo** (evita subir o teto e aprovar a própria fila) | Sem segregação |
| D14 | Consulta pelo parceiro | `GET pending-operations/{id}` só da própria operação | Só por aviso |
| D15 | Pauta do 80 % | Uma vez por mês e aplicativo, só na 5ª ocorrência do mês | A cada ocorrência |
| P1 | **Pausa durante a espera (pendente de confirmação do PO)** | Pausar só o lembrete da régua e o aviso `receivable.overdue`; o boleto continua válido | Cancelar o boleto |
| P2 | **Valores padrão, D8 (pendente de confirmação do PO)** | 10 baixas/dia e R$ 20.000,00/dia; limite por baixa = 2 × p95 do aplicativo com piso de R$ 5.000,00 (sem histórico: R$ 5.000,00) | R$ 5.000,00 fixo |
| P3 | **Apps já conectados (pendente de confirmação do PO)** | Teto nasce ligado com o maior entre D8 e 2 × p95 do histórico, depois de 15 dias de aviso no `CHANGELOG` e com o cenário no sandbox | Ligar na hora |
| P4 | **Cancelamento abaixo da alçada e redução (pendente de confirmação do PO)** | Contam no teto | Não contar |
| P5 | **Afrouxar o teto (pendente de confirmação do PO)** | Exige também `finance.approve` | Só `partner_apps.set_limits` |

## Não faz (com motivo)
- Bloqueio ou recusa automática (decisão do PO: sempre aprovação humana).
- Limite para outros efeitos do aplicativo (criação de título em aberto, fechamento, lote de liquidação): já têm trava própria nas stories INT-08a, INT-09b e INT-14a.
- Limite por conta financeira ou por usuário; só por aplicativo.
- Aprovação por WhatsApp, e-mail ou pelo parceiro.
- Aprendizado automático do teto (a sugestão é só estatística simples e não muda sozinha).
- Lote de liquidação (INT-14a): hoje não baixa títulos; quando passar a baixar, essa baixa **passa pelo teto** e o caixa do lote fica **pendente de conciliação** (story própria).
- Alçada por valor escalonada (vários aprovadores): segue a regra única de `finance.approve`.

## Testes
- Unidade: cálculo de média, maior dia e p95 (poucos dias, dia zero, dado atípico); sugestão ≈ 2 × p95 e arredondamento; limite inclusivo; virada do dia em São Paulo (23:59 e 00:01, horário de verão não se aplica mais, mas testar o fuso); regra de 80% em 5 dias do mês.
- Integração (Testcontainers, PostgreSQL real): baixa dentro do limite passa; acima do limite de contagem, de valor do dia e de valor máximo → 202 `pending_approval` sem efeito no título/boleto/régua; **20 envios paralelos nunca passam do teto (CA 13)**; mesma `Idempotency-Key` → mesma resposta; aprovar executa com as regras atuais (título cancelado no meio → não executada); aprovar em lote com 2FA; recusar com motivo e aviso; cancelamento acima da alçada com teto ligado e desligado; estorno não devolve consumo; IDOR (outro aplicativo recebe 404 na operação); alterar limite sem 2FA 403 `two_factor_required`, sem a ação 403 `forbidden`, e aviso aos Proprietários; app novo nasce ligado com os valores do tenant; reconexão mantém limites e consumo; reenvio após recusa devolve `rejected`; aprovar/recusar concorrentes → 409; índice único parcial e segunda operação no mesmo título vai à fila; aprovar com app suspenso ou sem escopo → não executada; reserva volta se a gravação falhar; pausa da régua e "N operações aguardando" no fechamento.
- Acesso: só regra própria (ação `partner_apps.set_limits`, segregação D13, valor mascarado sem `finance.view`); as três camadas ficam por varredura.
- Front (Vitest): seção de limites (sugestão aceita/digitada, sem histórico), fila e lote, botão "Ajustar limite" do aviso.
- Carga (`LoadTest`): contador com 1.000 baixas paralelas por aplicativo não ultrapassa o teto.

## Revisão de segurança (07/12/2026)
| Achado | Resumo | Onde foi aplicado |
|---|---|---|
| A1 | Cancelamento acima da alçada sempre aguarda e não consome o teto | CA 3, CA 22, D2, D3 |
| A2 | Cancelamento abaixo da alçada e redução contam (diferença) | CA 2, CA 22, D2, P4 |
| A3 | Reenvio após recusa devolve `rejected`; settlement diferente sempre para aprovação | CA 23 |
| A4 | Contrato do 202 (título + `result` + `pendingOperationId`); sandbox, checklist da INT-17 e aviso no CHANGELOG | CA 7, CA 31, Contrato |
| M1 | Escopos reais `finance.create` / `finance.edit`; GET com `finance.view` | Escopos e permissões |
| M2 | Afrouxar exige `finance.approve`; editar valores exige `finance.view` | CA 30, Escopos, P5 |
| M3 | Aprovar re-checa app, escopo e módulo; aprovador com `finance.edit`/`create`; auditoria "aprovado por Y"; 2FA individual e em lote | CA 8, CA 24, Auditoria |
| M4 | Aprovar/recusar atômico, 409 no concorrente | CA 25 |
| M5 | Índice único parcial sob `LockAsync`; nova operação no título pendente vai à fila | CA 26 |
| M6 | Pausa de lembretes e `receivable.overdue`; faixa no título; fechamento e conciliação | CA 27, CA 28, P1 |
| M7 | Eventos de sempre na execução; tipos novos só para recusa e "não executada" | CA 29, Contrato |
| M8 | Lote de liquidação futuro passa pelo teto | Não faz |
| B1 | Teto nasce na primeira conexão; reconectar mantém; falha fechada | CA 6 |
| B2 | D13 objetiva por aplicativo | CA 16, D13 |
| B3 | Recusa com código; texto livre interno | CA 9, Contrato |
| B4 | Reserva na mesma transação; 20 paralelos com falha no meio | CA 13 |
| B5 | Aviso de 80% com tendência | CA 19 |
| P1 a P5 | Decisões pendentes de confirmação do PO, com a recomendação adotada | Tabela de decisões |

## Segunda revisão de segurança (07/12/2026)
| Achado | Resumo | Situação |
|---|---|---|
| M1 | Depois de uma recusa, qualquer nova operação do mesmo tipo (baixa, redução ou cancelamento) no título vai para aprovação com `after_rejection`, seja qual for o corpo e o teto | Corrigido |
| M1 (risco aceito) | Reenvio da mesma operação com `externalId` novo (outro título) não é ligado à recusa anterior; o teto e a alçada continuam valendo | Aceito |
| M2 | Gravar o teto trava a linha (`FOR UPDATE`) antes de calcular o "antes" e o "afrouxar"; conflito vira 409 em português | Corrigido |
| B1 | Avisos de 80% e de operação aguardando saem sem R$ para quem não tem `finance.view` | Corrigido |
| B2 | Teto inicial vindo do histórico limitado a 5 × o padrão do tenant (o p95 só do histórico anterior à migration ficou fora; o teto 5× cobre) | Corrigido em parte |
| B3 | Migration usa a data de São Paulo (`(now() AT TIME ZONE 'America/Sao_Paulo')::date + 15`) | Corrigido |
