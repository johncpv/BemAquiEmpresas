# FND-17 — Role de provisionamento restrito: o `bemaqui_provisioner` deixa de alcançar os bancos das empresas

| Campo | Valor |
|---|---|
| ID | FND-17 |
| Título | O role `bemaqui_provisioner` cria o role e o banco de uma empresa e, na mesma etapa, perde todo vínculo com eles: não consegue apagar, ler, renomear nem trocar a senha de nenhuma empresa real. Conferência no deploy e na subida da API; correção única das empresas que já existem no SaaS e na Konebras |
| Tamanho | M |
| Status | Rascunho (aguardando revisão) |
| Requisitos | Achado **O9** da [INT-12c](INT-12c-sandbox-zerar-cota-fila.md) (revisão adversarial de 03/12/2026; o PO aprovou pôr na fila em 03/12/2026) · [FND-03a](FND-03a-migrator-provisionamento.md) CA 7 (role de provisionamento sem SUPERUSER) · [ADR 0006](../adr/0006-persistencia-e-mensageria.md) (migrator e CLI) · [ADR 0007](../adr/0007-chaves-e-segredos.md) (segredos) · [ADR 0015](../adr/0015-deploy-homologacao.md) e [ADR 0051](../adr/0051-ambiente-saas-multitenant.md) (deploy, ordem SaaS → Konebras) · R-SEC-5 · `docs/02-arquitetura.md` §multi-tenant |
| Dependências | Nenhuma de código. **Exige adendo de ADR aceito e revisão de segurança própria antes de codar** (mexe em privilégio de banco de produção). O ponto O1 (ensaio no PostgreSQL 17) é feito **antes** de codar |
| Bloqueia | Nada. **Recomendada antes da INT-12c** (o `bemaqui_sandbox_reaper` nasce sobre o mesmo desenho) e antes do primeiro cliente pagante no SaaS |
| Repositórios | ERP (código, `deploy/postgres/`, scripts de deploy e runbooks) |
| Ordem | Pós-go-live, ambiente SaaS, ordem 2 (depois da SAAS-01). Pode andar em paralelo à INT-12a; se a INT-12a entrar antes, vale a exceção das empresas de teste (CA 7) |

## User story
Como **dono da plataforma BemAqui**, quero **que a credencial que cria bancos não consiga apagar nem ler o banco de nenhuma empresa**, para **que um defeito de código ou o vazamento dessa credencial não custe os dados da Konebras nem de outro cliente**.

## Contexto (conferido no código em 03/12/2026, main 551fefa7)

**O que existe hoje:**

- `PostgresTenantDatabaseAdmin` (`src/Modules/Platform/BemAqui.Platform.Infrastructure/Provisioning/PostgresTenantDatabaseAdmin.cs`) é a única implementação de `ITenantDatabaseAdmin` e o único uso de `ConnectionStrings:Provisioner`. Só o `ProvisioningService` a chama (etapas `CreateRole` e `CreateDatabase`).
- `EnsureRoleAsync` cria (ou, se já existe, **altera a senha de**) o role `tenant_<key>` com `LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT`.
- `EnsureDatabaseAsync` (linha 43) faz `GRANT {ownerRole} TO CURRENT_USER` e depois `CREATE DATABASE … OWNER {ownerRole}`. **A associação nunca é desfeita.**
- A etapa `Migrate`, os seeds, o `migrate` do deploy e a API em execução usam **a conexão do próprio tenant** (role `tenant_<key>`, dono do banco). A extensão `pg_trgm` (`TenantDbContext`, `HasPostgresExtension`) é criada pela migration, com esse mesmo role: é extensão *trusted* e o dono do banco pode criá-la. **O `provisioner` não participa de migração, seed nem extensão.**
- O role `bemaqui_provisioner` nasce no `deploy/postgres/init-roles.sh` (`LOGIN NOSUPERUSER CREATEDB CREATEROLE`), que roda **uma vez**, na criação do volume. A *connection string* dele (`provisioner-connection`) é montada na **API** e no **migrator** (`deploy/saas/docker-compose.yml`, `deploy/prod/docker-compose.yml`, `deploy/homolog/docker-compose.yml`). A API precisa dela porque o super admin provisiona pelo painel (FND-03b).
- Na Konebras (produção), o role e o banco `tenant_konebras` foram criados **pelo superusuário** na virada (`docs/operacao/go-live.md` §5.4, bloco 4.4), não pelo `provisioner`.

