# INT-12c — Sandbox: zerar dados de teste, cota de dados e fila própria

| Campo | Valor |
|---|---|
| ID | INT-12c (terceira de três: [INT-12a](INT-12a-sandbox-empresa-de-teste.md), [INT-12b](INT-12b-sandbox-simuladores-e-rotas.md)) |
| Título | "Zerar dados de teste" recriando o banco da empresa de teste, com um role do PostgreSQL que só alcança bancos de teste; cota de banco e de arquivos; fila `sandbox` em servidor de jobs dedicado |
| Tamanho | M |
| Status | Revisada; decisões do PO em 03/12/2026. **Não começa sem adendo de ADR aceito e revisão de segurança própria** (é o primeiro código do sistema que apaga um banco) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §18 · ADR 0006 (jobs com `tenantId`) · ADR 0007 (segredos) · FND-03a (provisionamento) · INT-12a |
| Dependências | INT-12a |
| Bloqueia | nada do M1. A INT-17 depende do ponto O5 |
| Repositórios | ERP (código, scripts de deploy e de banco) |
| Ordem | depois da INT-12a, fora do M1 |

## User story
Como **operador da plataforma**, quero **zerar uma empresa de teste e limitar o que ela consome**, para **o parceiro recomeçar limpo sem que o sandbox pese no SaaS nem ponha um banco real em risco**.

## Contexto (conferido no código em 03/12/2026, main fed11618)
Até esta história, recomeçar é criar outra empresa de teste (INT-12a). A revisão adversarial achou três problemas no desenho anterior do zerar:

| Achado | Realidade | Ajuste |
|---|---|---|
| **B2** — "roda de novo as etapas do provisionamento" | `ProvisioningService` **pula toda etapa já concluída** (`ProvisioningService.cs:80-88`, pelo log por tenant). Reexecutar não refaz nada | O log de etapas ganha `run_id`; zerar abre uma **execução nova**; Retomar continua a corrente (CA 1 e 6) |
| **B2** — "convite novo ao Proprietário" | O e-mail só existia no banco que será apagado | Coluna `sandbox_owner_email`, já gravada pela INT-12a |
| **B3** — "a guarda da função impede apagar banco real" | `EnsureDatabaseAsync` faz `GRANT {ownerRole} TO CURRENT_USER` (`PostgresTenantDatabaseAdmin.cs:43`): o `bemaqui_provisioner` é membro do role de **todo** tenant e **pode apagar qualquer banco**. A guarda em código era a única barreira | Role próprio, `bemaqui_sandbox_reaper`, membro só dos roles `tenant_sbx_*` (CA 2 a 4) |
| **I1** — job com nova tentativa automática | Um `DROP` repetido pelo Hangfire depois de recriar apagaria o banco novo | Sem nova tentativa; pedido com identificador de uso único (CA 6) |
| **I7** — fila `sandbox` por filtro | O servidor principal tem `WorkerCount = 2` (`JobsServiceCollectionExtensions.cs:17`) e atende `JobQueues.All`: prioridade menor não impede o sandbox de ocupar os dois | Servidor de jobs dedicado, com 1 *worker* (CA 13) |
| **I9** — zerar empresa suspensa | O fluxo terminava em `Activate`: reativaria uma empresa suspensa de propósito | 409 (CA 5) |

## Critérios de aceite

### Catálogo e execução do provisionamento
1. **Dado** a migration **aditiva** do catálogo, **então**:
   - `catalog.tenants` ganha `sandbox_reset_at timestamptz null`, `sandbox_reset_request_id uuid null`, `sandbox_over_quota boolean not null default false` e `provisioning_run_id uuid null`;
   - `catalog.provisioning_logs` ganha `run_id uuid null` (linhas antigas ficam nulas: são a execução original);
   - `CHECK`: `is_sandbox OR (sandbox_reset_request_id IS NULL AND NOT sandbox_over_quota)`.
   `CompletedStepsAsync` passa a filtrar pela **execução corrente** do tenant (`provisioning_run_id`; nulo = a original). **Retomar** continua a execução corrente; **zerar** abre uma nova. Para as empresas reais nada muda (a execução delas é sempre a original). Teste: retomar um provisionamento antigo interrompido pula as mesmas etapas de hoje.

