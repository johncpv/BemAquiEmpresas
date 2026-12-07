# INT-18 — Teto de baixas automáticas por aplicativo (aguardando aprovação acima do limite)

| Campo | Valor |
|---|---|
| ID | INT-18 |
| Título | Teto de baixas automáticas por aplicativo (aguardando aprovação acima do limite) |
| Tamanho | G |
| Status | Rascunho (decisão do PO em 07/12/2026; aguarda revisão de segurança e confirmação das decisões D8 a D15) |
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
2. **Operações cobertas.** Dado o limite ligado, então ele vale para: baixa de título pela API (`settlement` em título existente, INT-08b CA 3), criação de título já liquidado (INT-08b CA 1) e cancelamento de título pela API **acima da alçada por valor do tenant** (INT-08a D19; o cancelamento até a alçada não conta no teto). Reduções de valor e demais alterações não entram.
3. **Cancelamento acima da alçada com o teto desligado.** Dado o teto desligado, quando o aplicativo cancela título acima da alçada por valor do tenant, então o cancelamento fica **Aguardando aprovação** do mesmo jeito (a alçada do tenant vale com ou sem teto).
4. **Estatística.** Dado o app com histórico, então a seção mostra, dos últimos 3 meses, **média diária, maior dia e p95**, em quantidade e em valor, e a **sugestão de teto ≈ 2 × p95**, arredondada (quantidade para cima ao inteiro; valores para cima ao múltiplo de R$ 100,00; valor máximo de uma baixa: 2 × p95 das baixas individuais, arredondado igual). Posso **aceitar a sugestão** (preenche os campos) ou digitar.
5. **Sem histórico.** Dado app com menos de 30 dias de uso, então a tela diz "A sugestão aparece depois de 30 dias de uso." e não mostra estatística.
6. **App novo.** Dado aplicativo novo (Rascunho ou conexão nova), então o teto nasce **ligado** com os valores iniciais do tenant (D8) e o Proprietário é avisado de que pode ajustar.
7. **Acima do teto.** Dado uma baixa que levaria a contagem do dia, o valor do dia ou o valor da própria baixa acima do limite, quando o aplicativo envia, então **nada é recusado**: a operação é gravada como **Aguardando aprovação**, a API responde **202** com `status: "pending_approval"` e o `pendingOperationId`, o título não muda (boleto não é cancelado no banco e o título continua na régua) e nenhum efeito financeiro, fiscal ou de estoque acontece.
8. **Aprovar ou recusar.** Dado operação aguardando, quando alguém com `finance.approve` aprova (individual ou **em lote**, com 2FA uma vez por lote), então a operação é executada **como se tivesse chegado agora**, com as mesmas regras da rota (valor, conta, período fechado, título ainda aberto). Se uma regra não vale mais, a operação fica **Não executada** com o motivo e o aprovador vê o erro. Ao **recusar** (motivo obrigatório), a operação é descartada e o título não muda.
9. **Aviso ao parceiro.** Dado operação aprovada ou recusada, então o parceiro recebe um aviso (D12: nomes pendentes de confirmação) com `pendingOperationId`, `externalId`, resultado e, na recusa, o motivo curto (sem nome da pessoa). O parceiro também pode reler a situação por `GET /api/v1/integration/pending-operations/{id}`.
10. **Idempotência.** Dado a mesma `Idempotency-Key`, então a resposta é a mesma (o mesmo 202 e o mesmo `pendingOperationId`) e nada duplica; reenviar o mesmo corpo com chave nova enquanto a operação aguarda responde 202 com a **mesma** operação pendente (não cria outra nem soma ao teto). Depois de aprovada, o reenvio igual responde 200 `unchanged`.
11. **Quem altera.** Dado a ação nova `partner_apps.set_limits`, quando alguém liga, desliga ou muda os limites, então exige a ação, o **2FA** de novo, grava **auditoria antes/depois** e **avisa os Proprietários** (sino) com o resumo ("Limite de baixa do aplicativo X: de 20 baixas para 50 baixas por dia"). Desligar o teto também exige 2FA e avisa.
12. **Contagem por dia de São Paulo.** Dado a virada do dia em `America/Sao_Paulo`, então a contagem e o valor do dia zeram nessa virada (não à meia-noite UTC).
13. **[Segurança] Corrida entre baixas simultâneas.** Dado várias baixas ao mesmo tempo do mesmo aplicativo, então a soma que passa direto **nunca ultrapassa** o teto: a conferência e a reserva do consumo são feitas por **contador transacional** (linha `partner_app_limit_usage (client_id, day)` atualizada com `UPDATE … WHERE consumido + novo <= limite` ou trava `SELECT … FOR UPDATE`, na mesma transação da gravação da operação), nunca por leitura seguida de escrita. Teste de integração com 20 envios paralelos.
14. **[Segurança] Consumo e estorno.** Dado uma baixa que passou direto e depois é estornada, então o consumo do dia **não é devolvido** (o teto mede o que o aplicativo fez, não o saldo). Dado operação aprovada pelo ERP, então ela **não** conta no teto do dia (já passou por pessoa).
15. **[Segurança] Fronteira do limite.** Dado limite igual ao consumo + valor da baixa, então passa (limite inclusivo); um centavo a mais fica aguardando. Dado valor total ou contagem do dia já no limite, toda baixa nova do dia fica aguardando.
16. **[Segurança] Quem aprova.** Dado operação aguardando, então aprovar ou recusar exige `finance.approve` e a pessoa **não** pode ser quem alterou o limite nas últimas 24 h na mesma sessão de risco (D13); a ação é auditada com o ator. O aplicativo (token de integração) **nunca** aprova nem consulta a fila de outros aplicativos (IDOR: 404).
17. **[Segurança] Alteração do teto pelo parceiro.** Dado token de aplicativo, então não existe rota de integração para ler ou mudar o teto. A seção só aparece e só grava pela API de pessoas do ERP.
18. **Fila de aprovação.** Dado `finance.approve`, quando abro **Financeiro > Aprovações > Baixas de aplicativos**, então vejo a lista (aplicativo, título, tipo, valor, data do pedido, quanto falta do teto), filtros por aplicativo e situação, seleção em lote e os botões "Aprovar" e "Recusar". Estados de carregando, vazio ("Nenhuma baixa aguardando.") e erro.
19. **Propositivo (80 %).** Dado que o uso do aplicativo passou de 80% do teto (contagem ou valor) em **5 dias do mesmo mês**, então o sistema avisa (sino e **Minha pauta**, categoria `finance.partner_limit_near`, uma vez por mês e aplicativo) com a sugestão de novo teto (a mesma regra do CA 4) e o botão **"Ajustar limite"**, que leva direto à seção com os campos preenchidos (a gravação continua exigindo 2FA e `partner_apps.set_limits`).
20. **Aviso por operação acima do teto.** Dado a primeira operação aguardando no dia de um aplicativo, então quem tem `finance.approve` recebe aviso (sino e pauta) com link para a fila; as seguintes do dia entram num resumo (uma vez por hora), como o resumo da INT-08a.
21. **Saúde (INT-15).** Dado operações aguardando há mais de 2 dias úteis, então a aba **Saúde** do aplicativo mostra "N baixas aguardando aprovação" com link para a fila; o alerta antigo `partner_daily_settlements` (INT-08b M1b) fica no lugar do consumo do teto quando o teto está ligado e continua valendo quando está desligado.