**O problema, em três camadas** (PostgreSQL 17; a confirmar no ensaio do ponto O1):

| # | O que o `provisioner` tem hoje sobre cada empresa criada por ele | De onde vem | O que isso permite |
|---|---|---|---|
| 1 | Associação com `INHERIT` e `SET` ao role dono do banco | O `GRANT … TO CURRENT_USER` da linha 43 | `DROP DATABASE`, conectar e **ler ou alterar tudo**, `ALTER DATABASE … RENAME/OWNER`, `SET ROLE` |
| 2 | Associação `WITH ADMIN OPTION` (sem `INHERIT` nem `SET`) | Automática desde o PostgreSQL 16: quem tem `CREATEROLE` e cria um role recebe `ADMIN OPTION` sobre ele, concedida pelo superusuário inicial | **Conceder a si mesmo de novo** a associação da linha 1, a qualquer momento |
| 3 | `CREATEROLE` somado ao `ADMIN OPTION` | Atributo do role | `ALTER ROLE tenant_<key> PASSWORD …` (**trocar a senha e entrar como a empresa**) e `DROP ROLE` |

Consequência: **revogar só a associação da linha 1 não fecha o achado.** Com a linha 2 de pé, quem tiver a credencial refaz o `GRANT` em um comando. Revogar só a linha 1 protege contra defeito de código (um `DROP` emitido por engano pela conexão do `provisioner` passa a ser recusado), mas não contra vazamento da credencial. Esta história fecha as três linhas.

**Quem está exposto de fato (hipótese a confirmar pelo inventário do CA 12, sem tocar em nada):** toda empresa provisionada pelo painel ou pela CLI (no SaaS: `bemaqui` e as demais). A `tenant_konebras`, criada pelo superusuário, provavelmente **não** tem associação com o `provisioner`; só o inventário diz. Nenhum ambiente foi consultado para escrever esta história.

## Glossário
- **Selar o role:** retirar do `provisioner` **toda** associação com o role de uma empresa (as linhas 1 e 2 da tabela). Depois de selado, só o superusuário mexe nesse role e nesse banco.
- **Empresa real:** tenant que não é empresa de teste (`is_sandbox = false`, INT-12a). Até a INT-12a existir, toda empresa é real.
- **Conferência de roles:** consulta de leitura em `pg_auth_members`, `pg_roles` e `pg_database` que diz se o `provisioner` alcança alguma empresa real.

## Desenho

**1. Criar com o mínimo e desfazer na mesma etapa.** Em `EnsureDatabaseAsync`, quando o banco não existe:
```sql
GRANT tenant_x TO CURRENT_USER WITH INHERIT FALSE, SET TRUE;   -- só o que o CREATE DATABASE … OWNER exige
CREATE DATABASE tenant_x OWNER tenant_x ENCODING 'UTF8' TEMPLATE template0;
REVOKE CONNECT, TEMPORARY ON DATABASE tenant_x FROM PUBLIC;    -- como hoje
GRANT CONNECT ON DATABASE tenant_x TO tenant_x;                -- como hoje
REVOKE tenant_x FROM CURRENT_USER;                             -- desfaz o GRANT acima
SELECT bemaqui_ops.seal_tenant_role('tenant_x');               -- retira o ADMIN OPTION (só para empresa real)
```
O `REVOKE … FROM PUBLIC` e o `GRANT CONNECT` continuam possíveis antes do selo porque o `provisioner` ainda tem `SET` sobre o dono (executa com `SET ROLE` na mesma conexão, se o ensaio O1 mostrar que `INHERIT FALSE` impede o comando direto). A sequência é **idempotente**: na retomada, com o banco já criado, a etapa refaz as revogações e o selo (que não fazem nada se já feitos) e nunca refaz o `GRANT`.

**2. O selo é uma função do banco, não um privilégio a mais.** O `ADMIN OPTION` automático é concedido pelo superusuário inicial, e o `provisioner` não consegue revogar o que ele mesmo não concedeu (O1). Em vez de dar mais poder ao `provisioner`, o deploy instala, como superusuário, no banco `postgres`:

