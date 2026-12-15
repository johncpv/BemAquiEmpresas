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

No `.env` do SaaS (`/opt/projetos/bemaqui-saas/.env`), passe estas variáveis para a API e o migrator:

```
Platform__Demo__Enabled=true
Platform__Demo__ShowcaseHostSuffix=demo.bemaquiapp.com.br
Platform__Demo__LabHostSuffix=lab.bemaquiapp.com.br
```

No Konebras dedicado, a demonstração fica desligada (o padrão).

## 2. DNS

O PO informou em 15/12/2026 que o DNS já resolve esses endereços para `2.25.82.127`. Antes de seguir, confira com `dig +short loja.demo.bemaquiapp.com.br` e `dig +short loja.lab.bemaquiapp.com.br`: os dois devem responder `2.25.82.127`. Se não responderem, crie na Cloudflare os registros A `*.demo.bemaquiapp.com.br` e `*.lab.bemaquiapp.com.br`, DNS only, para `2.25.82.127`. O curinga `*.bemaquiapp.com.br` cobre só um nível.

**E-mail dos usuários:** crie na Cloudflare o registro **MX nulo** de `demo.bemaquiapp.com.br` (`MX 0 .`, RFC 7505). Sem ele, o curinga A faria um servidor de fora tentar entregar mensagem para `dono@demo.bemaquiapp.com.br` na VPS. A aplicação já não envia e-mail de tenant demo.

## 3. Certificados curinga (DNS-01)

São dois curingas Let's Encrypt, emitidos e renovados como o da empresa de teste (`*.sandbox`, ver [ambiente de teste](ambiente-de-teste.md)):
- desafio DNS-01 pelo plugin `dns-cloudflare`;
- token em `/opt/infra/secrets/cloudflare.ini`, o mesmo do sandbox, só edição de DNS da zona e nunca no repositório;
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

**Renovação:** no `/opt/infra/renovar-cert.sh`, junto da linha do sandbox, acrescente uma linha para cada certificado, com `certbot/dns-cloudflare renew --config-dir /etc/letsencrypt/demo` e com `--config-dir /etc/letsencrypt/lab`. O cron que já existe chama o script e recarrega o nginx.

## 4. Vhost

O vhost é o [`deploy/saas/nginx/bemaqui-demo.conf`](../../deploy/saas/nginx/bemaqui-demo.conf). Ele tem um `server` para `*.demo` e outro para `*.lab`, com `server_name` em regex. Ramo novo não mexe no servidor. O `scripts/check-nginx.sh` confere o arquivo no cenário 4.

```bash
cp deploy/saas/nginx/bemaqui-demo.conf /opt/infra/nginx/conf.d/
docker exec stack-nginx nginx -t && docker exec stack-nginx nginx -s reload
```

O host só roteia. Quem decide que é demonstração, e aplica as travas (sem e-mail, sem banco ou fiscal de verdade, 2FA desligado), é o catálogo (`catalog.tenants.kind`), nunca o nome.

## 5. Senha comum

A senha é a mesma para todos os usuários de todas as demonstrações (decisão do PO de 15/12/2026). Ela **nunca entra no repositório**:
- gerar uma vez, com no mínimo 12 caracteres: `openssl rand -base64 18 > /opt/projetos/bemaqui-saas/secrets/demo-password && chmod 0600 …`;
- entregar ao PO fora do git;
- o script lê a senha desse arquivo e a passa ao container só pela variável `BQ_DEMO_PASSWORD`;
- a fila do Hangfire recebe só o hash.

Os usuários nascem ativos, já com a senha, sem convite e sem link. A lista por ramo está em [docs/demo/README.md](../demo/README.md#usuários).

## 6. Criar os ambientes

```bash
cd /opt/projetos/bemaqui-saas && cp <checkout>/deploy/saas/demo-provisionar.sh . && chmod 0755 demo-provisionar.sh
sh demo-provisionar.sh loja            # ou sem ramo: os seis, na ordem do backlog
# acompanhe em Plataforma → Tenants (filtro Tipo = Demonstração): quando modelo-loja terminar,
sh demo-provisionar.sh --so-restaurar loja
```

O script não cria o ramo que ainda não tem roteiro: o `demo model build` responde "Ramo sem roteiro".

## 7. Antes de qualquer rollback de imagem

Suspenda os tenants demo antes de voltar a imagem para uma versão anterior à DEMO-02 (revisão de segurança do #483, M2). O Down da migration `DemoTenants` recusa enquanto houver tenant `Demo` no catálogo, porque, sem as travas, a vitrine viraria empresa real.

## 8. Dump e backup

O dump antes do deploy e o backup devem pular `demo-*` e `modelo-*`, que se refazem sozinhos, e incluir `lab-*`, que guarda o que alguém fez (DEMO-03 CA 16). Esse filtro ainda não está nos scripts: até lá, eles entram no dump, o que só custa espaço.