- **Escopos e permissões:**
  - Ver a seção e as estatísticas: `partner_apps.view`; valores só com `finance.view` (sem ele, a seção mostra as quantidades e oculta os valores).
  - Alterar limites: **ação nova `partner_apps.set_limits`** (ação específica, ADR 0003), no `ModuleCatalog` do módulo `partner_apps` por seed; o grupo Proprietário a recebe. Ninguém concede o que não tem (ADR 0008).
  - Aprovar, aprovar em lote e recusar: `finance.approve`; aprovar em lote com 2FA.
  - Rotas novas da API de integração (só leitura da própria operação): reaproveitam o escopo da rota de origem (`receivables:write`); nenhum escopo novo.
- **Auditoria:** alteração do limite (antes/depois, ator, 2FA), operação pendente criada, aprovada, recusada e não executada (entidade `PartnerPendingOperation`, `IAuditable`); contador de uso não é auditado linha a linha (alto volume), mas o resumo do dia é gravado.
- **Migration:** `PartnerAutoSettleLimitsInt18`, aditiva: colunas de limite em `finance.partner_account_settings` (ligado, baixas por dia, valor por dia, valor máximo da baixa); tabelas `finance.partner_limit_usage (client_id, day_sp, count, amount)` e `finance.partner_pending_operations`; parâmetros do tenant por seed (D8).
- **Ajuda:** `Ajuda/configuracoes-integracoes-limites-de-baixa.md` (seção na página do aplicativo), `Ajuda/financeiro-aprovacoes-baixas-de-aplicativos.md` (fila nova) e acréscimo em `Ajuda/financeiro-receber-titulo.md` ("Aguardando aprovação"). Termos com `<Dica>`: p95, teto, alçada.
- **Contrato (`partner-finance-v1`, aditivo; também `openapi-integration-v1`):** nova resposta **202** nas rotas `PUT /receivables/{externalId}` (com `settlement`) e no cancelamento, com corpo `{ status: "pending_approval", pendingOperationId, externalId, reason: "daily_count" | "daily_amount" | "single_amount" | "approval_threshold" }`; `GET /api/v1/integration/pending-operations/{id}` (situação `pending_approval`, `approved`, `rejected`, `not_executed`); novos avisos (D12); código de erro nenhum novo. O `CHANGELOG` do contrato ganha a linha e o teste de compatibilidade (INT-16 CA 3) continua verde, pois só cresce.

