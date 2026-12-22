# Ambientes de demonstração: instalação na VPS (DEMO-04)

Decisões na [ADR 0063](../adr/0063-ambientes-de-demonstracao.md). Os dados de cada ramo estão em [docs/demo](../demo/README.md). **Nada aqui foi executado na VPS.** Este é o roteiro para quem faz o deploy, com o OK do John.

Por ramo, cada ambiente é um tenant próprio:

| Ambiente | Tenant | Endereço |
|---|---|---|
| Vitrine | `demo-<ramo>` | `<ramo>.demo.bemaquiapp.com.br` |
| Laboratório | `lab-<ramo>` | `<ramo>.lab.bemaquiapp.com.br` |
| Modelo | `modelo-<ramo>` | sem host |

Exemplo: a loja tem a vitrine em `loja.demo.bemaquiapp.com.br`, o laboratório em `loja.lab.bemaquiapp.com.br` e o modelo `modelo-loja`. Toda madrugada, às 3h, o modelo da loja ganha o dia de ontem e a vitrine volta a ser cópia dele. O laboratório só muda quando alguém pede.

```
03:00  modelo-industria + 1 dia ──► demo-industria restaurada
       modelo-loja      + 1 dia ──► demo-loja restaurada
       ...                           (um ramo por vez)
```

## 1. Configuração do SaaS

O `deploy/saas/docker-compose.yml` já passa as chaves da demonstração para a API e o migrator, no mesmo padrão do `SANDBOX_ENABLED`:

| Chave no `.env` | Vira | Padrão do compose |
|---|---|---|
| `DEMO_ENABLED` | `Platform__Demo__Enabled` | `false` |
| `DEMO_SHOWCASE_HOST_SUFFIX` | `Platform__Demo__ShowcaseHostSuffix` | `demo.bemaquiapp.com.br` |
| `DEMO_LAB_HOST_SUFFIX` | `Platform__Demo__LabHostSuffix` | `lab.bemaquiapp.com.br` |
| secret `demo-admin-connection` | `ConnectionStrings__DemoAdmin` | obrigatório no compose (seção 1a) |

Ligue com `DEMO_ENABLED=true` no `.env` do SaaS (`/opt/projetos/bemaqui-saas/.env`) só depois das seções 1a a 4. Os sufixos já são o padrão. No Konebras dedicado, a demonstração fica desligada (o padrão, e o compose da Konebras não tem essas chaves).

**Antes do primeiro deploy desta versão:** o compose do SaaS passa a exigir o arquivo `secrets/demo-admin-connection`. Sem ele, o `docker compose up` falha. Enquanto a demonstração estiver desligada, ele pode ficar vazio:

```bash
cd /opt/projetos/bemaqui-saas && install -m 0400 -o 1654 -g 1654 /dev/null secrets/demo-admin-connection
```

## 1a. Role `bemaqui_demo_admin`

