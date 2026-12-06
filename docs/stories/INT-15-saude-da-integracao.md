# INT-15 — Saúde da integração: última atividade, pendências, erros e conferências por aplicativo

| Campo | Valor |
|---|---|
| ID | INT-15 |
| Título | Saúde da integração: última atividade, pendências, erros e conferências por aplicativo |
| Tamanho | M |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) · [plano](../integracoes/api-financeira/00-plano.md) §5.3 · [INT-06b](INT-06b-integracoes-lista-de-aplicativos.md) D7 · [INT-11](INT-11-cadastro-aplicativo-parceiro-plataforma.md) O2 e P13 · [INT-12a](INT-12a-sandbox-empresa-de-teste.md) P10 · [INT-09a](INT-09a-fechamento-de-competencia-entrada.md) · [INT-09b](INT-09b-fechamento-aceite-trava-dre.md) · [INT-13](INT-13-mapa-de-contas-do-aplicativo.md) · [INT-14a](INT-14a-lote-de-liquidacao-diario.md) · [INT-14b](INT-14b-conciliacao-do-lote-com-o-extrato.md) |
| Dependências | INT-14b e INT-09b (na main) |
| Bloqueia | INT-17 (homologação) |
| Repositórios | ERP |
| Ordem | 18 (marco M5) |

## User story
Como **financeiro**, quero **ver num lugar se o aplicativo está mandando tudo e o que está pendente**, para **agir antes de o mês não fechar**.

## Critérios de aceite
Os seis primeiros vêm do backlog (`docs/05-backlog.md`, Feature A3); os seguintes são herdados de outras stories.

1. Dado `partner_apps.view`, quando abro a aba **Saúde** do aplicativo (`?aba=saude`), então vejo: conexão (situação e validade), último lote por conta, dias úteis sem lote, títulos recusados nos últimos 7 dias, competência aberta e o último fechamento, avisos com falha de entrega e chaves sem mapa.
2. Dado um dia útil sem lote numa conta com extrato, quando passa o prazo configurado (padrão: 2 dias úteis), então aparece "Falta o lote de dd/mm" e o item entra na **Minha pauta** de quem tem `finance.view` (categoria `finance.partner_batch_missing`).
3. Dado um item, quando clico, então vou direto à ação: Liquidações, Conciliação da conta, Mapa de contas, o fechamento aguardando aceite, a lista de fechamentos ou os Eventos enviados (já filtrados nos parados).
4. Dado uma chamada recusada, quando abro "Últimas recusas", então vejo data, método e rota (o modelo da rota, sem valores), situação HTTP, `code` e mensagem, sem corpo e sem dado pessoal. As 20 mais recentes; guardadas por 30 dias; no máximo 1.000 por aplicativo em 24 h.
5. Dado as conferências do plano §5.3, então cada uma mostra "Confere" ou a diferença em valor: lote × totais, lote × extrato e, do último fechamento, soma e totais, contratos, mapa de contas, adiantamentos, fechamento × lotes e fechamento × títulos.
6. Estados de carregando, vazio ("Ainda não recebemos nada deste aplicativo.") e erro. Resposta em menos de 2 s com 12 meses de dados (teste de carga `LoadTest`).
7. Valores (líquido do lote, resultado do fechamento e diferença das conferências) só com `finance.view`; sem ele, a aba mostra o mesmo item sem valor e sem link para tela do Financeiro.
8. **Prazo do lote** configurável por aplicativo (1 a 10 dias úteis), com `partner_apps.edit` e `finance.edit`; auditado.
9. **Enviar teste** dos avisos do parceiro (herdado da INT-06b D7): um `ping` pela mesma fila, com `partner_apps.edit`.
10. **Trocar segredo** dos avisos do parceiro (herdado da INT-06b D7 e da INT-11 O2): Proprietário (`settings.edit`) **e** `partner_apps.edit`, com o 2FA de novo; o anterior vale 24 h ou sai na hora ("Invalidar o anterior agora"); auditado; a resposta nunca traz segredo (nem o novo nem o anterior).

