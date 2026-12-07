# Runbook: deploy da homologação (FND-10, ADR 0015)

## Produção = stack bemaqui-empresas-homolog desde 02/11/2026

Ambiente SaaS multi-tenant (ADR 0051): veja a seção "Ambiente SaaS" no fim deste arquivo.

Na virada de 02/11/2026 a homologação **virou a produção** (decisão do PO; ADR 0034, adendo de 02/11/2026 à noite; ADR 0020; registro em [go-live.md](go-live.md) §12). A stack `/opt/projetos/bemaqui-empresas-homolog/` (containers `bqe-homolog-*`) serve o tenant `konebras` em **`https://app.konebras.com.br`**; `homolog.konebras.com.br` só redireciona (301) para ele; `plataforma-homolog.bemaquiapp.com.br` continua com o super admin, o Hangfire e os `/webhooks/`. O Dolibarr foi desligado. O ambiente `deploy/prod/` (seção "Produção" abaixo) é da **fase 2** e não está em uso.

Regras de cada deploy, a partir de agora:
- **Todo deploy é de produção.** Não existe `demo` nem tenant de teste nesta stack (o catálogo só tem o `konebras`): nada de teste manual, E2E ou dado de exemplo em `app.`. Teste só local ou numa cópia descartável.
- **Só da `origin/main`, depois do merge de um PR com o CI verde.** Nada de deploy de branch, de commit local ou com o CI vermelho.
- **Dump antes:** `catalog` e `tenant_konebras` em `predeploy-dumps/` (0600), conferidos com `pg_restore -l`, antes de trocar a imagem. É o backup até o B2 da fase 2.
- **Migration** só expand/contract (ADR 0006): o rollback do deploy volta a imagem, e o banco só volta pelo dump, com o PO ([restauracao.md](restauracao.md)).
- Marcas `fiscal_environment_allowed = 'None'` e `bank_production_allowed = false` até o checklist "Antes da primeira operação fiscal e bancária" ([go-live.md](go-live.md) §2): nenhum deploy as liga.

Como publicar (o pipeline `deploy-homolog.yml` continua desligado; o deploy é pelo script local):
```bash
BQE_SSH_KEY=~/.ssh/<chave da VPS> sh scripts/deploy-homolog.sh
```
O script (`scripts/deploy-homolog.sh`, sem nenhum segredo; a chave SSH vem da variável):
1. põe uma worktree só de deploy (`BQE_WORKTREE`, padrão `../bq-deploy`) no commit da `origin/main` e pede confirmação (`BQE_YES=1` pula);
2. monta as imagens `api`, `web` e `backup` com a tag do SHA e envia à VPS por `docker save | gzip | ssh docker load` (sem GHCR);
3. na VPS, faz o `pg_dump -Fc` do `catalog` e do `tenant_konebras` em `predeploy-dumps/` (0600) e confere cada um com `pg_restore -l`; falhou, nada muda;
4. instala o `docker-compose.yml` e o `deploy.sh` do commit, guardando os anteriores como `.bak-<carimbo>`, e confere com `docker compose config -q`; inválido, volta e para;
5. troca o `IMAGE_TAG` do `.env` e roda o `migrator`; falhou, volta a tag e o compose (a versão anterior continua no ar);
6. `docker compose up -d --no-deps --wait --wait-timeout 180` de `fiscal-pdf-reader`, `bqe-homolog-api` e `bqe-homolog-web`; sem saúde, volta a tag e o compose e sobe a anterior;
7. fumaça de fora: `scripts/smoke.sh app.konebras.com.br`, com o 301 de `homolog.konebras.com.br` (`SMOKE_PLATFORM_HOST=plataforma-homolog.bemaquiapp.com.br` só de um IP fora da allowlist).

Os dumps ficam em `predeploy-dumps/` na VPS (dado real em claro, 0700/0600): não copie para fora da VPS e apague os antigos quando houver muitos, mantendo os mais recentes.

---

Para quem opera a VPS. Este runbook prepara a homologação **uma vez**; depois disso, a publicação pelo Actions liga com a variável `HOMOLOG_DEPLOY`. Desde a economia de minutos do Actions (21/10/2026), o CI roda só no PR pronto para revisão e não no push da `main`; com a variável ligada, dispare "Deploy homologação" à mão (workflow_dispatch). Enquanto ela estiver desligada, o deploy de homologação é feito pelo script local, que monta as imagens do commit da `main`, envia à VPS, roda o migrator e a fumaça.

Regras que valem em toda a operação:
- **VPS compartilhada:** não mexa nos containers, volumes e vhosts dos outros projetos (`bemaqui-atende`, `nshome`…). Desde 02/11/2026, `app.konebras.com.br` é desta stack (seção do topo) e o Dolibarr e o Konebras UI foram removidos da VPS.
- **nginx:** `docker exec stack-nginx nginx -t` **antes** de todo `nginx -s reload`. Se o teste falhar, desfaça a cópia e não recarregue.
- **Nomes únicos:** na `stack_stack`, `postgres`, `redis`, `api` e `web` já são apelidos de outros projetos. Por isso a API e a web se chamam `bqe-homolog-api` e `bqe-homolog-web`, e o banco e o ClamAV são acessados pelo nome do container (`bqe-homolog-postgres`, `bqe-homolog-clamav`). Nunca use host genérico numa connection string.
- **Segredos:** nunca entram no repositório, em chat, em ticket ou em variável de ambiente. Cada um é um arquivo em `secrets/`, com chmod 0400.

