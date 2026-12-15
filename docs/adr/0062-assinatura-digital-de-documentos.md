# ADR 0062 — Assinatura digital de documentos: motor próprio em níveis, com porta para provedor externo

| Campo | Valor |
|---|---|
| Status | **Proposta (12/12/2026).** Aguarda as decisões do PO em [perguntas-po.md](../assinatura/perguntas-po.md). Nada desta ADR é implementado antes de ela ser aceita |
| Contexto de produto | [Plano](../assinatura/00-plano.md) (benchmark, base legal, modelo de dados, fluxos e backlog SIG) |
| Altera | **ADR 0040 §4** ("Sem link de aceite sem login. Assinatura eletrônica com validade jurídica fica fora"): passa a existir assinatura por link, sem login, só dentro do módulo `signature`. **ADR 0009** (rotas anônimas): adendo com as rotas da página do signatário e da verificação pública. **ADR 0041** (WhatsApp): adendo com o modelo de aviso de assinatura. **ADR 0018/0037** (LGPD): adendo com a retenção das evidências |
| Não altera | ADR 0056 ("assinatura" no sentido de plano mensal, módulo `subscriptions`). O nome do módulo novo na tela é **"Assinatura de documentos"**, para os dois não se confundirem |

## Contexto

O PO pediu um módulo, ligável por cliente, para assinar os documentos que o ERP gera (orçamento, contrato, aditivo, OS, termo de aceite, pedido de compra, romaneio e outros) e documentos externos enviados em PDF, com ou sem vínculo a projeto e derivados.

O que existe hoje (inventário de 12/12/2026, no plano §2):

- Todos os PDFs saem de um ponto único (`IPdfRenderer`, QuestPDF). Vários já trazem **linhas em branco para assinar** (`PdfDocumentFrame.Signature`).
- "Assinado" hoje é uma **data digitada** (`Contract.SignedAt`) ou um **PDF escaneado anexado à mão** (contrato assinado, termo de entrega, termo da folha paralela).
- Há anexos com SHA-256 e antivírus (ClamAV, falha fechada), token opaco guardado só como hash, rate limit por política, e-mail por fila, WhatsApp pelo Conecta, avisos de saída assinados, numeração por tenant e auditoria.
- Não há assinatura de PDF (PAdES), carimbo do tempo, fluxo com vários signatários nem página pública com token.

Regra do PO: nunca propor menos que os concorrentes. O piso de mercado (plano §3) é: vários signatários com ordem e papéis, autenticação por código (e-mail, SMS ou WhatsApp), lembretes e prazo, trilha de auditoria, página de assinaturas no PDF com verificação pública, modelos, API e avisos (webhooks), e opção de certificado ICP-Brasil.

Base legal (plano §4): entre particulares vale o art. 10 §2º da MP 2.200-2/2001 (meio de comprovação de autoria e integridade admitido pelas partes); o certificado ICP-Brasil dá a presunção do §1º. A Lei 14.063/2020 dá os nomes (simples, avançada, qualificada) e rege a relação com o poder público.

## Opções consideradas

| Opção | A favor | Contra |
|---|---|---|
| **A. Só provedor externo** (Clicksign, ZapSign, D4Sign, Autentique) atrás de `IDocumentSigner` | Menor esforço; selfie, biometria e ICP-Brasil prontos; a responsabilidade jurídica do "provedor de assinatura" é de terceiro | A solução deixa de funcionar sozinha (contraria a regra do hub: cada solução funciona sozinha); custo por documento em toda assinatura; dado pessoal do signatário sai para um terceiro (operador novo na LGPD); o cliente precisa de conta e contrato com o provedor; a página do signatário não tem a marca do tenant nos planos de entrada |
| **B. Só motor próprio** (simples e avançada, com trilha, hash, código por e-mail ou WhatsApp e PDF com manifesto) | Funciona sozinha, sem custo por documento, com a marca do tenant, e o documento não sai do ambiente | Assinatura qualificada (ICP-Brasil do signatário), selfie com documento e biometria são caros de fazer e manter; a plataforma passa a ser o "provedor de assinatura" e responde pela integridade |
| **C. Os dois, em níveis** (recomendada) | Cobre o caso comum sem custo e sem terceiro, e deixa o nível alto para quem precisa; a porta `IDocumentSigner` nasce junto, então o provedor externo entra sem refazer o módulo | Duas implementações para manter; a tela precisa explicar os níveis sem confundir |

