# Host de integrações (volta da autorização dos canais de venda)

MKT-00c1, ADR 0060 §4 e adendo de 06/12/2026 à ADR 0009. Um host só, para todas as empresas do ambiente SaaS, recebe a volta da autorização de cada canal de venda e manda a pessoa para a tela de retorno da empresa dela.

## O que é

- **Host:** `integracoes.bemaquiapp.com.br` (valor de `Marketplaces__IntegrationsHost`). É a URL de retorno cadastrada no aplicativo de cada canal (`https://integracoes.bemaquiapp.com.br/oauth/{canal}/callback`).
- **Única rota:** `GET /oauth/{canal}/callback`. Todo o resto responde 404, no nginx e na API.
- **O que faz:** confere o `state` assinado (validade de 10 minutos), o canal e se a empresa está ativa, e responde 302 para `https://{empresa}.bemaquiapp.com.br/app/canais/contas/retorno` com o `code` e o `state`. O destino vem só do catálogo (`tenant_domains`) e precisa estar sob o domínio da plataforma (`Marketplaces__PlatformDomain`). Domínio próprio do cliente nunca é destino.
- **O que não faz:** não troca o código, não consome o `state`, não grava nada e não abre banco de empresa. A conclusão acontece na tela de retorno, no host da empresa, com a sessão e o cookie de início de quem começou.
- **Volta recusada** (link vencido, adulterado, de outro canal, empresa inexistente ou suspensa, empresa sem host sob o domínio da plataforma, parâmetro de destino na consulta): página estática "O link expirou. Por segurança ele vale por poucos minutos.", status 400, sem redirecionar.

Exemplo concreto: a Loja Exemplo (`lojaexemplo.bemaquiapp.com.br`) clica em "Ir para o canal" às 14h00. O canal devolve o navegador às 14h02:

```
navegador ── GET https://integracoes.bemaquiapp.com.br/oauth/test/callback?code=…&state=…
   │            (nginx: só o caminho vai para o log)
   ▼
API (roteador) ── confere state ── empresa ativa? ── host da empresa no catálogo
   │
   └─ 302 ──► https://lojaexemplo.bemaquiapp.com.br/app/canais/contas/retorno?channel=test&code=…&state=…
                 │
                 └─ tela de retorno ── POST /api/v1/marketplaces/oauth/complete (sessão + cookie de início)
```

## Configuração da API (compose)

| Variável | Padrão | Uso |
|---|---|---|
| `Marketplaces__CallbackRouterEnabled` | `false` | Liga o roteador. Desligado, a rota responde 404 em todo host e nada muda. |
| `Marketplaces__IntegrationsHost` | `integracoes.bemaquiapp.com.br` | Host do roteador. Precisa ser diferente de `Platform__Host`. |
| `Marketplaces__PlatformDomain` | `bemaquiapp.com.br` | Sufixo aceito para o destino. |
| `Marketplaces__CallbackRouterPerMinute` | `30` | Voltas por minuto por IP (acima: 429, antes de ler o catálogo). |

Com o roteador ligado, a API confere na subida: host com forma de host e diferente do da plataforma, domínio preenchido e limite maior que zero. Configuração errada: a API não sobe e o log diz qual variável corrigir.

Só o ambiente SaaS liga o roteador (`MARKETPLACES_CALLBACK_ROUTER_ENABLED=true` no `.env` de `deploy/saas`). A instalação dedicada (Konebras, `deploy/homolog` e `deploy/prod`) fica com `false`: empresa fora do catálogo compartilhado não é atendida pelo roteador (D-19, ADR 0060 ponto 7).

## DNS, certificado e nginx (VPS 2.25.82.127)

Ordem, uma vez por ambiente:

1. **DNS:** registro A `integracoes` → `2.25.82.127`, DNS-only (sem proxy da Cloudflare).
2. **Certificado:** com o bloco da porta 80 de `deploy/saas/nginx/bemaqui-integracoes.conf` já instalado (ele serve o desafio ACME), emitir pelo certbot existente (webroot `/var/www/certbot`), como nos demais hosts do SaaS.
3. **nginx:** instalar o template com o host trocado e recarregar:
   ```
   sed 's/__INTEGRATIONS_HOST__/integracoes.bemaquiapp.com.br/g' deploy/saas/nginx/bemaqui-integracoes.conf > /opt/infra/nginx/conf.d/bemaqui-integracoes.conf
   docker exec stack-nginx nginx -t && docker exec stack-nginx nginx -s reload
   ```
4. **API:** `MARKETPLACES_CALLBACK_ROUTER_ENABLED=true` no `.env` do SaaS e novo deploy.
5. **Conferência:** `curl -si https://integracoes.bemaquiapp.com.br/oauth/test/callback?code=x\&state=y` responde 400 com a página "O link expirou"; `curl -si https://integracoes.bemaquiapp.com.br/` responde 404.

## Formato do log

- **nginx:** o bloco usa `access_log … bqe_masked` (definido em `deploy/nginx/00-bemaqui-empresas-common.conf`), que grava `$bqe_uri`, o caminho sem a query string. O `code` e o `state` nunca entram no log do nginx. O `error_log` fica em `crit`, para a URL completa não aparecer num erro de upstream.
- **API:** a linha por requisição grava só o caminho (`HTTP GET /oauth/test/callback respondeu 302`). Uma volta recusada grava "Roteador de canais: volta recusada (motivo)", com o motivo de uma lista fixa, nunca o código, o `state` nem texto vindo do canal.

## Dono e data

DNS, certificado e o bloco do nginx não são código: precisam de dono e data antes da homologação dos canais (MKT-01a). Até lá, o roteador fica desligado e nada muda.