O motor copia, troca e apaga bancos de demonstração com um role só dele, nunca com o `bemaqui_provisioner` (revisão de segurança do #484, B1). O `bemaqui_provisioner` é membro dos roles de todos os tenants, inclusive da Konebras.

O `bemaqui_demo_admin`:
- tem `CREATEDB`;
- não tem `CREATEROLE` nem `SUPERUSER`;
- é membro só dos roles `tenant_demo_*`, `tenant_lab_*` e `tenant_modelo_*`. O provisionamento de cada demonstração concede o role, e falha se a connection string não estiver configurada.

Crie uma vez, com o superuser, sem a senha passar pela linha de comando:

```bash
cd /opt/projetos/bemaqui-saas
(umask 077; openssl rand -base64 33 | tr -d "\n/+=" > /root/demo-admin-password)
# printf é embutido do shell: a senha vai pelo stdin do psql, não aparece na lista de processos.
{ printf "\\set pw %s\n" "$(cat /root/demo-admin-password)"
  echo "CREATE ROLE bemaqui_demo_admin LOGIN CREATEDB NOCREATEROLE NOSUPERUSER INHERIT PASSWORD :'pw';"
} | docker exec -i bqe-saas-postgres psql -v ON_ERROR_STOP=1 -U postgres -d postgres
(umask 077; printf "Host=bqe-saas-postgres;Database=postgres;Username=bemaqui_demo_admin;Password=%s" "$(cat /root/demo-admin-password)" > secrets/demo-admin-connection)
chown 1654:1654 secrets/demo-admin-connection && chmod 0400 secrets/demo-admin-connection && shred -u /root/demo-admin-password
```

Depois, suba a API de novo (`docker compose up -d bqe-saas-api`) para ela ler o secret.

Confira que ele não alcança empresa real: `SELECT r.rolname FROM pg_auth_members m JOIN pg_roles r ON r.oid = m.roleid WHERE m.member = 'bemaqui_demo_admin'::regrole;` só pode listar `tenant_demo_*`, `tenant_lab_*` e `tenant_modelo_*`.

## 2. DNS

O PO informou em 15/12/2026 que o DNS já resolve esses endereços para `2.25.82.127`. Antes de seguir, confira com `dig +short loja.demo.bemaquiapp.com.br` e `dig +short loja.lab.bemaquiapp.com.br`: os dois devem responder `2.25.82.127`. Se não responderem, crie na Cloudflare os registros A `*.demo.bemaquiapp.com.br` e `*.lab.bemaquiapp.com.br`, DNS only, para `2.25.82.127`. O curinga `*.bemaquiapp.com.br` cobre só um nível.

**E-mail dos usuários:** crie na Cloudflare o registro **MX nulo** de `demo.bemaquiapp.com.br` (`MX 0 .`, RFC 7505). Sem ele, o curinga A faria um servidor de fora tentar entregar mensagem para `dono@demo.bemaquiapp.com.br` na VPS. A aplicação já não envia e-mail de tenant demo.

## 3. Certificados curinga (DNS-01)

São dois curingas Let's Encrypt, emitidos e renovados como o da empresa de teste (`*.sandbox`, ver [ambiente de teste](ambiente-de-teste.md)):
- desafio DNS-01 pelo plugin `dns-cloudflare`;
- token em `/opt/infra/secrets/cloudflare.ini`, o mesmo do sandbox, só edição de DNS da zona e nunca no repositório (veja abaixo a recomendação de token separado);
- cada curinga numa configuração própria dentro do volume `stack_certbot-etc`.

```bash
for s in demo lab; do
  docker run --rm -v stack_certbot-etc:/etc/letsencrypt -v /opt/infra/secrets/cloudflare.ini:/cloudflare.ini:ro \
    certbot/dns-cloudflare certonly --config-dir /etc/letsencrypt/$s --dns-cloudflare --dns-cloudflare-credentials /cloudflare.ini \
    -d "*.$s.bemaquiapp.com.br" -d "$s.bemaquiapp.com.br" --cert-name $s.bemaquiapp.com.br --agree-tos -m <e-mail de alertas> --non-interactive
done
```

O resultado, visto do `stack-nginx`:
- `/etc/letsencrypt/demo/live/demo.bemaquiapp.com.br/fullchain.pem` e `privkey.pem`;
- `/etc/letsencrypt/lab/live/lab.bemaquiapp.com.br/fullchain.pem` e `privkey.pem`.

**Recomendação: token separado ou acme-dns** (revisão do #484, B9; quem decide é a sessão principal com o PO). O token de hoje edita a zona inteira `bemaquiapp.com.br`. Se ele vazar da VPS, dá para apontar qualquer nome da zona para outro servidor. Há duas saídas, em ordem de esforço:

1. **Token só para o desafio.** Na Cloudflare, crie um token com a permissão `Zone → DNS → Edit` só na zona `bemaquiapp.com.br`, com filtro de IP de cliente `2.25.82.127` e validade de 1 ano, e guarde em `/opt/infra/secrets/cloudflare-demo.ini` (0600, root). O comando acima passa a montar esse arquivo. O ganho é limitado: a Cloudflare não restringe o token a registros `_acme-challenge`.
2. **acme-dns** (o mais seguro). O DNS-01 de `*.demo` e `*.lab` passa a ser respondido por um servidor acme-dns, e a Cloudflare só guarda dois CNAME fixos. Nenhum token da zona fica na VPS. O plugin `certbot-dns-acmedns` usa um arquivo de credenciais que só altera o próprio TXT:
   ```
   _acme-challenge.demo.bemaquiapp.com.br  CNAME  <uuid-demo>.<servidor acme-dns>
   _acme-challenge.lab.bemaquiapp.com.br   CNAME  <uuid-lab>.<servidor acme-dns>
   ```
   1. Registre os dois nomes com `curl -s -X POST https://<servidor acme-dns>/register`.
   2. Guarde as respostas em `/opt/infra/secrets/acmedns.json` (0600, root).
   3. Troque o plugin no comando por `--authenticator dns-acmedns --dns-acmedns-credentials /acmedns.ini`.

   O servidor acme-dns pode ser o público (`auth.acme-dns.io`) ou um container próprio na VPS, com a porta 53/udp liberada.

**Renovação:** no `/opt/infra/renovar-cert.sh`, junto da linha do sandbox, acrescente uma linha para cada certificado, com `certbot/dns-cloudflare renew --config-dir /etc/letsencrypt/demo` e com `--config-dir /etc/letsencrypt/lab`. O cron que já existe chama o script e recarrega o nginx.

## 4. Vhost

O vhost é o [`deploy/saas/nginx/bemaqui-demo.conf`](../../deploy/saas/nginx/bemaqui-demo.conf). Ele tem um `server` para `*.demo` e outro para `*.lab`, com `server_name` em regex. Ramo novo não mexe no servidor. O `scripts/check-nginx.sh` confere o arquivo no cenário 4.

```bash
cp deploy/saas/nginx/bemaqui-demo.conf /opt/infra/nginx/conf.d/
docker exec stack-nginx nginx -t && docker exec stack-nginx nginx -s reload
```

O host só roteia. Quem decide que é demonstração, e aplica as travas (sem e-mail, sem banco ou fiscal de verdade, 2FA desligado), é o catálogo (`catalog.tenants.kind`), nunca o nome.

## 5. Senha comum

A senha é a mesma para todos os usuários de todas as demonstrações (decisão do PO de 15/12/2026). Ela **nunca entra no repositório**. Gere uma vez, com no mínimo 12 caracteres:

```bash
cd /opt/projetos/bemaqui-saas
install -d -m 0700 secrets
(umask 077; openssl rand -base64 18 > secrets/demo-password)
chown 1654:1654 secrets/demo-password && chmod 0600 secrets/demo-password
```

- Entregue a senha ao PO fora do git.
- O `demo-provisionar.sh` confere a permissão (600 ou 400) e o dono (1654, o usuário do container) antes de usar, e recusa se estiverem diferentes.
- O arquivo entra só no container do CLI, montado só leitura em `/run/demo/password`, e é lido por `--password-file`. A senha não passa por variável de ambiente, que apareceria no `docker inspect`, nem pela linha de comando.
- A fila do Hangfire recebe só o hash.
- Não é secret do compose: a API não precisa dela.

Os usuários nascem ativos, já com a senha, sem convite e sem link. A lista por ramo está em [docs/demo/README.md](../demo/README.md#usuários).

### 5a. PIN do caixa nas demonstrações de varejo

Os PINs do caixa (`RetailDemo` no roteiro) só valem no caixa da demonstração e nascem no modelo; na vitrine ninguém troca PIN. Diferente da senha, ficam no repositório.

| Para quê | Quem usa | PIN |
|---|---|---|
| Entrar no caixa (operador) | `caixa@` e os operadores sem e-mail (supermercado: Marta, Bruna e Caio; lanchonete: também `atendente@`) | `739204` |
| Aprovar como supervisor: desconto acima do limite, cancelamento e descarte da venda, encerramento do turno de outro operador | Supermercado e lanchonete: o gerente, `vendas@` (Gerente de loja). Oficina: a atendente, `vendas@` (Comercial e Fiscal de caixa) | `615283` |
| Aprovar sem internet (código sem internet do supervisor, só sem rede) | O mesmo supervisor | `274961` |

- O **Proprietário (`dono@`) não aparece** na lista de supervisores do caixa: o perfil dele tem ações reservadas (pagar, dados sensíveis, usuários, configurações), e quem as tem não usa PIN (PP-11, ADR 0048 §5). Ele resolve pela retaguarda, em Loja → Caixas.
- O operador também não aparece: a lista tira quem está no caixa, porque o supervisor não pode ser o próprio operador.
- Os PINs entraram nos roteiros em 22/12 (supermercado 5, lanchonete 2, oficina 4). Modelo de versão anterior não tem supervisor: rode `demo model build --branch <ramo> --rebuild`, a restauração da vitrine e, por último, a recarga do laboratório.

## 6. Criar os ambientes

```bash
cd /opt/projetos/bemaqui-saas && cp <checkout>/deploy/saas/demo-provisionar.sh . && chmod 0755 demo-provisionar.sh
sh demo-provisionar.sh loja            # ou sem ramo: os seis, na ordem do backlog
# acompanhe em Plataforma → Tenants (filtro Tipo = Demonstração): quando modelo-loja terminar,
sh demo-provisionar.sh --so-restaurar loja
```

O script não cria o ramo que ainda não tem roteiro: o `demo model build` responde "Ramo sem roteiro".

## 6a. Quando a recarga do laboratório falha

Recarga que falha nunca reativa: o laboratório fica em preparo (503), e o laboratório de antes está no banco `tenant_lab_<ramo>_antes`. Enquanto ele estiver em preparo, uma nova recarga é recusada (`demo_lab_review`), porque apagaria essa cópia. A etapa que falhou está no alerta da Saúde da Plataforma e em `catalog.demo_runs`.

Exemplo: a recarga do `lab-loja` falha na etapa "dia de hoje". O banco `tenant_lab_loja` já é a cópia nova, e o laboratório que o vendedor montou está em `tenant_lab_loja_antes`.

- **Para voltar ao laboratório de antes**, com o `bemaqui_demo_admin`:
  ```sql
  ALTER DATABASE tenant_lab_loja RENAME TO tenant_lab_loja_velho;
  ALTER DATABASE tenant_lab_loja_antes RENAME TO tenant_lab_loja;
  ```
  Antes, encerre as conexões com `pg_terminate_backend`. Depois, reative o tenant no catálogo:
  ```sql
  UPDATE catalog.tenants SET status = 'Active' WHERE key = 'lab-loja' AND kind = 'Demo';
  ```
- **Para ficar com a cópia nova:** corrija a causa e reative do mesmo jeito. A recarga seguinte volta a funcionar.

Recarga que caiu no meio (processo morto) deixa a execução `Running`; ela deixa de segurar o laboratório 30 minutos depois do último sinal de vida, e a próxima operação do ramo a fecha como interrompida (seção 6d). O laboratório continua em preparo até alguém conferir.

## 6b. Quando o provisionamento para no meio

Caso de 15/12 (ramo indústria): o `tenant provision` terminava com código diferente de 0 e sem mensagem, com o tenant em Provisioning e o banco parado na migration 134 de 233. O contêiner do `migrator` (limite de 512 MB) era morto por falta de memória (código 137) ao aplicar mais de 200 migrations num só contexto do EF, e o script seguia e enfileirava o `demo model build` com o banco pela metade ("42703: column ... does not exist").

O que mudou:

- O `migrator` ganhou 1 GB, e a migração de um banco novo roda em lotes de 25 migrations, cada lote com um contexto novo (`TenantDatabaseMigrator`).
- Exceção que escapa de qualquer comando da CLI vira mensagem em português e código 1.
- `tenant status --key <chave>` mostra a situação do tenant e sai com 0 só se ele estiver Active.
- O `demo-provisionar.sh` pula o tenant que já está Active, retoma com `--resume` (até 3 vezes) o que ficou em Provisioning e **para com erro** se algum dos três tenants do ramo não ficar Active: o `demo model build` só entra na fila com os três Active.
- O `demo model build` confere a situação e a versão do schema do modelo e falha cedo (`demo_model_not_ready` ou `demo_schema_outdated`), dizendo qual migration o banco tem e qual o build espera.

Se o script parar com "não ficou Active": rode `docker compose run --rm migrator tenant provision --key modelo-<ramo> --resume` e leia a mensagem. Código 137 sem mensagem é falta de memória: confira o limite do `migrator` no `docker-compose.yml` e `docker inspect bqe-saas-migrator`.

### 6c. Tenant sem os dados iniciais do perfil (caso de 16/12)

Caso de 16/12 (ramo supermercado): o `tenant provision` da CLI não compunha os módulos Commercial e Pos, e os pacotes de dados iniciais deles (`pos.retail`: a loja "Loja" com o caixa 01; `projects.services`: os modelos de etapas do perfil Serviços) foram pulados sem erro. O modelo-supermercado ficou sem loja do PDV e o `demo model build` falhou no primeiro dia (lista de lojas vazia). Ficaram assim os tenants do perfil Comércio (supermercado, loja, lanchonete, restaurante) e do perfil Serviços (oficina, empresas de teste) provisionados pela CLI. A indústria (só Fábrica) não tem pacote de perfil e não perdeu nada.

O que mudou:

- A CLI compõe Commercial e Pos; o teste `CliSeedServicesTests` falha se algum pacote que a API registra faltar na CLI ou se a CLI não resolver o que ele pede.
- `tenant seed --key <chave>` aplica os pacotes de dados iniciais dos perfis e segmentos do tenant (só tenant Active) e diz, por pacote, `APLICADO` (gravou algo) ou `JÁ EXISTIA`. Os pacotes são idempotentes pela `seed_key`: criam só o que falta, não recriam o que o tenant excluiu e nunca alteram nem apagam dado. Rodar de novo não muda nada.
- O `migrate` também roda esses pacotes em todos os tenants, então o próximo deploy já repara quem ficou para trás.
- O `demo-provisionar.sh`, depois de os três tenants do ramo estarem Active, roda o `migrate` (uma vez por execução: o `--resume` não migra tenant que já estava Active, e o build recusa schema velho com `demo_schema_outdated`) e o `tenant seed` dos três tenants do ramo, antes de enfileirar o modelo.

Para reparar à mão um tenant já provisionado (exemplo do supermercado), na pasta do SaaS e com a imagem nova:

```bash
cd /opt/projetos/bemaqui-saas
docker compose run -T --rm migrator migrate     # schema em dia (o seed precisa das tabelas da imagem nova)
for k in modelo-supermercado demo-supermercado lab-supermercado; do docker compose run -T --rm migrator tenant seed --key "$k"; done
# saída esperada no primeiro: "APLICADO    pos.retail ..." e "JÁ EXISTIA" nos demais pacotes
```

### 6d. Execução que ficou "em andamento" (caso de 16/12)

Caso de 16/12 (ramo supermercado): a geração inicial de um ramo grande leva **cerca de 2,5 horas** (90 dias simulados, ~1,5 min por dia). O Hangfire considerava abandonado todo job sem confirmação em 30 minutos e o entregava de novo: aos 29 min a segunda entrega abortou a primeira (o modelo parou no dia 2026-10-03), falhou na trava do ramo ("Já há uma operação em andamento neste ramo") e a execução ficou `Running` em `catalog.demo_runs`, recusando as ações do ramo por 6 horas.

O que mudou:

- O storage do Hangfire usa o timeout deslizante: enquanto a API está viva, o job em execução é renovado e não é entregue de novo, por mais longo que seja. Se a API morre, o job volta para a fila em 30 minutos, como antes.
- Cada etapa da execução grava um sinal de vida (`heartbeat_at`). Execução `Running` sem sinal há mais de 30 minutos não segura mais o ramo (antes contava pelo início, 6 horas).
- Quem consegue a trava do ramo fecha toda execução do ramo ainda `Running` como `Failed` "Execução interrompida…": a trava do banco cai com a conexão, então ninguém mais está rodando. Execução cancelada (job abortado, API desligando) também se fecha como interrompida.
- Duas operações ao mesmo tempo no mesmo ramo continuam recusadas.

Não espere a geração terminar em poucos minutos: acompanhe o `last_day` em `catalog.demo_models` (avança um dia a cada ~1,5 min). Um deploy no meio da geração interrompe a execução. O dia que estava no meio ficou pela metade no banco do modelo (o `last_day` só grava o dia completo), então refaça com `demo model build --branch <ramo> --rebuild` (mais ~2,5 h); evite deploy nesse intervalo.

**Para destravar à mão** (só se a próxima operação não fechar sozinha), no banco de catálogo, troque o ramo:

```sql
-- 1. Ninguém pode estar com a trava do ramo (nenhuma linha = livre). A trava é pg_advisory_lock(56880, hashtext(ramo)).
SELECT l.pid, a.datname, a.state, a.query_start
FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid
WHERE l.locktype = 'advisory' AND l.classid = 56880 AND l.objsubid = 2
  AND l.objid::bigint = (hashtext('supermercado')::bigint & 4294967295);

-- 2. Com o passo 1 vazio, feche as execuções do ramo que ficaram em andamento.
BEGIN;
UPDATE catalog.demo_runs r
SET status = 'Failed', finished_at = now(), error = 'Execução interrompida (destravada à mão pelo runbook).'
FROM catalog.tenants t
WHERE t.id = r.tenant_id AND t.kind = 'Demo' AND t.demo_branch = 'supermercado' AND r.status = 'Running';
-- confira o número de linhas (esperado: as execuções presas do ramo) e então:
COMMIT;
```

Se o passo 1 trouxer uma linha, há uma operação viva: espere ela terminar. Se o processo dela estiver travado, reinicie a API (a trava cai com a conexão) em vez de usar `pg_terminate_backend` às cegas.

### 6e. Avanço diário que falha toda madrugada (caso de 17 a 20/12)

O caso aconteceu no ramo supermercado. O build de 17/12 terminou bem, mas o `ModelAdvance` falhou em todas as madrugadas seguintes. Com isso, o modelo ficou parado em 16/12, e a vitrine passou a ser restaurada a partir desse modelo velho.

- **18/12:** a falha foi *"A loja não tinha o modo 'só cupom não fiscal' aceito na versão vigente"*.
- **19/12 e 20/12:** a falha virou *"Venda sem sessão de caixa conhecida"*.

**Causa:** o registro criado pelo provisionamento (a loja) leva a **hora real** do build. O roteiro edita esse registro com a **hora simulada**, meses antes. No histórico da auditoria, a criação aparecia depois do aceite e o desfazia, mas só para as vendas posteriores ao build, ou seja, só no avanço. O `AuditReader.HistoryAsync` agora põe a criação sempre primeiro.

**O que aprender:**
- **A primeira mensagem é a que importa.** O dia que falha fica pela metade, e a tentativa da noite seguinte repete o mesmo dia. Essa repetição falha por outro motivo (a abertura do caixa repetida), que esconde a causa original.
- **Um modelo com dia pela metade não se retoma.** Suba a versão do roteiro, para a execução noturna refazer o modelo do zero, ou rode `demo model build --branch <ramo> --rebuild`.
- **Toda validação por histórico que o roteiro atravessa precisa de teste.** O build sozinho não pega esse defeito; o teste tem de gerar o modelo e avançar dias depois do build (`DemoSupermercadoAdvanceTests`).

Para ver o erro real:

```sql
SELECT r.kind, r.status, r.started_at, left(r.error, 500)
FROM catalog.demo_runs r JOIN catalog.tenants t ON t.id = r.tenant_id
WHERE t.key = 'modelo-<ramo>' ORDER BY r.started_at DESC LIMIT 5;
```

## 7. Antes de qualquer rollback de imagem

Suspenda os tenants demo antes de voltar a imagem para uma versão anterior à DEMO-02 (revisão de segurança do #483, M2). O Down da migration `DemoTenants` recusa enquanto houver tenant `Demo` no catálogo, porque, sem as travas, a vitrine viraria empresa real.

## 8. Dump e backup

O dump antes do deploy e o backup devem pular `demo-*` e `modelo-*`, que se refazem sozinhos, e incluir `lab-*`, que guarda o que alguém fez (DEMO-03 CA 16). Esse filtro ainda não está nos scripts: até lá, eles entram no dump, o que só custa espaço.