## O que o PO providencia antes
1. **DNS** no Cloudflare, tipo A, DNS-only (nuvem cinza), apontando para `2.25.82.127`:
   - `homolog.konebras.com.br`;
   - `plataforma-homolog.bemaquiapp.com.br`.
2. **Bucket** S3 compatível. A recomendação é o Backblaze B2.
   - Dois buckets: `bqe-homolog-dumps` e `bqe-homolog-keyring`.
   - Em cada um, uma regra de ciclo de vida que apaga versões com mais de 30 dias.
   - Uma chave de aplicação por bucket, com `listBuckets`, `listFiles`, `readFiles` e `writeFiles`, **sem** `deleteFiles`.
3. **Chave do backup:** rode `age-keygen -o bqe-backup.key` na estação do PO.
   - A **chave privada** vai para o cofre de senhas e nunca vai para a VPS.
   - Só a linha `age1…` (a chave pública) vai para a VPS.
4. **Certificado do key ring:** gere o `dp-cert.pfx` e a senha conforme `segredos-e-chaves.md` e guarde a cópia offline.
5. **IPs liberados** para o painel da plataforma de homologação.

## Preparação da VPS (uma vez)
```bash
D=/opt/projetos/bemaqui-empresas-homolog
install -d -m 0755 $D $D/postgres && install -d -m 0700 $D/secrets
cp deploy/homolog/docker-compose.yml deploy/homolog/deploy.sh deploy/homolog/backup-cron.sh $D/
cp deploy/postgres/init-roles.sh $D/postgres/ && chmod 0755 $D/*.sh $D/postgres/init-roles.sh
cp deploy/homolog/.env.example $D/.env && chmod 0600 $D/.env   # ajuste hosts, alertas e SMTP
```

**Proxy confiável (D19):** a API só aceita `X-Forwarded-For`/`X-Forwarded-Proto` do container `stack-nginx` (`ReverseProxy__KnownProxyHosts__0` no compose). O nome é resolvido na subida e o log mostra o IP (`Proxy confiável stack-nginx resolvido para …`). Se o `stack-nginx` for recriado com outro IP, a API resolve de novo sozinha. Não use a sub-rede da `stack_stack`: outros projetos nessa rede poderiam forjar o IP do cliente. A variável `STACK_SUBNET` do `.env` não é mais usada.

### Secrets (`$D/secrets`, chmod 0400)
O dono de cada arquivo precisa ser o uid do container que o lê: api e migrator são `1654`, o postgres (alpine) é `70` e o backup é `10001`.

| Arquivo | Conteúdo | Dono |
|---|---|---|
| `pg-superuser-password` | senha do superuser `postgres` | 70 |
| `pg-catalog-password` / `pg-provisioner-password` | senhas dos roles `bemaqui_catalog` e `bemaqui_provisioner` | 70 |
| `catalog-connection` | `Host=bqe-homolog-postgres;Database=catalog;Username=bemaqui_catalog;Password=…` | 1654 |
| `provisioner-connection` | `Host=bqe-homolog-postgres;Database=postgres;Username=bemaqui_provisioner;Password=…` | 1654 |
| `auth-signing-key` | `openssl rand -base64 48` | 1654 |
| `smtp-password` | senha do SMTP | 1654 |
| `dp-cert.pfx` / `dp-cert-password` | certificado do key ring e a senha dele | 1654 |
| `backup-pg-password` | a mesma senha do superuser | 10001 |
| `backup-age-recipients` | a chave pública `age1…` do PO | 10001 |
| `dumps-s3-{endpoint,bucket,access-key,secret-key}` | bucket dos dumps (ex.: endpoint `https://s3.us-west-004.backblazeb2.com`) | 10001 |
| `keyring-s3-{endpoint,bucket,access-key,secret-key}` | bucket da trilha do key ring, com outra chave | 10001 |

Para gerar uma senha sem quebra de linha: `openssl rand -hex 24 | tr -d '\n' > arquivo`. Depois, ajuste dono e permissão: `chown 1654:1654 arquivo && chmod 0400 arquivo`.

### Imagens e primeira subida
```bash
echo "<PAT com read:packages>" | docker login ghcr.io -u johncpv --password-stdin   # só leitura de pacotes
cd $D
docker compose up -d postgres clamav            # cria os roles e o banco catalog (init-roles.sh)
ALLOW_KEY_RING_CREATION=true docker compose run --rm migrator   # só nesta vez: cria o key ring ("Key ring do Data Protection pronto")
docker compose run --rm migrator tenant provision --key konebras --legal-name "WSP Equipamentos por Elevação Ltda" \
  --document 47.225.005/0001-86 --host homolog.konebras.com.br --owner-email <e-mail do PO> --plan Piloto
docker compose up -d --no-deps --wait bqe-homolog-api bqe-homolog-web
docker compose run --rm migrator platform-admin create --email <e-mail do super admin>   # link aparece uma vez
```