## Decisão (proposta)

### 1. Módulo e acesso
- Módulo novo `signature`, nome **"Assinatura de documentos"**, área **Comercial**, projeto próprio `src/Modules/Signature` nas cinco camadas, esquema `signature` no banco do tenant.
- Entra no `ModuleCatalog` e nos **quatro perfis** (a entrada em `factory` depende de decisão explícita do PO, pergunta 2). Fica **fora dos planos já gravados**: quem não contratou vê o módulo com cadeado; a liberação é pelo plano ou por exceção manual (pergunta 3).
- Ações: `view`, `create`, `edit`, `delete` e as específicas `cancel` (cancelar envelope enviado), `sign_as_company` (assinar como representante da empresa; entra em `TwoFactorActions`) e `view_all` (ver envelopes de outros usuários). Detalhe no plano §9.
- Ver um envelope exige `signature.view` **e** a permissão de leitura do documento de origem (mesma ideia do `AttachmentOwnerRules.ReadAction`): quem não vê holerite não vê o envelope do holerite.

### 2. Níveis de assinatura
| Nível | Nome na tela | Como identifica o signatário | Quem executa | Entrega |
|---|---|---|---|---|
| 1 | **Simples** | Link de uso pessoal + nome e e-mail | Motor próprio | 1 |
| 2 | **Avançada** (padrão) | Link + **código de uso único** por e-mail ou WhatsApp + CPF confirmado; usuário interno assina logado, com 2FA no ato | Motor próprio | 1 |
| 3 | **Avançada com reforço** | Nível 2 + selfie com documento ou biometria | Provedor externo (`IDocumentSigner`) | 3 |
| 4 | **Qualificada (ICP-Brasil)** | Certificado digital do signatário (nuvem ou A1) | Provedor externo; motor próprio só depois do spike SIG-22 | 3 |

- O nível é escolhido por envelope, com o padrão vindo das Configurações do módulo e do modelo do documento.
- A tela diz, em linguagem simples, onde cada nível serve e avisa quando o documento pede forma especial (imóvel, ato perante órgão público): nesses casos a recomendação é o nível 4.

### 3. Motor próprio (níveis 1 e 2)
- **Congelamento:** ao enviar, o PDF é gerado uma vez, guardado como anexo de sistema (`AttachmentService.StoreGeneratedAsync`, SHA-256, antivírus) e nunca mais regerado. O signatário assina **aqueles bytes**.
- **Trilha de evidências só de inclusão**, com encadeamento por hash (cada evento guarda o hash do anterior): criado, enviado, aberto, código enviado, código conferido, assinado, recusado, lembrete, signatário trocado, cancelado, expirado, concluído, baixado. Cada evento leva data e hora em UTC, IP, agente do navegador e o hash do documento.
- **PDF final:** o documento original, sem alteração, seguido da **página de assinaturas (manifesto)** com signatários, papéis, datas, método de autenticação, IP, hash SHA-256 do original, código de verificação e QR code. O arquivo final recebe um **selo digital da plataforma** (assinatura PAdES do arquivo com o certificado da BemAqui), que prova que ninguém mexeu nele depois de concluído. O certificado do selo é decidido na pergunta 6.
- **Carimbo do tempo:** a hora do servidor (UTC, NTP) vale na Entrega 1. Carimbo de Autoridade de Carimbo do Tempo ICP-Brasil (RFC 3161) é opcional na Entrega 3 (SIG-24), porque o preço não é público e precisa de cotação.
- **Biblioteca de PDF:** a geração continua no QuestPDF. Juntar o manifesto a um PDF externo e aplicar o selo exige biblioteca nova; a escolha sai do spike SIG-00, só com licença permissiva (nada de licença comercial ou AGPL, como na regra do MediatR). O PDF externo é sempre tratado no **worker isolado** da ADR 0043 (sem rede), nunca no processo do Host.

