# INT-12 — Sandbox: empresa de teste, dados de exemplo, banco e emissor simulados e rotas de simulação

| Campo | Valor |
|---|---|
| ID | INT-12 |
| Título | Empresa de teste marcada no catálogo, com dados de exemplo sem dado pessoal, banco e emissor fiscal simulados, credencial de teste valendo só nela (e a de produção só em empresa real), rotas de simulação que só existem nela, "Zerar dados de teste" e cotas |
| Tamanho | M no backlog; **estimada em G** (ver P1: recomendação de dividir em INT-12a e INT-12b) |
| Status | Rascunho (aguardando revisão) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §2, §3, §15, §17, §18 e adendos da INT-11 · [ADR 0053](../adr/0053-aplicativos-conectados.md) · ADR 0032 (Banco Inter) · ADR 0027 (EmissorFiscal) · ADR 0034 (liberação de banco e fiscal por tenant) · ADR 0046 (exceção manual de módulo) · ADR 0009 · [INT-06a-2](INT-06a2-aplicativos-parceiros-motor.md) (CA 10 e 11) · [INT-06b](INT-06b-integracoes-lista-de-aplicativos.md) (CA 3, D9) · [INT-11](INT-11-cadastro-aplicativo-parceiro-plataforma.md) (CA 12, 15, 16; O3 e O5) · [plano](../integracoes/api-financeira/00-plano.md) §7, §8 e R11 |
| Dependências | INT-11 (em revisão, implementada em 03/12/2026) |
| Bloqueia | INT-16 (seção "Ambiente de teste" do guia), INT-17 (checklist lê os registros do sandbox), SQD-00a (o primeiro integrador desenvolve contra o sandbox) |
| Repositórios | ERP |
| Ordem | 4 (fecha o marco M1: "um segundo aplicativo conecta, com credencial de teste e sandbox") |

## User story
Como **desenvolvedor de um parceiro**, quero **um ambiente de teste que se comporta como produção**, para **desenvolver e homologar sem banco, prefeitura nem dado real**.

Como **operador da plataforma**, quero **que nada do ambiente de teste possa virar dinheiro, nota ou mensagem de verdade, nem pesar no SaaS**, para **abrir o sandbox a quem ainda não foi homologado**.

## Contexto (conferido no código em 03/12/2026, main fed11618)

O que já existe e esta story **reaproveita**:

- **Provisionamento em etapas** (`ProvisioningService`: Register, Profile, CreateRole, CreateDatabase, Migrate, Seed, NewTenantDefaults, CreateOwner, SendInvite, Activate), idempotente e retomável, pela tela (`POST /platform/tenants`, job `ProvisionTenantJob`) e pela CLI. Semeadores por módulo (`ITenantSeeder`: plano de contas, centros de custo, condições de pagamento, grupos) e pacotes por perfil (`IProfileSeedPackage`).
- **Travas por tenant no catálogo** (ADR 0034): `tenants.bank_production_allowed` (falso por padrão; sem ele, emitir boleto, registrar webhook e importar extrato de produção respondem 409) e `tenants.fiscal_environment_allowed` (`None` / `Homologation` / `Production`).
- **Portas de efeito externo**, uma por integração: `IBankBillingProvider` e `IBankStatementProvider` (implementação `Inter*`, sobre `IInterApiClient` com mTLS por conta), `IFiscalEmitterFactory` → `IFiscalEmitter` (`EmissorFiscalHttpEmitter`), `IEmailTransport` (SMTP, chamado só pelo `SendEmailJob`, que já sabe marcar `Skipped` com motivo), `IWhatsAppSender` (pelo Conecta; só com o módulo `conecta`).
- **Credencial por ambiente** (INT-11): `catalog.partner_app_secrets.environment` (teste e produção), prefixos `bqa_test_` e `bqa_live_`, só o SHA-256 guardado. `PartnerAppRules.AcceptedSecrets` aceita **só produção**; a credencial de teste é gerada e fica inerte.
- **Disponibilidade** numa função: `PartnerAppRules.IsAvailable(app, tenant)` = Homologado **e** liberado. Usada no `/oauth/token`, no `AppTokenAuthenticator.Bind` (a cada requisição), no consentimento (duas vezes) e na entrega de avisos.
- **Liberação por empresa**: `PartnerAppLifecycle.CanRelease(situação, empresaDeTeste)` já prevê a empresa de teste; `PartnerAppReleaseService` chama com `testTenant: false` fixo.
- **Rotas que só existem num host**: `TenantResolutionMiddleware` responde 404 **antes de qualquer autenticação** para `/api/v1/platform` fora do host da plataforma (`PlatformHostOptions.PlatformPaths`).
- **2FA de novo na plataforma**: `VerifyStepUpAsync`, com o código no corpo, fora de transação (INT-11 CA 14).

O que o backlog supunha e **não é assim** (ajustado aqui):

| Suposição | Realidade | Ajuste |
|---|---|---|
| `POST /integration/sandbox/receivables/{externalId}/pay` e `/overdue` (CA 4) | O contrato `partner-finance-v1` **não tem rota nenhuma** ainda; título por `externalId` nasce na INT-07b e a cobrança na INT-08a (M2). Nenhuma entidade do Finance tem `externalId` de aplicativo | O contrato das rotas fica fechado aqui; a entrega delas é a **Parte B** (P1) |
| `POST /integration/sandbox/statement-lines` para testar a conciliação do lote (CA 5) | Lote de liquidação é da INT-14a (M3) | Parte B |
| "Conta de gateway" de exemplo (CA 1) | `BankAccountKind` só tem `Bank` e `Cash`; o tipo novo é da BNK-04 (M3) | O pacote de exemplo é versionado; a conta de gateway entra nele com a BNK-04 |
| "403 `sandbox_only` ao conectar" (CA 3) | O consentimento não leva credencial (código de autorização com PKCE); o segredo só aparece no `/oauth/token`, que responde no formato da RFC 6749 e sem enumerar `client_id` (INT-06a-2) | 401 `invalid_client` com `code`, decidido **só pelo prefixo** do segredo (CA 20, T6) |
| "Nenhum e-mail sai para fora" (CA 2) | O Proprietário da empresa de teste precisa do convite e da recuperação de senha para entrar e consentir | Só e-mail de conta, só para usuário da própria empresa; o resto fica `Skipped` (CA 13, P3) |
| "Zerar apaga os dados da integração e o seed volta" (CA 7) | Apagar por origem cruza todos os módulos (título, baixa, lançamento, nota, projeto, auditoria), contraria "documento com movimento nunca é apagado" e criaria código de exclusão em massa que existiria também no binário das empresas reais | Zerar **recria o banco** da empresa de teste (CA 30, P2) |
| "Banco simulado" é o sandbox do Inter | `BankEnvironment.Sandbox` é o **sandbox do próprio Inter**: chama o Inter de verdade, com certificado. `FiscalEnvironmentAllowance.Homologation` é a **homologação da SEFAZ**: chama o Emissor de verdade | Simulado é outra coisa: implementação local, sem rede. A empresa de teste **não** usa nem o sandbox do Inter nem a homologação da SEFAZ (CA 9 e 11) |
| Aplicativo "Em teste" autentica no sandbox | `IsAvailable` exige Homologado em todo lugar; a lista do tenant (`PartnerAppAccess.IsVisibleAsync`) e `OutboundWebhookMaintenance` também filtram por Homologado direto | A regra passa a depender do tipo da empresa, numa função só (CA 19) |

## Glossário
- **Empresa de teste:** tenant com `catalog.tenants.is_sandbox = true`. É um tenant comum (banco próprio, mesmo código), no mesmo ambiente SaaS, com as travas desta story.
- **Empresa real:** todo tenant que não é de teste.
- **Simulado:** implementação local de uma porta de efeito externo. Não abre conexão de rede. Não é o sandbox do Inter nem a homologação da SEFAZ.
- **Credencial de teste / de produção:** o mesmo `client_id`, segredos diferentes (`bqa_test_…` / `bqa_live_…`).
- **Rota de simulação:** rota sob `/api/v1/integration/sandbox`, que provoca no ERP o que o mundo externo provocaria (pagamento, vencimento, linha de extrato, aviso de exemplo).