### O role que apaga (B3)
2. **[Segurança]** **Dado** o servidor PostgreSQL, **então** existe o role **`bemaqui_sandbox_reaper`**: `LOGIN`, sem `SUPERUSER`, `CREATEDB`, `CREATEROLE` nem `BYPASSRLS`, criado pelo script de deploy, com senha própria guardada como os demais segredos (ADR 0007) e *connection string* própria (`Platform:Sandbox:ReaperConnection`), usada **só** pelo `ResetSandboxJob`. Ele é membro **apenas** dos roles `tenant_sbx_*`: ao provisionar uma empresa de teste, `EnsureDatabaseAsync` faz também `GRANT tenant_sbx_… TO bemaqui_sandbox_reaper`; para empresa real, **nunca**.
3. **[Segurança]** **Dado** o deploy, **então** ele **confere e falha** se o `bemaqui_sandbox_reaper` for membro de qualquer role que não comece por `tenant_sbx_` (consulta em `pg_auth_members`), se tiver algum atributo proibido ou se for dono de algum objeto. A mesma conferência roda na subida da API (alerta de plataforma e zerar desligado) e num teste de integração com o Testcontainers.
4. **[Segurança]** **Dado** o `DROP DATABASE … WITH (FORCE)`, **então** é emitido **só** pela conexão do `bemaqui_sandbox_reaper`. A função `DropSandboxDatabaseAsync` não aceita outra conexão, e um teste de arquitetura falha se o texto `DROP DATABASE` aparecer em `src/` fora dela. O `bemaqui_provisioner` continua criando o banco; **o fato de ele ser membro de todo role de tenant é um risco que já existe hoje** e fica registrado como O9, com proposta de story própria (revogar a associação depois de criar o banco das empresas reais).

### Zerar
5. **[Segurança]** **Dado** `POST /api/v1/platform/tenants/{key}/sandbox/reset`, **então**:
   - empresa real ou inexistente: **404**, antes de conferir o 2FA; o botão não existe;
   - empresa de teste **Suspensa**: **409 `sandbox_reset_suspended`** ("Reative a empresa de teste antes de zerar.") — zerar nunca reativa uma empresa suspensa (I9);
   - empresa em `Provisioning` (zerar ou provisionamento em andamento): 409;
   - último zerar há menos de 10 min: 409;
   - o diálogo diz: "Zerar os dados de {empresa}?" · "Tudo o que foi criado nesta empresa de teste é apagado: clientes, contratos, títulos, notas, arquivos, usuários e a conexão do aplicativo. Os dados de exemplo voltam. O Proprietário ({e-mail}) recebe um convite novo e o aplicativo precisa conectar de novo. Não dá para desfazer." Pede a **chave digitada**, o motivo e o **código do autenticador**. Verbo **Zerar**, confirmação **"Dados zerados"**.
6. **[Segurança]** **Dado** a confirmação, **então** a ordem é fixa:
   1. pré-condições só de leitura (CA 5);
   2. `VerifyStepUpAsync` (ação `sandbox.reset`) **fora de transação**;
   3. numa transação do catálogo: `SELECT … FOR UPDATE` na linha do tenant; confere de novo `is_sandbox` e a situação Ativa; muda para `Provisioning`; grava `sandbox_reset_request_id = <uuid novo>` e `provisioning_run_id = <uuid novo>`; audita `SandboxResetRequested`; enfileira o `ResetSandboxJob(tenantId, requestId)`;
   4. o **`ResetSandboxJob` leva `[AutomaticRetry(Attempts = 0)]`** (I1) e a execução nova tem as etapas `DropDatabase → CreateDatabase → Migrate → Seed → NewTenantDefaults → SandboxSeed → CreateOwner → SendInvite → Activate`, cada uma registrada com o `run_id`. `DropDatabase` concluída **nunca roda de novo** na mesma execução: se o job falhar depois dela, a retomada continua de `CreateDatabase`.
   5. **A retomada é só manual** (botão **Retomar**, que reenfileira o job com o mesmo `requestId`). Não há nova tentativa automática em nenhum ponto.
   6. no fim: `sandbox_reset_at`, `sandbox_reset_request_id = null`, `sandbox_over_quota = false`, auditoria `SandboxResetCompleted`. Falha: fica em `Provisioning`, com `SandboxResetFailed` e o motivo da etapa.