### nginx e certificados
1. Copie `deploy/nginx/bemaqui-empresas-homolog.bootstrap.conf` para `/opt/infra/nginx/conf.d/bemaqui-empresas-homolog.conf`.
2. Rode `nginx -t` e depois o reload.
3. Emita os dois certificados pelo certbot existente, sempre no volume `stack_certbot-etc`, com webroot `/var/www/certbot`, para `homolog.konebras.com.br` e `plataforma-homolog.bemaquiapp.com.br`.
4. Troque o arquivo pelo `deploy/nginx/bemaqui-empresas-homolog.conf`.
5. Crie `/opt/infra/nginx/conf.d/bemaqui-empresas-homolog.allow` a partir do `.allow.example`, com os IPs liberados.
6. Rode `nginx -t` e depois o reload.
7. Confira com `SMOKE_REDIRECT_HOST=homolog.konebras.com.br sh scripts/smoke.sh app.konebras.com.br` (desde 02/11/2026; antes da virada era `homolog.` com o Dolibarr em `app.`).

### Backup no cron do root
```
30 3 * * *  /opt/projetos/bemaqui-empresas-homolog/backup-cron.sh daily   >> /var/log/bqe-homolog-backup.log 2>&1
45 3 * * 0  /opt/projetos/bemaqui-empresas-homolog/backup-cron.sh keyring >> /var/log/bqe-homolog-backup.log 2>&1
```
Rode uma vez à mão (`./backup-cron.sh daily`) e liste o bucket. Depois, **tente apagar** um objeto com a chave do backup: o provedor precisa recusar (CA 12).

### Ligar o pipeline
1. Gere uma chave só para o deploy: `ssh-keygen -t ed25519 -f bqe-homolog-deploy -N ''`.
2. Na VPS, em `/root/.ssh/authorized_keys`, inclua uma linha com o comando restrito:
   `command="/opt/projetos/bemaqui-empresas-homolog/deploy.sh",restrict ssh-ed25519 AAAA… bqe-homolog-deploy`
3. No GitHub, crie o environment `homolog` com os secrets `HOMOLOG_SSH_KEY` (a chave privada) e `HOMOLOG_KNOWN_HOSTS` (saída de `ssh-keyscan -t ed25519 2.25.82.127`).
4. Crie as variáveis do repositório `HOMOLOG_SSH_HOST` (IP da VPS) e `HOMOLOG_DEPLOY=true`. Na produção, `PROD_SSH_HOST` e `PROD_DEPLOY`.

## Cada deploy (manual)
- **Imagens:** o `deploy-homolog.yml` roda à mão (workflow_dispatch) na `main`, depois do CI verde do PR. Ele publica as imagens com a tag do SHA e chama `deploy.sh`.
- **Ordem no `deploy.sh`:** compose do commit, depois `pull`, depois `migrator`, depois `api` e `web` esperando `healthy`.
- **Fumaça:** `scripts/smoke.sh` confere `/health/ready`, o front, o HSTS, o tenant e a rota `/hubs` em `app.konebras.com.br` (padrão), e, se pedido, o 301 do host antigo e a plataforma. Não confere mais o Dolibarr (desligado em 02/11/2026).
- **Antes de ligar o `deploy-homolog.yml`:** o `deploy.yml` monta a web da `homolog` com `VITE_GALERIA=true` (galeria de moldes); agora que esta stack é a produção, isso tem de ser revisto antes (o `scripts/deploy-homolog.sh` monta sem a galeria).
- **Migrator falhou:** o deploy termina com erro, a versão anterior fica no ar e o alerta `migration_failed` é enviado.
- **API nova sem saúde:** o `deploy.sh` volta para a tag anterior.

## Voltar uma versão à mão
```bash
cd /opt/projetos/bemaqui-empresas-homolog
sed -i 's/^IMAGE_TAG=.*/IMAGE_TAG=<sha anterior>/' .env && docker compose up -d --no-deps --wait bqe-homolog-api bqe-homolog-web
```
As migrations seguem o padrão expand/contract, então a versão anterior aceita o schema mais novo.

**Valor novo de enum gravado em texto (INT-11, `AppConnectionReason.ReleaseWithdrawn`):** um binário anterior à INT-11 não lê esse valor em `identity.app_connections.status_reason`. Se for preciso voltar a uma versão anterior à INT-11 depois de alguma retirada de liberação de aplicativo parceiro, rode antes, em cada banco de tenant:
```sql
UPDATE identity.app_connections SET status_reason = 'DisconnectedByApp' WHERE status_reason = 'ReleaseWithdrawn';
```
O valor só passa a ser gravado com o binário novo no ar na API e no worker (sobem juntos no deploy). A tabela `catalog.partner_app_withdrawals` é aditiva e não atrapalha a versão anterior.

**Valor novo de enum gravado em texto (INT-12b, `BankProvider.Simulated` e `BankEnvironment.Simulated`):** só o pacote de exemplo da empresa de teste grava esses valores (em `finance.bank_accounts.provider`, `finance.bank_integrations.provider/environment` e `finance.billing_slips.provider`), e só com o binário novo na API e no worker. Empresa real nunca tem esses valores. Para voltar a uma versão anterior à INT-12b, rode antes, em cada banco de **empresa de teste**, a desativação do banco simulado (a empresa de teste volta ao "barrado" da INT-12a):
```sql
UPDATE finance.bank_integrations SET status = 'Disabled', provider = 'Inter', environment = 'Sandbox' WHERE provider = 'Simulated' OR environment = 'Simulated';
UPDATE finance.bank_accounts SET provider = 'None' WHERE provider = 'Simulated';
UPDATE finance.billing_slips SET provider = 'Inter' WHERE provider = 'Simulated';
```
As tabelas `finance.simulated_bank_slips` e `finance.simulated_statement_lines` são aditivas (vazias em empresa real) e não atrapalham a versão anterior.