## Critérios de aceite

### Parte A — base do sandbox (entregável no M1)

#### Empresa de teste no catálogo
1. **[Segurança]** **Dado** a migration **aditiva** do catálogo, **então** `catalog.tenants` ganha `is_sandbox boolean not null default false`, `sandbox_reset_at timestamptz null` e `sandbox_over_quota boolean not null default false`, com as garantias **no banco** (não só no serviço):
   - gatilho: `is_sandbox` **não muda** depois do `INSERT` (empresa de teste nunca vira real e empresa real nunca vira de teste);
   - `CHECK`: `is_sandbox = (key LIKE 'sbx-%')` (o tipo é visível na chave, no nome do banco `tenant_sbx_…` e no host);
   - `CHECK`: `NOT is_sandbox OR (NOT bank_production_allowed AND fiscal_environment_allowed = 'None' AND webhook_key IS NULL)` (empresa de teste nunca recebe liberação de banco de produção, de ambiente fiscal, nem endereço de webhook de entrada).
   A migration **falha com mensagem clara** se já existir tenant com chave `sbx-…` (conferir os catálogos do SaaS e da Konebras antes do deploy). Nenhum tenant existente muda.
2. **[Segurança]** **Dado** o `ResolvedTenant`, **então** ele ganha `IsSandbox`, lido **só do catálogo** pelo `CatalogTenantResolver`. Nenhum cabeçalho, corpo, parâmetro, claim de token nem configuração de tenant decide se a empresa é de teste. Como o valor é imutável, o cache do resolvedor (5 min) não cria janela de troca.
3. **Dado** o super admin em **Plataforma → Tenants → Novo tenant**, **quando** marca **Empresa de teste**, **então** o formulário muda para o caso: a chave ganha o prefixo fixo `sbx-` (o campo mostra o prefixo e pede só o resto), o host vem sugerido (`{chave}.{Platform:Sandbox:HostSuffix}`), o plano e o perfil são fixos (plano `Sandbox`, perfil `services`; P9), o CNPJ **não é pedido** e a razão social vem como "Empresa de teste — {nome informado}". O e-mail do Proprietário é obrigatório (P4). O pedido (`ProvisionRequest.Sandbox`) segue o provisionamento de hoje, com três diferenças: a linha nasce com `is_sandbox = true`; o módulo `partner_apps` é liberado por exceção manual (ADR 0046) na etapa Profile; e uma etapa nova, **SandboxSeed** (depois de NewTenantDefaults), grava os dados de exemplo (CA 6). A CLI ganha `tenant provision --sandbox`. Chave sem o prefixo com a caixa marcada, ou com o prefixo sem a caixa, responde 422.
4. **Dado** o limite `Platform:Sandbox:MaxTenants` (padrão **20**; P8), **quando** o pedido passaria dele (contando empresas de teste em qualquer situação), **então** responde 409 `sandbox_limit_reached` ("Limite de empresas de teste atingido. Suspenda ou zere uma existente.").
5. **Dado** a lista e o detalhe de tenants da plataforma, **então** a empresa de teste aparece com o chip **Teste** (informativo), a lista ganha o filtro "Tipo" (Todas, Reais, De teste; no servidor) e o detalhe ganha a aba **Ambiente de teste** (`?aba=teste`, só para empresa de teste), com: criada em, zerada em, tamanho do banco, "Acima da cota" (CA 33), aplicativos liberados (com link para cada um) e o botão **Zerar dados de teste** (CA 30). Depois de provisionar, o próximo passo oferecido é **Liberar um aplicativo para esta empresa** (leva à aba Empresas do aplicativo, INT-11).

#### Dados de exemplo
6. **Dado** a etapa SandboxSeed, **então** a empresa de teste nasce com o que os semeadores padrão já gravam (plano de contas, centros de custo, condições de pagamento, grupos) **mais** o pacote de exemplo, um contrato novo `ISandboxSeedPackage` implementado por módulo dono (nenhum módulo grava tabela de outro):
   - **Configurações:** identidade da empresa fictícia ("Empresa de Teste Ltda", endereço genérico);
   - **Finance:** conta bancária "Banco simulado" com a integração **Simulada** ativa (CA 9);
   - **Parties:** dois clientes **pessoa jurídica** fictícios ("Cliente Exemplo 1 Ltda" e "Cliente Exemplo 2 Ltda");
   - **Catálogo/Comercial:** um item de serviço recorrente ("Serviço de exemplo (mensal)"), no cadastro que a assinatura usa hoje (conferir na implementação).
   O pacote tem **versão**; "Zerar" aplica a versão do binário atual. A conta de gateway entra no pacote com a BNK-04, e o mapa de contas de exemplo com a INT-13 (cada uma acrescenta ao pacote, sem mexer nesta story).
7. **[Segurança/LGPD]** **Dado** o pacote de exemplo, **então** ele não tem dado pessoal: **nenhuma pessoa física**; nomes com "Exemplo" ou "Teste"; e-mails só no domínio reservado `exemplo.invalid` (RFC 2606, nunca entrega); telefones vazios; CNPJs de uma **lista fixa sintética** com dígito verificador válido (O3). Um teste roda o detector de dado pessoal da ADR 0058 §15 (CPF, telefone, e-mail, chave Pix) sobre tudo o que o pacote grava e só aceita e-mail `@exemplo.invalid`.

#### Nada sai para fora
8. **[Segurança]** **Dado** qualquer porta de efeito externo, **então** a escolha entre real e simulado é feita **num lugar só** (`SandboxEffects`, em BuildingBlocks), pelo `IsSandbox` do tenant resolvido, e **falha fechada**: sem tenant resolvido no escopo (job mal montado, escopo sem tenant), a porta **recusa** a chamada; não cai para o real nem para o simulado. Cada porta tem **duas barreiras**: o seletor (devolve o simulado) e a recusa dentro do adaptador real (se alguém o resolver por fora).
9. **[Segurança] Banco simulado.** **Dado** uma empresa de teste, **então**:
   - `IBankBillingProvider` e `IBankStatementProvider` resolvem para `SimulatedBankBillingProvider` e `SimulatedBankStatementProvider`; `IInterApiClient` (`ProbeAsync`, `TestConnectionAsync`, `SendAsync`) **recusa** antes de montar o *handler* de mTLS;
   - `BankProvider` ganha o valor `Simulated`; a integração de exemplo não tem certificado, client id nem segredo (as colunas já são anuláveis);
   - gravar, trocar ou testar credencial do Inter em Configurações → Integrações → Banco Inter responde **409 `live_only`** ("Empresa de teste usa o banco simulado. Credencial real não é aceita aqui."); a tela mostra o cartão somente leitura "Banco simulado";
   - em **empresa real**, `BankProvider.Simulated` é recusado na gravação e na leitura (integração com esse valor é tratada como desligada): o simulado nunca "paga" título de verdade;
   - o boleto simulado é **impagável**: código de solicitação `sim-…`, linha digitável do banco `000` com dígitos verificadores inválidos, Pix copia e cola que **não é um BR Code** (texto `SIMULADO-…`, sem QR pagável) e PDF com a marca d'água "SEM VALOR — AMBIENTE DE TESTE";
   - o estado dos boletos e das linhas de extrato simuladas fica em tabelas novas do Finance (`finance.simulated_bank_slips`, `finance.simulated_statement_lines`; migration aditiva de tenant, vazias em empresa real);
   - o pagamento simulado percorre **o mesmo caminho do aviso do Inter**: muda o estado no simulador e chama o tratador do aviso, que reconsulta (o simulador) e baixa pelo `BankPaymentService`. Serviço interno `ISandboxBank` (`PayAsync`, `ExpireAsync`, `AddStatementLinesAsync`), usado pelas rotas da Parte B e testado aqui no nível de serviço;
   - resultados previsíveis para testar erro (T8): valor do título terminado em `,91` → o banco recusa a emissão; `,92` → banco indisponível (o ERP tenta de novo).
