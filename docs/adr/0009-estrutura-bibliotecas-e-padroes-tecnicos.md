# ADR 0009 — Bibliotecas e padrões técnicos da Fase 0

- Status: Aceito (16/10/2026)
- Responde aos pontos técnicos em aberto 15 a 28 de `docs/stories/README.md`.
- Regra geral: na dúvida, vale o padrão mais seguro e mais simples.

## Bibliotecas e CI
- **Testes:** xUnit v3, NetArchTest e Testcontainers.
  - **FluentAssertions fixado em 7.2.2**, a última versão Apache 2.0. A partir da 8, a licença é comercial e paga, o que vai contra o "Não usar licença comercial" do CLAUDE.md. Se um dia o 7.x não servir, a alternativa é o fork AwesomeAssertions.
- **Validação:** FluentValidation.
- **QuestPDF Community:** gratuita para empresa com receita bruta anual abaixo de US$ 1 milhão. A Konebras (ME) e o titular do BemAqui se enquadram hoje. Reavaliar a cada novo tenant ou se a receita mudar. O pacote só entra na Fase 2.
- **Runner do CI:** hospedado pelo GitHub (`ubuntu-latest`), com Docker disponível para o Testcontainers.
- **Registry de imagens:** GHCR privado.

## Autenticação e sessão
- **Cookie de refresh:** `__Host-bq_rt`, com `Secure`, `HttpOnly`, `SameSite=Strict` e `Path=/`.
  - O prefixo `__Host-` exige `Path=/`, o que derruba o "Path restrito" proposto na revisão.
  - A proteção do refresh e do logout fica no servidor: exigem `Origin` igual ao host do tenant e o header `X-CSRF: 1`.
- **Rotas anônimas:** além de login, convite, quiosque e webhooks, ficam anônimas:
  - `GET /api/v1/public/tenant-context`, que devolve só o nome e o logo para a tela de login;
  - `/health/live` e `/health/ready`, sem detalhes.
- **Cache de tenant:** o cache em memória é invalidado por `LISTEN/NOTIFY` do PostgreSQL no catálogo (canal `tenant_changed`), com TTL de reserva de 60 s. Suspender um tenant vale em menos de 10 s.

## Anexos e LGPD
- **Tipos permitidos:** pdf, png, jpg, webp, xml, xlsx, docx, csv, dwg, dxf e zip.
  - Limite de 25 MB por arquivo.
  - Validação de extensão e de magic bytes.
- **Antivírus (ClamAV):** se estiver fora do ar, o arquivo fica "aguardando verificação" e o download é bloqueado até a varredura.
- **`[PersonalData]` na Fase 0:** nome, e-mail e telefone do usuário, e IP na auditoria. O diff da auditoria mascara esses campos para quem não tem `identity.view`.

## Tempo real, e-mail e ajuda
- **Sino de notificações:** SignalR, com polling de 60 s como reserva.
- **E-mail:**
  - Fluid para todos os templates, inclusive os do sistema.
  - SMTP da plataforma por padrão, com SMTP próprio opcional por tenant, cifrado conforme a ADR 0007.
  - SPF e DKIM do domínio remetente são configurados antes do go-live.
- **Ajuda:**
  - Arquivos `Ajuda/*.md` embutidos no projeto `Endpoints` de cada módulo. As telas do shell e da plataforma ficam no Host.
  - No cabeçalho, `padrao: sim` marca a aba padrão da tela.
  - A busca do "Pergunte ao BemAqui" usa termos normalizados, como no NSHome.
  - O teste de cobertura inclui as rotas públicas e as da plataforma.

## Infra de homologação
- Host `homolog.konebras.com.br`, com DNS pelo PO, no diretório `/opt/projetos/bemaqui-empresas-homolog/`.
- **Backup:**
  - cifrado com `age`; a chave pública fica na VPS e a privada fica offline, com o PO;
  - armazenado em bucket S3-compatível, com o provedor escolhido na FND-10b;
  - credencial com permissão só de `PutObject`.

## Modelo de dados
- O `03-modelo-dados.md` recebe, na story que criar cada uma:
  - `user_preferences` (tema, ajudas vistas);
  - `platform_audit_log`;
  - `ai_settings` e `ai_usage_logs`;
  - `inbox_messages`;
  - `platform_alerts`;
  - `data_protection_keys`.