**Empresa de teste criada antes da INT-12b:** não precisa ser recriada. O `migrate` do deploy, depois dos seeders, roda a atualização do pacote de exemplo **só nas empresas de teste** (`ISandboxSeedPackage.UpgradeAsync`): a "Conta de exemplo" vira "Banco simulado" (banco 999, integração Simulada) e a configuração fiscal passa para a série 999 em homologação. É idempotente (com a integração já gravada e a série 999, nada muda) e empresa real nunca passa por ela. Confira no relatório do migrate que as empresas de teste terminaram com sucesso (a falha delas não falha a rodada, INT-12a CA 31).

# Produção (GOL-01a, ADR 0034) — fase 2, NÃO está em uso

> Desde 02/11/2026 a produção é a stack da homologação (seção do topo). Esta seção vale para o ambiente novo da **fase 2**, depois do go-live, junto com o B2. O `adm-dolibarr.conf` não será mais usado (Dolibarr desligado).

Ambiente **novo**, em `/opt/projetos/bemaqui-empresas/`, projeto `bqe-prod`: nada é copiado da homologação (nem secret, nem key ring, nem volume). O único dado que passa é o banco do `konebras`, restaurado e recifrado pelo runbook da virada (`go-live.md`). Arquivos no repositório:

| Arquivo | Para que |
|---|---|
| `deploy/prod/docker-compose.yml` | Compose `bqe-prod-*`. Todo container não-root, `read_only`, `cap_drop: ALL`, `no-new-privileges`, com limite de CPU, memória e processos, inclusive o postgres (uid 70) e o clamav (uid 100), ensaiados assim em 02/11/2026. Postgres só na rede `internal`, sem `ports:`. Sem `importer` e sem `dolibarr-api`. O `check-compose.mjs` cobra tudo isso no CI quando o projeto é `bqe-prod` |
| `deploy/prod/.env.example` | Só nomes, sem valor (o compose recusa subir com variável obrigatória vazia), mais a lista dos arquivos de `secrets/` |
| `deploy/prod/deploy.sh` | Comando restrito da chave de deploy de produção (ordem abaixo) |
| `deploy/prod/backup-cron.sh` | Backup diário e trilha semanal do key ring, no cron, fora do horário da homologação |
| `deploy/nginx/00-bemaqui-empresas-common.conf` | `log_format bqe_masked` e os maps `$bqe_*`, **comuns** à homologação, à produção e ao Dolibarr (o mesmo nome em dois arquivos derruba o `nginx -t`; o prefixo `00-` faz o arquivo ser lido antes dos que usam o formato) |
| `deploy/prod/nginx/bemaqui-empresas.conf` | `app.konebras.com.br` (público) e `plataforma.bemaquiapp.com.br` (painel com allowlist, `/webhooks/` fora dela) |
| `deploy/prod/nginx/bemaqui-empresas.bootstrap.conf` | Só o ACME da plataforma e do `adm.`, antes da virada |
| `deploy/prod/nginx/adm-dolibarr.conf` | Dolibarr em `adm.konebras.com.br`, só leitura, allowlist de IP **ou** senha básica (`satisfy any`), API REST e instalador fechados |
| `.github/workflows/deploy-prod.yml` | Tag `v*` de commit da `main`, desligado por `vars.PROD_DEPLOY`, environment `production` com aprovação, secrets do environment, imagens em `ghcr.io/<dono>/prod/*:<sha>` |

**Decisões:**
- **Allowlist:** o host do tenant é público, como na homologação (os usuários entram de qualquer rede). A allowlist vale só para o painel da plataforma (super admin e Hangfire, ADR 0005 D2), com lista própria (`bemaqui-empresas.allow`), e nunca para `/webhooks/`. No host do tenant, `/webhooks/` dá 404 no próprio nginx (o `tenantKey` só vale na plataforma, ADR 0031).
- **Cabeçalhos de segurança:** vêm dos upstreams (API e `deploy/web/nginx.conf`), como na homologação; o vhost só tira a versão do nginx (repetir os cabeçalhos duplicaria a resposta). A fumaça confere o HSTS.
- **Registry só da produção** (`REGISTRY=ghcr.io/johncpv/prod`): a imagem web da homologação pode ter a galeria de moldes; com o mesmo nome e a mesma tag `<sha>`, uma sobrescreveria a outra no GHCR e no Docker da VPS.
- **Login do GHCR separado:** o `deploy.sh` e o `backup-cron.sh` usam `DOCKER_CONFIG=/opt/projetos/bemaqui-empresas/.docker`, com um token só de leitura da produção; revogar o da homologação não derruba a produção e vice-versa.
- **Backup:** buckets B2 só da produção, chaves sem `deleteFiles`, retenção de **30 dias** pelo ciclo de vida (a mesma da ADR 0015, e o prazo em que as anonimizações da LGPD-01b precisam ser reaplicadas numa restauração, `restauracao.md`). O diário leva também o **volume de arquivos** (`bqe-prod-files`: anexos, XML das notas, holerites, PDFs), montado só leitura no backup e cifrado com `age`.
- **Dumps antes do deploy:** em `predeploy-dumps/` (0700), cada arquivo 0600 e conferido com `pg_restore -l`; ficam os 5 últimos de cada banco (é dado real em claro no disco: não aumente sem motivo).