10. **[Segurança]** **Dado** uma empresa de teste, **quando** o super admin tenta ligar `bank_production_allowed`, mudar `fiscal_environment_allowed` ou liberar o módulo `conecta`, **então** o serviço recusa com 409 `live_only` (e o `CHECK` do CA 1 segura os dois primeiros mesmo por fora da aplicação). `Tenant.AssignWebhookKey` recusa empresa de teste: os webhooks de entrada (Inter, Emissor) **nunca resolvem** uma empresa de teste (404).
11. **[Segurança] Emissor simulado.** **Dado** uma empresa de teste, **então**:
    - `IFiscalEmitterFactory.Create` devolve o `SimulatedFiscalEmitter`; `EmissorFiscalHttpEmitter` recusa;
    - gravar a chave do Emissor, testar a conexão e enviar certificado A1 respondem 409 `live_only` ("Empresa de teste usa o emissor simulado. Chave e certificado reais não são aceitos aqui."). **Nenhum certificado é aceito, nem para descartar**: a rota recusa antes de ler o arquivo;
    - a nota simulada não pode passar por verdadeira: emitente fictício, série `999`, chave de acesso com `tpAmb = 2` e protocolo `SIM…`, XML **sem assinatura** com o marcador de simulação, DANFE e PDF de NFS-e com a marca d'água "SEM VALOR FISCAL — AMBIENTE DE TESTE";
    - `UploadCertificateAsync` do simulado sempre falha; `GetAccountAsync` devolve a conta simulada, sem certificado;
    - resultados previsíveis (T8): total terminado em `,81` → rejeição simulada (código 999, "Rejeição simulada"); `,82` → `fiscal_unavailable`;
    - os avisos `invoice.authorized` e `invoice.rejected` saem pelo caminho de produção.
12. **Dado** qualquer PDF gerado numa empresa de teste (orçamento, contrato, boleto, DANFE, pedido de compra), **então** leva a marca d'água "AMBIENTE DE TESTE", posta num lugar só (`PdfFrameFactory`).
13. **[Segurança] E-mail.** **Dado** uma empresa de teste, **quando** o `SendEmailJob` vai enviar, **então** só sai o e-mail que é **de conta** (convite, recuperação de senha e avisos de segurança da conta; lista fechada de modelos em código) **e** cujo destinatário é **usuário daquela empresa**. Todo o resto (cobrança, orçamento, nota, pedido de compra, régua) é marcado `Skipped` com o motivo "Ambiente de teste: e-mail não enviado." e aparece no registro de e-mails. Para o convite não virar canal de spam: no máximo **5 usuários** por empresa de teste e **10 convites por dia** (`Platform:Sandbox:MaxUsers`, `MaxInvitesPerDay`); acima disso, 409 `sandbox_limit_reached`.
14. **Dado** os avisos de saída para o aplicativo parceiro (`OutboundWebhookDelivery`), **então** eles **saem** (é a única saída de rede de uma empresa de teste além do e-mail de conta), para a URL de avisos do cadastro, com as mesmas guardas (`OutboundUrlGuard`, host atual, escopo e tipo atuais) e com o cabeçalho aditivo `BemAqui-Environment: test` (em empresa real o cabeçalho leva `live`). O corpo é igual ao de produção.
15. **[Segurança]** **Dado** a suíte, **então** entram duas provas de que nada vaza:
    - **integração (`SandboxEgressTests`)**: com os *handlers* HTTP do Inter e do Emissor e o transporte SMTP trocados por falsos que **falham se chamados**, numa empresa de teste rodam emitir boleto, simular pagamento, cancelar boleto, buscar extrato, emitir e cancelar NF-e, emitir NFS-e, enviar cobrança por e-mail e a conferência diária. Nenhum falso é chamado; o único destino externo registrado é a URL de avisos do aplicativo;
    - **arquitetura**: a lista das portas de efeito externo (`IBankBillingProvider`, `IBankStatementProvider`, `IInterApiClient`, `IFiscalEmitterFactory`, `IEmailTransport`, `IWhatsAppSender`) fica declarada num lugar; o teste falha se uma implementação dessas portas for registrada fora do `SandboxEffects`, e se aparecer `AddHttpClient`/`HttpClient` novo em `src/Modules` sem estar na lista de "saída permitida em teste" (consulta de CNPJ e índices do Banco Central: dado público, só leitura) ou na de "barrada em teste".

#### O que a pessoa vê
16. **Dado** uma empresa de teste, **quando** qualquer tela abre (login, backoffice, PWA do operador, Painel da TV, portal), **então** mostra no topo a faixa fixa, que não pode ser fechada: **"Ambiente de teste — nada aqui é real. Boleto, nota e e-mail são simulados."**, em tom de alerta (token de estado, sem cor literal). O dado vem de `GET /api/v1/public/tenant-context` (`sandbox: true`, antes do login) e de `/me/permissions`. O título da aba do navegador ganha o prefixo "[TESTE]". Em empresa real, nada muda (o campo vem `false`).
17. **Dado** a tela **Configurações → Integrações → Aplicativos** numa empresa de teste, **então** a lista mostra também os aplicativos **Em teste** e **Em homologação** liberados para ela, com o chip **Em teste** (informativo; pendência D9 da INT-06b), e a página e o consentimento dizem "Conexão de teste: este aplicativo ainda não foi homologado." quando for o caso. Em empresa real a regra da INT-06b não muda (só Homologado, e Suspenso com conexão viva).

#### Credencial e ambiente (ADR 0058 §18)
18. **[Segurança]** **Dado** `PartnerAppRules.AcceptedSecrets`, **então** passa a receber o tenant: em **empresa de teste** valem só os hashes de **teste** dentro do vencimento; em **empresa real**, só os de **produção**; **sem tenant resolvido, nenhum**. Matriz de testes (2 × 2): teste→teste autentica; produção→real autentica; teste→real e produção→teste falham.
19. **[Segurança]** **Dado** `PartnerAppRules.IsAvailable(app, tenant)`, **então**: em empresa real, Homologado **e** liberado (como hoje); em empresa de teste, **Em teste, Em homologação ou Homologado**, **e** liberado. Rascunho e Suspenso nunca, em nenhum dos dois. Todos os pontos passam a usar **só essa função**: `/oauth/token`, `Bind`, os dois pontos do consentimento, a entrega de avisos, `PartnerAppAccess.IsVisibleAsync` e `OutboundWebhookMaintenance` (que hoje filtra por Homologado direto e passa a decidir por empresa). Um teste de varredura falha se `AppStatus.Homologated` for comparado fora de `PartnerApps.cs` e do módulo Platform. O Conecta (primeira parte, sem liberação) não muda e **não autentica em empresa de teste** (o módulo `conecta` nunca é liberado nela, CA 10).
20. **[Segurança]** **Dado** o `/oauth/token` (e o `/oauth/revoke`), **quando** o segredo apresentado tem o prefixo do ambiente errado para aquela empresa (`bqa_test_` em empresa real; `bqa_live_` em empresa de teste), **então** responde **401** `{"error":"invalid_client","error_description":…,"code":…}` com `code` **`sandbox_only`** ("Credencial de teste só vale em empresa de teste.") ou **`live_only`** ("Credencial de produção não vale em empresa de teste."). A decisão é **só pelo prefixo do texto recebido, antes de qualquer comparação de hash** e sem olhar se o `client_id` existe: a resposta é a mesma para segredo certo, errado, `client_id` real ou inventado, então não confirma nada a quem tem um segredo vazado. A tentativa conta como falha de autenticação (alerta e limite de taxa de hoje). Segredo sem prefixo conhecido segue o caminho normal (`invalid_client` simples).
21. **[Segurança]** **Dado** um *access token* ou *refresh token* emitido numa empresa de teste, **quando** é apresentado a uma empresa real (ou o contrário), **então** 401 `invalid_token`. Já é assim por construção (o token é opaco e mora no banco de cada tenant); entra o teste que prova.
22. **Dado** a aba **Empresas** do aplicativo na plataforma (INT-11 CA 16), **então** `PartnerAppReleaseService` passa a chamar `CanRelease(situação, tenant.IsSandbox)`: empresa de teste aceita aplicativo Em teste, Em homologação e Homologado; empresa real continua só com Homologado. A busca de empresa mostra o chip **Teste**; o texto "A empresa de teste chega com o ambiente de teste." sai. O diálogo avisa quando a empresa de teste já tem **outro** aplicativo liberado ("Esta empresa de teste já é usada por {aplicativo}. Os dados de teste dos dois ficam visíveis para o mesmo Proprietário."; P5).
23. **Dado** a aba **Credenciais** (INT-11 CA 15), **então** o texto "A credencial de teste passa a valer quando o ambiente de teste estiver disponível." vira "Vale só em empresa de teste." e a de produção ganha "Vale só em empresa real.".