## Adendo (FND-09c, 18/10/2026): contrato da API para o front
- **OpenAPI versionado:** o documento do Host (`/openapi/v1.json`, só em Development) fica em `src/Web/openapi.json` e é a entrada do Orval.
  - O teste `OpenApiDocumentTests` falha quando o documento fica desatualizado. Para atualizar, rode `BQ_UPDATE_OPENAPI=1 sh scripts/test-docker.sh --filter-class "*OpenApiDocumentTests"`.
  - O CI do front roda `pnpm gen:api` e falha se o cliente gerado em `src/api/generated` mudar.
- **Tipos de resposta:** os endpoints declaram `.Produces<T>()`, para o cliente gerado ter os tipos de resposta.
- **Números no JSON:** `NumberHandling = Strict`. O padrão do ASP.NET aceitava número como string, e o OpenAPI do .NET 10 publicava `integer|string`.
- **Mutator único** (`src/api/http.ts`): cuida da mesma origem, do access token só em memória, do `X-CSRF`, do refresh silencioso no 401 (um por vez), do `X-Perm-Version` e do ProblemDetails convertido em `ApiError`. Fora dele, `fetch`, `axios` e `XMLHttpRequest` reprovam no lint.
- **Bibliotecas do front:** TanStack Query 5, TanStack Table 8 (a 9 tem outra API), React Hook Form, Zod 4 (mensagens em `pt`), sonner (toasts), Radix (Dialog, Popover, DropdownMenu, ToggleGroup) e cmdk.

- Ver ADR 0016 (rota anônima `GET /api/v1/public/tenant-logo`, dados sensíveis por rota e auditoria sem dado pessoal), ADR 0017 (importação do Dolibarr) e ADR 0018 (LGPD).

- Ver ADR 0021 (mensagens no topo do conteúdo, no lugar do toast) e ADR 0022 (geração de PDF com QuestPDF atrás do `IPdfRenderer`).

## Adendo 21/10/2026 (revisão pré-Fase 3, decisão D5 do PO): rota anônima do PIN
- Ficam anônimas, **só com o cookie do aparelho registrado válido** (`__Host-bq_dev`), `POST /api/v1/auth/pin` (entrar por PIN) e `GET /api/v1/auth/pin/users` (primeiro nome e inicial de quem tem PIN no aparelho). Sem o cookie, as duas respondem 404, como rota inexistente.
- Valem as mesmas proteções do refresh e do logout: `Origin` igual ao host do tenant, `X-CSRF: 1`, rate limit do login (ADR 0010 item 6), resposta e tempo uniformes (ADR 0011).
- O cookie `__Host-bq_dev` segue o padrão do `__Host-bq_rt` (`Secure`, `HttpOnly`, `SameSite=Strict`, `Path=/`). Detalhes na ADR 0026.

## Adendo 21/10/2026 (revisão pré-Fases 4 a 8, decisões D11, D13, D16 e D19 do PO): rotas anônimas novas e teste de rotas
- **Painel da TV (ADR 0030):** a página `/tv` do front é pública (sem dado nenhum até a sessão existir). A troca do token é **`POST /api/v1/kiosk/session`**, anônima, com o token do **fragmento** (`/tv#{token}`) no corpo, que devolve o cookie `__Host-bq_kiosk`; tempo e mensagem uniformes, rate limit próprio. Depois disso, `GET /api/v1/kiosk/*` e `/hubs/kiosk` exigem o esquema `Kiosk`, não usuário. A rota `/tv/{token}` deixa de existir.
- **Webhooks (ADR 0031):** **`POST /webhooks/{provider}/{tenantKey}`**, fora de `/api/v1`, anônima de usuário, com validador de origem obrigatório por provedor; fora do middleware de tenant por host.
- **Portal do cliente (ADR 0040)**, só no host do portal: `POST /api/v1/portal/auth/login`, `POST /api/v1/portal/auth/refresh` e `POST /api/v1/portal/auth/logout` (com `Origin` do host do portal e `X-CSRF: 1`, como o backoffice), `POST /api/v1/portal/auth/2fa` (segundo passo do login), `GET` e `POST /api/v1/portal/invites/{token}` (validar e aceitar o convite), `POST /api/v1/portal/auth/password-reset` e `POST /api/v1/portal/auth/password-reset/confirm`, e o `GET /api/v1/public/tenant-context` no host do portal. Resposta uniforme e rate limit por política nomeada em todas.
- **Teste de arquitetura das rotas (D19):** reprova todo endpoint que não tenha `RequirePermission`/`RequireModule` (ou `RequireSelfService`, ADR 0035, ou o esquema `Kiosk`, ADR 0030) e que **não esteja na lista versionada de rotas anônimas** (arquivo no projeto de testes de arquitetura, com o método, o caminho e a ADR que a autoriza). Entrar na lista exige ADR; a lista nasce com as rotas deste adendo, as do adendo do PIN e as anteriores (login, refresh, logout, convite, recuperação de senha, `tenant-context`, `tenant-logo`, `/health/live|ready`).