## O que o PO providencia antes (produção)
1. **DNS** (Cloudflare, A, DNS-only, `2.25.82.127`): `plataforma.bemaquiapp.com.br` e `adm.konebras.com.br`. O `app.konebras.com.br` já existe.
2. **B2:** buckets `bqe-prod-dumps` e `bqe-prod-keyring`, cada um com ciclo de vida de 30 dias (`daysFromUploadingToHiding: 30`, `daysFromHidingToDeleting: 1`) e **uma chave de aplicação por bucket**, restrita ao bucket, com `listBuckets`, `listFiles`, `readFiles` e `writeFiles` e **sem** `deleteFiles`. Nenhuma chave da homologação.
3. **Chave `age` de produção** (`age-keygen -o bqe-prod-backup.key` na estação do PO; a privada só no cofre).
4. **Certificado do key ring de produção** (`segredos-e-chaves.md`, "Produção"), com cópia no cofre.
5. **Token do GHCR** só de leitura para a produção (PAT clássico só com `read:packages`, nome "bqe-prod-vps").
6. **IPs liberados** do painel da plataforma de produção e do Dolibarr em `adm.`; usuário e senha da autenticação básica do `adm.`.

## Preparação da VPS (uma vez, antes do ensaio)
```bash
D=/opt/projetos/bemaqui-empresas
install -d -m 0755 $D $D/postgres && install -d -m 0700 $D/secrets $D/.docker $D/predeploy-dumps
cp deploy/prod/docker-compose.yml deploy/prod/deploy.sh deploy/prod/backup-cron.sh $D/
cp deploy/postgres/init-roles.sh $D/postgres/ && chmod 0755 $D/*.sh $D/postgres/init-roles.sh
cp deploy/prod/.env.example $D/.env && chmod 0600 $D/.env   # preencha; TENANT_HOST vazio até a virada
# secrets: segredos-e-chaves.md, seção "Produção" (tabela e comandos); depois confira:
find $D/secrets -type f ! -perm 0400 -print        # não pode listar nada
DOCKER_CONFIG=$D/.docker docker compose version    # o plugin do compose precisa ser achado com o DOCKER_CONFIG próprio
echo "<PAT bqe-prod-vps>" | DOCKER_CONFIG=$D/.docker docker login ghcr.io -u johncpv --password-stdin
cd $D && docker compose --profile backup config -q
```

## nginx da produção
1. **Comum + homologação, primeiro e juntos:** copie `deploy/nginx/00-bemaqui-empresas-common.conf` e o novo `deploy/nginx/bemaqui-empresas-homolog.conf` para `/opt/infra/nginx/conf.d/` (guarde o anterior fora do `conf.d`), `docker exec stack-nginx nginx -t` e reload. O vhost novo da homologação também traz a location `/webhooks/` fora da allowlist: em 02/11/2026, `POST https://plataforma-homolog.bemaquiapp.com.br/webhooks/emissor-fiscal/…` respondia **405 do front**, ou seja, a location do `emissor-fiscal.md` §2 não estava na VPS. Depois do reload, o mesmo `curl` de um IP fora da allowlist tem de dar 401.
2. **Bootstrap:** `deploy/prod/nginx/bemaqui-empresas.bootstrap.conf` como `conf.d/bemaqui-empresas.conf`, `nginx -t`, reload, e emita pelo certbot existente (volume `stack_certbot-etc`, webroot `/var/www/certbot`) os certificados de `plataforma.bemaquiapp.com.br` e `adm.konebras.com.br`.
3. **Na virada (GOL-01b), num reload só:** mova o vhost atual do Dolibarr (`app.konebras.com.br`) para fora do `conf.d` (é o arquivo do rollback), troque o bootstrap pelo `deploy/prod/nginx/bemaqui-empresas.conf` e instale `adm-dolibarr.conf` (com o upstream do Dolibarr copiado do vhost antigo no lugar de `CONFIRMAR-container-do-dolibarr`), `bemaqui-empresas.allow`, `adm-dolibarr.allow` e `adm-dolibarr.htpasswd` (`htpasswd -B -c adm-dolibarr.htpasswd <usuário>`, chmod 0640). `nginx -t` e reload; se o teste falhar, desfaça a cópia e não recarregue.
4. Confira: `SMOKE_PLATFORM_HOST=plataforma.bemaquiapp.com.br SMOKE_ADM_HOST=adm.konebras.com.br sh scripts/smoke.sh app.konebras.com.br`.

Ensaio local dos vhosts: `sh scripts/check-nginx.sh` (também no CI) faz o `nginx -t` da produção atual (comum + `bemaqui-empresas-homolog.conf`), do ambiente novo da fase 2 (comum + `deploy/prod/nginx/bemaqui-empresas.conf`) e do bootstrap da homologação.

## Primeira subida (ensaio e virada)
```bash
cd /opt/projetos/bemaqui-empresas
docker compose up -d postgres clamav               # cria os roles e o banco catalog (init-roles.sh)
ALLOW_KEY_RING_CREATION=true docker compose run --rm migrator   # só nesta vez: key ring NOVO ("Key ring do Data Protection pronto")
# promoção do tenant konebras e recifração: go-live.md (nunca "tenant provision" do zero com dado real)
docker compose up -d --no-deps --wait fiscal-pdf-reader bqe-prod-api bqe-prod-web
docker compose run --rm migrator platform-admin create --email <e-mail do super admin>
```