- schema `bemaqui_ops` e a função `bemaqui_ops.seal_tenant_role(target name)`: `SECURITY DEFINER`, dona `postgres`, `SET search_path = pg_catalog`, `REVOKE EXECUTE … FROM PUBLIC` e `GRANT EXECUTE … TO bemaqui_provisioner`;
- a função **só retira privilégio**: valida o nome (`^tenant_[a-z0-9_]{1,56}$`, role existente, sem `SUPERUSER`), e revoga do `bemaqui_provisioner` cada linha de `pg_auth_members` desse role (com `GRANTED BY` do concedente de cada linha, identificadores com `format('%I')`). Não aceita outro beneficiário, não concede nada e não executa texto vindo do parâmetro;
- o pior uso indevido da função é selar um role de empresa de teste (o zerar da INT-12c passa a falhar até o superusuário reconceder): perda de conveniência, nunca de dado.

**3. Falha fechada.** Se a função não existe e o usuário da conexão não é superusuário, a etapa `CreateDatabase` **falha antes do `GRANT`**, com mensagem que aponta o runbook. No desenvolvimento local o provisionador é o superusuário `bemaqui` do compose: o `CREATE ROLE` de superusuário não gera `ADMIN OPTION`, a função não é exigida e o resto da sequência roda igual.

**4. O que o migrator e as extensões precisam: nada do `provisioner`.** Migração, seed e `pg_trgm` já rodam com o role do tenant, dono do banco. Regra que passa a valer e fica no runbook: **extensão nova só entra se for *trusted*** (criada pelo dono do banco na migration). Extensão que exige superusuário é instalada por passo de deploy, como superusuário, em cada banco, com ADR; nunca devolvendo privilégio ao `provisioner`.

**5. O que deixa de ser possível pela aplicação (de propósito).** Depois do selo, `EnsureRoleAsync` não consegue mais alterar a senha de um role de empresa real. Hoje isso só acontece na retomada da etapa `CreateRole`, que ocorre **antes** do selo; nenhum código troca senha de tenant ativo (a troca é manual, pelo superusuário, em `docs/operacao/segredos-e-chaves.md`). `EnsureRoleAsync` passa a tratar o `42501` de role já selado com mensagem clara, em vez de erro cru.

**6. Conferência em três lugares** (mesmo padrão do CA 3 da INT-12c): script de deploy, subida da API e teste de integração. Ela reprova se o `bemaqui_provisioner`:
- tiver qualquer linha em `pg_auth_members` para role `tenant_%` que não seja `tenant_sbx_%` (qualquer opção: `ADMIN`, `INHERIT` ou `SET`);
- for membro de qualquer outro role (`bemaqui_catalog`, `pg_read_all_data`, `pg_write_all_data`, `pg_execute_server_program` e demais predefinidos);
- tiver `SUPERUSER`, `REPLICATION` ou `BYPASSRLS`;
- for dono de algum banco ou tiver `CONNECT` em banco `tenant_%` ou no `catalog`.

**7. Empresas de teste (INT-12a/12c).** Para `tenant_sbx_*` a sequência do item 1 roda **sem o selo**: o `provisioner` fica só com o `ADMIN OPTION` (sem `INHERIT` nem `SET` permanentes), porque a INT-12c precisa dele para `GRANT tenant_sbx_… TO bemaqui_sandbox_reaper` e para recriar o role e o banco no zerar. Quem decide se é empresa de teste é o catálogo (`is_sandbox`, com os `CHECK` da INT-12a), nunca só o nome. Se esta história entrar antes da INT-12a, toda empresa é selada e a INT-12a acrescenta a exceção.

**Alternativas descartadas**

| Alternativa | Por que não |
|---|---|
| Só `REVOKE` da associação depois de criar (proposta original do O9) | Fecha a linha 1 e deixa a 2 e a 3: a credencial vazada refaz o `GRANT` ou troca a senha do tenant |
| `createrole_self_grant` vazio (já é o padrão) ou `NOINHERIT` no `provisioner` | Não retira o `ADMIN OPTION` automático |
| Banco com dono `provisioner` e privilégios concedidos ao tenant | O `provisioner` vira dono de todos os bancos: pior que hoje; e `pg_trgm` deixa de ser criável pelo tenant |
| Função `SECURITY DEFINER` que cria role e banco inteiros | `CREATE DATABASE` não roda dentro de função; e a superfície de ataque seria maior que a de uma função que só revoga |
| Selar só no deploy, pelo superusuário (sem função) | Empresa criada pelo painel ficaria exposta até o próximo deploy; fica como rede de segurança (conferência), não como mecanismo |
| Tirar a `provisioner-connection` da API e provisionar só por CLI | Quebra a FND-03b (painel) e a INT-12a (empresa de teste pelo painel). Ver P4 |