## Adendo 21/10/2026 (revisão pré-Fases 4 a 8, ponto 29; aplicado na BNK-03a em 27/10/2026): OFX só no dono `BankStatementBatch`
- O OFX (`.ofx`, `application/x-ofx`) **não entra na allowlist geral**. É um tipo extra declarado só pelo dono `BankStatementBatch`
  (`AttachmentOwnerRules.ExtraTypes`), com magic bytes próprios: cabeçalho `OFXHEADER:` (1.x SGML) ou XML com `<?OFX`/`<OFX>` (2.x), texto sem
  página HTML. Até 5 MB.
- O arquivo é lido pelo sistema, então a triagem (`AttachmentService.ScreenAsync`: permissão de gravar do dono, limite de envios, tamanho, tipo
  e **antivírus**) vem **antes** do parser; com o antivírus indisponível, recusa (falha fechada). Depois da leitura, o arquivo bruto vira anexo do
  lote (`StoreScreenedAsync`), na mesma transação. A rota genérica de anexos recusa o dono (o arquivo entra só por "Importar extrato").
- Parser próprio e restrito: 2.x com `DtdProcessing.Prohibit` e sem resolver; qualquer `<!DOCTYPE`/`<!ENTITY` recusa; limite de lançamentos e de
  tempo (10 s).

## Adendo de 26/11/2026: rotas de cliente OAuth (ADR 0053)
- Entram na lista de rotas anônimas **`POST /api/v1/oauth/token`** e **`POST /api/v1/oauth/revoke`**: sem sessão de pessoa, mas **autenticadas pelo cliente** (`client_secret_basic`), com rate limit próprio (`oauth-token`) e corpo fora do request logging. Detalhes na [ADR 0053](0053-aplicativos-conectados.md).
- As rotas de aplicativo (`/api/v1/integration/*`) **não** são anônimas: usam o esquema `App`, reconhecido pelo teste de rotas.

## Adendo de 29/11/2026: imagens de logo e foto (UX-01, CAD-07)
- **SVG não é aceito no servidor; o navegador converte.** Nenhum dono aceita SVG (nem `TenantLogo` nem `PartyLogo`): pelo nome (`.svg`, `.svgz`) ou pelo conteúdo (texto com `<svg`), a API responde 422 `attachment.svg_not_accepted` com "Envie a imagem em PNG, JPG ou WebP. O sistema converte o SVG automaticamente quando você usa a tela." O componente de imagem da interface lê o SVG e envia PNG ou WebP.
  - Motivo (revisão de segurança da UX-01/CAD-07): um SVG pequeno (105 KB, ~4.400 elementos, 400 níveis de `<use>` com 10 cópias) passava pelo limpador e, no PDF, derrubava o processo do Host com erro nativo do Skia (0xC0000409), que o `try/catch` não pega; um só arquivo afetaria todos os tenants. Tirar o SVG da superfície de ataque é mais seguro que limitar a expansão de `<use>`. Por isso o `SvgSanitizer` foi removido.
  - No PDF, o `PdfLogo` só desenha raster (PNG, JPEG, WebP, conferido pelos primeiros bytes). Outro conteúdo (um SVG gravado por outro caminho, por exemplo) deixa o PDF sem o logo e gera um aviso no log, sem nenhum dado do arquivo.
