# MKT-00c1 — Volta da autorização pelo domínio central

| Campo | Valor |
|---|---|
| ID | MKT-00c1 |
| Título | Um host próprio (`integracoes.bemaquiapp.com.br`) recebe, para todas as empresas, a volta da autorização de cada canal: confere o `state` e redireciona a pessoa para a tela de retorno da empresa dela, sempre num endereço sob o domínio da plataforma, sem trocar código nem abrir banco de empresa |
| Tamanho | P |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.2, §3 (S-5), §4 (A-12) e §7 (volta da autorização) · [Plano](../integracoes/marketplaces/00-plano.md) §1.3 (lacuna 12), §5 (Roteador central) e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §3 e §5.8 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §2 (passos 4 e 5) e §15.3 · [telas](../integracoes/marketplaces/04-telas.md) §4 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §4 · ADR 0009 (rotas anônimas; recebe adendo) · ADR 0052 §5 |
| Dependências | MKT-00b1 |
| Bloqueia | MKT-00c2, MKT-01a |
| Repositórios | ERP (e a configuração do DNS, do nginx e do certificado na VPS) |
| Ordem | 3 do marco M1 (em paralelo com a MKT-00b2) |

> **Texto de tela.** A pessoa só vê a página de erro do roteador, quando o link de volta é inválido: "O link expirou. Por segurança ele vale por poucos minutos." Nunca "OAuth", "state", "token" nem texto vindo do canal.

## User story
Como **dono da empresa**, quero **que, depois de autorizar no canal, eu volte direto para o meu sistema, na minha empresa**, para **conectar a conta sem passo técnico e sem risco de ser levado a um endereço que não é do BemAqui**.

## Contexto (conferido no código em 03/12/2026)
- **Não há um terceiro tipo de host.** O `TenantResolutionMiddleware` conhece o host da plataforma e os hosts de tenant; `/webhooks/*` só passa no da plataforma e responde 404 nos outros (`src/Host/BemAqui.Host/Tenancy/TenantResolutionMiddleware.cs:69-81`).
- **Rotas anônimas são lista fixa.** `Anonymous` em `tests/BemAqui.Integration.Tests/Security/EndpointAuthorizationTests.cs:23`; rota nova fora dela reprova o build.
- **Cabeçalhos.** O `SecurityHeadersMiddleware` já sabe emitir `Referrer-Policy: no-referrer` em rota sensível (`src/Host/BemAqui.Host/Security/SecurityHeadersMiddleware.cs:40`).
- **Sessão.** A API autentica por `Bearer` posto pelo `fetch` (`src/Web/src/api/http.ts:99`): uma navegação de página não leva a sessão. O destino do redirecionamento é, por isso, uma **rota de tela** (`/app/canais/contas/retorno`), que chama a API (revisão §7).
- **Hosts do tenant.** `tenant_domains` aceita domínio próprio do cliente e marca o principal (`src/Modules/Platform/BemAqui.Platform.Domain/CatalogEntities.cs:90`). O tenant piloto usa domínio próprio como principal.
- **Limite de taxa.** As políticas ficam em `src/Host/BemAqui.Host/Security/AuthRateLimiting.cs`; a de `webhooks` é por IP e provedor (`:165-175`).
- A MKT-00b1 entrega o `state` assinado, o cookie de início, o `complete` e a tela de retorno.

## Glossário
- **Host de integrações:** o host central, único para todas as empresas, cadastrado no canal como URL de retorno e de avisos.
- **Roteador:** as rotas do host de integrações. Esta história entrega `GET /oauth/{canal}/callback`; a de avisos é da MKT-00c2.
- **Endereço sob o domínio da plataforma:** host do tenant que termina no sufixo configurado da plataforma (por exemplo, `{empresa}.bemaquiapp.com.br`), em oposição ao domínio próprio do cliente.

## Critérios de aceite

### Regressão: nada muda para quem não usa
1. **Dado** a configuração sem o host de integrações (padrão), **quando** a aplicação sobe, **então** as rotas do roteador não existem em host algum; e a rota de hoje `/webhooks/{provider}/{tenantKey}` não muda em nada (teste: integração sem a chave de configuração; a suíte `WebhookTests` passa sem alteração; caso acrescentado a `MarketplacesDisabledSweepTests`).
2. **Dado** um tenant sem `marketplaces`, **quando** uma volta com `state` dele chega ao roteador, **então** a pessoa é redirecionada e a tela de retorno mostra `ModuleNotReleased`: o roteador não consulta módulo nem banco de empresa, e o `complete` é que recusa (teste: caso na varredura única).