### 4. Porta para provedor externo
- `IDocumentSigner` em `Signature.Application`, no padrão do `IFiscalEmitter`: `CreateAsync(envelope)`, `CancelAsync`, `ResendAsync`, `GetStatusAsync`, `DownloadSignedAsync`, mais o validador de webhook do provedor (ADR 0031).
- O motor próprio é a primeira implementação (`NativeDocumentSigner`). O envelope guarda `provider` e `provider_envelope_id`; o resto do módulo (lista, vínculos, efeitos, avisos) não sabe quem assinou.
- Credencial do provedor por tenant, cifrada (`SecretKind` novo), informada só pela tela, com 2FA.
- O primeiro provedor é escolhido na pergunta 7, depois de cotação: os preços de API achados no benchmark divergem entre fontes.

### 5. ICP-Brasil
- **Signatário com certificado em nuvem** (BirdID, VIDaaS, SafeID, NeoID): pelo provedor externo na Entrega 3. Fazer no motor próprio exige credenciamento como aplicação junto a cada prestador; fica para depois do spike.
- **Certificado A1 da empresa** (a empresa assina os próprios documentos): o ERP hoje não guarda A1 para assinar documento (o do Fiscal vai para o cofre do EmissorFiscal). A proposta é **não guardar** na Entrega 1 e 2; a empresa assina no nível 2 com `sign_as_company`. Guardar o A1 cifrado para assinatura qualificada da empresa é a pergunta 8.
- **A3** (cartão ou token): não funciona em página web sem programa instalado. Fica fora; quem tem A3 usa o certificado em nuvem.

### 6. Página do signatário (rotas anônimas)
- Página do front `/assinar` (pública, sem dado até a sessão existir), com o token no **fragmento** (`/assinar#<token>`), como o Painel da TV (ADR 0030). O token não vai para log de servidor nem para cabeçalho `Referer`.
- `POST /api/v1/public/signing/session` troca o token por um cookie de sessão curto (`__Host-bq_sig`, 30 minutos, só para aquele signatário e envelope). Tempo e mensagem uniformes para token inválido, expirado ou de envelope cancelado.
- Token: `OpaqueToken` de 32 bytes, **só o hash no banco**, um por signatário, válido até o prazo do envelope, invalidado ao assinar, recusar, trocar o signatário ou cancelar. Reenviar gera token novo e mata o anterior.
- Rotas do signatário, todas com o esquema `Signing` (cookie), nunca usuário: ver o documento, pedir o código, conferir o código, assinar, recusar, baixar o final. Rate limit próprio por IP, por token e por envelope; o código tem 6 dígitos, 10 minutos e 5 tentativas.
- `GET /api/v1/public/signing/verify/{codigo}` e `POST /api/v1/public/signing/verify` (confere o hash calculado **no navegador**, sem enviar o arquivo): devolvem só situação, datas, quantidade de signatários e nomes mascarados.
- O link é montado por `TenantLinks` (host primário do catálogo), nunca pelo `Host` da requisição.
- WhatsApp: o link de WhatsApp não pode levar token (`WhatsAppRules.IsSafeLinkPath`). O convite por WhatsApp leva o signatário a `/assinar/c/{localizador}` (identificador não secreto) e a página exige o **código enviado ao mesmo número**. Detalhe no plano §7.5.

