# Host de integrações (volta da autorização e avisos dos canais de venda)

MKT-00c1, ADR 0060 §4 e adendo de 06/12/2026 à ADR 0009. Um host só, para todas as empresas do ambiente SaaS, recebe a volta da autorização de cada canal de venda e manda a pessoa para a tela de retorno da empresa dela.

## O que é

- **Host:** `integracoes.bemaquiapp.com.br` (valor de `Marketplaces__IntegrationsHost`). É a URL de retorno cadastrada no aplicativo de cada canal (`https://integracoes.bemaquiapp.com.br/oauth/{canal}/callback`).
- **Rotas:** `GET /oauth/{canal}/callback` e, com a recepção de avisos ligada (MKT-00c2), `POST /webhooks/{canal}`. Todo o resto responde 404, no nginx e na API.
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

## Avisos dos canais (MKT-00c2)

Cada canal manda os avisos do aplicativo (pedido novo, anúncio mudou, envio andou) para `https://integracoes.bemaquiapp.com.br/webhooks/{canal}`. O aviso **nunca é verdade**: ele só diz qual recurso reler, com a credencial da conta dona.

- **Rota:** só grava quatro campos (canal, vendedor, tópico, id do recurso) em `catalog.marketplace_notice_inbox` e responde **200 sem corpo, sempre, depois de um tempo mínimo** (300 ms por padrão). Não abre banco de empresa nem consulta o índice de vendedores. Recusas por forma: 429 (limite por origem), 415 (não é JSON), 413 (acima de 64 KB), 405 (outro método). Catálogo fora: 503 (o canal reentrega).
- **Job de entrega** (`marketplaces-notice-delivery`, a cada minuto): acha a empresa dona pelo índice de vendedores e grava o evento no banco dela. Vendedor desconhecido, empresa suspensa: descartado e contado. Banco da empresa fora: tenta de novo (30 s, 1 min, 2 min... até 1 h), nunca perde.
- **Expurgo** (`marketplaces-notice-purge`, 03h50): apaga o que foi entregue ou descartado há mais de 7 dias.

Exemplo concreto: às 14h00 a Loja Exemplo vende um item; o canal avisa:

```
canal ── POST /webhooks/test {"user_id":"S1","topic":"orders","resource":"/orders/123", …}
   │       (nginx: só POST, até 64 KB, log só com o caminho)
   ▼
rota ── forma ok ── lê 4 campos ── grava na caixa de entrada ── 200 (após 300 ms)
                                        │
job de entrega (14h00–14h01) ───────────┘── índice: S1 → Loja Exemplo, conta X
   │
   └─ banco da Loja Exemplo: webhook_events (canal, conta X, order, 123) + outbox
          │
          └─ ProcessWebhookEventJob ── conta conectada? ── pede a reconsulta do pedido 123
```

| Variável | Padrão | Uso |
|---|---|---|
| `Marketplaces__Notices__Enabled` (`MARKETPLACES_NOTICES_ENABLED` no compose) | `false` | Liga a recepção. Desligada, `POST /webhooks/{canal}` responde 404 em todo host. |
| `Marketplaces__Notices__MinResponseMilliseconds` | `300` | Tempo mínimo de toda resposta (nunca acima da metade do menor prazo dos conectores). |
| `Marketplaces__Notices__PerSourcePerMinute` | `600` | Avisos por minuto por IP (acima: 429). IPv6 conta por prefixo /64. |
| `Marketplaces__Notices__PerSellerPerMinute` | `120` | Avisos por minuto por (origem, vendedor), contados só depois do filtro de origem (acima: descartados, mesma resposta). |
| ~~`Marketplaces__Notices__AllowedSources__{canal}__N`~~ | — | **Não é mais lida (MKT-00c3).** A lista de IPs de origem de cada canal fica no catálogo e é cadastrada pelo operador na tela **Plataforma → Canais de venda → Origens confiáveis** (colada à mão ou pelo "Sincronizar", com prévia e 2FA, auditada). Se o compose ainda tiver a variável, pode removê-la. |
| `Marketplaces__Notices__RequireAllowedSources` | vazio | A lista de origens é obrigatória para o canal receber avisos? Em `Production` é sempre obrigatória (`false` impede a API de subir); `true` exige também em Development e Testing. **Canal sem lista com a lista obrigatória fica com a recepção desligada** (os avisos dele recebem 503, para o canal reenviar, são contados e o primeiro do dia gera o alerta `marketplace_notice_sources_missing`; a API sobe normalmente e os outros canais seguem). |
| `Marketplaces__Notices__SourcesCacheSeconds` | `60` | Por quanto tempo a lista lida do catálogo vale em memória (1 a 3600). Salvar pela tela vale na hora no processo que salvou. |