#### Rotas de simulação: o que existe só na empresa de teste
24. **[Segurança]** **Dado** o grupo `/api/v1/integration/sandbox`, **quando** a requisição chega a uma **empresa real**, **então** responde **404 antes de qualquer autenticação**, no `TenantResolutionMiddleware` (mesmo mecanismo de `PlatformPaths`, com `StartsWithSegments` sem diferenciar maiúsculas), com o mesmo corpo de rota inexistente: com token válido, sem token, com token de outro aplicativo, sempre 404. Segunda barreira: todo serviço de simulação chama `SandboxGuard.Require()` (recusa fora de empresa de teste) na primeira linha; terceira: os simuladores não têm estado em empresa real. Um teste de varredura lista as rotas do host sob `/integration/sandbox` e confere, para cada uma, o 404 em empresa real com token válido de Proprietário e de aplicativo.
25. **Dado** uma empresa de teste, **então** o grupo exige aplicativo (esquema `App`, contrato `partner-finance-v1`, módulo `partner_apps`), `Idempotency-Key` em toda escrita, o limite de taxa do CA 32 e `Cache-Control: no-store`. Fica no documento OpenAPI com a etiqueta "Sandbox" e a nota "Só existe em empresa de teste." A varredura de escopos do contrato (INT-06a-2) ignora este grupo.
26. **Dado** `POST /integration/sandbox/events` com `{ "type": "<tipo>" }`, **quando** o tipo está nos tipos de aviso do aplicativo e o escopo dele foi concedido na conexão, **então** o ERP enfileira **um aviso de exemplo** daquele tipo **só para a inscrição do próprio aplicativo**, pelo caminho de produção (assinatura, novas tentativas, `GET /events` quando existir). Os ids do corpo são fictícios (o `resource` responde 404) e o envelope leva `"sample": true`. Serve para o parceiro testar assinatura, repetição e idempotência do lado dele antes de existir recurso. Tipo fora da lista ou sem escopo: 403 `insufficient_scope`. Limite próprio: 30 por minuto por conexão.
27. **[Segurança]** **Dado** qualquer simulação, **então** entra na auditoria do tenant com a origem "Integração {aplicativo}", a ação (`SandboxEventSent`, `SandboxPaymentSimulated`, …), o `externalId` ou o id e o resultado.

#### Zerar dados de teste
28. **[Segurança]** **Dado** uma empresa real, **então** o botão não existe e `POST /api/v1/platform/tenants/{key}/sandbox/reset` responde **404** (igual a tenant inexistente), **antes** de conferir o 2FA.
29. **Dado** a aba Ambiente de teste, **quando** clico **Zerar dados de teste**, **então** o diálogo diz o que acontece, sem meias palavras: "Zerar os dados de {empresa}?" · "Tudo o que foi criado nesta empresa de teste é apagado: clientes, contratos, títulos, notas, usuários e a conexão do aplicativo. Os dados de exemplo voltam. O Proprietário ({e-mail}) recebe um convite novo e o aplicativo precisa conectar de novo. Não dá para desfazer." Pede a **chave da empresa digitada**, o motivo e o **código do autenticador**. Verbo **Zerar**, confirmação **"Dados zerados"**.
30. **[Segurança]** **Dado** a confirmação, **então** (ordem fixa, T3):
    1. pré-condições só de leitura (existe, é de teste, não há outro zerar em andamento, último zerar há mais de 10 min);
    2. `VerifyStepUpAsync` (ação `sandbox.reset`) **fora de transação**;
    3. numa transação do catálogo: `SELECT … FOR UPDATE` na linha do tenant, confere **de novo** `is_sandbox` e a chave `sbx-`, muda a situação para `Provisioning` (a API da empresa para de responder e os `TenantJob` são pulados), grava a auditoria `SandboxResetRequested` e enfileira o `ResetSandboxJob` (fila de manutenção);
    4. o job: invalida o resolvedor e os caches daquele tenant (permissões, tokens de aplicativo, logo), encerra as conexões e limpa o *pool* daquele banco, **apaga o banco** por `ITenantDatabaseAdmin.DropSandboxDatabaseAsync`, recria e roda de novo as etapas CreateDatabase → Migrate → Seed → NewTenantDefaults → SandboxSeed → CreateOwner → SendInvite → Activate, grava `sandbox_reset_at`, limpa `sandbox_over_quota` e audita `SandboxResetCompleted`. Falhou no meio: a empresa fica em `Provisioning`, com **Retomar** (o mecanismo de hoje) e a auditoria `SandboxResetFailed`.
    `DropSandboxDatabaseAsync` é a **única** função do sistema que apaga um banco e tem guarda própria, independente de quem a chama: recebe o **id do tenant**, relê o catálogo e só executa se `is_sandbox` é verdadeiro **e** a chave começa por `sbx-` **e** o nome do banco começa por `tenant_sbx_`; o nome é montado no servidor, nunca vem do pedido. Teste de unidade: chamada para tenant real, para nome fora do padrão e para tenant inexistente lança, sem emitir SQL.
31. **Dado** o zerar concluído, **então**: a linha do catálogo (id, chave, host, plano) e as **liberações de aplicativo** continuam; usuários, 2FA, grupos, conexões, inscrição de avisos e todo `externalId` somem (o parceiro conecta de novo, o que é em si um teste do fluxo). As entregas de avisos pendentes morrem com o banco. O registro do zerar fica **só** na auditoria do catálogo (a do tenant foi apagada junto; O5).

#### Cotas: o sandbox não pesa no SaaS
32. **Dado** uma empresa de teste, **então** a API de integração usa limites próprios, menores: `Integrations:AppRateLimit:SandboxReadsPerMinute` (**120**) e `SandboxWritesPerMinute` (**30**), no lugar de 600 e 120. A partição continua por conexão; quem escolhe o teto é o `IsSandbox` do tenant.
33. **Dado** o job diário de plataforma `SandboxQuotaJob` (não é job de tenant: lê `pg_database_size` pela conexão de administração), **quando** o banco de uma empresa de teste passa de `Platform:Sandbox:MaxDatabaseMb` (**500**), **então** grava `sandbox_over_quota = true`, audita `SandboxQuotaExceeded` e levanta um alerta de plataforma. Com a cota estourada, toda **escrita** da API de integração naquela empresa responde **403 `sandbox_quota_exceeded`** ("O ambiente de teste encheu. Peça ao BemAqui para zerar os dados de teste."); leitura e telas continuam. Zerar limpa a marca.
34. **Dado** os jobs do Hangfire de uma empresa de teste, **então** vão para a fila **`sandbox`**, a de menor prioridade, por um filtro global que troca a fila quando o `tenantId` do job é de empresa de teste (T9). O filtro **falha para o lado seguro**: tenant desconhecido, erro de leitura ou job sem `tenantId` ficam na fila original (um job de empresa real nunca é rebaixado por engano).
35. **Dado** a operação, **então** os bancos `tenant_sbx_*` ficam **fora do backup** (dado descartável) e isso entra em `docs/operacao/` junto com o roteiro de DNS e certificado do sufixo de host (O1).