### Host e rotas
3. **[Segurança]** **Dado** o host de integrações configurado, **quando** chega uma requisição nele, **então** só existem as rotas do roteador e todo o resto responde 404; nos hosts de tenant e no da plataforma, as rotas do roteador respondem 404 (teste: integração do middleware nos três tipos de host).
4. **Dado** a rota nova, **quando** as varreduras rodam, **então** ela está na lista `Anonymous` com a justificativa (adendo à ADR 0009, A-12), fora do OpenAPI, sem cookie próprio e sem CSRF (teste: `EndpointAuthorizationTests` atualizado).

### Volta da autorização
5. **Dado** `GET /oauth/{canal}/callback` com `code` e um `state` de assinatura válida e não vencido, **quando** o roteador o recebe, **então** responde 302 para `https://{host do tenant}/app/canais/contas/retorno` (**rota de tela**, nunca da API) com os mesmos `code` e `state`, **sem** abrir banco de tenant, sem trocar o código, sem consumir o `state` e sem gravar nada (teste: integração contando escopos de tenant abertos e linhas gravadas).
6. **[Segurança]** **Dado** o destino do redirecionamento, **quando** o roteador o monta, **então** o host vem **só** do catálogo (`IMarketplaceDirectory.PlatformHostAsync`) e **só** é aceito se estiver **sob o domínio da plataforma**; tenant cujo único host é domínio próprio, parâmetro de destino na requisição, `state` com host embutido e host fora do sufixo levam à página de erro, **sem redirecionar** (teste: integração com tenant de domínio próprio como principal, com parâmetros extras de destino e com o sufixo trocado; S-5).
7. **[Segurança]** **Dado** um `state` com assinatura inválida, vencido, de canal diferente do da rota ou de tenant inexistente ou não ativo, **quando** chega, **então** o roteador mostra a página de erro genérica ("O link expirou. Por segurança ele vale por poucos minutos."), **sem redirecionar** e com a mesma resposta nos quatro casos (teste: integração com os quatro casos).
8. **[Segurança]** **Dado** a volta com erro do canal (a pessoa recusou), **quando** chega, **então** o roteador redireciona com um código neutro de uma lista fixa; nenhum texto vindo do canal é refletido na página nem no endereço (teste: integração com `error_description` contendo HTML).
9. **[Segurança]** **Dado** as respostas do roteador, **então** levam `Cache-Control: no-store` e `Referrer-Policy: no-referrer`, e `code` e `state` não aparecem no log da aplicação nem no log do nginx, que só grava o caminho (teste: canário; conferência do formato de log no bloco de servidor).
10. **[Segurança]** **Dado** o mesmo retorno repetido, ou aberto em **outro navegador**, **quando** chega, **então** o roteador redireciona, mas só o primeiro `complete` com o cookie de início de quem iniciou tem efeito: o uso único e o cookie são conferidos no host do tenant, pela MKT-00b1 (teste: integração ponta a ponta com o conector de teste, repetindo a volta e trocando de navegador; S-5).
11. **[Segurança]** **Dado** rajada de chamadas ao retorno do mesmo IP, **quando** passa do limite, **então** a política própria do roteador responde 429 antes de qualquer leitura do catálogo (teste: integração).

### Página de erro, ajuda e infraestrutura
12. **Dado** a página de erro do roteador, **então** é HTML estático em português, sem dado da requisição, legível a 400 px, em tema fixo com tokens de cor, com o caminho "Volte ao sistema e comece de novo em Canais de venda → Contas"; `Ajuda/canais-conectar.md` ganha "O link expirou" e o que fazer no mesmo commit; `docs/infra/` descreve o host, o DNS, o certificado, o bloco de servidor do nginx e o formato de log (teste: integração da página; cobertura de ajuda; revisão do documento).

## Regras de negócio e técnicas
- **O roteador só confere e encaminha.** Não troca código, não guarda token, não consome o `state`, não abre banco de tenant.
- **Sem redirecionamento aberto (S-5).** O destino vem do catálogo e fica sob o domínio da plataforma; nada da requisição decide o destino.
- **A volta é concluída por rota de tela** (revisão §7), que garante a sessão e chama `POST …/oauth/complete`.
- **Limite de taxa próprio**, separado dos provedores com `tenantKey`.
- **Adendo de ADR** no mesmo PR: ADR 0009 (rota anônima nova), aceito junto com a ADR 0060 (A-12).
- **Nenhum dado real**: `state` e respostas montados com o conector de teste.
- **Sem job e sem migration.**

