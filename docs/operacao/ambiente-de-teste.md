# Ambiente de teste (empresas de teste, INT-12a)

Empresas de teste dos desenvolvedores de aplicativos parceiros, dentro do SaaS. A regra completa está na [INT-12a](../stories/INT-12a-sandbox-empresa-de-teste.md) e na [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §18.

## Onde liga

| Ambiente | `Platform:Sandbox:Enabled` | `Platform:Sandbox:HostSuffix` |
|---|---|---|
| SaaS (`bemaquiapp.com.br`) | `true` (`SANDBOX_ENABLED=true` no `.env` do `deploy/saas`, depois do vhost abaixo; o padrão do compose é `false`) | `sandbox.bemaquiapp.com.br` (`SANDBOX_HOST_SUFFIX`, já é o padrão) |
| Dedicado da Konebras | `false` (padrão; nunca liga) | vazio |

Desligado, nada muda para as empresas reais: a caixa "Empresa de teste" não aparece, o provisionamento recusa (409 `sandbox_disabled`), as rotas `/api/v1/integration/sandbox/*` respondem 404 e uma empresa de teste que já exista no catálogo fica suspensa (403), com alerta de plataforma na subida.

Outros tetos (todos em `Platform:Sandbox`, padrão da P8): `MaxTenants` 20, `MaxUsers` 5, `MaxInvitesPerDay` 10, `MaxUploadMb` 5, `PublicLookupsPerDay` 10. Limite de taxa da API em `Integrations:AppRateLimit`: `SandboxReadsPerMinute` 120 e `SandboxWritesPerMinute` 30.

## DNS e certificado (O1)

- **DNS:** registro curinga `*.sandbox.bemaquiapp.com.br` (tipo A, sem proxy da Cloudflare, "DNS only") apontando para a VPS `2.25.82.127`. Já existe.
- **Certificado:** curinga Let's Encrypt para `*.sandbox.bemaquiapp.com.br`, emitido em 03/12/2026 pelo certbot com desafio DNS-01 (plugin `dns-cloudflare`), numa configuração separada dentro do volume `stack_certbot-etc`:
  - no `stack-nginx`: `/etc/letsencrypt/sandbox/live/sandbox.bemaquiapp.com.br/fullchain.pem` e `privkey.pem`;
  - renovação automática pelo cron que já existe (`/opt/infra/renovar-cert.sh`), na segunda linha, com `certbot/dns-cloudflare --config-dir /etc/letsencrypt/sandbox`;
  - o token da Cloudflare fica em `/opt/infra/secrets/cloudflare.ini` (só edição de DNS da zona, filtrado pelo IP da VPS). Nunca entra no repositório.

## Vhost do nginx

O `stack-nginx` ganha um `server` para os hosts das empresas de teste, apontando para o mesmo upstream do SaaS. O host só serve para o roteamento: quem decide se a empresa é de teste é o catálogo (`catalog.tenants.is_sandbox`), nunca o nome.

```nginx
server {
    listen 443 ssl;
    http2 on;
    server_name ~^[a-z0-9-]+\.sandbox\.bemaquiapp\.com\.br$;

    ssl_certificate     /etc/letsencrypt/sandbox/live/sandbox.bemaquiapp.com.br/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/sandbox/live/sandbox.bemaquiapp.com.br/privkey.pem;

    # Mesmos cabeçalhos, limites de corpo e proxy do vhost do SaaS (app.bemaquiapp.com.br).
    location / {
        proxy_pass http://<upstream do SaaS>;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
}
```

O vhost é aplicado na VPS no deploy, por quem faz o deploy; não está no código da aplicação. O redirecionamento da porta 80 para a 443 segue o padrão dos outros vhosts.

## Criar uma empresa de teste

- **Tela:** Plataforma → Tenants → Novo tenant → marcar **Empresa de teste**. Pede o resto da chave (o `sbx-` é fixo), o nome e o e-mail do Proprietário (o desenvolvedor do parceiro), e o código do 2FA. O endereço `sbx-<chave>.sandbox.bemaquiapp.com.br` é montado pelo sistema.
- **CLI (no servidor):** `tenant provision --key sbx-<chave> --legal-name "<nome>" --owner-email <e-mail> --sandbox` (sem 2FA: quem roda a CLI já está no servidor).

Depois de provisionar: liberar **um** aplicativo para a empresa (Plataforma → Aplicativos → aba Empresas). Uma empresa de teste aceita um aplicativo só.

## Backup e deploy

- Os bancos `tenant_sbx_*` ficam fora do backup diário (`deploy/backup/backup.sh`) e dos dumps antes do deploy (`deploy/saas/deploy.sh` e `scripts/deploy-saas.sh`).
- A pasta de arquivos de cada empresa de teste (o id do tenant sem hífens, debaixo de `FILES_DIR`) fica fora do tar diário.
- O `migrate` migra as empresas reais primeiro. Falha numa empresa de teste fica no relatório e no alerta, mas não falha o código de saída.

## Antes do deploy

- Conferir no catálogo do SaaS e no da Konebras que não existe tenant com chave `sbx-…`. A migration `SandboxTenants` para com mensagem clara se existir.
- Conferir que os CNPJs sintéticos do pacote de exemplo (`SandboxDocuments`) não aparecem na base pública (O3).