## Critérios de aceite

### Provisionamento
1. **[Segurança]** **Dado** o provisionamento de uma empresa real com o `bemaqui_provisioner` (sem superusuário), **quando** a etapa `CreateDatabase` termina, **então** `pg_auth_members` **não tem nenhuma linha** com `member = bemaqui_provisioner` e `roleid = tenant_<key>`, e o banco tem dono `tenant_<key>`, `CONNECT` só para ele e nada para `PUBLIC`.
2. **[Segurança]** **Dado** uma empresa real provisionada, **quando** a conexão do `provisioner` tenta cada um destes comandos, **então** o PostgreSQL recusa todos (`42501`, ou `28000`/`42501` na conexão) e o banco e o role ficam intactos: `DROP DATABASE tenant_x` (com e sem `WITH (FORCE)`); conectar em `tenant_x`; `SET ROLE tenant_x`; `GRANT tenant_x TO bemaqui_provisioner`; `ALTER ROLE tenant_x PASSWORD …`; `DROP ROLE tenant_x`; `ALTER DATABASE tenant_x RENAME TO …` e `OWNER TO …`; `CREATE DATABASE copia TEMPLATE tenant_x`; `GRANT pg_read_all_data TO bemaqui_provisioner`.
3. **Dado** o mesmo provisionamento, **então** as etapas `Migrate`, `Seed`, `NewTenantDefaults`, `CreateOwner`, `SendInvite` e `Activate` concluem como hoje, a extensão `pg_trgm` existe no banco e o comando `migrate` do deploy migra a empresa selada sem usar a conexão do `provisioner`.
4. **Dado** uma empresa selada, **quando** uma segunda empresa é provisionada, **então** ela conclui e também fica selada (o selo de uma não atrapalha a criação de outra).
5. **Dado** uma falha depois do `CREATE DATABASE` e antes do selo (simulada), **quando** roda `tenant provision --key … --resume`, **então** a etapa refaz as revogações e o selo, não refaz o `GRANT` e termina com o CA 1 atendido. Rodar a retomada de novo não muda nada.
6. **[Segurança]** **Dado** um servidor sem a função `bemaqui_ops.seal_tenant_role` e um provisionador que não é superusuário, **quando** a etapa `CreateDatabase` roda, **então** falha **antes de qualquer `GRANT`**, com a mensagem "O servidor não tem a função de selo do role (bemaqui_ops.seal_tenant_role). Rode o passo de roles do deploy e retome.", e a etapa fica `Failed` no log, retomável.
7. **Dado** uma empresa de teste (`is_sandbox = true`, quando a INT-12a existir), **então** depois da etapa o `provisioner` tem sobre `tenant_sbx_…` **só** `ADMIN OPTION` (`inherit_option = false`, `set_option = false`) e os comandos de dado do CA 2 (apagar o banco, conectar, `SET ROLE`) são recusados. Sem a INT-12a, este CA não se aplica e toda empresa cai no CA 1.
8. **Dado** `EnsureRoleAsync` para um role já selado (retomada fora de ordem), **então** o erro é o texto "O role desta empresa já foi selado; a senha só é trocada pelo superusuário (runbook de segredos)." e nenhuma senha aparece em log nem na saída.

### Função de selo
9. **[Segurança]** **Dado** a função, **então**: é `SECURITY DEFINER` com `search_path` fixo; `PUBLIC` não a executa e só o `bemaqui_provisioner` tem `EXECUTE`; recusa nome fora de `^tenant_[a-z0-9_]{1,56}$`, role inexistente e role com `SUPERUSER`; chamada com `bemaqui_catalog`, `postgres` ou texto com aspas não altera nada; chamada duas vezes para o mesmo role não dá erro. Ela **nunca** concede privilégio (conferido por teste: nenhuma linha nova em `pg_auth_members` depois de qualquer chamada).

### Conferência
10. **[Segurança]** **Dado** o script de deploy (SaaS, Konebras e homologação), **então**, antes do migrator, ele instala ou atualiza o schema e a função (idempotente) e roda a conferência do Desenho §6. Com `BQ_ROLE_CHECK=enforce` no `.env`, qualquer reprovação **aborta o deploy antes de migrar** (nada mudou; a versão anterior segue no ar) e imprime o que achou e o comando de correção do runbook. Com `warn` (valor inicial, até a correção do CA 13), só imprime e segue.
11. **[Segurança]** **Dado** a subida da API, **então** a mesma conferência roda (com a conexão do `provisioner`, só leitura de catálogo do sistema) e, se reprovar, grava alerta de plataforma (FND-12) com o nome dos roles alcançados e **recusa novos provisionamentos** (a etapa `CreateRole` falha com mensagem que aponta o runbook) até a conferência passar. A API **não** deixa de subir: as empresas em uso não podem parar por isso.