## Backup no cron do root (produção)
```
15 4 * * *  /opt/projetos/bemaqui-empresas/backup-cron.sh daily   >> /var/log/bqe-prod-backup.log 2>&1
40 4 * * 0  /opt/projetos/bemaqui-empresas/backup-cron.sh keyring >> /var/log/bqe-prod-backup.log 2>&1
```
Rode uma vez à mão, liste o bucket (`prod/<dia>/` com `globals`, `catalog`, `tenant_konebras` e `files`) e **tente apagar** um objeto com a chave do backup: o B2 tem de recusar.

## Ligar o pipeline de produção
1. Chave só de deploy de produção: `ssh-keygen -t ed25519 -f bqe-prod-deploy -N '' -C bqe-prod-deploy` (nunca a da homologação).
2. Em `/root/.ssh/authorized_keys`: `command="/opt/projetos/bemaqui-empresas/deploy.sh",restrict ssh-ed25519 AAAA… bqe-prod-deploy`.
3. GitHub → Settings → Environments → `production`: **Required reviewers** = PO, **Prevent self-review** ligado, **Deployment branches and tags** = só tags `v*`; secrets do **environment**: `PROD_SSH_KEY` (privada da `bqe-prod-deploy`) e `PROD_KNOWN_HOSTS` (`ssh-keyscan -t ed25519 2.25.82.127`). Não crie secrets `PROD_*` no nível do repositório.
4. Variáveis do repositório: `PROD_SSH_HOST` e, **só na virada**, `PROD_DEPLOY=true`. Proteja as tags `v*` (Settings → Rules → Tag rulesets: só o PO cria).
5. Publicar: `git tag vAAAA.MM.DD <sha da main> && git push origin vAAAA.MM.DD`; aprovar o deploy no Actions.

## Cada deploy de produção (`deploy.sh`)
1. Confere o compose do commit com o `.env` e os secrets da VPS (`docker compose config`); inválido, nada muda.
2. Troca o `IMAGE_TAG` e baixa as imagens do SHA; falhou, nada muda.
3. `pg_dump -Fc` do `catalog` e de cada `tenant_*` em `predeploy-dumps/`, `chmod 0600`, conferido com `pg_restore -l`; falhou, nada muda.
4. `docker compose run --rm migrator`; falhou, volta o compose e a tag (a versão anterior continua no ar, o migrator manda o alerta).
5. `up -d --no-deps --wait` de `fiscal-pdf-reader`, `bqe-prod-api` e `bqe-prod-web`; sem saúde, volta para a tag e o compose anteriores.
6. Fumaça local pelo stack-nginx (`/health/ready` e `tenant-context` em `TENANT_HOST`); falhou, volta como no passo 5.

Depois, o workflow roda `scripts/smoke.sh` de fora. Voltar o **banco** é manual, pelo dump do passo 3 (`restauracao.md`), só com o PO.

## Monitor externo
UptimeRobot em `https://app.konebras.com.br/health/ready` (5 min, alerta em 2 falhas), como em `monitoramento.md`, ligado na virada.

---

# Ambiente SaaS (ADR 0051)

Ambiente multi-tenant novo do BemAqui, **separado** da stack da Konebras: `/opt/projetos/bemaqui-saas/`, projeto compose `bqe-saas`, containers `bqe-saas-*` (`postgres`, `clamav`, `migrator`, `api`, `fiscal-pdf-reader`, `web`, `backup`), volumes `bqe-saas-*`, catálogo vazio, key ring e certificado do Data Protection novos. Arquivos em `deploy/saas/`; deploy por `scripts/deploy-saas.sh`. O primeiro tenant é o `bemaqui` (gestão do ecossistema); clientes novos entram pelo painel de plataforma, cada um com banco isolado. A Konebras segue na stack dela.

Regras, além das da seção do topo (que valem aqui também):
- **Não mexa** em containers, volumes ou vhosts de outros projetos nem nos `bqe-homolog-*`. Nenhuma porta é publicada no host: o `stack-nginx` alcança `bqe-saas-api:8080` e `bqe-saas-web:8080` pela `stack_stack`.
- **Nada vem da Konebras:** senha, chave de assinatura, `dp-cert.pfx`, SMTP e `.docker/config.json` são novos.
- **Backup externo (B2) desligado** no início. Vale só o dump antes do deploy. **Ligue antes do primeiro cliente com dado real** (seção "Ligar o backup" abaixo).
- **Domínios ainda não definidos:** os templates de nginx usam `__PLATFORM_HOST__` (painel de plataforma, Hangfire, `/webhooks/`) e `__APP_HOST__` (ERP do tenant `bemaqui`). Defina-os com o PO antes do passo 1 e troque por `sed` na instalação.

## O que o PO providencia antes (SaaS)
1. Os dois domínios: `PLATFORM_HOST` e `APP_HOST`.
2. **DNS** no Cloudflare, tipo A, **DNS-only** (nuvem cinza), para `2.25.82.127`: um registro para cada host (plataforma e ERP). **Cada cliente novo também precisa de um registro A DNS-only para 2.25.82.127 e de um certificado** (passo "Cliente novo" abaixo). Alternativa futura, **não implementada**: curinga `*.<domínio>` com certbot DNS-01 via Cloudflare (um certificado e um vhost para todos os subdomínios; exige token da API do Cloudflare com escopo de zona).
3. Certificado do key ring novo: gere o `dp-cert.pfx` e a senha conforme `segredos-e-chaves.md` (cópia offline no cofre do PO; **não** reutilize o da Konebras).
4. **IPs liberados** para o painel da plataforma do SaaS (lista própria).
5. Chave SSH do root da VPS (a mesma do deploy da Konebras serve; ela nunca vai para o repositório).
6. E-mail do super admin e o SMTP (host, usuário e senha) para os convites.