- **Escopos e permissões:** ver: `partner_apps.view`; valores: `finance.view`; prazo: `partner_apps.edit` + `finance.edit`; enviar teste: `partner_apps.edit`; trocar segredo: `settings.edit` + `partner_apps.edit` + 2FA. Nenhuma ação nova no catálogo.
- **Auditoria:** leitura não audita; o prazo (`partner_account_settings`) e a troca do segredo (`outbound_subscriptions`, segredo marcado `[ProtectedSecret]`) pela entidade auditada.
- **Ajuda:** `Ajuda/configuracoes-integracoes-saude.md` (aba nova) e `Ajuda/configuracoes-integracoes-aplicativo-eventos.md` (Enviar teste e Trocar segredo).
- **Migration:** `PartnerHealthInt15`, aditiva: tabela `shared.partner_api_refusals`, coluna `finance.partner_account_settings.missing_batch_business_days` (nula = padrão) e índice `settlement_batches (client_id, date)`.

## Decisões tomadas sem o PO (opção conservadora)

| # | Dúvida | Decisão | Alternativa descartada |
|---|---|---|---|
| D1 | O que é "dia útil sem lote numa conta com extrato" | Dia útil do calendário padrão (CAD-03) em que a conta tem linha de extrato (não desfeita) e o aplicativo não mandou lote; só a partir do primeiro lote do aplicativo na conta e só em conta que recebeu lote dele nos últimos 90 dias. Dia sem extrato não cobra lote | Cobrar lote todo dia útil (alarme falso em dia sem movimento) |
| D2 | Quando "passa o prazo" | Falta quando há **mais** de N dias úteis depois do dia até hoje (com N = 2, o lote de segunda falta na quinta) | Contar o dia do prazo como vencido (um dia antes) |
| D3 | Onde fica o prazo | Por aplicativo, na linha do mapa de contas (`partner_account_settings`), editável na própria aba com `partner_apps.edit` + `finance.edit` | Parâmetro da empresa único para todos os aplicativos |
| D4 | Link do item da pauta | Liquidações do Financeiro (a tela que quem tem `finance.view` abre); a página do aplicativo exige `partner_apps.view`, que o financeiro pode não ter | Link para a aba Saúde |
| D5 | Onde guardar as recusas | Tabela nova `shared.partner_api_refusals`, gravada por um filtro do grupo `/integration` do contrato `partner-finance-v1` (só aplicativo parceiro; o Conecta fica de fora), com `INSERT` direto (nunca grava o que o handler deixou no contexto) | Reaproveitar a idempotência (que apaga a recusa) ou o log (sem tela) |
| D6 | O que entra na recusa | Modelo da rota, método, situação HTTP, `code` (só no formato dos códigos da API) e a mensagem do ERP (uma linha, até 200 caracteres); mensagem com cara de dado pessoal (CPF, CNPJ, telefone, e-mail, chave Pix) vira texto fixo. Recusa da autenticação, do escopo e do limite de taxa (antes da rota) não entra | Guardar o corpo para ajudar o suporte |
| D7 | Retenção das recusas | 30 dias, no expurgo diário da idempotência; teto de 1.000 por aplicativo em 24 h (depois disso responde igual, sem gravar) | Guardar para sempre |
| D8 | "Títulos recusados" | Recusas em rotas `/api/v1/integration/receivables*` nos últimos 7 dias. Até a INT-08a a contagem é zero | Contar recusas de qualquer rota |
| D9 | Competência aberta | O mês seguinte ao último fechamento aceito; sem aceite, o primeiro mês recebido. "Atrasado" quando o mês já acabou e não há fechamento dele aguardando aceite | Considerar aberta toda competência sem fechamento desde o início do contrato |
| D10 | Conferências do fechamento | As da chegada (INT-09a), do **último** fechamento recebido; "Fechamento × títulos" continua "Sem dado ainda" até a INT-08a | Recalcular as conferências na leitura |
| D11 | Lote × extrato | Lotes dos últimos 35 dias com extrato no dia e alguma linha sem conciliar; a diferença é a soma das linhas sem par | Contar também lote sem extrato no dia (é esperado: o extrato chega depois) |
| D12 | Conexão na aba | Vem da página do aplicativo (INT-06b), sem rota nova no Identity | Rota da saúde ler a conexão (cruzaria módulo) |
| D13 | Valores sem `finance.view` | O item e a conferência aparecem, sem valor e sem link para o Financeiro; a mensagem diz que o valor aparece para quem tem acesso | Esconder o item |
| D14 | Trocar segredo: o novo "aparece uma vez" | O segredo novo **nunca** aparece na tela: vai ao aplicativo pelo `/oauth/token` (INT-04 CA 5), como no Conecta. É mais restrito que "uma vez" e não muda o contrato do parceiro. A tela pede o 2FA de novo, como a credencial da INT-11 | Mostrar o segredo uma vez na tela (a pessoa precisaria repassar ao parceiro por fora) |
| D15 | Quem troca o segredo | Proprietário (`settings.edit`) e `partner_apps.edit`, como conectar e desconectar (INT-06b) | Só `partner_apps.edit` |

