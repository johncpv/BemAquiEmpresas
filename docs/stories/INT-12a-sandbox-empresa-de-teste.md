# INT-12a — Sandbox: empresa de teste, credencial por ambiente e nada sai para fora

| Campo | Valor |
|---|---|
| ID | INT-12a (primeira de três: [INT-12b](INT-12b-sandbox-simuladores-e-rotas.md) simuladores e rotas por recurso; [INT-12c](INT-12c-sandbox-zerar-cota-fila.md) zerar, cota e fila) |
| Título | Empresa de teste marcada no catálogo (imutável), provisionada com host fixo e dados de exemplo sem dado pessoal; credencial de teste valendo só nela e a de produção só em empresa real; banco, emissor e demais saídas **barrados**; e-mail só de conta; faixa "Ambiente de teste"; rota de aviso de exemplo |
| Tamanho | M |
| Status | Done (em produção no SaaS em 04/12/2026, PR #347; vhost `*.sandbox.bemaquiapp.com.br` com o certificado curinga e `SANDBOX_ENABLED=true` só no SaaS; Konebras sem sandbox) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §2, §3, §15, §17, §18 e adendos da INT-11 · [ADR 0053](../adr/0053-aplicativos-conectados.md) · ADR 0032 · ADR 0027 · ADR 0034 · ADR 0046 · ADR 0009 · [INT-06a-2](INT-06a2-aplicativos-parceiros-motor.md) (CA 10 e 11) · [INT-06b](INT-06b-integracoes-lista-de-aplicativos.md) (CA 3, D5, D9) · [INT-11](INT-11-cadastro-aplicativo-parceiro-plataforma.md) (CA 12, 15, 16; O3 e O5) · [plano](../integracoes/api-financeira/00-plano.md) §7, §8 e R11 |
| Dependências | INT-11 (em revisão, implementada em 03/12/2026) |
| Bloqueia | INT-12b, INT-12c, INT-16 (seção "Ambiente de teste" do guia), SQD-00a |
| Repositórios | ERP |
| Ordem | 4 (fecha o marco M1: "um segundo aplicativo conecta, com credencial de teste e sandbox") |

## User story
Como **desenvolvedor de um parceiro**, quero **uma empresa de teste onde o meu aplicativo conecta com a credencial de teste**, para **desenvolver a conexão, o consentimento e o recebimento de avisos sem tocar em empresa real**.

Como **operador da plataforma**, quero **que nada da empresa de teste possa virar dinheiro, nota ou mensagem de verdade**, para **abrir o sandbox a quem ainda não foi homologado**.

## Por que três histórias (revisão adversarial de 03/12/2026, I14; a confirmar pelo PO, P1)
A primeira versão (uma história só) juntava três riscos diferentes. Ficou assim:

| História | Entrega | Quando |
|---|---|---|
| **INT-12a** (esta) | Marca imutável, provisionamento, credencial por ambiente (ADR 0058 §18), saídas **barradas**, e-mail só de conta, faixa, rota `events`, limite de taxa | Fecha o M1 |
| **INT-12b** | Simuladores do banco e do emissor, marca d'água, `ISandboxBank`, rotas `pay`, `overdue` e `statement-lines` | Com a INT-08a (e a INT-14a para o extrato) |
| **INT-12c** | Zerar com `DROP DATABASE`, cota de dados e fila própria, com adendo de ADR e revisão de segurança próprios | Depois da 12a; **nenhum código que apaga banco entra no M1** |

Nesta história, banco e emissor **não são simulados: são recusados** (409). O parceiro, no M1, conecta, consente, autentica, lê e recebe avisos de exemplo. Até a INT-12c, "recomeçar do zero" é **criar outra empresa de teste** (cabe no teto de 20) e suspender a antiga.

## Contexto (conferido no código em 03/12/2026, main fed11618)

O que já existe e esta história reaproveita:

- **Provisionamento em etapas** (`ProvisioningService`), pela tela (`POST /platform/tenants`, `ProvisionTenantJob`) e pela CLI; semeadores `ITenantSeeder` e pacotes por perfil.
- **Travas por tenant no catálogo** (ADR 0034): `bank_production_allowed` e `fiscal_environment_allowed`.
- **Credencial por ambiente** (INT-11): `partner_app_secrets.environment`, prefixos `bqa_test_` e `bqa_live_`. `PartnerAppRules.AcceptedSecrets` aceita só produção.
- **Disponibilidade:** `PartnerAppRules.IsAvailable` (Homologado e liberado), usada no `/oauth/token`, no `AppTokenAuthenticator.Bind`, no consentimento e na entrega de avisos.
- **Liberação:** `PartnerAppLifecycle.CanRelease(situação, empresaDeTeste)`; hoje chamado com `testTenant: false` fixo.
- **Rota que só existe num host:** o `TenantResolutionMiddleware` responde 404 antes da autenticação para `/api/v1/platform` fora do host da plataforma.
- **Guarda de e-mail:** `IEmailSendGuard` (`EmailSendGuard.cs`), chamada pelo `SendEmailJob` logo antes de enviar; quem devolve motivo marca o e-mail `Skipped`.
- **2FA de novo na plataforma:** `VerifyStepUpAsync`, fora de transação (INT-11 CA 14).

O que o backlog e a primeira versão supunham e **não é assim**:

| Suposição | Realidade | Ajuste |
|---|---|---|
| Rotas `pay`, `overdue` e `statement-lines` no M1 | O contrato `partner-finance-v1` não tem rota nenhuma; título por `externalId` é da INT-07b/INT-08a, lote é da INT-14a | INT-12b |
| "403 `sandbox_only` ao conectar" | O consentimento não leva credencial; o segredo só aparece no `/oauth/token` (RFC 6749, sem enumeração) | 401 `invalid_client` com `code`, decidido só pelo prefixo (CA 23) |
| "Nenhum e-mail sai" | O Proprietário precisa do convite e da recuperação de senha | Só e-mail de conta, com as travas do CA 14 |
| Um seletor único (`SandboxEffects`) decide real ou simulado | As portas recusam **antes** de qualquer seletor: `FiscalEmitterAccess.CurrentAsync` (`FiscalEmitterAccess.cs:25-53`) barra por chave ausente, integração inativa, ambiente não permitido e `BaseUrl`; `BankIntegrationService` exige `BankCode` 077 (`:115`), decide o efeito pelo `Environment` (`BankEffectGuard`, `:189`) e decifra a credencial em `Open()` (`:163-168`) | `SandboxEffects` é a **política**; os pontos de decisão ficam listados (CA 10). O simulado é da INT-12b |
| `IsAvailable` é a única comparação de situação | `PartnerAppAccess.IsVisibleAsync` (`PartnerAppAccess.cs:42-47`) aceita também **Suspenso com conexão viva** (D5 da INT-06b); `OutboundWebhookDelivery.cs:234` e `OutboundWebhookMaintenance.cs:72/74` comparam direto | Fonte única `AcceptedStatuses(tenant)`; a regra do Suspenso continua (CA 22) |
| Definição sem situação é inofensiva | `AppDefinition.Status` tem padrão `Homologated` (`AppDefinitions.cs:157`; `ConfiguredAppDefinitions.cs:76` grava o mesmo): quem esquecer o campo **falha aberto** | O padrão passa a ser indisponível (CA 22) |
| `IEmailTransport` sempre tem tenant | `CatalogAlertSink` envia alerta de plataforma pelo mesmo transporte, sem tenant | Escopo de plataforma explícito (CA 10) |
| O e-mail do Proprietário está no catálogo | Não está: só existe no banco do tenant | Coluna `sandbox_owner_email` (CA 1) |
| O host da empresa de teste é informado à mão | Host livre permite domínio próprio e parecido com o de uma empresa real | Host fixo, não editável (CA 5) |

## Glossário
- **Empresa de teste:** tenant com `catalog.tenants.is_sandbox = true`. Mesmo binário, mesmo SaaS, banco próprio.
- **Empresa real:** todo tenant que não é de teste.
- **Barrada:** porta de efeito externo que **recusa** em empresa de teste (409 `live_only` na ação de pessoa; motivo gravado no job).
- **Credencial de teste / de produção:** o mesmo `client_id`, segredos `bqa_test_…` / `bqa_live_…`.

## Critérios de aceite

### Empresa de teste no catálogo
1. **[Segurança]** **Dado** a migration **aditiva** do catálogo, **então** `catalog.tenants` ganha `is_sandbox boolean not null default false` e `sandbox_owner_email varchar(320) null`, com as garantias **no banco**:
   - gatilho: `is_sandbox`, `key` e `db_name` **não mudam** depois do `INSERT`, para **todo** tenant (as propriedades já são `init` na entidade; o gatilho segura quem gravar por fora);
   - `CHECK`: `is_sandbox = (key LIKE 'sbx-%')`;
   - `CHECK`: `NOT is_sandbox OR db_name = 'tenant_' || replace(key, '-', '_')` (o nome do banco de uma empresa de teste é sempre derivado da chave; base da guarda da INT-12c);
   - `CHECK`: `NOT is_sandbox OR (NOT bank_production_allowed AND fiscal_environment_allowed = 'None' AND webhook_key IS NULL)`;
   - `CHECK`: `NOT is_sandbox OR sandbox_owner_email IS NOT NULL`.
   A migration **falha com mensagem clara** se já existir tenant com chave `sbx-…` (conferir os catálogos do SaaS e da Konebras antes do deploy). Nenhum tenant existente muda. As colunas do zerar e da cota são da INT-12c.
2. **[Segurança]** **Dado** o `ResolvedTenant`, **então** ganha `IsSandbox`, lido **só do catálogo** pelo `CatalogTenantResolver`. Nenhum cabeçalho, corpo, parâmetro, claim nem configuração de tenant decide se a empresa é de teste.
3. **[Segurança]** **Dado** a configuração `Platform:Sandbox:Enabled`, **então** o padrão é **`false`** e ela é ligada **só no SaaS** (I13). Desligada: a caixa "Empresa de teste" não aparece, `POST /platform/tenants` com `sandbox: true` responde 409 `sandbox_disabled`, a credencial de teste não autentica em lugar nenhum e as rotas `/integration/sandbox/*` respondem 404. Se existir empresa de teste no catálogo com a chave desligada, ela é tratada como **suspensa** (403) e um alerta de plataforma sai na subida. O ambiente dedicado (Konebras) não muda de comportamento.
4. **Dado** o super admin em **Plataforma → Tenants → Novo tenant**, **quando** marca **Empresa de teste**, **então**:
   - a chave ganha o prefixo fixo `sbx-` (o campo pede só o resto); chave sem o prefixo com a caixa marcada, ou com o prefixo sem a caixa, responde 422;
   - o plano e o perfil são fixos (plano `Sandbox`, perfil `services`, módulos da P9), o CNPJ não é pedido e a razão social vira "Empresa de teste — {nome}";
   - o e-mail do Proprietário é obrigatório, gravado em `sandbox_owner_email` e **auditado**;
   - o pedido exige o **2FA de novo** (`VerifyStepUpAsync`, ação `sandbox.provision`; P14), porque cria um Proprietário externo dentro do SaaS;
   - a linha nasce com `is_sandbox = true`; o módulo `partner_apps` é liberado por exceção manual (ADR 0046) na etapa Profile; a etapa nova **SandboxSeed** (depois de NewTenantDefaults) grava os dados de exemplo (CA 8).
   A CLI ganha `tenant provision --sandbox` (sem 2FA: quem roda a CLI já está no servidor).
5. **[Segurança] Host fixo (I5).** **Dado** uma empresa de teste, **então** o host é **`{chave}.{Platform:Sandbox:HostSuffix}`**, montado no servidor: o formulário mostra e **não deixa editar**, e a API ignora (422) qualquer `host` informado. Empresa de teste tem **um domínio só**: acrescentar domínio a ela responde 409 `live_only`. Em sentido contrário, host terminado em `HostSuffix` é **recusado para empresa real** (provisionamento e domínio adicional, 422 "Este endereço é reservado ao ambiente de teste."). Assim, pelo endereço já se sabe o tipo, e uma empresa de teste nunca recebe um domínio parecido com o de um cliente.
6. **Dado** o limite `Platform:Sandbox:MaxTenants` (padrão **20**; P8), **quando** o pedido passaria dele (contando empresas de teste em qualquer situação), **então** responde 409 `sandbox_limit_reached`. Contar e inserir acontecem na **mesma transação, sob `pg_advisory_xact_lock`** numa chave fixa, para dois pedidos ao mesmo tempo não passarem do teto.
7. **Dado** a lista e o detalhe de tenants, **então** a empresa de teste aparece com o chip **Teste**, a lista ganha o filtro "Tipo" (no servidor) e o detalhe ganha a aba **Ambiente de teste** (`?aba=teste`, só para empresa de teste): criada em, Proprietário (`sandbox_owner_email`), endereço (com **Copiar**), aplicativo liberado, endereços de convite aprovados (CA 14) e o texto "Para recomeçar do zero, crie outra empresa de teste e suspenda esta." (até a INT-12c). Próximo passo depois de provisionar: **Liberar um aplicativo para esta empresa**.

### Dados de exemplo
8. **Dado** a etapa SandboxSeed, **então** a empresa nasce com o que os semeadores padrão gravam mais o pacote de exemplo, um contrato novo `ISandboxSeedPackage` por módulo dono: identidade fictícia ("Empresa de Teste Ltda"), uma conta bancária "Conta de exemplo" **sem integração**, dois clientes pessoa jurídica ("Cliente Exemplo 1 Ltda" e "Cliente Exemplo 2 Ltda") e um item de serviço recorrente ("Serviço de exemplo (mensal)"). O pacote tem **versão**. A integração de banco simulada entra com a INT-12b, a conta de gateway com a BNK-04 e o mapa de contas com a INT-13.
9. **[Segurança/LGPD]** **Dado** o pacote, **então** não tem dado pessoal: nenhuma pessoa física; nomes com "Exemplo" ou "Teste"; e-mails só em `exemplo.invalid` (RFC 2606); telefones vazios; CNPJs de uma lista fixa sintética, **conferida uma vez contra a base pública antes do merge** (O3). Um teste roda o detector de dado pessoal da ADR 0058 §15 sobre tudo o que o pacote grava. **Se o PO aprovar a P7b:** em empresa de teste, cadastrar pessoa física (tela ou API) com CPF válido que **não está na lista de documentos de teste do guia** responde 422 `sandbox_test_document_required` ("No ambiente de teste, use um CPF da lista de documentos de teste.").

### Nada sai para fora
10. **[Segurança]** **Dado** uma empresa de teste, **então** toda saída está numa de duas listas, declaradas num lugar (`SandboxEffects`, a **política**) e conferidas em cada **ponto de decisão** abaixo (o seletor não é o único lugar: as portas decidem antes dele):

    | Saída | Onde decide | Em empresa de teste |
    |---|---|---|
    | Banco Inter (cobrança, extrato, webhook, teste de conexão) | `BankIntegrationService` (`InterAccountAsync`, `BankEffectGuard`/`EffectsAllowed`, `Open`) e `IInterApiClient` | **Barrada** |
    | EmissorFiscal (emitir, consultar, cancelar, certificado) | `FiscalEmitterAccess.CurrentAsync` e `EmissorFiscalHttpEmitter` | **Barrada** |
    | E-mail de negócio (SMTP) | `SendEmailJob` pela `IEmailSendGuard` | **Barrada** (CA 14) |
    | WhatsApp | `IWhatsAppSender` e módulo `conecta` | **Barrada** |
    | Provedores de IA (`IdentityInfrastructure.cs:167-169`) | o cliente de cada provedor | **Barrada** |
    | Webhooks de saída configurados pela própria empresa | cadastro e entrega | **Barrada** (fecha o O6) |
    | Importação fiscal de entrada e leitura de PDF | serviço e *worker* | **Desligadas** (P9) |
    | Consulta de CNPJ (`PublicDataHttp`) | cliente | **Permitida com limite próprio**: 10 por dia por empresa de teste (a cota do provedor é do IP do SaaS, compartilhada com as empresas reais) |
    | Índices do Banco Central | job de plataforma, sem tenant | Permitida (não é por tenant) |
    | E-mail de conta | `SendEmailJob` | Permitida com as travas do CA 14 |
    | Avisos ao aplicativo parceiro | `OutboundWebhookDelivery` | Permitida (CA 16) |

    **Falha fechada:** escopo de tenant sem tenant resolvido **recusa** a saída. O que é de plataforma tem escopo próprio e explícito: o `CatalogAlertSink` passa a usar `IPlatformEmailTransport` (I2), e não o transporte dos tenants; a ausência de tenant no transporte dos tenants continua recusando. `MariaDbSnapshotSource.cs:112` é da CLI de migração e fica isento, declarado.
11. **[Segurança] Banco barrado.** **Dado** uma empresa de teste, **então** emitir, cancelar, consultar boleto, registrar webhook, buscar extrato e testar conexão respondem **409 `live_only`** ("Cobrança pelo banco não existe no ambiente de teste ainda."), decididos em `BankEffectGuard` **pelo tipo da empresa, antes** do `Environment` e antes de `Open()` (nada é decifrado). Gravar ou trocar credencial do Inter responde 409 `live_only` ("Credencial real não é aceita no ambiente de teste."). `IInterApiClient` recusa antes de montar o *handler* de mTLS (segunda barreira). A tela de Banco Inter mostra o cartão somente leitura "Indisponível no ambiente de teste".
12. **[Segurança] Emissor barrado.** **Dado** uma empresa de teste, **então** `FiscalEmitterAccess.CurrentAsync` devolve a recusa `live_only` **antes** de olhar chave, situação, `fiscal_environment_allowed` e `BaseUrl`; `EmissorFiscalHttpEmitter` recusa (segunda barreira); gravar a chave do Emissor responde 409 `live_only`. **Certificado A1:** a recusa acontece **antes de o arquivo ser lido**. Como o *binding* de `IFormFile` lê o corpo antes dos filtros de rota, a recusa é um **middleware por caminho**, logo depois da resolução do tenant (lista fechada das rotas que recebem certificado ou credencial em `multipart`: A1 do fiscal e certificado do Inter). **Prova:** teste de integração envia o pedido com um corpo cujo *stream* conta os bytes lidos e lança se passar de zero; a resposta é 409 e o contador fica em zero.
13. **[Segurança]** **Dado** uma empresa de teste, **quando** o super admin tenta ligar `bank_production_allowed`, mudar `fiscal_environment_allowed` ou liberar o módulo `conecta`, **então** 409 `live_only` (e o `CHECK` do CA 1 segura os dois primeiros por fora da aplicação). `Tenant.AssignWebhookKey` recusa: os webhooks de entrada (Inter, Emissor) nunca resolvem uma empresa de teste (404).
14. **[Segurança] E-mail.** **Dado** uma empresa de teste, **então** o `SendEmailJob` só envia o e-mail que passa por uma guarda nova, `SandboxEmailGuard`, que **reusa o `IEmailSendGuard`** (o contrato ganha a forma "todos os modelos"): sai só o que é **de conta** (convite, recuperação de senha, avisos de segurança da conta; lista fechada em código) **e** cujo destinatário é **usuário daquela empresa** (conferido pelo Identity, por contrato; o BuildingBlocks não lê tabela de usuário). O resto fica `Skipped` com "Ambiente de teste: e-mail não enviado." Travas contra uso como canal de spam (I8):
    - convite só para e-mail do **mesmo domínio** do `sandbox_owner_email` ou do contato técnico do aplicativo liberado; se esse domínio é de webmail público (lista em código), só para o endereço exato;
    - outro endereço: 409 `sandbox_invite_needs_approval`; o super admin aprova até **3 endereços** por empresa, na aba Ambiente de teste, com 2FA;
    - o **nome digitado** por quem convida **não vai no corpo** do e-mail (texto fixo), e o assunto de todo e-mail de empresa de teste começa por **"[TESTE]"**;
    - no máximo **5 usuários** e **10 convites por dia** por empresa de teste (409 `sandbox_limit_reached`).
15. **Dado** os arquivos (anexos, PDFs, logos) de uma empresa de teste, **então** ficam **sob o prefixo do tenant** no armazenamento (conferir o `IFileStorage`; se já é assim, só o teste), com teto de **5 MB por arquivo** (`Platform:Sandbox:MaxUploadMb`). O backup exclui o prefixo (CA 31). Contar na cota e apagar a pasta são da INT-12c.
16. **Dado** os avisos de saída para o aplicativo parceiro, **então** saem para a URL de avisos do cadastro, com as guardas de hoje, e ganham o cabeçalho `BemAqui-Environment: test`. **Em empresa real o cabeçalho também passa a ir, com `live`:** é uma mudança **aditiva** no que as empresas reais (e o Conecta) recebem, declarada aqui; conferir que o receptor do Conecta ignora cabeçalho desconhecido. O corpo não muda.
17. **[Segurança]** **Dado** a suíte, **então** entram:
    - **integração (`SandboxEgressTests`)**: com os *handlers* HTTP do Inter, do Emissor e dos provedores de IA e o transporte SMTP trocados por falsos que falham se chamados, numa empresa de teste rodam emitir boleto, buscar extrato, emitir NF-e, enviar cobrança por e-mail, perguntar à IA, disparar webhook da empresa e os jobs recorrentes. Nenhum falso é chamado; cada ação devolve a recusa certa;
    - **arquitetura**: toda implementação das portas da tabela do CA 10 e todo `AddHttpClient`/`HttpClient` em `src/` tem de estar numa das listas ("barrada", "permitida com limite", "plataforma", "isenta"); o que aparecer fora falha o teste. Saída que não é HTTP (SMTP, `MySqlConnector`) não é achada por varredura: fica **listada à mão** no mesmo arquivo, com o motivo.

### O que a pessoa vê
18. **Dado** uma empresa de teste, **quando** qualquer tela abre (login, backoffice, PWA do operador, Painel da TV, portal), **então** mostra a faixa fixa, que não fecha: **"Ambiente de teste — nada aqui é real."** (P12), em tom de alerta por token de estado. O dado vem de `GET /api/v1/public/tenant-context` (`sandbox: true`) e de `/me/permissions`. O título da aba ganha "[TESTE]". Em empresa real o campo vem `false` e nada muda.
19. **Dado** **Configurações → Integrações → Aplicativos** numa empresa de teste, **então** a lista mostra o aplicativo **Em teste** ou **Em homologação** liberado para ela, com o chip **Em teste** (pendência D9 da INT-06b), e a página e o consentimento dizem "Conexão de teste: este aplicativo ainda não foi homologado." Em empresa real a regra da INT-06b não muda.

### Credencial e ambiente (ADR 0058 §18)
20. **[Segurança]** **Dado** `PartnerAppRules.AcceptedSecrets`, **então** passa a receber o tenant: em empresa de teste valem só os hashes de **teste**; em empresa real, só os de **produção**; sem tenant resolvido (ou com `Platform:Sandbox:Enabled` desligado, para teste), **nenhum**. Matriz 2 × 2 nos testes.
21. **[Segurança]** **Dado** a função nova `PartnerAppRules.AcceptedStatuses(tenant)`, **então** ela é a **fonte única** das situações que valem: empresa real → só Homologado; empresa de teste → Em teste, Em homologação e Homologado; sem tenant → nenhuma. `IsAvailable(app, tenant)` = situação em `AcceptedStatuses` **e** liberado para o tenant.
22. **[Segurança]** **Dado** os pontos que hoje comparam a situação, **então**:
    - `/oauth/token`, `Bind`, os dois pontos do consentimento e a entrega de avisos usam `IsAvailable`;
    - `PartnerAppAccess.IsVisibleAsync` usa `AcceptedStatuses(tenant)` **somando a regra que já existe**: Suspenso com conexão viva continua visível (D5 da INT-06b), nos dois tipos de empresa;
    - `OutboundWebhookDelivery.cs:234` e `OutboundWebhookMaintenance.cs:72/74` deixam de comparar `Homologated` direto;
    - **a varredura é só de comparações** (`== AppStatus.Homologated`, `is AppStatus.Homologated`, `switch` com esse caso) fora de `PartnerApps.cs` e do módulo Platform; atribuições não entram;
    - **o padrão que falha aberto é corrigido:** `AppDefinition.Status` deixa de ter `Homologated` como padrão (`AppDefinitions.cs:157`) e passa a exigir o valor; a definição do Conecta (`ConfiguredAppDefinitions.cs:76`) continua gravando `Homologated` de forma explícita. Definição sem situação não compila ou não carrega;
    - **em empresa de teste, `IsAvailable` recusa aplicativo de primeira parte de forma explícita** (o Conecta não depende de liberação por empresa; sem essa linha, ele autenticaria numa empresa de teste).
23. **[Segurança]** **Dado** o `/oauth/token` (e o `/oauth/revoke`), **quando** o segredo tem o prefixo do ambiente errado (`bqa_test_` em empresa real; `bqa_live_` em empresa de teste), **então** responde **401** `{"error":"invalid_client","error_description":…,"code":…}` com `code` `sandbox_only` ou `live_only`. A decisão é **só pelo prefixo do texto recebido, antes de qualquer comparação de hash** e sem olhar se o `client_id` existe: a resposta é igual para segredo certo, errado, `client_id` real ou inventado. Conta como falha de autenticação. Segredo sem prefixo conhecido segue o caminho normal.
24. **[Segurança]** **Dado** um token emitido numa empresa de teste, **quando** é apresentado a uma empresa real (ou o contrário), **então** 401 `invalid_token` (já é assim por construção; entra o teste).
25. **[Segurança]** **Dado** a aba **Empresas** do aplicativo (INT-11 CA 16), **então** `PartnerAppReleaseService` chama `CanRelease(situação, tenant.IsSandbox)`: empresa de teste aceita Em teste, Em homologação e Homologado; empresa real, só Homologado. **Uma empresa de teste aceita um aplicativo só** (I10, P5): liberar um segundo responde 409 `sandbox_app_limit` ("Esta empresa de teste já é usada por outro aplicativo. Crie outra empresa de teste."), conferido na mesma transação com trava na linha do tenant. A busca de empresa mostra o chip **Teste**.
26. **Dado** a aba **Credenciais** (INT-11 CA 15), **então** os textos viram "Vale só em empresa de teste." e "Vale só em empresa real.".

### Rota de simulação
27. **[Segurança]** **Dado** o grupo `/api/v1/integration/sandbox`, **quando** a requisição chega a uma empresa real (ou com o sandbox desligado), **então** responde **404** no `TenantResolutionMiddleware`, **logo depois de resolver o tenant e antes do 403 de tenant Suspenso e do 503 de Provisioning** (`TenantResolutionMiddleware.cs:101-121`) e antes de qualquer autenticação: empresa real ativa, suspensa ou em provisionamento respondem o mesmo 404. Segunda barreira: `SandboxGuard.Require()` na primeira linha do serviço. Um teste de varredura lista as rotas do host sob `/integration/sandbox` e confere o 404 em empresa real nos três estados, com token válido de Proprietário e de aplicativo.
28. **Dado** uma empresa de teste, **então** o grupo exige aplicativo (contrato `partner-finance-v1`, módulo `partner_apps`), `Idempotency-Key` nas escritas e `Cache-Control: no-store`; fica no documento OpenAPI com a etiqueta "Sandbox"; a varredura de escopos do contrato ignora o grupo.
29. **Dado** `POST /integration/sandbox/events` com `{ "type": "<tipo>" }`, **quando** o tipo está nos tipos de aviso do aplicativo e o escopo foi concedido, **então** o ERP enfileira **um aviso de exemplo** só para a inscrição do próprio aplicativo, pelo caminho de produção (assinatura, novas tentativas). Os ids são fictícios e o envelope leva `"sample": true`. Tipo fora da lista ou sem escopo: 403 `insufficient_scope`. Limite: 30 por minuto por conexão. Auditoria do tenant: `SandboxEventSent`, com a origem "Integração {aplicativo}".
30. **Dado** uma empresa de teste, **então** a API de integração usa limites próprios: `Integrations:AppRateLimit:SandboxReadsPerMinute` (**120**) e `SandboxWritesPerMinute` (**30**).

### Operação e padrão
31. **Dado** a operação, **então**:
    - os bancos de empresa de teste ficam **fora do backup**: `deploy/backup/backup.sh:50`, `deploy/saas/deploy.sh:75` e `scripts/deploy-saas.sh` passam a excluir `datname LIKE 'tenant\_sbx\_%'` (com o `\` escapando o `_`), e o prefixo de arquivos do CA 15;
    - o `TenantMigrationRunner` (`Cli/TenantMigrationRunner.cs:23`) migra **as empresas reais primeiro**, e a falha numa empresa de teste **não aborta** as reais (fica registrada e o deploy segue com alerta);
    - DNS e certificado do `HostSuffix` entram em `docs/operacao/` (O1).
32. **[Segurança]** **Dado** qualquer ação desta história na plataforma, **então** entra na auditoria do catálogo (`Entity = "Tenant"`, `Origin = "Plataforma"`): `TenantProvisionRequested` com `sandbox: true` e o e-mail do Proprietário, `SandboxInviteAddressApproved`. Sem segredo, hash nem código do 2FA.
33. **Dado** as rotas novas, **então** entram no `openapi.json`, o cliente Orval é regerado e as de plataforma são cobertas pela varredura da INT-11 (CA 25).

## Contrato da API

| Rota | Onde | 2FA |
|---|---|---|
| `POST /platform/tenants` (ganha `sandbox`, `totpCode`; `host` proibido com `sandbox`) | plataforma | sim, quando `sandbox` |
| `GET /platform/tenants` (ganha `kind`; a linha ganha `IsSandbox`) | plataforma | não |
| `GET /platform/tenants/{key}/sandbox` | plataforma; 404 se não for de teste | não |
| `POST /platform/tenants/{key}/sandbox/invite-addresses` (`email`, `totpCode`) | plataforma; 404 se não for de teste | sim |
| `POST /integration/sandbox/events` | aplicativo, só em empresa de teste | — |

**Erros novos (`code`)**: `sandbox_only`, `live_only`, `sandbox_disabled`, `sandbox_limit_reached`, `sandbox_app_limit`, `sandbox_invite_needs_approval`, `sandbox_test_document_required` (se a P7b for aprovada). Aditivos; entram no plano §4 na implementação. O contrato `integration-v1` não muda, fora o cabeçalho do CA 16.

## Regras de negócio e técnicas
- **Mesmo código, mesmo SaaS.** A empresa de teste é um tenant comum com a marca; o que a marca comanda está nos CA.
- **A marca só vem do catálogo** e as garantias fortes são do banco (CA 1).
- **Falha fechada** em tudo que decide por `IsSandbox`: sem tenant, não autentica e não chama saída.
- **Camadas.** `BuildingBlocks/Sandbox`: `SandboxEffects` (política e listas), `SandboxGuard`, `ISandboxSeedPackage`, `SandboxEmailGuard`. Cada módulo dono aplica a recusa no seu ponto de decisão. Platform não referencia Identity.
- **Migration:** só no catálogo, aditiva (duas colunas, gatilho, quatro `CHECK`). Nada em tenant.
- **Nome de parceiro não entra em `src/` nem em `Ajuda/`.** Sem cor literal.
- **Registro da decisão:** depois do OK do PO, adendo na ADR 0058 **§18** (marca imutável, host fixo, regra de credencial e de situação por tipo de empresa, resposta por prefixo, saídas barradas até os simuladores, um aplicativo por empresa de teste, sandbox desligado por padrão) e **§2** (aplicativo Em teste e Em homologação autentica só em empresa de teste). O adendo registra também que a **simulação de nota** citada no §18 não vira rota (INT-12b CA 12).

## Telas e estados
**Novo tenant:** caixa **Empresa de teste** com `<Dica texto="Para o desenvolvedor de um parceiro testar a integração. Nada sai para banco, prefeitura nem cliente. Não vira empresa real depois." />`; endereço somente leitura; campo do código do autenticador. Botão **Criar empresa de teste**, confirmação **"Empresa de teste criada"**.

**Aba Ambiente de teste:** carregando (esqueleto); erro ("Não foi possível carregar o ambiente de teste." · **Tentar de novo**); sem aplicativo ("Nenhum aplicativo usa esta empresa de teste." · **Liberar um aplicativo**).

**Empresa de teste (tenant):** faixa; cartões "Indisponível no ambiente de teste" em Banco Inter e em Fiscal → Integração; registro de e-mails com "Não enviado (ambiente de teste)".

**Propositivo:** depois de criar, **Liberar um aplicativo para esta empresa**; depois de liberar, "Envie ao contato técnico o endereço da empresa de teste e a credencial de teste." com **Copiar endereço** e **Escrever para o contato técnico** (`mailto:`, sem segredo).

## Ajuda
- `Ajuda/plataforma-empresa-de-teste.md` (nova; `rota: /plataforma/tenants/$key`, `aba: teste`, `modulo: plataforma`).
- Atualizar: ajuda de tenants da plataforma, `plataforma-aplicativo-parceiro-credenciais.md` e `-empresas.md`, `configuracoes-integracoes-aplicativos.md` e `-aplicativo.md`, a do Banco Inter e a da integração fiscal ("No ambiente de teste").
- `<Dica>` em "Empresa de teste" e "Indisponível no ambiente de teste".
- Conteúdo para o guia (INT-16): cabeçalho `BemAqui-Environment`, limites, códigos de erro, **"nunca envie dado real ao ambiente de teste"**.

## Benchmark (piso de mercado)
Sem pesquisa nova (não conferido nas telas atuais): Stripe (chave de teste com prefixo, dados isolados), Mercado Pago (credenciais e usuários de teste), Asaas (sandbox com webhooks e pagamento simulado), QuickBooks Online (empresa de sandbox antes das chaves de produção). **O piso completo (simular pagamento e limpar dados) só se cumpre com a INT-12b e a INT-12c.** Nesta história: credencial separada por prefixo, empresa de teste com dados de exemplo e faixa visível. **Acima:** separação garantida no catálogo, nenhuma credencial real aceita, host reservado. **Abaixo, de propósito:** sandbox criado pelo próprio parceiro (API-01).

## O que muda (arquivos)
**BuildingBlocks:** `Tenancy/TenantResolution.cs`; `Sandbox/` (novo); `Integration/PartnerApps.cs` (`AcceptedSecrets`, `AcceptedStatuses`, `IsAvailable`, prefixo); `Integration/AppDefinitions.cs` (padrão da situação); `Integration/IntegrationApi.cs` (grupo do sandbox); `Webhooks/OutboundWebhookDelivery.cs`, `OutboundWebhookMaintenance.cs` e o cadastro de webhooks da empresa; `Email/` (`IEmailSendGuard` global, `IPlatformEmailTransport`); `Lookups/PublicDataHttp.cs` (limite).
**Platform:** `Domain/CatalogEntities.cs`; migration e `CatalogNotifySql`; `CatalogTenantResolver`; `Provisioning/` (`ProvisionRequest.Sandbox`, etapa SandboxSeed); `TenantAdminService`; `TenantModuleService`; `PartnerAppReleaseService`; `Infrastructure/Alerts/CatalogAlertSink.cs`; endpoints.
**Identity:** `OAuthTokenService`, `AppTokenAuthenticator`, `OAuthAuthorizeService`, `PartnerAppAccess`, `ConfiguredAppDefinitions`; convites; clientes de IA.
**Finance:** `BankIntegrationService`, `InterApiClient` (recusas). **Fiscal:** `FiscalEmitterAccess`, `EmissorFiscalHttpEmitter`, serviços de integração (recusas). **Parties, Catálogo/Comercial, Configurações:** pacote de exemplo.
**Host:** `TenantResolutionMiddleware` (404 e middleware do certificado); `AuthRateLimiting.cs`; opções `Platform:Sandbox`. **CLI e deploy:** `TenantMigrationRunner`, scripts de backup e deploy.
**Web:** faixa nos layouts; formulário, chip, filtro e aba da plataforma; cartões "Indisponível"; chip Em teste; cliente regerado.
**Testes existentes que mudam de asserção (declarado):** os da INT-06a-2 CA 11 e da INT-11 que esperam "credencial de teste não autentica em lugar nenhum" passam a esperar "não autentica em empresa real". As suítes do Conecta passam sem asserção alterada.

## Segurança (resumo para a revisão)
| Risco | Controle | CA |
|---|---|---|
| Empresa de teste virar real (ou o contrário) | Marca, chave e nome do banco imutáveis; `CHECK` | 1 |
| Marca forjada pelo pedido | Só do catálogo | 2 |
| Sandbox ligado onde não devia | Desligado por padrão; ligado só no SaaS | 3 |
| Host de teste imitando cliente, ou cliente em host de teste | Host fixo, um domínio, sufixo reservado | 5 |
| Credencial de teste alcançar dado real | `AcceptedSecrets` por tipo de empresa; sem tenant, nenhuma | 20 |
| Aplicativo não homologado em empresa real; definição sem situação | `AcceptedStatuses`; padrão corrigido; primeira parte recusada em teste | 21, 22 |
| Resposta de ambiente errado como oráculo | Só pelo prefixo, antes do hash | 23 |
| Certificado ou chave real num ambiente de terceiros | Recusa por middleware, antes de ler o corpo | 11, 12 |
| Saída esquecida (IA, webhook da empresa, alerta de plataforma) | Listas completas; teste de arquitetura; escopo de plataforma explícito | 10, 17 |
| Cota de CNPJ do IP do SaaS consumida por teste | Limite próprio | 10 |
| Convite como spam ou *phishing* | Domínio do contato, aprovação, texto fixo, "[TESTE]", tetos | 14 |
| Dois parceiros vendo os dados um do outro | Um aplicativo por empresa de teste | 25 |
| Rota de simulação em produção | 404 antes de 403/503 e da autenticação; guarda; varredura | 27 |
| Corrida no teto de empresas | Trava consultiva | 6 |
| Dado pessoal real no sandbox | Pacote sem PF; CPF só da lista (P7b); fora do backup | 9, 31 |
| Migration de teste derrubar deploy das reais | Reais primeiro; falha em teste não aborta | 31 |

## Plano de testes
Sem repetir teste de padrão. Rodar `--filter-class "*Sandbox*"` e as classes de `PartnerApp`, `OAuth` e `PlatformAuth` tocadas. **Um Docker por vez.**

**Integração:** gatilho e `CHECK` por SQL direto (CA 1); provisionar (marca, host fixo, e-mail gravado, módulos, pacote, detector limpo, 2FA, teto com dois pedidos simultâneos); host com o sufixo recusado para empresa real; sandbox desligado (CA 3); matriz 2 × 2 da credencial; resposta por prefixo igual nos quatro casos; token cruzado; `AcceptedStatuses` por tipo, Suspenso com conexão viva continua visível, primeira parte recusada em teste; liberação e trava de um aplicativo; `SandboxEgressTests` e cada recusa (CA 11 a 13), inclusive o corpo do certificado não lido; e-mail (convite sai, cobrança não, domínio, aprovação, tetos, assunto); webhooks da empresa barrados; limite de CNPJ; rota `events` e varredura do 404 nos três estados; limite de taxa.
**Unidade:** `AcceptedSecrets`, `AcceptedStatuses`, `IsAvailable`, prefixo (tabelas inteiras, inclusive sem tenant); `SandboxEffects` falhando fechado; regra de domínio do convite.
**Arquitetura:** listas de saídas (CA 17); varredura das comparações de situação (CA 22); varredura das rotas do sandbox (CA 27).
**Vitest:** faixa em cada layout; formulário com a caixa; aba; chip Em teste; cartões "Indisponível".
**Sem E2E** (INT-99). Sem teste de carga.

## Decisões técnicas tomadas

| # | Dúvida | Decisão | Por quê |
|---|---|---|---|
| T1 | Como um tenant vira de teste | `is_sandbox` no catálogo, imutável, amarrado à chave e ao nome do banco por `CHECK` | A garantia não depende do código da aplicação |
| T2 | Onde decidir cada saída | Política num lugar (`SandboxEffects`) e recusa em cada ponto de decisão listado, mais a recusa no adaptador | As portas decidem antes de qualquer seletor (B1) |
| T5 | Situação do aplicativo no sandbox | `AcceptedStatuses(tenant)` | Uma fonte para autenticar, entregar e listar |
| T6 | Resposta de ambiente errado | 401 `invalid_client` com `code`, só pelo prefixo | RFC 6749 §5.2 (o backlog dizia 403); sem oráculo |
| T7 | 404 das rotas de simulação | No middleware, antes do 403/503 e da autenticação | A rota "não existe" em empresa real, em qualquer situação |
| T11 | Contrato das rotas de simulação | Dentro do `partner-finance-v1`, etiqueta "Sandbox" | Sem contrato novo |
| T13 | Banco e emissor no M1 | Barrados; simulador na INT-12b | O simulador só tem valor com as rotas de título; antes disso é superfície sem uso |
| T14 | Recusa do certificado | Middleware por caminho | O *binding* lê o corpo antes dos filtros |

(T3, T4, T8, T9 e T10 da primeira versão foram para a INT-12b e a INT-12c.)

## Decisões do PO

**Decididas em 03/12/2026: o PO aprovou todas as recomendações.**

| # | Dúvida | Recomendação | Se decidir o contrário |
|---|---|---|---|
| **P1** | Dividir a INT-12 | **Em três:** 12a (fecha o M1), 12b (com a INT-08a) e 12c (zerar, cota e fila, com ADR e revisão próprias) | Uma história só: sai do M1, fecha no M3 e leva código de `DROP DATABASE` para a mesma revisão |
| **P3** | E-mail na empresa de teste | **Só de conta, para usuário da empresa**, com as travas do CA 14 | Nenhum e-mail: senha do Proprietário criada por fora |
| **P4** | Quem é o Proprietário | **O desenvolvedor do parceiro** | Alguém do BemAqui: o parceiro não testa o consentimento sozinho |
| **P5** | Empresa de teste compartilhada? | **Não: trava dura de um aplicativo por empresa de teste** (409). Invertida na revisão (I10): com aviso apenas, dois parceiros veriam os dados um do outro | Só aviso |
| **P6** | Aplicativo Homologado usa o sandbox | **Sim** | Só Em teste e Em homologação |
| **P7** | Dados de exemplo sem pessoa física | **Sim** | Semear um cliente PF fictício |
| **P7b** | CPF no ambiente de teste (I11) | **Só CPF da lista de documentos de teste do guia**; outro CPF válido → 422 `sandbox_test_document_required`. É o único controle técnico contra dado pessoal real no sandbox | Sem trava: só guia e termo |
| **P8** | Tetos | **20 empresas, 120 leituras e 30 escritas por minuto, 5 usuários, 10 convites por dia, 5 MB por arquivo, 10 consultas de CNPJ por dia** | Ajustar |
| **P9** | Módulos e recursos | **Só o que o contrato financeiro usa** (terceiros, comercial/projetos, financeiro, fiscal, assinaturas, configurações, `partner_apps`). **Desligados (I4):** importação fiscal de entrada, leitura de PDF, IA ("Pergunte ao BemAqui"), webhooks da empresa, `conecta`, PDV, produção, estoque, RH | Plano completo: mais superfície e mais custo para um terceiro |
| **P10** | Empresa de teste parada; uso como ERP gratuito | **Termo de parceiro proíbe uso real e alerta de inatividade na INT-15**; suspensão manual agora | Suspensão automática depois de 90 dias |
| **P12** | Texto da faixa | **"Ambiente de teste — nada aqui é real."** (com a INT-12b: "Boleto, nota e e-mail são simulados.") | Ajustar |
| **P13** | Sufixo de host | **`sandbox.<domínio do SaaS>`**, com DNS e certificado curinga (O1) | Sem alternativa segura: host livre foi descartado (I5) |
| **P14** | 2FA ao criar empresa de teste (era T12, "não") | **Sim**: cria um Proprietário externo no SaaS e manda e-mail | Sem 2FA, como o provisionamento de hoje |
| **P15** | Webhooks de saída configurados pela empresa de teste (era O6) | **Barrar** | Permitir com as guardas de hoje |

## Pontos abertos
- **O1 — domínio, DNS e certificado** do sufixo (pendência do John). Sem isso a história não vai para produção: o host fixo depende dele.
- **O3 — CNPJ sintético:** conferir a lista contra a base pública antes do merge.
- **O4 — dado pessoal real mandado pelo parceiro:** a P7b cobre CPF; nome, e-mail e telefone dependem do guia e do termo de parceiro (que ainda não existe).
- **O9 — `provisioner` é membro de todo role de tenant** (`PostgresTenantDatabaseAdmin.cs:43`): achado da revisão que existe **hoje**, fora desta história; tratado na INT-12c (B3), com proposta de story própria para as empresas reais ([FND-17](FND-17-role-de-provisionamento-restrito.md), Rascunho).

## Fora do escopo
- Simuladores, marca d'água e rotas `pay`, `overdue` e `statement-lines` (INT-12b).
- Zerar, cota de dados e fila própria (INT-12c).
- Sandbox criado pelo parceiro (API-01); guia (INT-16); checklist (INT-17); saúde (INT-15); termo de parceiro; E2E (INT-99).

## Change Log
- 03/12/2026: **achados da revisão de segurança corrigidos** (continua Em revisão). O sandbox roda na mesma VPS da produção do SaaS e será aberto a parceiros externos:
  - **I1:** e-mail de empresa de teste montado só com a lista fechada de chaves por modelo (`SandboxEmailGuard.SandboxModelKeys`: link e datas) e o nome fixo da empresa; nome do convidado, de quem convida e da empresa não saem pelo SMTP.
  - **I2:** o teto de 10 convites por dia conta **envios** (e-mails `invite` enfileirados no dia, `EmailLogReader.CountSinceAsync`): criar e reenviar consomem.
  - **I3:** cota por empresa de teste: total de arquivos (`Platform:Sandbox:MaxStorageMb`, 200 MB, 409 `sandbox_quota_exceeded`; o arquivo gerado pelo sistema conta, mas não é recusado) e escritas na API de integração por dia UTC (`IntegrationWritesPerDay`, 5.000, 429 `sandbox_quota_exceeded`, middleware depois do limite por minuto; só aplicativo autenticado consome). Sem alerta de disco na stack: comandos de conferência em `docs/operacao/ambiente-de-teste.md`.
  - **M1:** avisos de saída recusam na empresa de teste também quando a inscrição é do Conecta, de aplicativo de primeira parte ou de aplicativo desconhecido; teste pelo HTTP real com o módulo forçado no catálogo.
  - **M2:** convite parte do endereço exato (Proprietário, contato técnico, aprovado); domínio inteiro só o do contato técnico, nunca webmail (lista ampliada). Ajuda e tela atualizadas.
  - **M3:** gatilho de domínio recusa trocar `tenant_id`, host do sufixo reservado em empresa real e host da empresa de teste fora de `{chave}.{sufixo}`; o sufixo fica em `catalog.sandbox_settings` (gravado pelo provisionamento, dentro da trava consultiva). `tenant promote` recusa host do sufixo. Ajuste na própria migration `SandboxTenants` (não está na main).
  - **M4:** guia do parceiro (plano da API, base do INT-16): o ambiente se deduz pela conexão e pelo segredo; o corpo assinado do aviso de empresa de teste leva `"environment": "test"` (aditivo; empresa real não muda, sem o campo = `live`).
  - **M5:** exceção de módulo numa empresa de teste só dentro do plano do ambiente de teste e do `partner_apps`.
  - **M6:** a guarda devolve uma prova selada (`SandboxEmailClearance`, HMAC de chave aleatória do processo, presa a tenant, destinatário e modelo); o SMTP confere a prova em vez da marca booleana.
  - **M7:** ADR 0058 (adendo): tetos diários em memória são por processo.
  - **M8:** trocar segredo de webhook em empresa de teste responde 409 `live_only`; a tela fiscal abre sem tentar criar a chave de webhook; a chave nunca nasce para empresa de teste e a `SandboxRefusedException` que chega à rota vira 409 `live_only` (handler novo).
  - **M9:** plano "Sandbox" criado pela migration com id fixo (`Plan.SandboxId`), achado só pelo id; módulos alinhados dentro da trava consultiva.
  - **Testes:** concorrência do teto de empresas de teste e de "um aplicativo por empresa" (dois super admins em paralelo); `SandboxEgressTests` com falsos que registram e falham se chamados (Emissor, IA, handler mTLS do Inter, SMTP) e os jobs recorrentes de banco, nota, e-mail, WhatsApp e avisos.
- 03/12/2026: **implementada (Em revisão)**, branch `feat/int-12a-sandbox`. Decisões tomadas na implementação (a opção mais segura quando a história e o código divergiam):
  - Endereços aprovados para convite em tabela nova do catálogo (`catalog.sandbox_invite_addresses`); gatilho extra garante domínio único e host fixo da empresa de teste (além dos `CHECK` do CA 1).
  - Aviso de exemplo marcado pelo prefixo `sample:` no `resource` guardado (sem migration de tenant); o corpo sai sem o prefixo e com `"sample": true` no fim.
  - Teto de empresas de teste conferido no endpoint e de novo sob `pg_advisory_xact_lock` no registro; um aplicativo por empresa de teste com `SELECT … FOR UPDATE` na linha do tenant.
  - Plano fixo da empresa de teste inclui `dashboard` e `identity` além da lista da P9 (sem eles a empresa não abre). Trocar o plano e liberar o `conecta` numa empresa de teste respondem 409 `live_only`.
  - Barreira da IA no `HttpAiProvider` (todos os provedores); cota diária de CNPJ/CEP em memória por processo.
  - E-mail: transporte dividido — o SMTP dos tenants exige o tenant do e-mail (falha fechada) e o alerta da plataforma usa `IPlatformEmailTransport`.
  - Middleware de certificado recusa toda escrita sob `/settings/integrations/inter` e `/fiscal/settings/certificate` (não só as rotas multipart), antes de ler o corpo.
  - Webhooks da empresa: `Update`, `Rotate` e `Test` do lado da empresa recusam na empresa de teste.
  - SaaS: `Platform__Sandbox__Enabled` entra no compose como `${SANDBOX_ENABLED:-false}` (liga no `.env` depois do vhost `*.sandbox`), `HostSuffix` `sandbox.bemaquiapp.com.br`; detalhes em `docs/operacao/ambiente-de-teste.md`.
  - `/oauth/token` e `/oauth/revoke`: a recusa pelo prefixo vem antes até do gate de módulo de aplicativo (empresa de teste sem aplicativo liberado responde `live_only`, não 403), conforme "antes de qualquer comparação" do CA 23.
  - A varredura de saída do CA 17 ignora socket Unix local (IPC) e lista à mão o antivírus interno (ClamAV, isento) e o connect do handler dos avisos.
  - Front: a caixa "Empresa de teste" aparece sempre (o front não sabe se o sandbox está ligado; desligado, o servidor responde 409 `sandbox_disabled`); o sufixo do endereço não é exposto ("Montado pelo sistema").
  - Detector de dado pessoal da ADR 0058 §15 ainda não existe: o teste de integração aplica um detector simples (CPF válido, e-mail fora de `exemplo.invalid`, telefone) sobre o que o pacote grava.
- 03/12/2026: PO aprovou todas as recomendações.
- 03/12/2026: **revisão adversarial incorporada** (continua Rascunho, aguardando revisão). A história única foi dividida em três (I14). Nesta parte:
  - **B1:** `SandboxEffects` deixa de ser "o único lugar"; os pontos de decisão ficam listados e banco e emissor são **barrados** aqui (simulador na 12b). **B2/B3 (parte da 12a):** coluna `sandbox_owner_email`; `CHECK` do nome do banco e gatilho de `key` e `db_name`.
  - **I2:** `IPlatformEmailTransport` para o `CatalogAlertSink`. **I3:** listas completas (IA, CNPJ com limite, CLI isenta, SMTP e `MySqlConnector` à mão); webhooks da empresa barrados (O6 fechado). **I4:** prefixo e teto de arquivos; importação fiscal, leitura de PDF e IA desligadas. **I5:** host fixo e sufixo reservado. **I6:** `AcceptedStatuses`, Suspenso com conexão viva preservado, varredura só de comparações, padrão `Homologated` corrigido, primeira parte recusada em teste. **I8:** travas do convite. **I10:** um aplicativo por empresa de teste. **I11:** CPF só da lista (P7b). **I13:** `Platform:Sandbox:Enabled` desligado por padrão.
  - **Menores:** 404 antes do 403/503; `IEmailSendGuard` reusado; cabeçalho `live` declarado como mudança aditiva e "única saída de rede" retirado; trava consultiva no teto; scripts de backup nomeados e ordem do `TenantMigrationRunner`; recusa do certificado por middleware com prova; 2FA ao criar (P14).
- 03/12/2026: criada como história única (Rascunho), a partir do backlog, da ADR 0058 §18 e do código da main fed11618.
