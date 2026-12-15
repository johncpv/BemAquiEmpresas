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
  - Com a fumaça ok, `scripts/vps-limpar-imagens.sh` apaga na VPS as versões antigas de `bemaqui-empresas-api/-web/-backup`, mantendo as `BQE_KEEP_IMAGES` (padrão 10) mais recentes e nunca as de contêiner; só `docker image prune -f`, sem tocar em volumes.
  - Use `BQE_SSH_KEY=~/.ssh/hostinger_vps_novo`.
  - Só PR verde e mergeado: todo deploy é produção.
- **Conecta:** fluxo da skill `maintainer`.
  - Branch, main e só então deploy.
  - Backup do banco em `/root/backups`.
  - Cópia arquivo a arquivo com conferência de hash (anti-clobber).
  - `docker compose -f docker-compose.hostinger.yml`.

## Ambiente das contas de canal de venda

Cada ambiente do ERP precisa de um valor próprio em `Marketplaces__EnvironmentId` (no compose, na seção `environment` da API). Sem ele, a API não sobe fora de Development.

- SaaS, Konebras, homologação e o note de desenvolvimento: um valor diferente em cada um (ex.: `saas`, `konebras`, `homolog`, `note-john`).
- Nunca copie o valor de um ambiente para outro e nunca troque o valor de um ambiente que já tem contas conectadas: as contas desse ambiente passariam a ser vistas como copiadas e ficariam pausadas até reautorizar.
- É esse valor que faz a cópia do banco de um ambiente em outro não chamar o canal (regra do ambiente de origem).

## Host de integrações (canais de venda)

O SaaS recebe a volta da autorização dos canais de venda num host próprio, `integracoes.bemaquiapp.com.br` (MKT-00c1). DNS, certificado, bloco do nginx (`deploy/saas/nginx/bemaqui-integracoes.conf`), variáveis da API e formato do log em [host-integracoes.md](host-integracoes.md). Sem `MARKETPLACES_CALLBACK_ROUTER_ENABLED=true` no `.env`, o roteador fica desligado e nada muda.

## Restauração de um dump do ERP

Ao restaurar um dump de banco de tenant (`predeploy-dumps/` ou backup), confira também:

- **Contas de canal de venda (MKT-00b2).** O canal dá ao sistema uma permissão de renovação de uso único: a guardada no dump pode já ter sido usada depois dele.
  - Depois de subir, espere uma rodada da renovação (a cada 10 minutos) e procure contas em "Acesso vencido" em Canais de venda → Contas.
  - Avise o lojista de cada conta nessa situação para clicar em **Reautorizar**. Nada se perde: pedidos e vínculos ficam guardados.
  - Dump restaurado em **outro ambiente** (homologação, máquina de desenvolvimento): as contas nascem pausadas pela regra do ambiente de origem e não chamam o canal. Só reautorizar tira a pausa; não reautorize contas reais fora da produção.
  - Não copie nem edite à mão as colunas cifradas de `marketplaces.channel_account_tokens`.

## Fora deste servidor

- `konebras.com.br` (raiz) é o WordPress da Konebras, hospedado à parte via Cloudflare. **Não mexer.**
- O e-mail @konebras.com.br fica no cPanel (MX `mail.konebras.com.br`).
