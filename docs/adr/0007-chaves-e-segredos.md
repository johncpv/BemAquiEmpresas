# ADR 0007: Chaves e segredos

- Status: Aceito em 16/10/2026. Revisado em 17/10/2026 após a revisão de segurança da FND-11.
- Origem: revisão pré-Fase 0, §2.2. Este era o achado mais grave: perder o key ring torna ilegíveis as conexões de todos os tenants.

## Decisão

### Key ring
- O key ring do Data Protection fica persistido no banco de catálogo (`PersistKeysToDbContext`, tabela `security.data_protection_keys`).
- Cada chave do key ring é cifrada com um certificado X.509 (`ProtectKeysWithCertificate`), que precisa de chave privada e de RSA com pelo menos 3072 bits. O Host valida isso na subida.
- O certificado chega à api como um arquivo de secret montado: `/run/secrets/dp-cert.pfx`, modo 0400, dono = uid da app.
- A senha do certificado fica em outro arquivo de secret (`DataProtection:CertificatePasswordFile`), nunca em variável de ambiente.
- Rotação automática a cada 90 dias. As chaves antigas continuam decifrando.
- **Não revogar chaves nem trocar o certificado** até existir o job de recifração (FND-10b). O procedimento está em `docs/operacao/segredos-e-chaves.md`.
- O certificado de desenvolvimento só é gerado com opt-in (`GenerateDevelopmentCertificate`), em `Development` e fora de container.

### Cópia offline
- O `.pfx` e a senha ficam no cofre de senhas do PO, fora da VPS e fora do backup dos bancos.
- O backup do catálogo inclui o key ring, cifrado. Sem o certificado, esse backup não decifra nada.

### Fail fast
O Host recusa subir nestes casos:
- key ring inacessível;
- key ring sem chave ativa quando `AllowKeyRingCreation=false`;
- chave que não decifra com o certificado;
- certificado ausente ou inválido.

Com a flag de criação ligada, toda subida registra um aviso.

### Propósito por tenant e por tipo
- Formato: `CreateProtector("bemaqui", "platform" | "tenant:{id sem hífens}", "<tipo>", "v1")`.
- Os nomes dos tipos são fixos e não dependem do nome do enum: `connection`, `smtp`, `totp`, `ai-key`. Na Fase 5 entram `inter-credentials`, `inter-certificate` e `fiscal-certificate`.
- Um teste golden trava essas cadeias.
- Um ciphertext copiado de um tenant para outro não decifra.

### Segredos write-only
- Os segredos nunca voltam numa resposta. A tela mostra só "configurado em dd/mm/aaaa".
- O tipo `Secret` reforça isso:
  - `ToString()` devolve `***`;
  - o conversor JSON lança exceção se tentarem serializar o valor e recusa receber `***`;
  - a comparação é feita em tempo constante.
- Os segredos só são decifrados no momento do uso.
- O Serilog mascara todo `Secret`. A redação de `Authorization`, cookies e tokens entra junto com o request logging (FND-12).

### Teste de restauração mensal
Restaurar o catálogo e um tenant numa máquina limpa, com o certificado offline, e decifrar um segredo.

## Consequências
- A FND-11 implementa o key ring, os protetores e a máscara.
- A FND-10b implementa a montagem dos secrets no compose, a trilha separada do backup do key ring, a lista de certificados antigos e o job de recifração.
- A criação inicial do key ring passa a ser um passo explícito do provisionamento na FND-03a. A flag de subida fica só para o primeiro ambiente.

## Adendo 21/10/2026 (revisão pré-Fases 4 a 8, decisões D3, D12, D13 e D17 do PO): segredos das integrações
- **Tipos novos de segredo** (`SecretKind`, BuildingBlocks), com propósito fixo e o teste golden atualizado:
  - `WebhookSecret` → `webhook-secret`: segredo de assinatura de webhook por provedor e tenant (FND-16, ADR 0031), com o anterior guardado durante a sobreposição de 24 h;
  - `FiscalApiKey` → `fiscal-api-key`: chave do BemAqui no EmissorFiscal, sem o escopo `admin` (FIS-01, ADR 0027);
  - `WhatsAppCredentials` → `whatsapp-credentials`: credenciais do parceiro (BSP) da API oficial do WhatsApp por tenant (WPP-01, ADR 0041).