- Imagens dos donos de logo e de foto têm limite de **pixels** (`MaxImagePixels`, pela leitura do cabeçalho, sem decodificar) além do maior lado: logo 1024 px e 1 MP; foto 8192 px e 40 MP (bomba de descompressão).
- Limpeza de metadados (`StripImageMetadata`) por **allowlist**: PNG só com IHDR, PLTE, IDAT, IEND, tRNS, gAMA, cHRM, sRGB, iCCP, pHYs, sBIT, bKGD, acTL, fcTL e fdAT; WebP só com VP8, VP8L, VP8X, ALPH, ANIM, ANMF e ICCP; JPEG termina no primeiro EOI real (os dados comprimidos são percorridos, com o escape `FF 00` e os RSTn) e o APP2 fica só com o perfil ICC (o MPF sai).

## Adendo de 30/11/2026 (INT-05): prova de domínio do registro no Conecta

Entra na lista de rotas anônimas `GET /api/v1/public/conecta-registration/{proofId}`, só em host de tenant: devolve uma vez o `binding` (HMAC-SHA256 com o código de registro como chave) da prova criada pelo super admin com 2FA, em até 2 min e só para o host da prova; qualquer outro caso, 404 padrão, sem o `binding`. Guarda só o hash do `proofId`, limite de 20 por minuto por IP (`conecta-registration-proof`), `Cache-Control: no-store`.

## Adendo de 06/12/2026 (MKT-00c1, A-12 da ADR 0060): volta da autorização dos canais de venda

Entra na lista de rotas anônimas `GET /oauth/{canal}/callback`, fora de `/api/v1` e do OpenAPI, **só no host de integrações** (`Marketplaces:IntegrationsHost`) e só com `Marketplaces:CallbackRouterEnabled=true`. Esse host é um terceiro tipo de host no `TenantResolutionMiddleware`: nele só existe essa rota (todo o resto, `/health` inclusive, 404), e a rota responde 404 em todos os outros hosts e com o roteador desligado (padrão).

- Só confere o `state` (assinado e cifrado pelo Data Protection, propósito próprio, 10 minutos), o canal da rota e o tenant ativo no catálogo, e responde 302 para a **rota de tela** `/app/canais/contas/retorno` do host do tenant **sob o domínio da plataforma** (`Marketplaces:PlatformDomain`), lido do catálogo. Nada da requisição decide o destino; parâmetro com cara de destino na consulta, `code` ou `state` repetido, tenant só com domínio próprio e host fora do sufixo levam à página de erro, sem redirecionar.
- Não troca o código, não consome o `state`, não grava e não abre banco de tenant. O uso único e o cookie de início de quem começou são conferidos na conclusão, no host do tenant (MKT-00b1).
- Erro do canal segue só como código neutro de lista fixa (`access_denied` ou `channel_error`); nenhum texto do canal é refletido.
- Sem cookie e sem CSRF; `Cache-Control: no-store`, `Referrer-Policy: no-referrer`; limite de taxa próprio por IP (`marketplaces-callback-router`), aplicado antes de qualquer leitura do catálogo; recusa com a mesma página HTML estática (status 400, CSP só com o hash do próprio estilo).
- `code` e `state` fora dos logs da aplicação (só o caminho) e do nginx (`bqe_masked`). Infraestrutura em `docs/infra/host-integracoes.md`.

## Adendo de 06/12/2026 (MKT-00c2, A-12 da ADR 0060): avisos dos canais de venda

Entra na lista de rotas anônimas `POST /webhooks/{canal}`, fora de `/api/v1` e do OpenAPI, **só no host de integrações** e só com `Marketplaces:Notices:Enabled=true` (padrão desligado; 404 em todo outro host, o da plataforma inclusive; outro método, 405). A origem não é provada por assinatura (o canal não assina): a defesa é o caminho da ADR 0031 (adendo de 06/12/2026): limite por origem e por vendedor, `Content-Type` e 64 KB antes de ler o corpo, só quatro campos conferidos pelo formato do tópico, aplicativo do corpo igual ao nosso, lista de endereços por canal, a mesma resposta 200 sem corpo e o mesmo tempo mínimo para todo aviso, e a empresa achada depois, pelo job, **só pelo índice de vendedores**. A rota não abre banco de empresa, não decifra segredo e não consulta módulo; o aviso nunca é verdade (o módulo só pede a reconsulta com a credencial da conta dona).

## Adendo de 07/12/2026 (INT-16, plano da API financeira §7): documentação pública do integrador