7. **[Segurança]** **Dado** a etapa `DropDatabase`, **então** `DropSandboxDatabaseAsync(tenantId, requestId)` relê o catálogo e só executa se **todas** forem verdadeiras, sem emitir SQL caso contrário:
   - `is_sandbox` é verdadeiro e a chave começa por `sbx-`;
   - `db_name` do catálogo **=** `ProvisioningService.DatabaseName(key)` **=** o `Database` da *connection string* decifrada do tenant (três fontes, o mesmo nome);
   - o nome começa por `tenant_sbx_`;
   - a situação é `Provisioning`;
   - `sandbox_reset_request_id` do catálogo **=** o `requestId` do job (um job antigo, repetido ou forjado não passa).
   O nome usado no SQL é o montado no servidor e citado como identificador; nada vem do pedido HTTP. Testes de unidade: cada condição falsa, uma a uma, lança sem SQL.
8. **Dado** o job, **então**, antes de apagar: invalida o resolvedor e os caches daquele tenant (permissões, tokens de aplicativo, logo) e limpa o *pool* daquele banco. Depois de recriar: apaga a **pasta de arquivos** do tenant no armazenamento (I4). **A janela entre o pedido e a invalidação nos outros processos é coberta pelo 503 de `Provisioning`** (toda requisição da empresa para na resolução do tenant) **e pelo TTL de 30 s do `AppConnectionCache`** (`AppConnectionCache.cs:14`): um token em cache não alcança nada, porque a requisição nem chega à autenticação.
9. **Dado** o zerar concluído, **então**: ficam a linha do catálogo (id, chave, host, plano), a liberação do aplicativo e os endereços de convite aprovados; somem usuários, 2FA, grupos, conexões, inscrição de avisos, arquivos e todo `externalId`. O convite vai para o `sandbox_owner_email` e **não conta** no teto de convites por dia (I8). O registro do zerar fica só na auditoria do catálogo (O5).

### Cota
10. **Dado** o job diário de plataforma `SandboxQuotaJob`, **quando** a soma do **banco** (`pg_database_size`, pela conexão de administração) e dos **arquivos** (tamanho do prefixo do tenant) de uma empresa de teste passa de `Platform:Sandbox:MaxDataMb` (**500**), **então** grava `sandbox_over_quota = true`, audita `SandboxQuotaExceeded` e levanta alerta de plataforma. Com a cota estourada, toda **escrita** da API de integração e todo **upload** naquela empresa respondem **403 `sandbox_quota_exceeded`** ("O ambiente de teste encheu. Peça ao BemAqui para zerar os dados de teste."); leitura e telas continuam. Zerar limpa a marca.
11. **Dado** a aba **Ambiente de teste**, **então** mostra o tamanho (banco e arquivos), "Acima da cota", "Zerada em" e o botão **Zerar dados de teste**; o texto "crie outra empresa de teste" da INT-12a sai. Estados: zerando (com as etapas), falhou (motivo · **Retomar**), acima da cota (faixa de alerta que leva ao zerar).

### Fila própria
12. **Dado** os jobs de uma empresa de teste, **então** vão para a fila **`sandbox`**, por um filtro global que troca a fila quando o `tenantId` do job é de empresa de teste. O filtro falha para o lado seguro: tenant desconhecido, erro de leitura ou job sem `tenantId` ficam na fila original.
13. **[Segurança]** **Dado** o processamento, **então** a fila `sandbox` é atendida por um **`BackgroundJobServer` dedicado, com 1 *worker***, e **fica fora do `JobQueues.All`** do servidor principal (que tem `WorkerCount = 2`): um volume de jobs de teste não ocupa nenhum *worker* das empresas reais. Com `Platform:Sandbox:Enabled` desligado, o servidor dedicado não sobe. Teste: com a fila `sandbox` cheia de jobs lentos, um job de empresa real começa dentro do tempo normal.