## Preparação da VPS (uma vez)
Na VPS, como root, a partir de um checkout do commit `origin/main` (ou dos arquivos copiados por `scp`):
```bash
D=/opt/projetos/bemaqui-saas
install -d -m 0755 $D $D/postgres && install -d -m 0700 $D/secrets $D/predeploy-dumps
cp deploy/saas/docker-compose.yml deploy/saas/deploy.sh deploy/saas/backup-cron.sh $D/
cp deploy/postgres/init-roles.sh $D/postgres/ && chmod 0755 $D/*.sh $D/postgres/init-roles.sh
cp deploy/saas/.env.example $D/.env && chown root:root $D/.env && chmod 0600 $D/.env
# Edite $D/.env: REGISTRY (ghcr.io/johncpv, o mesmo da Konebras), PLATFORM_HOST, ALERT_RECIPIENT, SMTP_HOST, SMTP_USERNAME.
# Deixe TENANT_HOST vazio até o tenant bemaqui existir; ALLOW_KEY_RING_CREATION=true SÓ na primeira subida.
```

### Secrets (`$D/secrets`, chmod 0400)
Mesma tabela da produção, com os nomes `bqe-saas-*` nas connection strings, **sem** os secrets de backup (`backup-*`, `dumps-s3-*`, `keyring-s3-*`), que só entram quando o backup for ligado. O dono de cada arquivo é o uid do container que lê: `postgres` = `70`; `api` e `migrator` = `1654`.

| Arquivo | Conteúdo | Dono |
|---|---|---|
| `pg-superuser-password`, `pg-catalog-password`, `pg-provisioner-password` | senhas novas (`openssl rand -hex 24 \| tr -d '\n'`) | 70 |
| `catalog-connection` | `Host=bqe-saas-postgres;Database=catalog;Username=bemaqui_catalog;Password=<pg-catalog-password>` | 1654 |
| `provisioner-connection` | `Host=bqe-saas-postgres;Database=postgres;Username=bemaqui_provisioner;Password=<pg-provisioner-password>` | 1654 |
| `auth-signing-key` | `openssl rand -base64 48` | 1654 |
| `smtp-password` | senha do SMTP | 1654 |
| `dp-cert.pfx` / `dp-cert-password` | certificado do key ring novo e a senha | 1654 |

```bash
cd $D/secrets && chown 70:70 pg-*-password && chown 1654:1654 catalog-connection provisioner-connection auth-signing-key smtp-password dp-cert.pfx dp-cert-password && chmod 0400 *
```
O compose lê os secrets pelo caminho `./secrets`; sem os arquivos de backup, `docker compose config` e o deploy funcionam (o serviço `backup` fica no profile `backup`).

### nginx e certificados
Os formatos de log (`00-bemaqui-empresas-common.conf`) já estão instalados pela stack da Konebras; **não** instale de novo se o arquivo for o mesmo (o mesmo `log_format` em dois arquivos derruba o `nginx -t`).
```bash
P=<host da plataforma>; A=<host do ERP>
# 1. Bootstrap (só ACME):
sed -e "s/__PLATFORM_HOST__/$P/g" -e "s/__APP_HOST__/$A/g" deploy/saas/nginx/bemaqui-saas.bootstrap.conf > /opt/infra/nginx/conf.d/bemaqui-saas.conf
docker exec stack-nginx nginx -t && docker exec stack-nginx nginx -s reload      # nginx -t SEMPRE antes do reload; falhou, apague a cópia e não recarregue
# 2. Certificados (certbot existente, volume stack_certbot-etc, webroot /var/www/certbot), um por host:
#    use o mesmo comando que a seção "nginx e certificados" da Konebras usa, com -d $P e depois -d $A.
# 3. Allowlist do painel e vhost definitivo:
cp deploy/saas/nginx/bemaqui-saas.allow.example /opt/infra/nginx/conf.d/bemaqui-saas.allow   # edite com os IPs liberados
sed -e "s/__PLATFORM_HOST__/$P/g" -e "s/__APP_HOST__/$A/g" deploy/saas/nginx/bemaqui-saas.conf > /opt/infra/nginx/conf.d/bemaqui-saas.conf
docker exec stack-nginx nginx -t && docker exec stack-nginx nginx -s reload
```
Os hosts do SaaS são novos: nenhum vhost existente é alterado. Se o `nginx -t` falhar, restaure o arquivo anterior e não recarregue.