## Decisões a confirmar (opção conservadora; o PO decidiu o desenho, não estes pontos)

| # | Dúvida | Decisão proposta | Alternativa |
|---|---|---|---|
| D1 | Operações acima do teto | Ficam **Aguardando aprovação**; nada é recusado (decisão do PO, 07/12/2026) | Recusar com 429 |
| D2 | O que conta no teto | Baixa (existente ou já liquidada) e cancelamento acima da alçada do tenant | Contar qualquer alteração |
| D3 | Cancelamento acima da alçada com o teto desligado | Aguarda aprovação (decisão do PO, item 21) | Passar direto |
| D4 | Estimativa | p95 dos últimos 3 meses, teto sugerido = 2 × p95 arredondado | Média + 3 desvios |
| D5 | Dia | Dia de São Paulo | UTC |
| D6 | Estorno | Não devolve consumo (CA 14) | Devolver ao estornar |
| D7 | Operação aprovada | Não conta no teto (CA 14) | Contar |
| D8 | **Valores iniciais do app novo (pendente de confirmação)** | Parâmetros do tenant `finance.partner_limit_default_count` = **10 baixas/dia**, `finance.partner_limit_default_daily_amount` = **R$ 20.000,00/dia** e `finance.partner_limit_default_single_amount` = **R$ 5.000,00 por baixa** (coerentes com os avisos de 10 baixas e R$ 50.000,00 da INT-08b, mais apertados) | Copiar os avisos da INT-08b (10 e R$ 50.000,00) |
| D9 | Expiração da operação aguardando | **Não expira**; aparece na Saúde após 2 dias úteis (CA 21); o parceiro é avisado do atraso a cada 7 dias (pendente de confirmação) | Expirar em 7 dias com recusa automática |
| D10 | Mudança de limite com operações aguardando | Não reavalia as já aguardando (continuam na fila) | Liberar sozinhas as que passaram a caber |
| D11 | Teto desligado | Pode ser desligado com 2FA, aviso aos Proprietários e auditoria; o desligamento não libera as operações aguardando | Proibir desligar |
| D12 | **Nomes dos avisos ao parceiro (pendentes de confirmação)** | `receivable.operation_approved` e `receivable.operation_rejected` (assinam-se como os demais tipos, INT-10; entram em "tipos de aviso" do aplicativo) | `partner_operation.approved` e `partner_operation.rejected` |
| D13 | Segregação | Quem alterou o limite nas últimas 24 h não aprova as operações que esse limite barrou, quando for a mesma pessoa (evita subir o teto e aprovar a própria fila) | Sem segregação |
| D14 | Consulta pelo parceiro | `GET pending-operations/{id}` só da própria operação | Só por aviso |
| D15 | Pauta do 80 % | Uma vez por mês e aplicativo, só na 5ª ocorrência do mês | A cada ocorrência |

## Não faz (com motivo)
- Bloqueio ou recusa automática (decisão do PO: sempre aprovação humana).
- Limite para outros efeitos do aplicativo (criação de título em aberto, fechamento, lote de liquidação): já têm trava própria nas stories INT-08a, INT-09b e INT-14a.
- Limite por conta financeira ou por usuário; só por aplicativo.
- Aprovação por WhatsApp, e-mail ou pelo parceiro.
- Aprendizado automático do teto (a sugestão é só estatística simples e não muda sozinha).
- Alçada por valor escalonada (vários aprovadores): segue a regra única de `finance.approve`.

## Testes
- Unidade: cálculo de média, maior dia e p95 (poucos dias, dia zero, dado atípico); sugestão ≈ 2 × p95 e arredondamento; limite inclusivo; virada do dia em São Paulo (23:59 e 00:01, horário de verão não se aplica mais, mas testar o fuso); regra de 80% em 5 dias do mês.
- Integração (Testcontainers, PostgreSQL real): baixa dentro do limite passa; acima do limite de contagem, de valor do dia e de valor máximo → 202 `pending_approval` sem efeito no título/boleto/régua; **20 envios paralelos nunca passam do teto (CA 13)**; mesma `Idempotency-Key` → mesma resposta; aprovar executa com as regras atuais (título cancelado no meio → não executada); aprovar em lote com 2FA; recusar com motivo e aviso; cancelamento acima da alçada com teto ligado e desligado; estorno não devolve consumo; IDOR (outro aplicativo recebe 404 na operação); alterar limite sem 2FA 403 `two_factor_required`, sem a ação 403 `forbidden`, e aviso aos Proprietários; app novo nasce ligado com os valores do tenant.
- Acesso: só regra própria (ação `partner_apps.set_limits`, segregação D13, valor mascarado sem `finance.view`); as três camadas ficam por varredura.
- Front (Vitest): seção de limites (sugestão aceita/digitada, sem histórico), fila e lote, botão "Ajustar limite" do aviso.
- Carga (`LoadTest`): contador com 1.000 baixas paralelas por aplicativo não ultrapassa o teto.