### Auditoria e padrão
14. **[Segurança]** **Dado** as ações, **então** entram na auditoria do catálogo: `SandboxResetRequested`, `SandboxResetCompleted`, `SandboxResetFailed`, `SandboxQuotaExceeded`, com o super admin, o IP, o motivo e o `requestId`. Nunca a *connection string* nem o código do 2FA. As rotas são cobertas pela varredura de `/api/v1/platform/*`.

## Contrato da API
| Rota | 2FA | Resposta |
|---|---|---|
| `GET /platform/tenants/{key}/sandbox` (ganha tamanho, cota, `ResetAt`, `ResetInProgress`, etapas) | não | `SandboxView` |
| `POST /platform/tenants/{key}/sandbox/reset` (`confirmKey`, `reason`, `totpCode`) | sim | 202; 404 se não for de teste |
| `POST /platform/tenants/{key}/sandbox/reset/retry` | não (só reenfileira o pedido em aberto) | 202 |

Erros novos: `sandbox_reset_suspended`, `sandbox_quota_exceeded`.

## Regras de negócio e técnicas
- **ADR antes do código.** Adendo próprio na ADR 0058 §18 (ou ADR nova): o sistema passa a ter uma operação que apaga banco; role dedicado; conferência no deploy; guarda de cinco condições; sem nova tentativa; fila em servidor próprio. CLAUDE.md: "Migration nunca destrutiva sem ADR" — o `DROP` não é migration, mas a regra vale pelo espírito.
- **Duas barreiras independentes para apagar:** o que o PostgreSQL deixa o role fazer (CA 2 a 4) e o que o código confere (CA 7). Nenhuma depende da outra.
- **Jobs de plataforma** (`ResetSandboxJob`, `SandboxQuotaJob`): argumentos só com ids.
- **Ordem de deploy:** o role e a *connection string* do `reaper` antes do binário; as empresas de teste criadas pela INT-12a recebem o `GRANT` por um passo do script (só para roles `tenant_sbx_*`).
- Migration só no catálogo, aditiva.

## Ajuda
Atualizar `Ajuda/plataforma-empresa-de-teste.md` (zerar: o que apaga e o que fica; cota; retomar). `<Dica>` em "Zerar dados de teste" e "Acima da cota". Runbook em `docs/operacao/`: criar o role, conferir as associações, retomar um zerar que falhou.

## Segurança (resumo para a revisão)
| Risco | Controle | CA |
|---|---|---|
| Apagar o banco de uma empresa real | Role que só é membro de `tenant_sbx_*`; conferência no deploy e na subida; `DROP` só por ele | 2, 3, 4 |
| Guarda em código burlada ou com erro | Cinco condições, três fontes para o nome, situação e identificador do pedido | 7 |
| `DROP` repetido apagar o banco recém-criado | Sem nova tentativa; `DropDatabase` uma vez por execução; `requestId` | 6, 7 |
| Reexecução não refazer nada (etapas "já concluídas") | `run_id` por execução | 1 |
| Zerar reativar empresa suspensa | 409 | 5 |
| Token em cache depois de zerar | 503 de `Provisioning` e TTL de 30 s | 8 |
| Sessão do super admin sequestrada | 2FA de uso único, chave digitada, só empresa de teste | 5, 6 |
| Sandbox ocupar os *workers* das empresas reais | Servidor dedicado com 1 *worker*, fora do `JobQueues.All` | 13 |
| Job de empresa real desviado | Filtro falha mantendo a fila | 12 |
| Disco cheio por dados ou arquivos de teste | Cota de banco mais arquivos; escrita e upload recusados | 10 |
| Evidência de homologação apagada | O5 | — |

## Plano de testes
`--filter-class "*Sandbox*"` e `*Provisioning*`. **Um Docker por vez.**
**Integração:** `run_id` (retomar antigo igual a hoje; zerar refaz todas as etapas); role do `reaper` no Testcontainers (não consegue apagar banco real: o PostgreSQL recusa; a conferência falha quando ele é posto como membro de um role real); zerar feliz (banco recriado, pacote de volta, convite ao e-mail do catálogo, liberação mantida, token antigo recusado, pasta de arquivos apagada); 404 em empresa real antes do 2FA; 409 em suspensa; código errado não muda nada e conta a falha; falha depois do `DROP` retoma sem apagar de novo; job repetido com `requestId` antigo não faz nada; dois pedidos ao mesmo tempo resultam em um; cota (marca, 403 na escrita e no upload, 200 na leitura, zerar limpa); fila (job de teste na `sandbox`, real e desconhecido na original; fila cheia não atrasa job real).
**Unidade:** `DropSandboxDatabaseAsync` (cada condição falsa, sem SQL).
**Arquitetura:** `DROP DATABASE` só na função; `ResetSandboxJob` com `Attempts = 0`.
**Vitest:** diálogo de zerar (não confirma sem a chave igual; erro do 2FA mantém aberto); estados da aba.

