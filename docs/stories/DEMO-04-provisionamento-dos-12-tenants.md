# DEMO-04 — Provisionar os 12 tenants: endereços, certificado, nginx e usuários

| Campo | Valor |
|---|---|
| ID | DEMO-04 |
| Título | Os seis modelos, as seis vitrines e os seis laboratórios criados no SaaS, com perfil e segmento da ADR 0046, endereço com certificado, vhost no `stack-nginx`, série fiscal própria, módulos liberados e runbook |
| Tamanho | P |
| Entrega | Ambientes de demonstração — Fase 1 (fundação) |
| Status | Em revisão (15/12/2026): script, vhost e runbook prontos; nada aplicado na VPS |
| Requisitos | [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §6 e §7 · `docs/infra/vps.md` · `docs/operacao/ambiente-de-teste.md` (padrão do curinga) · `docs/operacao/provisionamento.md` |
| Dependências | DEMO-02 (tipo) e DEMO-03 (modelo); resposta D1 (formato do endereço) |
| Bloqueia | DEMO-05 a DEMO-10 em produção; DEMO-0z |
| Repositórios | ERP (deploy e documentação) |
| Ordem | 4 da frente DEMO (pode andar em paralelo com a DEMO-03 na parte de DNS, certificado e vhost) |

## User story
Como **time do BemAqui**, quero **os 12 endereços no ar, com certificado válido e a empresa certa em cada um**, para **começar a usar assim que o primeiro roteiro de dados ficar pronto**.

## Contexto (conferido em 15/12/2026)
- O curinga `*.bemaquiapp.com.br` aponta para 2.25.82.127. O `zz-bemaquiapp-catchall.conf` recusa todo subdomínio sem vhost (444 em HTTP, `ssl_reject_handshake` em HTTPS) e serve `/.well-known/acme-challenge/` em HTTP. É avaliado depois dos nomes exatos e do regex do sandbox.
- As empresas de teste usam `{chave}.sandbox.bemaquiapp.com.br`, certificado curinga por DNS-01 (plugin `dns-cloudflare`, configuração em `/etc/letsencrypt/sandbox`, token em `/opt/infra/secrets/cloudflare.ini`, renovação no cron que já existe) e o vhost `bemaqui-saas-sandbox.conf`.
- Vhost por cliente: `deploy/saas/nginx/bemaqui-saas-tenant.conf.template`. Antes de todo reload: `docker exec stack-nginx nginx -t`. Certificados no volume `stack_certbot-etc`.
- O CI valida os vhosts de `deploy/saas/nginx/` (`check-nginx.sh`).

## Critérios de aceite
1. **Dado** a decisão D1, **quando** a story começa, **então** segue **uma** das duas formas, registrada no runbook:
   - **A (nomes decididos):** `demo-<ramo>.bemaquiapp.com.br` e `lab-<ramo>.bemaquiapp.com.br`; um certificado com os 12 nomes, por DNS-01, em configuração própria (`/etc/letsencrypt/demo`); um vhost `bemaqui-saas-demo.conf` com os 12 `server_name`.
   - **B (recomendada):** `<ramo>.demo.bemaquiapp.com.br` e `<ramo>.lab.bemaquiapp.com.br`; dois curingas por DNS-01; um vhost com regex, no padrão do `bemaqui-saas-sandbox.conf`.
2. **Dado** o vhost de demonstração, **quando** o CI valida, **então** ele está em `deploy/saas/nginx/`, passa no `check-nginx.sh`, segue as regras do vhost de tenant (`/webhooks/` 404, SignalR, limites) e não altera o catch-all nem o vhost do sandbox (teste: CI).
3. **Dado** o certificado, **quando** é emitido, **então** a renovação entra no cron existente (`/opt/infra/renovar-cert.sh`) e o runbook diz como conferir a validade; nenhum token ou chave entra no repositório (teste: revisão do runbook; `nginx -t` antes do reload).
4. **Dado** `Platform:Demo:Enabled=true` no `.env` do SaaS, **quando** rodo o comando de criação por ramo, **então** nascem `modelo-<ramo>` (sem domínio), `demo-<ramo>` e `lab-<ramo>`, com:

   | Ramo | Perfis | Segmento | Módulos por exceção |
   |---|---|---|---|
   | lanchonete | `retail` | `snack_bar` | |
   | restaurante | `retail` | `restaurant` | |
   | supermercado | `retail` | `supermarket` | |
   | oficina | `services` | `workshop` | `conecta` (desviado) |
   | loja | `retail` + `ecommerce` | `counter` | `marketplaces`, `marketplace_mercadolivre` |
   | industria | `factory` | | `configurator` |

   (teste: integração do comando com um ramo; conferência no painel da Plataforma).
5. **Dado** cada empresa criada, **quando** confiro o catálogo, **então** `kind = demo`, o papel e o ramo estão certos, `fiscal_environment_allowed = Homologation`, `two_factor_mode = off`, e a série fiscal reservada está gravada (teste: consulta do runbook).
6. **Dado** os laboratórios, **quando** são criados, **então** cada pessoa do time recebe um usuário próprio, por convite a endereço do BemAqui; as senhas dos usuários por papel da vitrine ficam no cofre do time, nunca no repositório, em chat ou em ticket (teste: revisão do runbook).
7. **Dado** o deploy do SaaS, **quando** roda, **então** o `Marketplaces__EnvironmentId` não muda, o dump antes do deploy pula vitrine e modelo, e a fumaça do deploy inclui o login de uma vitrine (teste: `deploy-saas.sh` revisado).
8. **Dado** o runbook `docs/operacao/demonstracao.md`, **quando** leio, **então** ele cobre: criar um ramo novo, emitir e renovar o certificado, restaurar a vitrine à mão, recarregar o laboratório, conferir disco e tamanho dos bancos `tenant_demo_*`, `tenant_lab_*` e `tenant_modelo_*`, trocar a senha da vitrine e desligar tudo (`Platform:Demo:Enabled=false`) (teste: revisão).
9. **[Segurança]** **Dado** o ambiente dedicado da Konebras, **quando** a story termina, **então** nada mudou nele: sem vhost, sem variável, sem tenant (teste: conferência no checklist do deploy).

## O que muda
- `deploy/saas/nginx/bemaqui-saas-demo.conf` (ou o regex), `deploy/saas/docker-compose.yml` e `.env.example` (`DEMO_ENABLED`, `DEMO_HOST_SUFFIX` ou a lista de hosts, `DEMO_MAIL_SINK`), `scripts/deploy-saas.sh`, `docs/operacao/demonstracao.md`, `docs/infra/vps.md` (uma seção).
- **Permissões:** nenhuma.

## Plano de testes
- CI dos vhosts e do compose (`check-compose.mjs`, `check-nginx.sh`).
- Integração do comando de criação por ramo.
- Conferência manual do runbook na VPS, registrada no PR.

## Fora do escopo
- Os dados (DEMO-05 a 10). Publicar a senha no site (D2).

## Riscos
- **Rollback de imagem (revisão de segurança do #483, M2):** antes de qualquer rollback de imagem para uma versão anterior à DEMO-02, suspender os tenants demo. O Down da migration `DemoTenants` recusa enquanto houver tenant `Demo` no catálogo, porque a vitrine viraria empresa real e soltaria e-mail, IA e 2FA.
- **Limite de emissão do Let's Encrypt:** um certificado com 12 nomes ou dois curingas ficam longe do limite.
- **Disco e memória da VPS de produção:** 18 bancos pequenos; o runbook manda conferir depois da primeira madrugada.
- **Deploy em produção só com OK do PO**, como todo deploy.

## Perguntas [PO]
- **D1** Formato do endereço. **Recomendação: B** (`<ramo>.demo…` e `<ramo>.lab…`).
- **D2** Senha da vitrine só com o time? **Recomendação: sim.**
- O tenant `demo` antigo (indústria, montado à mão) é aposentado quando o `demo-industria` entrar? **Recomendação: sim**, depois da DEMO-10.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita com o estado do DNS e do nginx de 15/12/2026. | Claude |
| 15/12/2026 | 0.2 | `deploy/saas/demo-provisionar.sh`, `deploy/saas/nginx/bemaqui-demo.conf` (regex `*.demo` e `*.lab`), cenário no `check-nginx.sh` e runbook `docs/operacao/ambientes-de-demonstracao.md` (DNS, certificado curinga por DNS-01, senha fora do git, rollback). A aplicação na VPS fica com a sessão principal. | Claude |
| 15/12/2026 | 0.3 | Revisão de segurança do #484 e do #485:
- `docker-compose.yml` do SaaS ganhou `DEMO_ENABLED`, `DEMO_SHOWCASE_HOST_SUFFIX` e `DEMO_LAB_HOST_SUFFIX` (padrão desligado), na API e no migrator, e o secret `demo-admin-connection` (`ConnectionStrings__DemoAdmin`), obrigatório no compose.
- `.env.example` e runbook atualizados, com a criação do role `bemaqui_demo_admin` (B1).
- B4: senha em `secrets/` (0700) gerada com `umask 077`. O script confere 600 e o dono 1654 e monta o arquivo só leitura no container do CLI (`--password-file`), sem variável de ambiente.
- Runbook com a recuperação de uma recarga do laboratório que falhou.
- B9 fica como recomendação no runbook, para a sessão principal decidir com o PO: token só para o desafio, ou acme-dns. | Claude |