- **Inter por conta bancária:** os propósitos `inter-credentials` e `inter-certificate` (já previstos acima) passam a ser cifrados **por integração de conta** (`finance.bank_integrations`, BNK-01a, ADR 0032), não por tenant: cada conta tem o seu client id/secret e o seu certificado mTLS; a cadeia do propósito ganha o id da integração depois do tipo (`"tenant:{id}", "inter-credentials", "{integrationId}", "v1"`), travada no teste golden.
- **Certificado A1 fora do BemAqui:** o propósito `fiscal-certificate` **não é usado**. O A1 fica só no cofre do EmissorFiscal (ADR 0027 §3); o BemAqui guarda só validade, titular, CNPJ e thumbprint, e repassa o `.pfx` ao Emissor sem gravá-lo em disco, log, auditoria ou `IFileStorage`.
- **Token do webhook do Inter** não é segredo cifrado: só o hash fica guardado (ADR 0031 §6), como os tokens opacos da ADR 0011.
- Todos seguem as regras de segredo só de escrita desta ADR (nunca voltam numa resposta, `Secret` mascarado, canário no log) e a ADR 0042 (telas de Configurações com "configurado em dd/mm/aaaa").

## Adendo de 26/11/2026: segredo dos avisos de saída (ADR 0053)
- **Tipo novo** `SecretKind.OutboundWebhookSecret` → `outbound-webhook-secret`: segredo de assinatura HMAC dos avisos de saída (INT-02), por inscrição (o id da inscrição entra na cadeia do propósito), com o anterior guardado durante a sobreposição de 24 h. Propósito separado do `webhook-secret` da entrada; teste golden atualizado.
- O segredo do cliente do Conecta é **por ambiente** (arquivo de secret, só o SHA-256 no ERP), não por tenant. Detalhes na [ADR 0053](0053-aplicativos-conectados.md).

## Adendo de 04/12/2026: tokens das contas de canal de venda (MKT-00b1, ADR 0060)
- **Tipos novos** `SecretKind.MarketplaceToken` → `marketplace-token` (escopo do tenant; item = id da conta para os tokens de acesso e de renovação, e id do `oauth_state` para o verificador do PKCE) e `SecretKind.MarketplaceAppCredentials` → `marketplace-app-credentials` (escopo da plataforma; item = id do aplicativo do canal em `catalog.marketplace_apps`). Teste golden atualizado e teste de que um texto cifrado não abre com outra conta, outro tenant ou outro tipo.
- **Renovação com propósito próprio (revisão de segurança, 04/12/2026):** o token de renovação usa `SecretKind.MarketplaceRefreshToken` → `marketplace-refresh-token` (escopo do tenant; item = id da conta), distinto do `marketplace-token` do acesso, para um cifrado não valer no lugar do outro. `marketplaces.channel_account_tokens.refresh_cipher` entra no `SecretColumns` com o tipo novo. Sem dado gravado antes da mudança, não houve migração de dados.
- **Uma peça só decifra:** no módulo Canais de venda, só o `ChannelTokenStore` usa `ISecretProtector` e lê o segredo do aplicativo; o conector recebe autenticadores, nunca o texto (teste de arquitetura). Na plataforma, só o cadastro do aplicativo cifra e só o leitor de credencial decifra.
- **Recifragem:** as colunas `marketplaces.channel_account_tokens.access_cipher`, `refresh_cipher`, `marketplaces.oauth_states.pkce_verifier_cipher` e `catalog.marketplace_apps.credentials_cipher` entram no `SecretColumns` (esta última com o propósito novo `PlatformItem`, escopo de plataforma com item).
- O `state` e o cookie de início nunca são guardados: só o SHA-256. Token, código, `state`, verificador e segredo do aplicativo não vão a log, evento, auditoria, e-mail nem resposta (teste de canário).