## Decisões técnicas tomadas
| # | Dúvida | Decisão | Por quê |
|---|---|---|---|
| T3 | Como zerar | Apagar e recriar o banco, numa execução nova do provisionamento | Sem resíduo e sem código de exclusão em massa por módulo |
| T9 | Jobs do sandbox (fechada, I7) | Fila `sandbox` em servidor dedicado com 1 *worker* | Prioridade de fila não isola com 2 *workers* |
| T10 | Cota | Banco mais arquivos, medidos uma vez por dia | Barato; o atraso de um dia é aceitável com o limite de taxa |
| T18 | Quem apaga | Role `bemaqui_sandbox_reaper` | O `provisioner` alcança todo tenant |
| T19 | Repetição do job | Nenhuma automática; retomada manual com o mesmo `requestId` | Um `DROP` não pode ser repetido às cegas |

## Decisões do PO

**Decididas em 03/12/2026: o PO aprovou todas as recomendações.**
| # | Dúvida | Recomendação | Se decidir o contrário |
|---|---|---|---|
| **P2** | Zerar recria o banco: apaga também usuários e a conexão | **Sim** | Limpeza seletiva por origem: outra história, com revisão própria |
| **P8c** | Cota | **500 MB (banco mais arquivos)** | Ajustar |
| **P17** | Esta história é necessária? | **Sim, mas sem pressa:** com o teto de 20 e "criar outra", o M1 e o M2 funcionam sem ela | Não fazer: o operador suspende as antigas e o teto sobe |

## Pontos abertos
- **O2 — `DROP DATABASE … WITH (FORCE)` e associação de role:** conferir no PostgreSQL 17 que ser membro do role dono basta para apagar e forçar o encerramento das conexões; se não bastar, o desenho do role é revisto **antes** de codar (nunca dando mais privilégio ao `reaper`).
- **O5 — evidência da homologação:** o checklist da INT-17 lê os registros do sandbox, e zerar apaga esses registros e a auditoria do tenant. A INT-17 guarda a evidência no catálogo, ou o zerar é recusado enquanto o aplicativo da empresa está "Em homologação".
- **O7 — vários processos:** coberto pelo 503 de `Provisioning` (CA 8).
- **O8 — jobs recorrentes** rodam nas empresas de teste; com o servidor dedicado deixam de disputar *worker*.
- **O9 — `provisioner` membro de todo role de tenant:** risco atual das empresas reais. Proposta: story própria para revogar a associação depois de criar o banco. **Story criada: [FND-17](FND-17-role-de-provisionamento-restrito.md)** (Rascunho; prevê que as empresas de teste mantêm só o `ADMIN OPTION`, que o CA 2 daqui usa).

## Fora do escopo
Limpeza seletiva; excluir a empresa de teste do catálogo; suspensão automática por inatividade (INT-15); correção do O9 para as empresas reais.

## Change Log
- 03/12/2026: PO aprovou todas as recomendações.
- 03/12/2026: **criada na divisão da INT-12** (revisão adversarial, I14), Rascunho. Incorpora **B2** (`run_id` no log de etapas; e-mail do Proprietário no catálogo), **B3** (role `bemaqui_sandbox_reaper`, conferência no deploy, guarda com nome em três fontes, situação e identificador do pedido), **I1** (sem nova tentativa; retomada manual), **I4** (arquivos na cota e pasta apagada), **I7** (servidor de jobs dedicado; T9 fechada), **I8** (convite do zerar fora do teto), **I9** (409 em empresa suspensa) e o menor do CA 30.4 (janela coberta pelo 503 e pelo TTL de 30 s).