**Antes de ligar a recepção do Mercado Livre em produção:** abra a página de notificações do canal (F2, `developers.mercadolivre.com.br/pt_br/produto-receba-notificacoes`), copie a tabela de IPs e cole em **Origens confiáveis** (a página recusa leitura automática com 403, então o "Sincronizar" pode falhar). Confira a prévia e salve com o 2FA. Sem a lista, a recepção desse canal fica desligada e a tela mostra "Desligada: falta a lista".
| `Marketplaces__Notices__DiscardAlertThreshold` / `DiscardAlertWindowMinutes` | `50` / `5` | Alerta de plataforma por canal e motivo. |
| `Marketplaces__Notices__DeliveryBatchSize` | `50` | Linhas por lote do job de entrega (reserva de 2 min; a rodada para em 60 s e solta o resto). |
| `Marketplaces__Notices__MaxPendingInbox` | `50000` | Teto global de linhas pendentes na caixa de entrada. Acima, o aviso não é gravado (200 igual, descarte `caixa_cheia`, conta no alerta). |
| `Marketplaces__Notices__MaxDeliveryAttempts` | `24` | Tentativas de entrega antes de descartar a linha (`max_attempts`) e disparar o alerta. |
| `Marketplaces__Notices__RetentionDays` | `7` | Retenção da caixa de entrada (linhas descartadas por vendedor desconhecido saem em 1 hora; expurgo de hora em hora). |
| `Marketplaces__Queue__DeniedResourceMinutes` | `10` | Memória curta de recurso negado pelo canal (por empresa, no processo). |
| `Marketplaces__Queue__MissedNoticesEnabled` | `false` | Conferência dos avisos perdidos **por conta** (MKT-01b). **Fica desligada** (revisão de segurança M1): a lista de perdidos do canal é do aplicativo inteiro, e o desenho definitivo é uma conferência por aplicativo (MKT-01b2), que só liga depois de a MKT-000b confirmar quem pode ler a lista. Desligada, o recorrente não enfileira nada e a causa `webhook_gap` não aparece. |

Com a recepção ligada, a API confere na subida o host (diferente do da plataforma), limites positivos, tempo mínimo entre 0 e 10 s e a lista de endereços. Configuração errada: a API não sobe. O `bemaqui-integracoes.conf` também limita `/webhooks/` no nginx (`limit_req_zone bqe_notices`, 30 req/s por IP, rajada de 60, 429), com a zona declarada no próprio arquivo (conf.d entra no contexto `http`).

**Ordem para ligar (S-9):** a fila de chamadas (MKT-00d1) já está no ar; falta (1) instalar o bloco `location ~ ^/webhooks/...` do `bemaqui-integracoes.conf` (mesmo passo 3 abaixo), (2) `MARKETPLACES_NOTICES_ENABLED=true` no `.env` do SaaS e novo deploy, (3) conferir: `curl -si -X POST -H "Content-Type: application/json" -d "{}" https://integracoes.bemaquiapp.com.br/webhooks/test` responde 200 sem corpo e `curl -si https://integracoes.bemaquiapp.com.br/webhooks/test` responde 403 (nginx) ou 405. A instalação dedicada (`deploy/homolog` e `deploy/prod`) fica com `false` (D-19). Só ligar depois da homologação do primeiro canal (MKT-01a), quando o aplicativo do canal apontar para este endereço.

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

DNS, certificado e o bloco do nginx não são código: precisam de dono e data antes da homologação dos canais (MKT-01a). Até lá, o roteador e a recepção de avisos ficam desligados e nada muda.