### Empresas que já existem (produção)
12. **Dado** o script `deploy/postgres/roles-inventario.sh` (só leitura, `default_transaction_read_only=on`), **então** ele lista, por ambiente: cada linha de `pg_auth_members` do `provisioner` (role, concedente, `ADMIN`, `INHERIT`, `SET`), atributos do `provisioner`, dono e ACL de cada banco `tenant_%` e do `catalog`, e objetos de que o `provisioner` é dono. A saída é guardada em arquivo `0600` e anexada à história.
13. **[Segurança]** **Dado** o script `deploy/postgres/roles-corrigir.sh`, rodado pelo Ops como superusuário **com o OK do PO**, **então** ele: (a) recusa rodar sem um `globals` do dia (`pg_dumpall --globals-only`) e sem os dumps do deploy conferidos; (b) grava **antes** o arquivo de desfazer, com um `GRANT` exato para cada linha que vai revogar (mesmas opções e concedente); (c) revoga do `provisioner`, numa transação, toda associação a role `tenant_%` de empresa real; (d) roda a conferência e **desfaz a transação** se ela não passar; (e) imprime o antes e o depois. `--dry-run` é o padrão; aplicar exige `--aplicar`.
14. **Dado** a correção aplicada, **então** a verificação de fumaça passa: login numa empresa, `migrate` sem pendência com saída 0, e (só no SaaS) provisionamento e conferência de uma empresa de ensaio (P3). Depois dela, `BQ_ROLE_CHECK=enforce` é gravado no `.env` do ambiente.

### Documentação
15. **Dado** a entrega, **então** estão atualizados: `docs/operacao/provisionamento.md` (pré-requisitos, o selo, a regra de extensão *trusted*), `docs/operacao/deploy.md` e `go-live.md` (passo de roles; o bloco 4.4 continua criando pelo superusuário), `docs/operacao/restauracao.md` (restaurar um `globals` antigo traz a associação de volta: rodar a conferência depois de restaurar), `docs/operacao/segredos-e-chaves.md` (troca de senha de tenant só pelo superusuário), `docs/02-arquitetura.md` (uma linha em multi-tenant) e o comentário de `ITenantDatabaseAdmin`. **Sem tela e sem arquivo de ajuda** (não há rota nova).

## Plano de migração em produção

Ordem: **homologação (ensaio) → SaaS → Konebras**, um ambiente por vez, com intervalo de pelo menos um dia de uso entre o SaaS e a Konebras. Nenhum passo altera dado de empresa: só associações de role, que são metadados do servidor. Cada passo tem volta.

| # | Passo | Quem | Volta |
|---|---|---|---|
| 0 | **Ensaio O1** num PostgreSQL 17 descartável (Testcontainers ou container local): reproduzir as três linhas do problema e a sequência do Desenho §1 | Dev | Nada a desfazer |
| 1 | **Inventário** (CA 12) nos três ambientes, só leitura. Resultado anexado; o PO vê o que cada ambiente tem | Ops | Nada a desfazer |
| 2 | **Deploy A** (binário novo + passo de roles): instala a função, provisionamento novo já sela, conferência em `warn`. Dumps do `deploy.sh` (catálogo e todo `tenant_*`) como sempre | Ops | `deploy.sh` volta a tag anterior; a função pode ficar (não faz nada sozinha) ou sair com `DROP SCHEMA bemaqui_ops CASCADE` |
| 3 | **Dump antes da correção:** `globals` do dia + dumps do passo 2 conferidos com `pg_restore -l`; cópia do `globals` fora do diretório rotativo | Ops | — |
| 4 | **Correção** (CA 13): `--dry-run`, o PO lê a lista, depois `--aplicar`. Janela de baixo uso; **não exige parar a API** (nenhuma conexão em uso é do `provisioner`) | Ops, com OK do PO | Rodar o arquivo de desfazer (os `GRANT` gravados no passo b) como superusuário; em último caso, restaurar o `globals` do passo 3 num servidor de ensaio e copiar as linhas |
| 5 | **Fumaça** (CA 14) | Ops | Se falhar: desfazer o passo 4 e abrir ponto na história |
| 6 | **`BQ_ROLE_CHECK=enforce`** no `.env` | Ops | Voltar para `warn` |
| 7 | Repetir 2 a 6 na Konebras, com o mesmo SHA | Ops, com OK do PO | Igual |