## Não faz (com motivo)
- **Reenviar por aplicativo os avisos retidos e propagar o endereço novo** (INT-11 O2 e P13): a decisão P13 foi **reter**; reenviar o retido ao endereço novo pede regra de janela e de duplicidade e mexe em inscrição de empresa a partir da plataforma. Fica para story própria, se algum parceiro pedir. "Reenviar" por aviso e "Reenviar os parados" continuam.
- **Alerta de inatividade da empresa de teste** (INT-12a P10): é tela da plataforma (super admin), não do tenant; cabe na INT-17 (homologação) ou na INT-12c (cota), junto da suspensão automática.
- Painel para o parceiro (portal futuro); alerta por WhatsApp; limite de taxa por aplicativo (INT-11 P2).

## Contrato da API (interno, aditivo)
- `GET /api/v1/connected-apps/partners/{clientId}/health` (`partner_apps.view`) → `PartnerHealthView`: `hasActivity`, `canSeeValues`, `canEditSettings`, `missingBatchBusinessDays`, `items[]` (`code`, `severity`, `text`, `link`, `action`), `accounts[]`, `receivablesRefusedLast7Days`, `closing`, `webhooks`, `pendingKeys`, `checks[]` (`code`, `label`, `state`: `Ok`/`Difference`/`Unavailable`/`NotSent`, `message`, `difference`), `refusals[]`.
- `PUT /api/v1/connected-apps/partners/{clientId}/health/settings` (`partner_apps.edit` + `finance.edit`): `{ missingBatchBusinessDays }` (1 a 10) → `PartnerHealthView`.
- `POST /api/v1/connected-apps/partners/{clientId}/webhooks/subscriptions/{id}/test` (`partner_apps.edit`) → `{ deliveryId }`.
- `POST /api/v1/connected-apps/partners/{clientId}/webhooks/subscriptions/{id}/secret/rotate` (`settings.edit` + `partner_apps.edit` + 2FA) → `{ rotatedAt, previousValidUntil }`.
- Todas passam pela guarda do `clientId` (404 igual) e pelo limite de 120 por minuto por usuário das páginas do aplicativo. O contrato `partner-finance-v1` não muda.