#### Auditoria e padrão
36. **[Segurança]** **Dado** qualquer ação desta story na plataforma, **então** entra na auditoria do catálogo (`Entity = "Tenant"`, `Origin = "Plataforma"`, super admin, IP, hora): `TenantProvisionRequested` com `sandbox: true`, `SandboxResetRequested`, `SandboxResetCompleted`, `SandboxResetFailed`, `SandboxQuotaExceeded`. Nunca entram segredo, hash, código do 2FA nem a *connection string*.
37. **Dado** as rotas novas, **então** entram no `openapi.json` interno (e as de simulação no documento do parceiro), o cliente Orval é regerado e nenhum `fetch` é escrito à mão. As rotas de plataforma são cobertas pela varredura de `/api/v1/platform/*` da INT-11 (CA 25), sem teste por rota.

### Parte B — rotas de simulação por recurso (contrato fechado aqui; entrega depende de INT-07b, INT-08a e INT-14a; ver P1)

38. **Dado** um título de teste aberto, criado pelo aplicativo, **quando** ele chama `POST /integration/sandbox/receivables/{externalId}/pay` (corpo opcional: `amount`, `paidOn`; padrão: saldo do título, hoje), **então** o `ISandboxBank.PayAsync` registra o pagamento no banco simulado e o título é baixado **pelo caminho do aviso do banco** (CA 9), com o aviso `receivable.settled` saindo como em produção. Título já baixado: 409 `receivable_already_settled`. Título de outro aplicativo ou inexistente: 404 igual. Escopo `finance.create`.
39. **Dado** `POST /integration/sandbox/receivables/{externalId}/overdue`, **então** o vencimento do título de teste passa para ontem e a rotina de vencidos roda para ele, com o aviso `receivable.overdue`. Não mexe em relógio do sistema.
40. **Dado** `POST /integration/sandbox/statement-lines` (`accountKey`, linhas com data, valor com sinal e descrição; no máximo 200 por chamada), **então** as linhas entram no extrato simulado da conta e são importadas pelo caminho do extrato por API, prontas para conciliar com o lote. `accountKey` sem mapa: 422 `unknown_account_key`.
41. **Dado** a nota fiscal, **então** não há rota de simulação: o emissor simulado resolve na hora, pelas regras previsíveis do CA 11. Se a FIS-07 precisar de autorização demorada, a rota entra lá.

## Contrato da API

**Plataforma** (host da plataforma, sessão do super admin, filtro de origem):

| Rota | 2FA | Resposta |
|---|---|---|
| `POST /platform/tenants` (ganha `sandbox: bool`) | não (como hoje) | 202 `ProvisionAccepted` |
| `GET /platform/tenants` (ganha `kind=all\|real\|sandbox`; a linha ganha `IsSandbox`) | não | paginado |
| `GET /platform/tenants/{key}/sandbox` | não | `SandboxView`: `CreatedAt`, `ResetAt?`, `DatabaseMb?`, `OverQuota`, `ReleasedApps[]`, `ResetInProgress`; 404 se não for de teste |
| `POST /platform/tenants/{key}/sandbox/reset` (`confirmKey`, `reason`, `totpCode`) | sim | 202; 404 se não for de teste |

**Aplicativo** (só em empresa de teste; 404 antes da autenticação em empresa real):

| Rota | Escopo | Parte |
|---|---|---|
| `POST /integration/sandbox/events` | o do tipo pedido | A |
| `POST /integration/sandbox/receivables/{externalId}/pay` · `/overdue` | `finance.create` | B |
| `POST /integration/sandbox/statement-lines` | `finance.create` | B |

**Erros novos (`code`)**: `sandbox_only`, `live_only` (no `/oauth/token`, dentro do `invalid_client`; `live_only` também nas telas de configuração do banco, do emissor e de módulos), `sandbox_limit_reached`, `sandbox_quota_exceeded`. O plano §4 lista só `sandbox_only`; os demais são aditivos e entram no plano e no documento OpenAPI na implementação.

**Não muda:** o contrato `integration-v1` e o comportamento de qualquer empresa real.

## Regras de negócio e técnicas
- **Mesmo código, mesmo ambiente.** A empresa de teste roda no SaaS de produção, com o mesmo binário. O que muda é a marca no catálogo e o que ela comanda: credencial aceita, situação de aplicativo aceita, portas simuladas, rotas de simulação, faixa, cotas. Não há ambiente separado para manter.
- **A marca só vem do catálogo** (CA 2) e as garantias fortes são do banco (CA 1). O serviço confere antes para dar mensagem boa; o banco segura se alguém gravar por fora.
- **Fail-closed em tudo que decide por `IsSandbox`:** sem tenant resolvido, não autentica credencial nenhuma (CA 18), não chama porta externa (CA 8), não rebaixa fila (CA 34: aqui o lado seguro é o contrário, manter a fila).
- **Camadas.** `BuildingBlocks/Sandbox`: `SandboxEffects` (seletor), `SandboxGuard`, `ISandboxSeedPackage`. Finance: simuladores do banco e `ISandboxBank`. Fiscal: `SimulatedFiscalEmitter`. Platform: provisionamento, zerar, cota. Nenhum módulo lê tabela de outro; Platform continua sem referenciar Identity.
- **Jobs:** `ResetSandboxJob` e `SandboxQuotaJob` são de plataforma (não abrem escopo de tenant para regra de negócio); os argumentos levam só o id do tenant. O reprovisionamento reusa o `ProvisioningService`.
- **Sem cor literal;** faixa e chips pelos tokens de estado; datas em `America/Sao_Paulo`; tamanho do banco com `tabular-nums`.
- **Nome de parceiro não entra em `src/` nem em `Ajuda/`** (`PartnerNameRulesTests`); exemplos usam "Aplicativo Exemplo".
- **Migrations:** catálogo (três colunas, gatilho e dois `CHECK`; aditiva) e tenant (duas tabelas do simulador no Finance; aditiva, vazias em empresa real). Nada destrutivo. O `DROP DATABASE` do zerar não é migration: é operação sobre um banco descartável, com a guarda do CA 30; **precisa do registro em ADR** (adendo à 0058 §18).
- **Registro da decisão:** depois do OK do PO, adendo na ADR 0058 **§18** (empresa de teste: marca imutável no catálogo, simuladores obrigatórios, regra de credencial e de situação por tipo de empresa, resposta por prefixo, zerar recriando o banco, cotas) e **§2** (aplicativo Em teste e Em homologação autentica só em empresa de teste).

## Telas e estados

**Novo tenant** (existente): caixa **Empresa de teste** com `<Dica texto="Para o desenvolvedor de um parceiro testar a integração. Boleto, nota e e-mail são simulados. Não vira empresa real depois." />`. Marcada: prefixo `sbx-` na chave, host sugerido, plano e perfil fixos, sem CNPJ. Botão **Criar empresa de teste**, confirmação **"Empresa de teste criada"**.

**Detalhe do tenant → aba Ambiente de teste.** Estados: carregando (esqueleto de dois cartões); erro ("Não foi possível carregar o ambiente de teste." · **Tentar de novo**); sem aplicativo liberado ("Nenhum aplicativo usa esta empresa de teste." · **Liberar um aplicativo**); zerando ("Zerando os dados…", com as etapas do provisionamento); falhou (o motivo da etapa · **Retomar**); acima da cota (faixa de alerta "Acima da cota de {n} MB. A API recusa novas gravações." · **Zerar dados de teste**).

**Empresa de teste (tenant).** Faixa do CA 16 em todas as telas. Banco Inter: cartão "Banco simulado" (somente leitura, com o que ele simula e como forçar erro). Fiscal → Integração: cartão "Emissor simulado". Registro de e-mails: linhas "Não enviado (ambiente de teste)".