**Konebras:** se o inventário confirmar que o `provisioner` não tem associação com `tenant_konebras` (criado pelo superusuário na virada), o passo 4 é vazio para ela e sobra só fechar a conferência (passo 6). Se houver outra empresa provisionada pelo painel naquele servidor, ela entra no passo 4.

**O que a migração não faz:** não troca a senha do `provisioner` (P2), não mexe em dono de banco, não toca no `catalog`, não apaga role.

## Regras técnicas
- Identificadores continuam validados por `^[a-z][a-z0-9_]{1,62}$` antes de entrar em SQL; a função valida de novo do lado do banco.
- Nenhuma senha em log, saída ou arquivo de desfazer (ele só tem `GRANT`).
- `DROP DATABASE` continua sem existir em `src/` (a INT-12c cria o único ponto, com o `reaper`).
- Sem migration de EF: nada muda em `catalog` nem nos bancos de tenant. Os objetos novos ficam no banco `postgres` e são instalados pelo deploy (arquivo SQL único em `deploy/postgres/`, usado também pelo `TenancyFixture`, para o teste exercitar o mesmo texto que vai para produção).
- `init-roles.sh` (volume novo) passa a instalar a função também, para ambiente novo já nascer certo.

## O que muda (arquivos)

**Platform**
- `PostgresTenantDatabaseAdmin.cs`: sequência do Desenho §1, checagem da função (falha fechada), tratamento do role selado, conferência de roles (`RoleReachCheck`).
- `ProvisioningPorts.cs`: `EnsureDatabaseAsync` recebe se a empresa é de teste (ou fica como está até a INT-12a); comentário do contrato.
- `ProvisioningService.cs`: recusa de novo provisionamento quando a conferência reprova (CA 11).

**Host**
- Conferência na subida (serviço hospedado) e alerta de plataforma.

**Deploy**
- `deploy/postgres/roles-ops.sql` (schema e função), `roles-conferir.sql`, `roles-inventario.sh`, `roles-corrigir.sh`; `init-roles.sh`; `deploy/{saas,prod,homolog}/deploy.sh` (passo de roles antes do migrator); `.env.example` (`BQ_ROLE_CHECK`); `scripts/deploy-saas.sh` (copiar os arquivos novos).

**Testes**
- `tests/BemAqui.Integration.Tests/Tenancy/`: `TenancyFixture` instala `roles-ops.sql`; classe nova `ProvisionerReachTests`.

**Docs:** os runbooks do CA 15; adendo de ADR; Change Log; backlog.

**Não muda:** `TenantDbContext`, migrations, `TenantMigrationRunner`, seeds, compose (nenhum secret novo), telas, ajuda.

## Segurança (resumo para a revisão)

| Ameaça | Antes | Depois |
|---|---|---|
| Defeito de código emite `DROP`/`ALTER` pela conexão do `provisioner` | Executa em qualquer empresa | Recusado pelo PostgreSQL para empresa real |
| Credencial do `provisioner` vaza (RCE na API, arquivo de secret, backup do `.env`) | Lê, altera e apaga todo banco de empresa; troca senha de tenant | Cria roles e bancos novos (ruído e disco: ver Riscos); não alcança empresa real |
| Injeção de SQL numa consulta de tenant | Sem mudança: a conexão é a do tenant, isolada no próprio banco | Igual |
| Restauração de `globals` antigo ou `GRANT` manual desfaz o selo | Não detectado | Conferência reprova no deploy e na subida da API |
| Abuso da função de selo | — | Só retira privilégio do próprio `provisioner`; `EXECUTE` só para ele |

**Fica de fora, declarado:** a API em execução usa o role **dono** do banco do tenant (pode `DROP TABLE` no próprio banco); separar role de execução do role de migração é outra história. O superusuário `postgres` continua sendo usado pelo backup e pelo deploy (`docs/operacao/segredos-e-chaves.md`).

## Plano de testes