Entram na lista de rotas anônimas `GET /developers` e `GET /developers/{arquivo}`, fora de `/api/v1` e do OpenAPI, **só no host da plataforma** (em host de tenant e no host de integrações, 404). São rotas de leitura de documentação pública: o guia do integrador em HTML, o OpenAPI `partner-finance-v1`, o changelog do contrato e o guia em Markdown.

- Servem só arquivos do repositório embutidos no build (`docs/integracoes/api-financeira`), escolhidos por nome de uma **lista fixa**; nome fora da lista, 404 com texto fixo. Nada vem do banco, do catálogo, do tenant ou da requisição; sem cookie, sem sessão e sem CSRF (só GET).
- Ficam **fora da allowlist de IP** do painel da plataforma (na app, como `/webhooks/`, e no `stack-nginx`, com `location` própria só para GET e HEAD).
- O Markdown vira HTML pelo Markdig com **HTML cru desligado**; a página não tem script e usa a CSP padrão da API (o estilo vem de `/developers/estilo.css`). `Cache-Control: public, max-age=300` e `ETag`.
- Os exemplos do OpenAPI e do guia usam valores fictícios: nenhum dado de empresa, segredo, nome de cliente ou de parceiro real. O teste da documentação (`PartnerFinanceDocumentationTests`) recusa documento válido de CPF ou CNPJ nos exemplos.
- Nova dependência: **Markdig** (licença BSD-2-Clause), só no Host, só para esta página.

## Adendo de 13/12/2026: teste preso e dependência circular via fábrica

De 09/12 a 13/12, três blocos do CI ficaram presos até o limite de 6 h do GitHub por um ciclo que o contêiner de DI não detecta, porque passa por um registro de fábrica: `ISyncQueue` (fábrica) → `SyncQueueService` → `SyncKindCatalog` → executores → `FetchOrderExecutor` → `ChannelOrderCancellation` → `ISyncQueue`. A correção foi resolver a fila na hora do uso. O PR #457 pôs `timeout-minutes` nos jobs. Este adendo fecha o resto:

- **Regra:** dependência que fecharia um ciclo é resolvida na hora do uso (`IServiceProvider`), nunca no construtor.
- **Teste do grafo (`DependencyGraphTests`, bloco "resto"):** copia os registros reais do Host para um contêiner à parte. Cada registro passa por um guarda que empilha a resolução da thread, e registro que reaparece na própria pilha reprova na hora, com a cadeia (sem recursão, que derrubaria o processo com StackOverflow). Cada serviço é resolvido num escopo próprio, com tenant e `HttpContext` de mentira, numa thread com 30 s de limite. Ficam de fora os genéricos abertos, as instâncias prontas e os serviços só do framework (tipo, implementação e fábrica fora de `BemAqui.*`; o `AuthorizationPolicyCache` lê os endpoints do Host original e travou no CI). O guarda continua valendo para o framework no meio de uma cadeia nossa. Serviço que lança exceção fora de um request só é anotado na saída. Com o ciclo da 00k1 reintroduzido, o teste reprova em cerca de 40 s com `StockAvailabilityConsumer → ISyncQueue (fábrica) → SyncQueueService → SyncKindCatalog → ISyncExecutor (FetchOrderExecutor) → ChannelOrderCancellation → ISyncQueue (fábrica)`.
- **Validação da subida:** `ValidateOnBuild` e `ValidateScopes` ficam explícitos em `Program.cs`, só em Development. O mesmo teste roda essa validação sobre os registros reais, cerca de 1.850 em menos de 0,1 s. Ela não vê o ciclo via fábrica, e por isso existe o guarda. Em produção fica desligada: o CI já valida, e uma diferença de registro só de produção derrubaria a subida no deploy.
- **Teste preso:** `Microsoft.Testing.Extensions.HangDump` (MIT, mesma versão do Microsoft.Testing.Platform do xunit.v3) em todos os projetos de teste. O CI e o `scripts/test-docker.sh` rodam com `--hangdump --hangdump-type Mini`. O limite conta o tempo sem andamento de nenhum teste: 10 min no PR e no dia a dia, 30 min na rodada completa e com `BQ_CARGA=1`, por causa dos testes de carga. Ao estourar, o processo morre e o nome do teste em andamento fica em `test-results/*_hang.log`. No CI, esse nome aparece como anotação de erro, e o log e o minidump sobem como artefato só quando o job falha, com retenção de 3 dias.