### Primeira subida e super admin
```bash
cd $D
# Imagens da primeira vez: da estação, num worktree no commit da origin/main, monte e envie (passos 1 e 2 do scripts/deploy-saas.sh):
#   for i in api web backup; do docker build -q -f deploy/$i.Dockerfile -t <REGISTRY>/bemaqui-empresas-$i:<SHA> .; done
#   docker save <REGISTRY>/bemaqui-empresas-{api,web,backup}:<SHA> | gzip -1 | ssh -i <chave> root@2.25.82.127 'gunzip | docker load'
# e ponha IMAGE_TAG=<SHA> no .env da VPS. Depois desta vez, todo deploy é pelo scripts/deploy-saas.sh.
docker compose up -d postgres clamav                 # cria os roles e o banco catalog (init-roles.sh)
sed -i 's/^ALLOW_KEY_RING_CREATION=.*/ALLOW_KEY_RING_CREATION=true/' .env
docker compose run --rm --pull never migrator        # cria o key ring ("Key ring do Data Protection pronto") e migra o catálogo
sed -i 's/^ALLOW_KEY_RING_CREATION=.*/ALLOW_KEY_RING_CREATION=false/' .env
docker compose up -d --pull never --no-deps --wait --wait-timeout 180 fiscal-pdf-reader bqe-saas-api bqe-saas-web
docker compose run --rm --pull never migrator platform-admin create --email <e-mail do super admin>   # o link aparece uma vez
```
Abra o link (`https://<host da plataforma>/plataforma/definir-senha?...`, de um IP da allowlist), defina a senha e ative o 2FA.

### Provisionar o tenant `bemaqui`
1. Em `https://<host da plataforma>/plataforma/tenants`, **Provisionar tenant**: chave `bemaqui`, razão social e CNPJ do BemAqui, endereço = o host do ERP (o `A` acima), e-mail do proprietário, perfil de negócio e segmento conforme o PO e o plano (a tela avisa os módulos fora do plano). (Sem o painel disponível, o equivalente é `docker compose run --rm --pull never migrator tenant provision --key bemaqui --legal-name "<razão social>" --document <CNPJ> --host <APP_HOST> --owner-email <e-mail> --plan <plano>`; veja `provisionamento.md`.)
2. O proprietário abre o convite (ou `tenant invite-owner --key bemaqui` sem e-mail) e define a senha.
3. Ponha `TENANT_HOST=<APP_HOST>` no `.env` (a fumaça do deploy passa a valer) e confira: `sh scripts/smoke.sh <APP_HOST>`.

### Cliente novo (por tenant)
1. DNS: registro **A, DNS-only**, do host do cliente para `2.25.82.127`.
2. Certificado: bootstrap ACME do host (use um `server` temporário como o do bootstrap, com `__TENANT_HOST__`), certbot webroot, depois o vhost definitivo:
   `sed 's/__TENANT_HOST__/<host>/g' deploy/saas/nginx/bemaqui-saas-tenant.conf.template > /opt/infra/nginx/conf.d/bemaqui-saas-<chave>.conf` e `nginx -t` antes do reload.
3. Provisione pelo painel (host = o do cliente, que fica em `catalog.tenant_domains`; domínio próprio do cliente é aceito). Cada cliente tem banco `tenant_<chave>` isolado e já entra no dump e no migrator do próximo deploy.
4. **Antes do primeiro cliente com dado real: ligue o backup** (abaixo).

### Ligar o backup (antes do primeiro cliente com dado real)
1. Dois buckets B2 próprios do SaaS (dumps e key ring), com ciclo de vida de 30 dias e chaves **sem** `deleteFiles`; chave `age` nova (a privada só no cofre).
2. Crie em `secrets/` (dono `10001`, 0400) `backup-pg-password` (igual ao `pg-superuser-password`), `backup-age-recipients`, `dumps-s3-*` e `keyring-s3-*` (lista no `.env.example`).
3. Cron do root (horários em `backup-cron.sh`, fora dos da Konebras), rode uma vez à mão, liste o bucket e **tente apagar** um objeto (o provedor precisa recusar). Ensaie a restauração (`restauracao.md`).

## Cada deploy do SaaS e a ordem SaaS → Konebras
Mesma versão (SHA) nos dois; **primeiro o SaaS, depois a Konebras**:
```bash
# 1. SaaS (dump, migrator em todos os tenants, up --wait, fumaça):
BQE_SSH_KEY=~/.ssh/<chave da VPS> BQE_SAAS_APP_HOST=<APP_HOST> sh scripts/deploy-saas.sh
# 2. Só com a fumaça do SaaS verde, a Konebras (inalterado, seção do topo):
BQE_SSH_KEY=~/.ssh/<chave da VPS> sh scripts/deploy-homolog.sh
```
Só da `origin/main`, depois do merge de PR com o CI verde. O `scripts/deploy-saas.sh` faz: worktree de deploy; build das imagens `api`, `web` e `backup` com o SHA; envio por `docker save | ssh docker load`; na VPS, dump (`pg_dump -Fc`, 0600, conferido com `pg_restore -l`) do `catalog` e de **todo** `tenant_*`; compose do commit conferido com o `.env` e os secrets; `migrator` (TenantMigrator em todos os tenants); `up --wait` de `fiscal-pdf-reader`, API e web; fumaça de fora. Falhou o migrator ou a subida, volta a tag e o compose; voltar o **banco** é manual, pelo dump, com o PO. Falhou o SaaS, **não** faça o deploy da Konebras. Migration só expand/contract.

Voltar uma versão à mão: `cd /opt/projetos/bemaqui-saas && sed -i 's/^IMAGE_TAG=.*/IMAGE_TAG=<sha anterior>/' .env && docker compose up -d --pull never --no-deps --wait bqe-saas-api bqe-saas-web`.

Mover um cliente entre modelos (SaaS ↔ dedicado): `pg_dump -Fc tenant_<chave>`, restaurar no destino, registrar tenant e host no catálogo de destino e **recifrar os segredos do tenant** para o key ring de destino (ADR 0034 §2); depois trocar o DNS. Faça com o PO e com um ensaio numa cópia.