## Telas e estados
- **Aba Saúde** (entre "Eventos enviados" e "Mapa de contas"): Conexão; Pendências (chip de gravidade, texto e o botão da ação); Lote por conta; Fechamento de competência; Avisos do ERP ao aplicativo; Conferências (com `<Dica>`); Últimas recusas; Prazo do lote (com `<Dica>` e "Alterar prazo"). Carregando: esqueleto; erro: "Não foi possível carregar a saúde do aplicativo." com **Tentar de novo**; vazio: "Ainda não recebemos nada deste aplicativo." (a conexão e o prazo continuam).
- **Eventos enviados** do parceiro: **Enviar teste** e **Trocar segredo** no topo (o segundo só para o Proprietário, com "Invalidar o anterior agora").

## Testes
- Unidade: `PartnerHealthUnitTests` (lote que falta e prazo, dia sem extrato, antes do primeiro lote, faixa do prazo, competência aberta) e `PartnerApiRefusalTests` (mensagem com dado pessoal, limite, código).
- Integração (`PartnerHealthTests`, Testcontainers): vazio e 404; recusa gravada sem corpo pelo filtro do grupo; lote que falta na saúde e na pauta de quem tem `finance.view` (e não de quem não tem); valores e links escondidos sem `finance.view`; prazo (422 fora da faixa, 403 sem permissão, auditoria); trocar segredo (403 sem 2FA, 403 sem Proprietário, enviar teste, resposta sem segredo, auditoria sem a cifra); carga de 12 meses abaixo de 2 s (`LoadTest`).
- Front (Vitest): `partner-health.test.ts` (chip da conferência, "Falta o lote", prazo, competência).

## Revisão de segurança
A revisão aprovou o PR com os achados abaixo; os corrigidos entraram no mesmo PR.

| Achado | O que foi feito |
|---|---|
| M1 — leitura sem teto das linhas dos lotes | A revisão vigente é filtrada no SQL (join com o lote) e só os campos usados (lote, efeito, lançamento e transferência) vêm do banco, sem a entidade inteira. O teste de carga cria cerca de 200 linhas por lote e 2 revisões em um terço dos lotes recentes, e mantém a meta de menos de 2 s |
| M2 — a gravação da recusa podia mudar a resposta ao parceiro | O filtro captura qualquer exceção (menos `OutOfMemoryException`) e registra só o tipo dela. O corte da mensagem não parte um par substituto UTF-16 (teste de unidade) |
| B1 — "Enviar teste" sem limite próprio | Política `partner-webhook-test`: 5 por minuto por inscrição (e tenant); acima disso, 429 com ProblemDetails em PT-BR e `Retry-After` |
| B2 — duas trocas seguidas derrubavam o segredo em uso | Com o segredo atual ainda pendente de entrega, a troca mantém como "anterior" o último segredo **entregue** (com a sobreposição de 24 h renovada) e nunca promove o pendente. Vale igual para o Conecta, que usa a mesma entidade e a mesma confirmação pelo `/oauth/token`; teste de unidade cobre os dois casos |
| B3 — testes que faltavam | Integração: teto de 1.000 recusas (semeadas por SQL; a resposta ao parceiro não muda e as linhas param em 1.000), expurgo de 30 dias e o 429 do "Enviar teste". Unidade: corte em par substituto, saneamento e a regra da troca de segredo |
| B4 — saneamento da mensagem | Saem os caracteres de controle (Cc) e de formatação (Cf, como as marcas bidi e o espaço de largura zero); U+2028 e U+2029 viram espaço. A checagem de dado pessoal olha o texto original e o limpo |
| B6 — link da notificação da troca de segredo | Para aplicativo parceiro, aponta para a página do aplicativo (`/app/configuracoes/integracoes/aplicativos/{clientId}`); o Conecta continua em "Eventos enviados" |
| B5 — contador "Títulos recusados" zero até a INT-08a | **Aceito**: já documentado na D8 |
| B4 (resto) — nome próprio e similares na mensagem | **Aceito**: o que se guarda é a mensagem de rotas do ERP, que é texto fixo; o filtro de dado pessoal cobre CPF, CNPJ, e-mail e telefone |
