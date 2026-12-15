# INT-13 — Mapa de contas do aplicativo: tipo e categoria → conta e centro de custo; chave de conta → conta financeira

| Campo | Valor |
|---|---|
| ID | INT-13 |
| Título | Mapa de contas do aplicativo parceiro: tipo e categoria → conta e centro de custo; chave de conta → conta financeira |
| Tamanho | M |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §9, §10 e §11 · [plano](../integracoes/api-financeira/00-plano.md) §4, §5.1 e §13.3 · ADR 0042 (plano de contas padrão "A confirmar com a contadora") · [INT-06b](INT-06b-integracoes-lista-de-aplicativos.md) |
| Dependências | INT-06b (Done) |
| Bloqueia | INT-08a, INT-14a, INT-09a, SQD-00a |
| Repositórios | ERP |
| Ordem | 5 (marco M2) |

## User story
Como **financeiro**, quero **dizer em tela para qual conta e centro de custo vai cada tipo de linha do aplicativo**, para **o parceiro não precisar conhecer o meu plano de contas**.

## Critérios de aceite
Copiados do backlog (`docs/05-backlog.md`, Épico B, Feature B1).

1. Dado `partner_apps.edit` e `finance.edit`, quando abro a aba "Mapa de contas" do aplicativo, então vejo as linhas por caminho (Título, Liquidação, Fechamento), tipo e categoria, com conta, centro de custo e situação.
2. Dado um tipo sem categoria mapeado, quando chega linha com categoria sem mapa próprio, então vale o mapa do tipo.
3. Dado uma linha sem nenhum mapa, quando o aplicativo envia, então 422 `account_mapping_missing` com as chaves, e a chave aparece na tela como "Pendente: o aplicativo enviou em dd/mm".
4. Dado o caminho Liquidação, quando escolho a conta, então só entram contas do grupo Fora da DRE; para Fechamento, só contas de resultado.
5. Dado a mesma categoria apontando para conta de resultado em Título e em Fechamento, então a tela avisa "Risco de contar duas vezes" e pede confirmação.
6. Dado "Centro de custo padrão do aplicativo", então é obrigatório e recebe a linha sem contrato (ex.: `repasse_terceiros` de bônus de campanha).
6b. Dado "Contas financeiras", quando ligo uma `accountKey` a uma conta do ERP, então lotes e títulos liquidados nessa chave usam essa conta; chave sem conta: 422 `unknown_account_key`.
7. Dado uma mudança no mapa, então vale para o que chegar depois; o que já entrou não muda.
8. Dado um tenant novo com o aplicativo, então o mapa vem sugerido pelo plano de contas padrão, marcado "A confirmar com a contadora" (ADR 0042), com "Marcar como conferido".

- **Escopos e permissões:** `partner_apps.edit` + `finance.edit` para alterar; `partner_apps.view` + `finance.view` para ver.
- **Auditoria:** toda mudança, com antes e depois.
- **Ajuda:** `Ajuda/configuracoes-integracoes-mapa-de-contas.md` (aba), com `<Dica>` em "categoria" e "chave de conta".
- **Não faz:** criar conta do plano pela API; reclassificar o que já entrou.

## Decisões de implementação (sem requisito novo)