**Propositivo.** Depois de criar: **Liberar um aplicativo para esta empresa**. Depois de liberar (aba Empresas do aplicativo): "Envie ao contato técnico o endereço da empresa de teste e a credencial de teste." com **Copiar endereço** e **Escrever para o contato técnico** (`mailto:`, sem segredo). Depois de zerar: "O Proprietário recebeu um convite novo. O aplicativo precisa conectar de novo." Acima da cota: o alerta leva direto ao zerar.

## Ajuda
- `Ajuda/plataforma-empresa-de-teste.md` (nova; `rota: /plataforma/tenants/$key`, `aba: teste`, `modulo: plataforma`): para que serve, o que é simulado, o que nunca sai, credencial de teste, zerar (o que apaga), cota.
- Atualizar: `Ajuda/plataforma-tenants*.md` (caixa Empresa de teste e filtro), `Ajuda/plataforma-aplicativo-parceiro-credenciais.md` e `-empresas.md` (CA 22 e 23), `Ajuda/configuracoes-integracoes-aplicativos.md` e `-aplicativo.md` (chip Em teste), a ajuda do Banco Inter e a da integração fiscal (parágrafo "Em empresa de teste").
- `<Dica>` em: "Empresa de teste", "Banco simulado", "Emissor simulado", "Zerar dados de teste", "Acima da cota".
- A seção "Ambiente de teste" do guia do integrador é da INT-16; esta story deixa o conteúdo pronto no Change Log da implementação (valores que forçam erro, cabeçalho `BemAqui-Environment`, limites, o que o zerar apaga, **"nunca envie dado real ao ambiente de teste"**).

## Benchmark (piso de mercado)
Sem pesquisa nova: o que se conhece das plataformas (não conferido nas telas atuais).

| Referência | Como é o ambiente de teste | Piso que define |
|---|---|---|
| **Stripe** | Chaves de teste com prefixo próprio; valores "mágicos" para forçar recusa; dados de teste isolados e apagáveis | Credencial separada por prefixo, erro previsível, limpar dados |
| **Mercado Pago** | Credenciais e usuários de teste; pagamento simulado | Nada de dinheiro real com credencial de teste |
| **Asaas** | Sandbox com conta própria, webhooks e pagamento simulado pela API e pela tela | Simular pagamento e receber o aviso como em produção |
| **QuickBooks Online** | Empresa de sandbox com dados de exemplo; chaves de produção só depois da avaliação | Empresa de teste com dados de exemplo antes da homologação |
| **Conta Azul / Bling** | Conta de desenvolvedor ou de teste | Ambiente de teste antes de publicar |

**Cumprimos o piso:** credencial de teste com prefixo, empresa de teste com dados de exemplo, pagamento simulado com o aviso de produção, erro previsível, limpar dados, faixa visível.
**Acima:** a separação teste/real é garantida no banco de catálogo (imutável), e não só pela chave; nenhum certificado nem chave real é aceito na empresa de teste; artefatos simulados impagáveis e com marca d'água; cota por empresa de teste.
**Abaixo, de propósito:** criar o sandbox sozinho (API-01); relógio de teste; simulação pela tela (P11); mais de um perfil de dados de exemplo.

## O que muda (arquivos)