### 7. Documento do ERP: versão e invalidação
- Cada módulo dono de documento registra um `ISignableDocument` (no BuildingBlocks, como o `AddAttachmentOwner`): descreve o documento, gera o PDF congelado, devolve a **chave de revisão** atual e sugere os signatários.
- Se a chave de revisão muda depois do envio (orçamento revisado, pedido alterado), o envelope em andamento é **invalidado** (vai a `Cancelled`, motivo `DocumentChanged`), os signatários são avisados e a tela oferece "Enviar a nova versão". Envelope **concluído** nunca é invalidado: fica como "assinado na revisão N" e a tela mostra que existe revisão mais nova.

### 8. Efeitos no ERP
- O módulo publica `EnvelopeCompleted`, `EnvelopeRefused`, `EnvelopeExpired` e `EnvelopeCancelled` em `Signature.Contracts`, sem dado pessoal.
- Os módulos donos **só propõem**: "Assinado por todos. Aprovar orçamento?" com a data da assinatura preenchida. Aprovar, ativar, concluir aceite e tudo que tem efeito financeiro, fiscal ou de estoque continua pedindo a confirmação de quem tem a permissão (e 2FA, onde já é exigido). Tabela no plano §8.

### 9. Avisos e integração
- E-mail pelo `IEmailSender` (fila), com modelos novos. WhatsApp pelo Conecta, quando o tenant tem; sem o Conecta, tudo funciona por e-mail.
- Avisos de saída novos no catálogo v1: `signature_envelope.sent`, `.signed`, `.completed`, `.refused`, `.expired`, `.cancelled`, sem nome, documento nem e-mail no `data`.
- Jobs do Hangfire (lembrete, expiração, limpeza) sempre com `tenantId`.

### 10. LGPD e guarda
- Dados do signatário (nome, e-mail, telefone, CPF, IP, agente do navegador e, no nível 3, selfie) são tratados por **execução de contrato e exercício regular de direitos** (LGPD art. 7º, V e VI); para a selfie (dado biométrico, sensível) vale o art. 11, II, "d" e "g". Geolocalização **não é coletada** na Entrega 1 (pergunta 10).
- A página do signatário mostra o aviso de privacidade antes de assinar.
- Retenção: o documento assinado e a trilha seguem o prazo do documento de origem; para documento externo sem vínculo, o padrão proposto é 10 anos depois da conclusão (prazo geral de prescrição do Código Civil, art. 205), configurável (pergunta 11). Envelope não concluído (cancelado, expirado, recusado) tem as evidências reduzidas depois de 1 ano.
- CPF do signatário mascarado na tela e nos PDFs (`***.456.789-**`), inteiro só na trilha e para quem tem `signature.view_all`.

## Consequências
- Módulo novo com ADR 0009 (lista versionada de rotas anônimas), ADR 0040, ADR 0041 e ADR 0018/0037 recebendo adendos na story que implementa cada parte.
- A BemAqui passa a ser provedor de assinatura nos níveis 1 e 2: precisa de termo de uso do serviço de assinatura e de política de guarda de evidências, revistos por advogado antes da Entrega 1 ir para produção (risco R-1 do plano).
- O anexo manual "Contrato assinado" continua existindo: quem assina no papel segue como hoje.
- A Konebras não percebe nada enquanto o módulo não for liberado para ela: os botões "Enviar para assinatura" não aparecem com o módulo desligado.
- Backlog: 29 stories em três entregas (plano §12), para depois dos Marketplaces.

## Alternativas rejeitadas
- **Assinar dentro do Portal do cliente (ADR 0040), com login:** o signatário de um contrato muitas vezes não é contato cadastrado (testemunha, fiador, representante do fornecedor). Exigir conta derruba a taxa de assinatura. O portal vira **mais um caminho** (SIG-25), não o único.
- **Desenho de rubrica como prova:** o desenho na tela não prova autoria. Fica como elemento visual opcional, nunca como método de autenticação.
- **Guardar o A1 do signatário externo:** risco alto e sem necessidade; o certificado em nuvem resolve.