- **Onde mora.** No módulo Finance (as contas, os centros e as contas financeiras são dele), com a tela na página do aplicativo (Identity/Web). As tabelas guardam o `client_id` como texto, sem chave estrangeira para o Identity (nenhum módulo acessa tabela de outro); a guarda do `clientId` é a `IPartnerAppAccess` da INT-06b (404 sempre igual).
- **Tabelas (`finance`, todas aditivas):** `partner_account_rules` (caminho + tipo + categoria → conta, centro de custo, `is_suggested`), `partner_account_keys` (chave → conta financeira), `partner_account_settings` (centro de custo padrão, sugestão e conferência) e `partner_account_pending` (só as chaves que o aplicativo enviou sem mapa; sem valor e sem dado pessoal). As três primeiras são `IAuditable`.
- **Tipos por caminho** (ADR 0058 §10 a §12): Título `receita_propria` e `repasse_terceiros`; Liquidação `recebimento`, `adiantamento_cliente`, `repasse_terceiros`, `taxa_gateway` e `ajuste` (a `transferencia` não tem conta de resultado: usa as duas chaves de conta); Fechamento `receita`, `deducao_imposto`, `custo_repasse`, `taxa` e `ajuste`. Categoria: minúsculas, números e `_`, até 40 caracteres.
- **Resolução (CA 2, 3, 6, 6b).** `IPartnerAccountMap` (`Finance.Contracts`), consumido pelas INT-08a, INT-14a e INT-09a: `ResolveLinesAsync` (mapa da categoria, senão o do tipo; devolve conta e centro, e o centro padrão quando a linha não tem o próprio), `ResolveAccountKeysAsync` e `DefaultCostCenterAsync`. Faltou mapa: erro de validação (422) `account_mapping_missing` com `keys` (`path`, `type`, `category`), ou `unknown_account_key` com `accountKeys`; o que faltou é gravado como pendente na hora, ainda que a requisição seja recusada. Sem centro de custo padrão, a resolução também recusa (`account_mapping_missing`, `defaultCostCenter: true`). Conta ou conta financeira inativa conta como faltante.
- **Regra de conta por caminho (CA 4)** vale na gravação e de novo na leitura (o plano pode mudar depois): Liquidação só `Fora da DRE`; Fechamento só fora de `Fora da DRE`; Título, qualquer conta analítica ativa.
- **Dupla contagem (CA 5).** Quando a gravação deixaria a mesma categoria (inclusive "sem categoria") em conta de resultado no Título e no Fechamento, a rota responde 422 `double_count_risk`; a tela mostra "Risco de contar duas vezes" e regrava com `confirmDoubleCount`. O aviso fica visível enquanto o risco existir.
- **Sugestão (CA 8).** Só o Fechamento é sugerido, pelo plano padrão do ADR 0042 (`receita` → 1.9, `deducao_imposto` → 2.5, `custo_repasse` → 2.6, `taxa` → 3.9, `ajuste` → 1.4). O plano padrão não tem conta transitória (Fora da DRE): Título e Liquidação ficam sem proposta e a tela manda criar a conta no plano (SQD-00a). A proposta só vale depois de "Usar sugestão" (o sistema sugere, a pessoa decide); as linhas ficam "A confirmar com a contadora" até "Marcar como conferido".
- **Pendente enquanto o ERP não recebe linhas.** Ainda não há rota da API que receba linhas (INT-08a, INT-14a e INT-09a): a pendência é registrada pelo serviço de resolução, e os testes exercitam o serviço.

## Contrato da API (interno, aditivo; módulos `partner_apps` e `finance`)
`/api/v1/connected-apps/partners/{clientId}/account-map`: `GET` (`partner_apps.view` + `finance.view`); `PUT /rules`, `DELETE /rules/{id}`, `PUT /account-keys`, `DELETE /account-keys/{id}`, `PUT /default-cost-center`, `POST /use-suggestion` e `POST /confirm` (`partner_apps.edit` + `finance.edit`). Todas respondem o mapa inteiro.

## Telas e estados
Aba "Mapa de contas" na página do aplicativo (`/app/configuracoes/integracoes/aplicativos/$clientId?aba=mapa-de-contas`): carregando (esqueleto), vazio (aplicativo sem linhas: "Usar sugestão" ou escolher conta), erro com "Tentar de novo", e a leitura sem edição para quem só tem `view`.

## Testes
- Unidade (`Finance`): regras de conta por caminho, dupla contagem, sugestão, resolução (tipo × categoria, pendência, centro padrão, chave de conta).
- Integração (CI): rotas com as duas permissões, 404 do `clientId`, auditoria antes e depois, "o que já entrou não muda".
- Front (Vitest): aba, pendente, aviso de dupla contagem, somente leitura.