**Integração (Testcontainers, PostgreSQL 17 real; rodar `--filter-class "*ProvisionerReach*"` e `"*Provisioning*"`):**
- CA 1: sem linha em `pg_auth_members` depois de provisionar.
- CA 2: um teste por comando recusado, abrindo conexão com a credencial do `provisioner` e conferindo o `SqlState`; ao final, o banco e o role existem e o tenant conecta com a própria senha.
- CA 3 e 4: provisionamento completo de duas empresas; `pg_trgm` presente; `migrate` com saída 0.
- CA 5: falha injetada depois do `CREATE DATABASE`; retomada sela.
- CA 6: fixture sem a função; a etapa falha antes do `GRANT` (nenhuma linha em `pg_auth_members`).
- CA 9: nomes inválidos, role inexistente, superusuário, chamada repetida, `EXECUTE` negado a outro role.
- CA 10 e 11: estado legado montado pelo superusuário (o `GRANT` de hoje); a conferência reprova e lista o role; depois de `roles-corrigir` (o mesmo SQL do script), passa.
- CA 13: o arquivo de desfazer, aplicado, devolve exatamente as linhas de antes (comparação de `pg_auth_members`).
- Os testes existentes de `ProvisioningTests` (inclusive a asserção de atributos do `provisioner` em `ProvisioningTests.Resume.cs`) seguem verdes sem mudar de asserção.

**Unidade:** montagem dos comandos (identificador inválido nunca chega ao SQL); mensagem do role selado.

**Arquitetura:** o texto `TO CURRENT_USER` só aparece em `PostgresTenantDatabaseAdmin` e sempre seguido de `WITH INHERIT FALSE`.

**Scripts de deploy:** `sh -n` e *shellcheck* no CI, como os demais; o SQL é o mesmo arquivo exercitado pela integração.

**Sem Vitest, sem E2E, sem teste de carga.** Sem teste de padrão repetido (nenhuma rota nova).

## Decisões técnicas tomadas (opção mais segura; a revisão pode rever)

| # | Dúvida | Decisão | Por quê |
|---|---|---|---|
| T1 | Revogar só a associação ou selar por completo | **Selar** (associação e `ADMIN OPTION`) | Só revogar deixa a credencial vazada a um comando de refazer o acesso |
| T2 | Quem retira o `ADMIN OPTION` | Função `SECURITY DEFINER` que só revoga | Fecha na hora, inclusive pelo painel, sem dar privilégio novo a ninguém |
| T3 | Sem a função no servidor | Falha fechada | Criar empresa sem selo recriaria o achado em silêncio |
| T4 | Conferência reprovada na subida | Alerta e recusa de novo provisionamento; a API sobe | Derrubar todas as empresas por um desvio de role seria pior que o risco |
| T5 | Correção das empresas existentes | Script manual, único, com `--dry-run` e arquivo de desfazer; o deploy só confere | Mudança de privilégio em produção precisa de olho humano e de volta pronta |
| T6 | Empresas de teste | Sem selo, mas sem `INHERIT`/`SET` permanentes | A INT-12c precisa do `ADMIN OPTION` para o `reaper` e para recriar |
| T7 | Onde mora a função | Banco `postgres`, schema `bemaqui_ops`, instalada pelo deploy | Associação de role é do servidor; o `provisioner` já conecta em `postgres` |
| T8 | Código da história | `FND-17` | É continuação da FND-03a (provisionamento) e vale para os dois ambientes, não só para o SaaS |

## Decisões do PO

| # | Dúvida | Recomendação | Se decidir o contrário |
|---|---|---|---|
| **P1** | Quando fazer | **Antes da INT-12c e antes do primeiro cliente pagante no SaaS**; pode correr em paralelo à INT-12a | Depois: o risco segue como está hoje e a INT-12c nasce com a exceção já prevista |
| **P2** | Trocar a senha do `bemaqui_provisioner` na mesma janela (não há indício de vazamento) | **Sim, no fim do passo 6**, pelo runbook de segredos: barato e zera o histórico | Não trocar: fica para a troca anual |
| **P3** | Empresa de ensaio na fumaça do SaaS (`sbx-`/`zz-ensaio`, criada e depois removida pelo superusuário) | **Sim, só no SaaS**; na Konebras a fumaça é login e `migrate` | Sem ensaio: o primeiro provisionamento real é o teste |
| **P4** | Tirar a `provisioner-connection` da API (provisionar só por um serviço ou CLI separado) | **Não agora**: quebra o painel (FND-03b) e a INT-12a. Com o selo, o que resta à credencial é criar coisa nova | Sim: história própria, com fila e *worker* dedicado de provisionamento |
| **P5** | Janela da correção | **Fora do horário comercial**, SaaS primeiro, Konebras no dia seguinte, com o OK do PO em cada uma | Mesma janela para os dois: mais rápido, sem o dia de observação |
| **P6** | Conferência reprovada no deploy | **Aborta o deploy** (depois do passo 6) | Só avisa: o desvio pode ficar meses sem dono |
| **P7** | Separar o role de execução da API do role dono do banco do tenant | **Fora desta história**; registrar em `docs/06-pendencias-riscos.md` | Entrar aqui: vira história G, com migração de privilégios em todo banco |