**BuildingBlocks:** `Tenancy/TenantResolution.cs` (`IsSandbox`, `SandboxOverQuota`); `Sandbox/` (novo: `SandboxEffects`, `SandboxGuard`, `ISandboxSeedPackage`); `Integration/PartnerApps.cs` (`AcceptedSecrets` e `IsAvailable` por tipo de empresa; `EnvironmentMismatch` pelo prefixo); `Integration/IntegrationApi.cs` (grupo `MapSandboxGroup`); `Webhooks/OutboundWebhookDelivery.cs` (cabeçalho de ambiente) e `OutboundWebhookMaintenance.cs` (CA 19); `Email/SendEmailJob.cs` (CA 13); PDF (`PdfFrameFactory`, marca d'água).

**Platform:** `Domain/CatalogEntities.cs`; migration do catálogo e `CatalogNotifySql` (gatilho e `CHECK`); `CatalogTenantResolver`; `Provisioning/` (`ProvisionRequest.Sandbox`, etapa SandboxSeed, `ResetSandboxJob`, `SandboxQuotaJob`, `ITenantDatabaseAdmin.DropSandboxDatabaseAsync` e `PostgresTenantDatabaseAdmin`); `Tenants/TenantAdminService` (filtro, aba, zerar); `Modules/TenantModuleService` (recusa `conecta` e as liberações de produção); `PartnerApps/PartnerAppReleaseService` (CA 22); endpoints de tenant.

**Identity:** `OAuthTokenService` (CA 18 e 20), `AppTokenAuthenticator`, `OAuthAuthorizeService`, `PartnerAppAccess` (CA 17 e 19); limite de usuários e convites (CA 13).

**Finance:** `BankProvider.Simulated`; `Infrastructure/Simulated/` (provedores e tabelas, migration de tenant); `ISandboxBank`; `BankIntegrationService` (recusas); pacote de exemplo. **Fiscal:** `SimulatedFiscalEmitter`; fábrica; `FiscalIntegrationService` e `FiscalSettingsService` (recusas). **Parties, Catálogo/Comercial, Configurações:** pacote de exemplo.

**Host:** `TenantResolutionMiddleware` (404 do CA 24); `AuthRateLimiting.cs` (limites do sandbox); filtro de fila do Hangfire; opções `Platform:Sandbox`.

**Web:** faixa no `AppLayout`, no login e nas telas dedicadas; `platform/tenants` (caixa, chip, filtro, aba, diálogo de zerar); cartões "simulado"; chip Em teste; `openapi.json` e `api/generated`.

**Docs:** adendo na ADR 0058; `docs/operacao/` (DNS, certificado, backup, volta de versão); plano §4 (códigos de erro); `docs/03-modelo-dados.md`; backlog; Change Log.

**Testes existentes que mudam de asserção (declarado):** os da INT-06a-2 CA 11 e da INT-11 que esperam "credencial de teste não autentica em lugar nenhum" passam a esperar "não autentica em empresa real" (e ganham o par "autentica em empresa de teste"). Nenhum outro; as suítes do Conecta passam sem asserção alterada.

## Segurança (resumo para a revisão)
| Risco | Controle | CA |
|---|---|---|
| Empresa de teste virar real (ou o contrário) e passar a mexer com dinheiro | Marca imutável por gatilho; `CHECK` com a chave; sem rota de troca | 1 |
| Alguém liga banco de produção, ambiente fiscal ou webhook de entrada numa empresa de teste | `CHECK` no catálogo e recusa no serviço | 1, 10 |
| A marca de teste ser forjada pelo pedido | Lida só do catálogo; nenhum cabeçalho, corpo ou claim | 2 |
| Credencial de teste (menos protegida, de aplicativo não homologado) alcançar dado real | `AcceptedSecrets` por tipo de empresa; sem tenant, nenhuma; matriz 2 × 2 | 18 |
| Aplicativo não homologado autenticar em empresa real | `IsAvailable` numa função; varredura contra comparação solta de situação | 19 |
| A resposta de "ambiente errado" confirmar um segredo vazado ou enumerar `client_id` | Decidida só pelo prefixo, antes do hash, igual para tudo | 20 |
| Certificado A1, mTLS ou chave real guardados num ambiente frequentado por terceiros | Recusa antes de ler o arquivo; adaptadores reais recusam | 9, 11 |
| Simulado "pagar" título de empresa real | `BankProvider.Simulated` recusado em empresa real; `SandboxGuard` nos serviços; rotas 404 | 9, 24 |
| Boleto, Pix ou nota simulados usados como verdadeiros (golpe) | Linha digitável e Pix impagáveis; XML sem assinatura; marca d'água em todo PDF | 9, 11, 12 |
| Porta externa nova esquecida do seletor | Teste de arquitetura com a lista das portas e dos `HttpClient` | 15 |
| Job sem tenant chamar o banco real | Falha fechada no seletor | 8 |
| Convite da empresa de teste usado como canal de spam | Só e-mail de conta para usuário da empresa; teto de usuários e de convites | 13 |
| Rota de simulação alcançada em produção | 404 antes da autenticação, guarda no serviço, varredura das rotas | 24 |
| Zerar apagar o banco errado | Guarda dentro da função que apaga (marca + chave + nome), nome montado no servidor, `FOR UPDATE`, 2FA, chave digitada | 28, 30 |
| Sessão do super admin sequestrada zera ou cria ambiente | 2FA de uso único no zerar; teto de empresas de teste | 4, 30 |
| Token em cache continuar valendo depois de zerar | Caches do tenant invalidados antes de apagar; situação `Provisioning` durante o zerar | 30 |
| Sandbox derrubar o SaaS (volume, jobs, disco) | Limite de taxa menor, cota de banco, fila de menor prioridade, teto de empresas | 4, 32–34 |
| Job de empresa real rebaixado por engano | Filtro falha mantendo a fila original | 34 |
| Dado pessoal real no sandbox | Dados de exemplo sem pessoa física; guia e termo proíbem; zerar apaga; fora do backup (O4) | 7, 35 |
| Terceiro como Proprietário de um tenant na infraestrutura de produção | Mesmas três camadas e isolamento por banco de qualquer tenant; módulos mínimos; sem `conecta`; cotas (P9) | 3, 10 |
| SSRF pelos avisos de aplicativo ainda não homologado | Mesmas guardas da INT-11 (`OutboundUrlGuard`, host atual) | 14 |

## Plano de testes
Sem repetir teste de padrão (três camadas, rotas anônimas, cobertura da ajuda e arquitetura já são varridas). Rodar `--filter-class "*Sandbox*"` e as classes de `PartnerApp`, `OAuth` e `PlatformAuth` tocadas. **Um Docker por vez.**

**Integração (Testcontainers):**
- Catálogo: gatilho e `CHECK` (mudar `is_sandbox`, chave sem prefixo, ligar banco de produção, fiscal e `webhook_key` em empresa de teste falham por SQL direto); a migration falha com tenant `sbx-` preexistente.
- Provisionar empresa de teste: marca, módulo `partner_apps`, dados de exemplo, detector de dado pessoal limpo (CA 7); limite de empresas (CA 4); empresa real não ganha nada disso.
- Credencial: a matriz 2 × 2 (CA 18); resposta por prefixo igual para segredo certo, errado e `client_id` inventado (CA 20); token cruzado (CA 21); aplicativo Em teste autentica em empresa de teste e não em real; Suspenso e Rascunho em nenhuma (CA 19); o Conecta não muda.
- Liberação: Em teste libera para empresa de teste e é recusado em real (CA 22); o aplicativo aparece com o chip na lista do tenant de teste e não aparece em real (CA 17).
- `SandboxEgressTests` (CA 15) e as recusas de configuração (CA 9, 10 e 11), inclusive certificado recusado antes da leitura.
- Banco simulado: emite, paga pelo `ISandboxBank` e o título é baixado com `billing_slip.paid`; valores `,91` e `,92`; `BankProvider.Simulated` em empresa real é tratado como desligado.
- Emissor simulado: autoriza, rejeita (`,81`), indisponível (`,82`), cancela; XML sem assinatura; avisos saem.
- E-mail: convite sai para usuário da empresa; cobrança fica `Skipped`; teto de usuários e convites (CA 13).
- Rotas de simulação: varredura do 404 em empresa real (CA 24); `events` entrega só para a inscrição do próprio aplicativo, recusa tipo sem escopo, respeita o limite e audita (CA 26 e 27).
- Zerar: 404 em empresa real antes do 2FA; código errado não muda nada e conta a falha; fluxo completo (banco recriado, dados de exemplo de volta, convite novo, liberações mantidas, token antigo recusado); falha no meio deixa `Provisioning` e retoma; dois pedidos ao mesmo tempo resultam em um.
- Cota: marca gravada com o tamanho forçado; escrita 403 e leitura 200; zerar limpa (CA 33). Limite de taxa menor em empresa de teste (CA 32). Filtro de fila: empresa de teste vai para `sandbox`; real e desconhecido ficam (CA 34).

**Unidade:** `AcceptedSecrets`, `IsAvailable` e `EnvironmentMismatch` (tabelas inteiras, inclusive sem tenant); `DropSandboxDatabaseAsync` (guardas, sem SQL emitido); linha digitável e Pix simulados reprovados pelos validadores de verdade; `SandboxEffects` falhando fechado.

**Arquitetura:** lista das portas e dos `HttpClient` (CA 15); comparação de `AppStatus.Homologated` (CA 19); varredura das rotas `/integration/sandbox` (CA 24).

**Vitest:** faixa presente com `sandbox: true` e ausente com `false`, em cada layout (backoffice, login, PWA, TV); formulário com a caixa (prefixo, campos fixos); aba Ambiente de teste (todos os estados); diálogo de zerar (não confirma sem a chave igual; erro do 2FA mantém aberto); chip Em teste; cartões "simulado".

**Sem E2E** (fica na INT-99, que roda no sandbox). Sem teste de carga.

## Decisões técnicas tomadas (opção mais segura; a revisão pode rever)

| # | Dúvida | Decisão | Por quê |
|---|---|---|---|
| T1 | Como um tenant vira "de teste" | Coluna `is_sandbox` no catálogo, gravada no provisionamento, imutável por gatilho, amarrada à chave `sbx-` por `CHECK` | Uma marca só, lida de um lugar; a garantia não depende do código da aplicação. Provisionamento próprio em outro ambiente dobraria a operação e divergiria da produção |
| T2 | Onde decidir real ou simulado | Um seletor (`SandboxEffects`) mais a recusa dentro de cada adaptador real | Duas barreiras independentes; a segunda pega o registro esquecido |
| T3 | Como zerar | Apagar e recriar o banco da empresa de teste, reusando o provisionamento | Sem resíduo, sem código de exclusão em massa por módulo, sem ferir "documento nunca é apagado" em código que também roda para empresa real |
| T4 | Estado do banco simulado | Tabelas próprias no Finance (migration aditiva de tenant) | O simulador precisa lembrar o que foi pago; em memória não sobrevive a reinício nem a mais de um processo |
| T5 | Situação do aplicativo no sandbox | Em teste, Em homologação e Homologado autenticam em empresa de teste | É o que a ADR 0058 §2 descreve ("Em teste (sandbox)"); Homologado segue podendo testar |
| T6 | Resposta de ambiente errado | 401 `invalid_client` com `code` `sandbox_only`/`live_only`, decidida só pelo prefixo | RFC 6749 §5.2 (o backlog dizia 403); sem oráculo; dois códigos porque são dois erros opostos |
| T7 | 404 das rotas de simulação | No `TenantResolutionMiddleware`, antes da autenticação | Mesmo mecanismo já provado das rotas de plataforma; a rota "não existe" em empresa real |
| T8 | Forçar erro no simulado | Pelos centavos do valor (`,91`, `,92`, `,81`, `,82`) | Padrão de mercado; não cria campo que só existe em teste no contrato de produção |
| T9 | Jobs do sandbox | Fila `sandbox` por filtro global do Hangfire | Não toca em cada ponto que enfileira. **A confirmar na implementação** (filtro de estado trocando a fila); se não der, ficam o teto de empresas e o limite de taxa, e o risco vai para a INT-15 |
| T10 | Cota de dados | Tamanho do banco medido uma vez por dia, com marca no catálogo | Barato, sem contador por tabela; o atraso de até um dia é aceitável com o teto de taxa |
| T11 | Rotas de simulação no contrato | Dentro do `partner-finance-v1`, etiqueta "Sandbox", fora da varredura de escopos | Sem contrato novo para o parceiro declarar |
| T12 | 2FA ao provisionar empresa de teste | Não (como o provisionamento de hoje) | Criar a empresa não dá acesso a nada: liberar o aplicativo e gerar credencial já pedem 2FA (INT-11) |

## Decisões do PO (pendentes; recomendação em negrito)

| # | Dúvida | Recomendação | Se o PO decidir o contrário |
|---|---|---|---|
| **P1** | As rotas `pay`, `overdue` e `statement-lines` dependem de recursos do M2 e do M3, que não existem. Como fechar o M1? | **Dividir:** INT-12a (Parte A, fecha o M1) e INT-12b (Parte B, depois da INT-08a; `statement-lines` junto da INT-14a). O parceiro já conecta, recebe aviso de exemplo e desenvolve contra o sandbox | Manter uma story: a INT-12 sai do M1 e só fecha no M3; ou cada rota entra na story do recurso (INT-08a, INT-14a), sem INT-12b |
| **P2** | Zerar recria o banco: apaga também usuários e a conexão | **Sim.** O parceiro conecta de novo (minutos) e o Proprietário recebe convite novo | Limpeza seletiva por origem: story própria, com revisão de segurança (exclusão em massa por módulo) |
| **P3** | E-mail na empresa de teste | **Só e-mail de conta para usuário da empresa**; o resto não sai e aparece como "Não enviado" | Nenhum e-mail: o super admin teria de criar a senha do Proprietário por fora (pior) |
| **P4** | Quem é o Proprietário da empresa de teste | **O desenvolvedor do parceiro** (e-mail informado ao provisionar). Sem isso ele não consente a conexão nem vê o resultado nas telas | Proprietário do BemAqui: o parceiro não consegue testar o consentimento sozinho |
| **P5** | Uma empresa de teste por parceiro ou compartilhada | **Uma por parceiro** (o diálogo avisa quando a empresa já tem outro aplicativo; sem trava dura) | Trava dura de um aplicativo por empresa de teste |
| **P6** | Aplicativo já Homologado continua usando o sandbox | **Sim** (testar versão nova sem tocar produção) | Só Em teste e Em homologação |
| **P7** | Dados de exemplo sem pessoa física | **Sim.** Cliente PF de teste é criado pelo parceiro, com dado fictício; o guia proíbe dado real | Semear um cliente PF fictício (CPF sintético pode coincidir com um CPF real) |
| **P8** | Valores das cotas | **20 empresas de teste, 500 MB, 120 leituras e 30 escritas por minuto, 5 usuários, 10 convites por dia** (tudo configuração) | Ajustar os números |
| **P9** | Módulos da empresa de teste | **Só o que o contrato financeiro usa:** terceiros, comercial/projetos, financeiro, fiscal, assinaturas, configurações e `partner_apps` (plano `Sandbox`, perfil `services`). Sem `conecta`, PDV, produção, estoque, RH | Plano completo (mais superfície para um terceiro, mais jobs) |
| **P10** | Empresa de teste parada expira? | **Não agora.** A aba mostra criada em, zerada em e tamanho; suspender é manual. Alerta de inatividade fica com a saúde (INT-15) | Suspensão automática depois de 90 dias sem uso (job e leitura de último uso por tenant) |
| **P11** | Botão "Simular pagamento" na tela do boleto, só em empresa de teste | **Não agora.** A simulação é pela API (Parte B) | Incluir na Parte A (dá o que mostrar no M1 sem esperar o M2) |
| **P12** | Texto da faixa | **"Ambiente de teste — nada aqui é real. Boleto, nota e e-mail são simulados."** | Ajustar o texto |
| **P13** | Endereço das empresas de teste | **Subdomínio próprio** (`{chave}.sandbox.<domínio do SaaS>`), com DNS e certificado curinga (O1) | Host informado à mão a cada provisionamento, como hoje |

## Pontos abertos
- **O1 — domínio, DNS e certificado.** O sufixo de host do sandbox depende do domínio do SaaS (pendência antiga do John) e de certificado curinga ou de emissão por host no `stack-nginx`. Sem isso, cada empresa de teste é um host cadastrado à mão.
- **O2 — permissão para apagar banco.** Conferir se o role de provisionamento consegue `DROP DATABASE` e encerrar as conexões do banco que criou (o dono é o role do tenant). Se não, o zerar troca para "apagar e recriar o esquema" dentro do banco, com a mesma guarda.
- **O3 — CNPJ sintético.** Um CNPJ com dígito verificador válido pode coincidir com o de uma empresa real. Não é dado pessoal e o nome é "Exemplo", mas a lista fixa deve ser conferida uma vez antes do merge.
- **O4 — dado pessoal real mandado pelo parceiro.** Nada técnico impede o parceiro de mandar um CPF real para o sandbox. Controles: guia, termo de parceiro (ainda não existe), zerar e ausência de backup. Avaliar com o termo.
- **O5 — evidência da homologação.** O checklist da INT-17 lê os registros do sandbox; zerar apaga esses registros e a auditoria do tenant. A INT-17 precisa guardar a evidência no catálogo ou bloquear o zerar durante "Em homologação".
- **O6 — webhooks do próprio tenant.** Além dos avisos ao aplicativo, existem os webhooks de saída configurados pela empresa (Configurações → Integrações). Proposta: permitidos na empresa de teste, com as guardas de hoje; a revisão de segurança decide se devem ser barrados.
- **O7 — vários processos.** Como na INT-11 (O4): as invalidações de cache do zerar valem na hora no processo que executou o job; os outros dependem do `NOTIFY`. A situação `Provisioning` durante o zerar cobre a janela.
- **O8 — jobs recorrentes.** Os recorrentes por tenant (conferência do banco, pendentes fiscais, extrato, régua) rodam também nas empresas de teste, contra os simuladores. É barato com o teto de 20; reavaliar se o teto subir.

## Fora do escopo
- Banco ou prefeitura de homologação reais; sandbox do Inter e homologação da SEFAZ na empresa de teste.
- Dados de teste em empresa real; converter empresa de teste em real.
- Criação do sandbox pelo próprio parceiro (API-01) e portal do desenvolvedor.
- Documentação pública e guia (INT-16); checklist conferido pelo sistema (INT-17); saúde e alerta de inatividade (INT-15).
- Relógio de teste; simulação pela tela (P11); limpeza seletiva (P2).
- Conta de gateway e mapa de contas de exemplo (entram no pacote com a BNK-04 e a INT-13).
- Termo de parceiro; cobrança do parceiro.
- E2E (INT-99).

## Change Log
- 03/12/2026: **criada (Rascunho, aguardando revisão)**, a partir do backlog (CA 1 a 7), da ADR 0058 §18 (com os adendos da INT-11) e do código da main fed11618.
  - **Conferência com o código:** o contrato `partner-finance-v1` ainda não tem rota (as rotas de simulação por título e por extrato dependem do M2 e do M3); não existe conta de gateway; `IsAvailable` exige Homologado em todo lugar; `AcceptedSecrets` só aceita produção; `BankEnvironment.Sandbox` e `FiscalEnvironmentAllowance.Homologation` chamam serviços reais e não servem de simulado; o provisionamento não tem 2FA; o `SendEmailJob` já sabe pular com motivo.
  - **Resolvido aqui:** como o tenant vira de teste (T1); regra de autenticação da §18, deixada pela INT-11 (CA 18 a 21); o que impede dinheiro e nota reais (CA 8 a 15); dados de exemplo sem dado pessoal (CA 6 e 7); rotas de simulação inexistentes em produção (CA 24); zerar (CA 28 a 31); cotas (CA 32 a 35); o que o parceiro vê (CA 16 e 17).
  - **Acrescentado ao backlog:** códigos `live_only`, `sandbox_limit_reached` e `sandbox_quota_exceeded`; rota `sandbox/events`; cabeçalho `BemAqui-Environment`; marca d'água; teto de usuários e convites; fila `sandbox`; divisão proposta em INT-12a e INT-12b (P1).