## O que muda
- **Configuração:** host de integrações (vazio = desligado), sufixo do domínio da plataforma, limite do roteador.
- **Middleware:** terceiro tipo de host no `TenantResolutionMiddleware`, só com as rotas do roteador.
- **Rota anônima:** `GET /oauth/{canal}/callback` (fora do OpenAPI).
- **Página de erro** estática do roteador.
- **Infra:** DNS, bloco de servidor do nginx e certificado do host novo, com o log que só grava o caminho.
- **Testes:** lista de rotas anônimas; casos na varredura única.
- **Tabelas, permissões e jobs:** nenhum.

## Telas e estados
- **Página de erro do roteador:** única tela desta história; estática, com o que houve e como resolver.
- **Retorno da conexão** (`/app/canais/contas/retorno`, da MKT-00b1): passa a receber a pessoa vinda do roteador; os estados (carregando, erro, concluído) já são daquela história.

## Plano de testes
- **Unidade:** conferência do `state` no roteador; regra do host sob o domínio da plataforma.
- **Integração (Testcontainers):** `ChannelCallbackRouterTests` com o conector de teste e dois tenants: os três tipos de host, a volta válida e as inválidas, tenant só com domínio próprio, erro do canal, repetição e troca de navegador, limite de taxa, configuração desligada.
- **Segurança:** canário de `code` e `state`; sem redirecionamento aberto.
- **Regressão:** `WebhookTests` sem alteração; `EndpointAuthorizationTests`; casos na varredura única.
- Sem teste de padrão repetido e sem E2E (MKT-01z).

## Fora do escopo
- Os avisos do canal, a caixa de entrada e o roteamento: **MKT-00c2**.
- Trocar o código, gravar a conta e o cookie de início: **MKT-00b1**.
- Empresa com instalação dedicada, fora do catálogo compartilhado (D-19).
- E2E: **MKT-01z**.

## Pontos em aberto
- **Domínio central e instalação dedicada (D-19; ADR 0060, ponto 7).** Premissa: só o ambiente compartilhado.
- **Empresa só com domínio próprio (S-5, [PO]).** A volta só redireciona para endereço sob o domínio da plataforma. Premissa: toda empresa com `marketplaces` liberado tem também um host sob o domínio da plataforma, e é nele que a conexão começa e termina (ver MKT-00b1). O painel de plataforma avisa ao liberar o módulo para quem não tem. A confirmar, porque o tenant piloto usa domínio próprio.
- **Infraestrutura.** O host novo pede DNS, bloco do nginx e certificado na VPS; não é código e precisa de dono e data antes da homologação.
- **Fechado (revisão §7) — destino do redirecionamento.** É a rota de tela `/app/canais/contas/retorno`, e não uma rota da API.
- **Fechado — tamanho.** A MKT-00c foi dividida em 00c1 (volta) e 00c2 (avisos) (revisão §2.2, arquitetura 2).
- **Decisão (pendente de confirmação do PO) — como ligar o roteador.** O `Marketplaces:IntegrationsHost` já existia com valor padrão (é a URL de retorno do cadastro do aplicativo, MKT-00b1) e não podia virar "vazio = desligado" sem mudar aquele cadastro. O roteador é ligado por uma chave própria, `Marketplaces:CallbackRouterEnabled` (padrão `false`); com ela falsa ou com o host vazio, a rota responde 404 em todo host. A rota fica sempre mapeada (para a varredura de rotas anônimas enxergá-la) e o `TenantResolutionMiddleware` decide onde ela existe.
- **Decisão (pendente de confirmação do PO) — parâmetro de destino.** Parâmetro com cara de destino na consulta (`redirect_uri`, `next`, `return_to`, `host` e similares, lista fixa) leva à página de erro; `code`, `state` ou `error` repetidos também. Outros parâmetros do canal são ignorados e não seguem para a tela de retorno.
- **Decisão (pendente de confirmação do PO) — volta com erro do canal.** Segue só com o canal e o código neutro (`access_denied` quando a pessoa recusou, `channel_error` para qualquer outro), sem o `state`; o `state` precisa ser válido para haver redirecionamento.
- **Decisão (pendente de confirmação do PO) — `/health` no host de integrações.** Responde 404 como o resto (o healthcheck do Docker usa o nome interno do contêiner).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), como MKT-00c, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a MKT-00c foi dividida, e esta parte fica só com a volta da autorização; destino só sob o domínio da plataforma e conferência do mesmo navegador (S-5); volta concluída por rota de tela (§7); adendo à ADR 0009 (A-12); casos na varredura única no lugar do retrato (A-13). 12 critérios. | Claude |
| 06/12/2026 | 1.0 | Implementada: roteador no Host (terceiro tipo de host), regra única do host sob o domínio da plataforma, página de erro estática, política de limite própria, adendo à ADR 0009, docs/infra/host-integracoes.md e bloco do nginx. Decisões pendentes de confirmação do PO registradas em Pontos em aberto. | Claude |
