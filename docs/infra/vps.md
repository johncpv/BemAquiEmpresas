# VPS de produção: acesso e organização

Roteiro de acesso à VPS onde rodam o BemAqui Empresas (SaaS e Konebras) e o Conecta.
Antes ficava no `CLAUDE.md` do antigo projeto Konebras UI (Dolibarr), já desativado; trouxemos para cá só o que ainda vale.
**Este arquivo não tem senha nem segredo, e nunca deve ter.**

## Servidor

- **IP:** 2.25.82.127 (Hostinger VPS KVM 4: Ubuntu 24.04 LTS, 4 vCPU, 15 GB RAM, 193 GB SSD).
- **Acesso:** `ssh -i ~/.ssh/hostinger_vps_novo root@2.25.82.127`
  - Chave ed25519 sem senha. A chave pública está no painel da Hostinger.
  - A chave privada fica só nas máquinas de quem faz deploy. Copie por pendrive ou pela rede local, nunca por chat, e-mail, nuvem ou repositório.
- **Não confundir** com o servidor da Squad (72.60.48.225): são máquinas diferentes.

## Organização no servidor

```
/opt/infra/                              → stack-nginx + certbot (compartilhados)
/opt/projetos/bemaqui-empresas-homolog/  → ERP da Konebras (app.konebras.com.br), scripts/deploy-homolog.sh
/opt/projetos/bemaqui-saas/              → ERP SaaS multi-tenant (erp.bemaquiapp.com.br etc.), scripts/deploy-saas.sh
/opt/projetos/bemaqui-atende/            → Conecta (BemAqui Atende), deploy pela skill maintainer
/opt/secrets/                            → segredos montados como arquivo nos containers (chmod 600)
/root/backups/                           → backups manuais antes de deploy do Conecta
```

- Cada projeto tem o próprio `docker compose` na pasta dele. Nunca mexa em container, volume ou rede de outro projeto.
- Nunca rode `docker system prune` / `volume prune` (há volumes nomeados de outros projetos).
- Os segredos ficam nos `.env` de cada pasta e em `/opt/secrets/`, sempre com chmod 600. Nunca são versionados nem colados no chat. Para conferir, olhe só se a variável existe, sem ler o valor.

## Nginx e certificados

- O `stack-nginx` atende todos os projetos, na rede Docker externa `stack_stack`.
- Para apontar para containers de composes separados, use `resolver 127.0.0.11` e `set $upstream http://container:porta`. Sem isso, o nginx cai se o container subir depois dele.
- **Antes de qualquer reload, rode `docker exec stack-nginx nginx -t`.**
- O certbot grava no volume **`stack_certbot-etc`** (com o prefixo). Toda reemissão vai para esse volume. A renovação é automática (cron).
- No Cloudflare, os registros A dos hosts do ERP ficam em **DNS-only** (nuvem cinza), para o Let's Encrypt validar.

## Deploy

- **ERP:** `scripts/deploy-saas.sh` (SaaS) e `scripts/deploy-homolog.sh` (Konebras).
  - Ambos fazem `pg_dump` antes, em `predeploy-dumps/`, e rodam a fumaça no fim.
  - Use `BQE_SSH_KEY=~/.ssh/hostinger_vps_novo`.
  - Só PR verde e mergeado: todo deploy é produção.
- **Conecta:** fluxo da skill `maintainer`.
  - Branch, main e só então deploy.
  - Backup do banco em `/root/backups`.
  - Cópia arquivo a arquivo com conferência de hash (anti-clobber).
  - `docker compose -f docker-compose.hostinger.yml`.

## Fora deste servidor

- `konebras.com.br` (raiz) é o WordPress da Konebras, hospedado à parte via Cloudflare. **Não mexer.**
- O e-mail @konebras.com.br fica no cPanel (MX `mail.konebras.com.br`).