## Riscos

| Risco | Efeito | Mitigação |
|---|---|---|
| O comportamento do PostgreSQL 17 não é o descrito (quem revoga o `ADMIN OPTION`; `REVOKE CONNECT` sem `INHERIT`; concedente da linha automática) | Desenho muda | Ensaio O1 **antes** de codar; os CA 1 e 2 são escritos sobre o efeito, não sobre o mecanismo |
| Selo quebra um fluxo que dependia do alcance (retomada antiga, troca de senha de tenant por código, script de operação) | Provisionamento ou operação falha | Varredura feita: só `ProvisioningService` usa o `provisioner`; CA 5 e 8; fumaça do CA 14; volta pelo arquivo de desfazer |
| Deploy A sem a função instalada | Provisionamento falha fechado | O passo de roles roda antes do migrator, no mesmo `deploy.sh`; CA 6 dá a mensagem |
| Restaurar `globals` antigo recria a associação | Achado volta em silêncio | Conferência no deploy e na subida; nota no runbook de restauração |
| Credencial do `provisioner` ainda cria roles e bancos à vontade | Disco cheio, ruído | Fora do alcance de dado de cliente; alerta de disco da FND-12; `CONNECTION LIMIT` no role fica como ponto O3 |
| Função `SECURITY DEFINER` de superusuário com defeito | Escalada | Função mínima, só `REVOKE`, `search_path` fixo, nome validado, `EXECUTE` restrito; CA 9; item próprio na revisão de segurança |
| Correção aplicada no ambiente errado ou pela metade | Estado misto | Uma transação; `--dry-run` padrão; conferência dentro da transação; inventário antes e depois anexados |
| INT-12a/12c implementadas antes e contando com o `GRANT` atual | Conflito de merge e de desenho | CA 7 e T6 já preveem a exceção; quem entrar depois ajusta um ponto só (`EnsureDatabaseAsync`) |

## Pontos abertos
- **O1 — ensaio no PostgreSQL 17 (bloqueia o início do código):** confirmar (a) que o `CREATE ROLE` por `CREATEROLE` gera a linha `ADMIN OPTION` concedida pelo superusuário inicial; (b) que o `provisioner` não consegue revogá-la sozinho; (c) que `WITH INHERIT FALSE, SET TRUE` basta para `CREATE DATABASE … OWNER`; (d) se `REVOKE … ON DATABASE … FROM PUBLIC` exige `SET ROLE` nessa configuração; (e) que, selado, cada comando do CA 2 é recusado. Se (b) for falso, a função de selo sai do desenho e o próprio `provisioner` revoga; o resto não muda.
- **O2 — estado real de produção:** só o inventário (CA 12) diz quais empresas têm a associação e se a `tenant_konebras` tem alguma. Nada foi consultado.
- **O3 — limite de estrago do que sobra:** `CONNECTION LIMIT` no `provisioner` e alerta quando surge banco ou role fora do catálogo. Avaliar na revisão; não é CA.
- **O4 — homologação:** conferir se o ambiente `bqe-homolog` ainda está de pé para o ensaio do passo 2; se não, o ensaio é local com o compose do SaaS.
- **O5 — número do ADR:** adendo à ADR 0006 ou ADR nova com o próximo número livre na hora de escrever.

## Fora do escopo
Role de execução separado do dono do banco do tenant (P7); tirar a credencial do `provisioner` da API (P4); trocar o superusuário usado pelo backup; o `bemaqui_sandbox_reaper` e o `DROP DATABASE` (INT-12c); excluir empresa; rotação automática de senha de tenant.

## Change Log
- 03/12/2026: **criada** a partir do achado O9 da INT-12c, com o OK do PO para entrar na fila. Rascunho, só planejamento: nenhum código, nenhum ambiente consultado.
