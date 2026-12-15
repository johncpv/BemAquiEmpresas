# Assinatura digital de documentos — plano

- **Data:** 12/12/2026 · **Status:** proposta, só planejamento (nenhum código) · **Início:** depois dos Marketplaces
- **Decisão técnica:** [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · **Dúvidas para o PO:** [perguntas-po.md](perguntas-po.md) · **Stories:** `docs/stories/SIG-*.md`
- **Premissas:** este plano segue a recomendação de cada pergunta ao PO, marcada como **[premissa Pn]**. Se a resposta for outra, o trecho marcado muda.

> **Decisões do PO de 13/12/2026:** sem provedor externo e sem gov.br. O motor próprio faz a assinatura simples e a avançada (padrão), com selo e-CNPJ no PDF final. Os níveis 3 e 4, o provedor externo, a assinatura ICP-Brasil e a selfie (SIG-21 a 23) ficam como opção futura. Respostas completas em [perguntas-po.md](perguntas-po.md).

## 1. Resumo

O ERP já gera mais de 30 PDFs, e vários têm linha em branco para assinar. Hoje o cliente imprime, assina, escaneia e alguém anexa. O módulo **Assinatura de documentos** (`signature`) troca isso por um envelope: o usuário escolhe o documento (do ERP ou um PDF de fora), indica quem assina e em que ordem, e cada pessoa assina por um link, sem criar conta. O ERP guarda o PDF assinado com a página de assinaturas, a trilha de evidências e um código de verificação pública.

Recomendação: **motor próprio para a assinatura simples e a avançada** (o caso de quase todo documento entre empresas), **com uma porta (`IDocumentSigner`) para provedor externo** nos níveis que pedem selfie, biometria ou certificado ICP-Brasil. O módulo funciona sozinho, sem custo por documento, e não fica abaixo dos concorrentes no que é piso de mercado.

Atenção ao nome: no sistema, "Assinaturas" já é o módulo de **planos mensais** (`subscriptions`, ADR 0056). O módulo novo aparece como **"Assinatura de documentos"**, com rota `/app/assinatura-de-documentos` **[premissa P1]**.

## 2. O que o ERP gera hoje

Inventário de 12/12/2026 em `src/`. "Guardado" quer dizer que o PDF vira anexo com SHA-256 e antivírus; "gerado" quer dizer que sai na hora, a cada pedido.

| Documento | Módulo | Gerador | Guardado? | Linha de assinatura hoje | Entra na entrega |
|---|---|---|---|---|---|
| Orçamento | Commercial | `QuoteDocumentService` | Os dois (POST guarda) | Não tem | 1 |
| Contrato | Commercial | `ContractDocumentService` | Gerado | Contratante e Contratada; data digitada (`SignedAt`) | 1 |
| Aditivo | Commercial | `AmendmentPdfDocument` | Gerado | Tem | 1 |
| Termo de aceite do projeto de serviço | Commercial | `AcceptanceTermService` | Guardado | Nome, cargo, data; Cliente e Contratada | 2 |
| OS de instalação | Production | `InstallationDocumentService` | Gerado | Instalador e Responsável pela empresa | 2 |
| Termo de aceite técnico da instalação | Production | `AcceptanceTermPdfDocument` | Gerado | Quem aceita pelo cliente e instalador | 2 |
| Romaneio | Production | `ShipmentPdfDocument` | Guardado na confirmação | Expedido por e Recebido por | 2 |
| Inspeção de qualidade | Production | `QualityInspectionDocumentService` | Gerado | Inspetor | 2 |
| Não conformidade | Production | `NonConformityDocumentService` | Gerado | Não tem | 2 |
| Pedido de compra | Purchasing | `PurchaseOrderDispatchService` | Guardado no envio | Não tem | 2 |
| Cotação ao fornecedor | Purchasing | `RfqRequestPdfDocument` | Gerado | Fornecedor | fora (resposta de cotação não é contrato) |
| OS de manutenção | Assets | `MaintenanceOrderPdfDocument` | Gerado | Executado por e Conferido por | 2 |
| Pedido de venda | Sales | **não existe PDF do pedido** (só a lista de separação) | — | — | 2 (cria o PDF, SIG-14) |
| Espelho de ponto | HR | `TimesheetPdf` | Guardado | Funcionário | 2 |
| Holerite | HR | `PayslipDocumentService` | Guardado | Não tem | 2 (recibo) |
| Aviso de férias | HR | `VacationNoticePdfDocument` | Gerado | "Ciente" | 2 |
| Termo de rescisão | HR | `TerminationTermPdfDocument` | Gerado | Não tem | 2 |
| Termo da folha paralela | HR | `PayrollParallelTermDocument` | Assinado escaneado | Contadora e Proprietário; **o ERP exige o assinado antes de aceitar** | 2 |
| Ordem de pagamento, requisição, ajuste, inventário, recebimento, BOM, fechamento de caixa | vários | vários | Gerado | Vistos internos | fora na primeira versão (visto interno já é a aprovação do sistema) |
| DRE, extrato, conciliação, DANFE, boleto, etiqueta | vários | vários | — | Não | fora (não são documentos de assinar) |

Peças prontas que o módulo reusa: `IPdfRenderer` e `PdfDocumentFrame`; `DocumentTermsHandler` (termos congelados); `AttachmentService` (hash, ClamAV, limite de 25 MB, allowlist por conteúdo); worker isolado de leitura de PDF (ADR 0043); `OpaqueToken`; `TenantLinks`; rate limit por política; `IEmailSender`; `IWhatsAppSender` (Conecta); catálogo de avisos de saída; `IEventPublisher` (outbox); `INumberSequence`; `IAuditable`; `PdfQr` (QRCoder).

O que não existe e este plano cria: assinatura do arquivo PDF, vários signatários com ordem, página pública com token, versão assinada imutável, verificação pública.

## 3. Benchmark de mercado

**Como ler esta seção.** A pesquisa foi feita na web em 12/12/2026 e ficou incompleta: as páginas de preço da Clicksign e da TOTVS não abriram. Cada dado tem a marca **[V]** (lido na página do fornecedor), **[T]** (comparativo de terceiros, a confirmar) ou **[C]** (conhecimento geral, não conferido nesta pesquisa). **Os preços não devem ser usados em proposta comercial sem cotação.** A cotação é tarefa da SIG-00.

### 3.1 Por fornecedor

| Item | Clicksign | ZapSign | D4Sign | DocuSign | Autentique | Adobe Acrobat Sign |
|---|---|---|---|---|---|---|
| Tipos | Simples, avançada, qualificada [C]; lote, link, WhatsApp [C] | Simples e avançada [C]; qualificada como recurso pago [V/T] | Simples, avançada, qualificada [C] | Simples e avançada [C]; ICP-Brasil por parceiros [C] | Sem certificado e com certificado ICP-Brasil [T] | Simples e avançada [C] |
| Validação do signatário | 16 métodos: código por e-mail, SMS e WhatsApp, biometria facial, selfie com documento, certificado ICP-Brasil, Pix, IP [V] | Selfie e documento, código por e-mail ou link [V]; WhatsApp [T] | Certificado ICP-Brasil, WhatsApp, Pix, selfie, gov.br [T] | E-mail, SMS, código de acesso, documento por complemento [C] | E-mail, SMS e WhatsApp [V]; biometria por créditos [V] | E-mail e telefone [C] |
| Ordem e papéis | Sequencial e paralela; parte, testemunha, aprovador, cópia [C] | [C] | Grupos de assinatura na API [V] | Roteamento e papéis [C] | [C] | [C] |
| Lembretes | Automáticos [C] | Sim, desde o plano de entrada [V] | Reenvio pela API [V] | Sim [C] | Lembretes de assinatura e vencimento [V] | Sim [C] |
| Prazo | Data limite [C] | [C] | não achado | Sim [C] | Sim (plano pago) [V] | Sim [C] |
| Trilha | Log com IP, data e método [C] | Log de auditoria em tempo real [V] | [C] | Certificado de conclusão [C] | [C] | [C] |
| Manifesto e carimbo | Página de assinaturas e verificação [C] | Carimbo do tempo no plano mais alto [V] | [C] | [C] | [C] | [C] |
| API e avisos | API nos planos [T]; marca própria nos planos altos [V] | REST, ambiente de teste gratuito, webhooks [V] | Ambiente de teste, webhook por documento ou cofre [V] | API e webhooks [C] | GraphQL, ambiente de teste, webhooks, 60 req/min [V] | API e webhooks [C] |
| Preço | R$ 39 a 135/mês; excedente R$ 3,00 a 6,90 por documento [T] | US$ 9 a 29/mês (20 a 80 documentos) [V]; API com excedente de US$ 0,54 a 0,60 por documento [V] | R$ 39,90 a 79,90/mês [T] | A partir de R$ 45/mês [V] | Grátis até 10/mês; R$ 99/mês ilimitado; API por ação: R$ 0,06 por documento, R$ 0,12 por WhatsApp, R$ 0,16 por SMS [V] | Sob consulta [V] |

### 3.2 ERPs
- **TOTVS Assinatura Eletrônica:** produto próprio, cobrado por envelope, plano de entrada em torno de R$ 33,90/mês [V, trecho de busca]; envelope com vários documentos de até 10 MB [V].
- **Omie e Conta Azul:** não foi achada assinatura nativa; a integração é por terceiros (Pluga) com Clicksign e ZapSign [V].
- **Bling, Sankhya, Senior:** nada achado.

Leitura: nos ERPs para pequena empresa, assinatura **nativa, com vínculo ao documento e efeito no fluxo** é rara. É onde o BemAqui pode ficar acima do mercado.

### 3.3 Piso de mercado e o que o plano entrega

| Recurso de mercado | No plano | Entrega |
|---|---|---|
| Vários signatários, ordem sequencial ou paralela | Sim | 1 |
| Papéis: parte, testemunha, aprovador, cópia | Sim | 1 |
| Código por e-mail | Sim | 1 |
| Código e envio por WhatsApp | Sim, pelo Conecta | 2 |
| SMS | Não (WhatsApp cobre; SMS entra pelo provedor externo, se pedido) | — |
| Lembretes automáticos e prazo | Sim, configuráveis | 1 |
| Recusa com motivo, troca de signatário, reenvio | Sim | 1 |
| Trilha de auditoria | Sim, encadeada por hash | 1 |
| Página de assinaturas no PDF, QR code e verificação pública | Sim | 1 |
| Documento externo (upload de PDF) | Sim | 1 |
| Modelos e envio em lote | Sim | 2 |
| API e avisos (webhooks) | Sim, pelo contrato de integração v1 | 2 |
| Marca do cliente na página e no e-mail | Sim, de saída (os concorrentes cobram por isso) | 1 |
| Selfie com documento e biometria | Sim, por provedor externo | 3 |
| Certificado ICP-Brasil | Sim, por provedor externo | 3 |
| Carimbo do tempo de autoridade | Sim, opcional | 3 |
| Vínculo com orçamento, contrato, OS, projeto e próximo passo sugerido | Sim (acima do mercado) | 1 e 2 |
| Posicionar campos de assinatura dentro da página do PDF | **Não na primeira versão**: a assinatura fica na página de assinaturas, como o padrão da Clicksign. Fica registrado como diferença (pergunta 12) | — |
| Assinatura presencial no aparelho do atendente | Sim, com o código no celular do signatário | 2 (SIG-16) |

## 4. Base legal no Brasil

Resumo para decisão de produto, **não é parecer jurídico**. O termo de uso do serviço e a página do signatário precisam de revisão de advogado antes da produção (risco R-1).

| Norma | O que diz | Efeito no produto |
|---|---|---|
| **MP 2.200-2/2001, art. 10 §1º** [V] | Declarações em documento assinado com certificado ICP-Brasil presumem-se verdadeiras em relação aos signatários | É a assinatura **qualificada**: maior força, inverte o ônus da prova |
| **MP 2.200-2/2001, art. 10 §2º** [V] | Não impede outro meio de comprovar autoria e integridade, inclusive certificado não ICP-Brasil, desde que **admitido pelas partes** ou aceito por quem recebe o documento | É a base da assinatura simples e avançada entre particulares. O documento e a página do signatário levam a **cláusula de aceite do meio eletrônico** |
| **Lei 14.063/2020, art. 4º** [V] | Define: **simples** (identifica o signatário), **avançada** (certificado não ICP-Brasil ou outro meio de autoria e integridade admitido pelas partes, ligado ao signatário de forma unívoca, sob controle dele, e que detecta alteração posterior) e **qualificada** (certificado ICP-Brasil) | Dá os nomes dos níveis. O motor próprio com código de uso único, CPF, trilha e hash mira a **avançada** |
| **Lei 14.063/2020, art. 2º e 5º** [V] | A lei rege a relação com o **poder público**; não se aplica entre particulares. Exige a qualificada, entre outros, na **transferência e registro de imóveis** e em atos de autoridades | A tela avisa: documento para órgão público ou cartório pode pedir a qualificada |
| **CPC, art. 784 §4º (Lei 14.620/2023)** [V, redação a conferir no texto oficial] | Em título executivo constituído por meio eletrônico, vale qualquer modalidade de assinatura eletrônica prevista em lei, **dispensadas as testemunhas** quando a integridade é conferida por provedor de assinatura | Contrato assinado no módulo pode valer como título executivo sem testemunhas. O papel "testemunha" continua existindo para quem quiser |
| **Código Civil, art. 107** [C] | A validade da declaração de vontade não depende de forma especial, salvo quando a lei exigir | Regra geral: contrato comercial pode ser eletrônico |
| **Código Civil, art. 108** [C] | Escritura pública para negócios com imóveis acima de 30 salários mínimos | Fora do alcance do módulo |
| **Código Civil, art. 219 e 225; CPC, art. 411 e 441** [C] | Presunção de veracidade em relação aos signatários; reprodução eletrônica como prova; documento eletrônico admitido conforme a lei | Sustentam a força de prova da trilha |
| **Verificador do ITI (validar.iti.gov.br)** [V] | Confere só assinaturas com certificado ICP-Brasil (PAdES, CAdES, XAdES, DOC-ICP-15) | Assinatura simples e avançada **não aparece como válida** lá. A ajuda explica e aponta a verificação pública do BemAqui |

**Onde cada nível vale (linguagem da tela):**
- **Simples:** aceite de baixo risco entre quem já se conhece: recebimento de romaneio, ciência de aviso, OS interna.
- **Avançada (padrão):** orçamento, contrato, aditivo, termo de aceite, pedido de compra. É o que o mercado usa para contrato comercial.
- **Qualificada (ICP-Brasil):** quando a outra parte ou um órgão exige certificado digital, ou quando o risco de contestação é alto.

**LGPD dos signatários**

| Dado | Para quê | Base legal | Tratamento |
|---|---|---|---|
| Nome, e-mail, telefone | Convidar e identificar | Execução de contrato (art. 7º, V) | `[PersonalData]`, mascarado na auditoria |
| CPF | Ligar a assinatura à pessoa | Execução de contrato e exercício regular de direitos (art. 7º, V e VI) | Mascarado na tela e no PDF; inteiro só na trilha |
| IP e agente do navegador | Evidência de autoria | Exercício regular de direitos (art. 7º, VI) | Só na trilha |
| Geolocalização | Evidência adicional | Precisaria de consentimento no navegador | **Não coletar** na Entrega 1 **[premissa P10]** |
| Selfie e biometria | Reforço de identidade | Dado sensível: art. 11, II, "d" e "g" (prevenção à fraude) | Só no nível 3, pelo provedor; o ERP guarda o resultado, não a imagem |

- A página do signatário mostra o aviso de privacidade (quem é o controlador, o que é coletado, por quanto tempo) antes de assinar.
- O tenant é o **controlador**; a BemAqui é **operadora**; o provedor externo, quando usado, é suboperador e entra no registro de operadores.
- Pedido do titular (ADR 0037): a exportação inclui os envelopes em que a pessoa é signatária; a eliminação não apaga evidência de documento vigente (guarda para exercício de direitos), e a tela explica isso.

**Guarda:** documento assinado e trilha seguem o prazo do documento de origem (fiscal e contábil: 5 anos após o exercício, ADR 0018; trabalhista: prazo do RH). Documento externo sem vínculo: 10 anos após a conclusão, configurável **[premissa P11]**. Documento com movimento nunca é apagado, só cancelado.

## 5. Arquitetura

Decisão completa na [ADR 0062](../adr/0062-assinatura-digital-de-documentos.md). Em resumo:

```
                 ┌──────────────── Signature (módulo novo) ────────────────┐
 Módulos donos   │  Envelope · Documento congelado · Signatários · Trilha  │
 (Commercial,    │                                                          │
  Production,    │   IDocumentSigner ──┬── NativeDocumentSigner (níveis 1 e 2)
  Purchasing…)   │                     └── Provedor externo (níveis 3 e 4)  │
   │  registram  │                                                          │
   └─ISignableDocument (PDF congelado, chave de revisão, signatários sugeridos)
                 │  publica: EnvelopeCompleted / Refused / Expired / Cancelled
   ◄─────────────┘  (os donos só PROPÕEM o próximo passo)
```

- **Níveis:** 1 Simples e 2 Avançada no motor próprio; 3 Avançada com reforço e 4 Qualificada pelo provedor externo.
- **Por que os dois:** o motor próprio mantém a solução funcionando sozinha, sem custo por documento e com o documento dentro do ambiente; o provedor cobre o que é caro de construir (biometria, ICP-Brasil).
- **Custo do motor próprio:** a BemAqui vira provedor de assinatura e responde pela integridade. Por isso a trilha encadeada, o selo digital no arquivo final e a revisão jurídica.
- **Biblioteca de PDF:** decidida no spike SIG-00, só com licença permissiva.

## 6. Modelo de dados

Esquema `signature`, no banco do tenant. Ids `Guid` v7, datas `timestamptz` em UTC, `IAuditable` nas entidades editáveis, trilha só de inclusão. Nenhuma tabela de outro módulo é lida: os vínculos guardam tipo e id, e os dados vêm pelos contratos.

| Tabela | Campos principais | Observações |
|---|---|---|
| `envelopes` | `number` (ASD-2026-0001), `title`, `status`, `level` (Simple, Advanced, AdvancedPlus, Qualified), `order_mode` (Parallel, Sequential), `deadline_at`, `reminder_every_days`, `message`, `origin` (ErpDocument, Upload), `provider`, `provider_envelope_id`, `verification_code`, `created_by`, `sent_at`, `completed_at`, `closed_reason`, `template_id`, `version` | Número pelo `INumberSequence` (prefixo novo `ASD`). `verification_code` único, 16 caracteres, sem ambiguidade visual |
| `envelope_documents` | `envelope_id`, `position`, `source_type`, `source_id`, `source_revision_key`, `file_name`, `page_count`, `original_attachment_id`, `original_sha256`, `signed_attachment_id`, `signed_sha256` | Um envelope pode ter vários documentos (piso de mercado). O original nunca muda; o assinado é outro anexo |
| `envelope_links` | `envelope_id`, `owner_type`, `owner_id`, `is_primary` | Vínculo polimórfico: projeto, orçamento, contrato, aditivo, OS, pedido de venda, pedido de compra, romaneio, terceiro, funcionário. Índice por (`owner_type`, `owner_id`) para a aba "Assinaturas" de cada documento |
| `signers` | `envelope_id`, `order_group`, `role` (Party, Witness, Approver, Copy), `kind` (InternalUser, PartyContact, External), `user_id`, `party_id`, `contact_id`, `name`, `email`, `phone`, `cpf`, `auth_methods`, `status` (Pending, Notified, Viewed, Signed, Refused, Replaced), `token_hash`, `locator`, `token_expires_at`, `signed_at`, `refusal_reason`, `replaced_by_id` | `name`, `email`, `phone`, `cpf` com `[PersonalData]`. Só o hash do token. `locator` é o identificador não secreto do convite por WhatsApp |
| `signer_codes` | `signer_id`, `channel` (Email, WhatsApp), `code_hash`, `expires_at`, `attempts`, `consumed_at` | Código de 6 dígitos, 10 minutos, 5 tentativas |
| `signature_events` | `envelope_id`, `signer_id`, `sequence`, `type`, `occurred_at`, `ip`, `user_agent`, `document_sha256`, `data` (json), `previous_hash`, `hash` | Só de inclusão (sem `UPDATE` nem `DELETE` para o papel da aplicação). `hash` = SHA-256 do evento mais o `previous_hash` |
| `signer_sessions` | `signer_id`, `session_hash`, `expires_at`, `ip`, `revoked_at` | Sessão curta da página pública |
| `envelope_templates` | `name`, `document_type`, `level`, `order_mode`, `deadline_days`, `reminder_every_days`, `signer_roles` (json), `message`, `is_active` | Soft delete |
| `signature_settings` | nível padrão, prazo padrão, lembrete padrão, métodos exigidos, texto de privacidade, retenção, provedor externo e referência do segredo | Uma linha por tenant; segredo cifrado (`SecretKind` novo) |
| `envelope_usage` | `envelope_id`, `period` (date), `kind` (Native, Provider), `documents`, `signers`, `whatsapp_messages` | Base da medição mensal **[premissa P4]**: medir desde a Entrega 1, cobrar só quando o PO definir |

Documento externo enviado: é um `envelope_documents` com `source_type = Upload` e o anexo com dono `SignatureEnvelope` (registrado por `AddAttachmentOwner`: só PDF, até 25 MB, `CheckFile` que recusa PDF cifrado ou com conteúdo ativo).

## 7. Fluxos e estados

### 7.1 Envelope

```
Rascunho ──enviar──► Enviado ──1ª assinatura──► Parcialmente assinado ──última──► Concluído
   │                    │                              │
   └─excluir            ├─recusa de uma parte────────► Recusado
                        ├─prazo vencido──────────────► Expirado
                        ├─cancelar (signature.cancel)► Cancelado
                        └─documento mudou────────────► Cancelado (motivo: documento alterado)
```

- `Concluído`, `Recusado`, `Expirado` e `Cancelado` são finais. De qualquer final, "Enviar de novo" cria **outro envelope** a partir do mesmo documento (o anterior fica no histórico).
- Recusa de **testemunha** ou de **cópia** não encerra: testemunha pode ser trocada; cópia não assina.
- Ordem sequencial: o grupo seguinte só é avisado quando o anterior inteiro assinou.

### 7.2 Signatário
`Pendente → Avisado → Visualizou → Assinou` · `Recusou` · `Substituído` (o token do antigo morre na hora).

### 7.3 Congelamento e versão
1. Ao enviar, o módulo pede ao dono (`ISignableDocument`) o PDF e a chave de revisão. O PDF é guardado como anexo de sistema e o hash entra no envelope.
2. O signatário vê e assina aquele arquivo. O ERP nunca regera o PDF de um envelope enviado.
3. Se o documento do ERP muda (revisão nova do orçamento, pedido alterado), o dono publica o evento de mudança e o módulo também confere a chave de revisão quando o signatário abre o link. Envelope em andamento vai a `Cancelado` com motivo "documento alterado", os signatários recebem o aviso e a tela do documento mostra "A versão enviada para assinatura mudou. Enviar a nova versão".
4. Envelope concluído não é tocado: a tela mostra "Assinado na revisão 2. Existe a revisão 3, ainda sem assinatura."

Exemplo: o orçamento ORC-2026-0042 revisão 2 é enviado ao cliente na segunda. Na terça o vendedor muda o prazo de entrega e cria a revisão 3. O envelope ASD-2026-0017 é cancelado na hora, o cliente recebe "O documento foi atualizado; você receberá um novo link" e o vendedor vê o botão "Enviar a revisão 3 para assinatura", com os mesmos signatários já preenchidos.

### 7.4 Página do signatário (sem login)
1. O e-mail traz o link `https://<host do tenant>/assinar#<token>`.
2. A página troca o token por uma sessão de 30 minutos (cookie `__Host-bq_sig`).
3. Mostra a marca do tenant, quem enviou, o documento (visualizador próprio, sem baixar antes) e o aviso de privacidade.
4. "Assinar": confirma nome e CPF, marca o aceite do meio eletrônico, pede o código (e-mail ou WhatsApp), digita o código e confirma.
5. "Recusar": pede o motivo.
6. Depois de assinar: "Assinado. Você receberá o documento final por e-mail quando todos assinarem." Concluído: link para baixar o PDF final.
- Proteções: token só como hash; mensagem e tempo uniformes; rate limit por IP, por token e por envelope; código com 5 tentativas; link reenviado mata o anterior; nada de dado do envelope antes da sessão; cabeçalhos de segurança e CSP estrita; a página não carrega recurso de terceiro.
- Upload pelo signatário (anexo pedido, como documento de identidade): **fora da primeira versão** (pergunta 13). Se entrar, passa pelo `AttachmentService` com antivírus.

### 7.5 Avisos
- **E-mail** (sempre disponível): convite, lembrete, concluído (com o PDF final), recusado, cancelado, documento atualizado. Modelos Liquid novos; respeita o teto diário do `EmailDispatchLimiter`.
- **WhatsApp** (se o tenant tem o Conecta, Entrega 2): modelo novo `signature_request` (categoria utilidade) com o caminho `/assinar/c/{localizador}`, sem token, como exige o `WhatsAppRules.IsSafeLinkPath`. A página aberta por localizador não mostra nada até a pessoa digitar o código enviado ao mesmo número (modelo `identity_code`, que já existe). Respeita opt-out e os tetos diários.
- **Lembretes:** job diário do Hangfire por tenant (`tenantId` obrigatório), na cadência do envelope (padrão: a cada 3 dias, no máximo 5 lembretes) e um aviso ao remetente 2 dias antes do prazo.
- **Expiração:** o mesmo job fecha o envelope vencido e avisa o remetente com o próximo passo ("Enviar de novo com novo prazo").
- **Avisos de saída (webhooks):** `signature_envelope.sent`, `.signed`, `.completed`, `.refused`, `.expired`, `.cancelled`, com id, número, situação e vínculos; sem nome, e-mail nem documento.

### 7.6 PDF assinado e verificação
- PDF final = original + página de assinaturas (manifesto) + selo digital da plataforma.
- Manifesto: número do envelope, hash SHA-256 do original, cada signatário (nome, papel, CPF mascarado, data e hora em Brasília e em UTC, método, IP), código de verificação, QR code e a frase legal (MP 2.200-2, art. 10 §2º).
- Verificação pública: `https://<host>/verificar/<código>` ou o QR. Mostra situação, datas e nomes mascarados. "Conferir arquivo": o navegador calcula o SHA-256 do PDF escolhido e compara, sem enviar o arquivo ao servidor.

## 8. Efeitos no ERP

O módulo propõe; a pessoa confirma. Nada com efeito financeiro, fiscal ou de estoque acontece sozinho.

| Documento | Quando todos assinam | Quem confirma | Recusado ou expirado |
|---|---|---|---|
| Orçamento | Chip "Assinado pelo cliente"; item na Minha pauta do vendedor e do aprovador: "Cliente assinou ORC-… Aprovar orçamento", com a data de assinatura já preenchida | `quotes.approve` (regras atuais, 2FA) | Chip "Recusado pelo cliente" com o motivo; sugere "Revisar orçamento" |
| Contrato | O PDF assinado vira o "Contrato assinado" do contrato (no lugar do anexo manual); chip "Assinado digitalmente". O contrato já nasce ativo na aprovação: **não há mudança de situação** **[premissa P5]** | — | Alerta ao responsável |
| Aditivo | Sugere "Aprovar aditivo" | `projects.approve` | Sugere rever |
| Termo de aceite do projeto de serviço | Sugere "Registrar aceite do cliente", com nome, cargo e data do signatário e o PDF assinado como evidência | `projects.register_acceptance` + 2FA (pode liberar parcela) | Alerta |
| Termo de aceite técnico da instalação | Sugere "Registrar aceite técnico", com quem aceitou e a data | `production.approve` (conclui a OS e confirma o título do instalador) | Alerta |
| Romaneio | Guarda o comprovante de recebimento no romaneio; chip "Recebimento assinado" | Sem confirmação: não mexe em estoque | — |
| Pedido de compra | Chip "Aceito pelo fornecedor" | — | Alerta ao comprador |
| Pedido de venda | Chip "Aceito pelo cliente"; sugere o próximo passo do pedido | Regra atual do pedido | Alerta |
| OS de manutenção | Guarda o comprovante; sugere "Concluir OS" | Regra atual | — |
| Inspeção de qualidade | Assinatura interna do inspetor (logado, 2FA no ato); não substitui `approve_quality` | — | — |
| Espelho de ponto, aviso de férias, holerite | Marca "Ciente em dd/mm" | — | Lista de pendentes para o RH |
| Termo da folha paralela | O PDF assinado preenche o `SignedTermAttachmentId`; sugere "Aceitar" | Regra atual do aceite | — |
| Documento externo | Guarda nos vínculos (projeto, terceiro etc.) | — | — |

Parâmetro opcional por tenant (desligado por padrão): "Exigir assinatura do cliente antes de aprovar o orçamento".

## 9. Permissões e módulo desligado

| Permissão | O que libera |
|---|---|
| `signature.view` | Lista e detalhe dos envelopes que a pessoa criou ou em que é signatária, e dos envelopes de documentos que ela já pode ver |
| `signature.create` | Montar e enviar envelope, reenviar convite, trocar signatário. Para documento do ERP, exige também ver o documento de origem |
| `signature.edit` | Modelos de envelope e Configurações do módulo |
| `signature.delete` | Excluir rascunho |
| `signature.cancel` (específica) | Cancelar envelope já enviado (segregação: quem envia não precisa poder cancelar o de outro) |
| `signature.sign_as_company` (específica, com 2FA) | Assinar como representante da empresa. Vincula a empresa juridicamente; nasce só com o Proprietário, que delega |
| `signature.view_all` (específica) | Ver envelopes de todos, CPF inteiro na trilha e baixar a trilha |

- Sem ação `approve`. Nenhuma permissão direta no usuário; tudo pelo `ModuleCatalog` e por seed.
- **Camada 1, módulo não liberado:** API 403 `module_not_released`; rota direta mostra `ModuleNotReleased` com "Funcionalidade não liberada nessa versão do sistema." e a linha "Envie documentos para assinar por link, acompanhe quem assinou e guarde o PDF assinado com a trilha." No perfil e fora do plano: cadeado no menu. Os botões "Enviar para assinatura" e a aba "Assinaturas" dos documentos **não aparecem** (`<Can perm="signature.create">` e `signature.view`).
- **Página do signatário com o módulo desligado depois do envio:** os links em andamento continuam valendo até o prazo (o signatário externo não pode ser prejudicado); criar e enviar param. Decisão registrada na SIG-01.
- **IDOR:** toda rota confere o envelope **e** o tenant; envelope de outro tenant responde 404. A sessão do signatário só enxerga o próprio envelope.

## 10. Telas

Referência: `docs/prototipo/prototipo-erp-konebras.html` e os padrões do `CLAUDE.md`. Toda tela tem carregando, vazio com ação e erro com saída. Cores só por token. Números com `tabular-nums`.

| Tela | Rota | Conteúdo | Ajuda (`Ajuda/`) |
|---|---|---|---|
| Lista de envelopes | `/app/assinatura-de-documentos` | Filtros por situação, documento, signatário e período; chips de situação; faixa âmbar no que vence em 2 dias e vermelha no vencido; vazio: "Nenhum documento enviado para assinar. Enviar o primeiro" | `assinatura-envelopes.md` |
| Novo envelope | `/app/assinatura-de-documentos/novo` | Três passos: **Documento** (do ERP ou "Enviar PDF"), **Quem assina** (sugeridos pelo documento, ordem por arrastar, papéis), **Enviar** (nível, prazo, lembrete, mensagem, prévia). Vem preenchido pelo modelo e pelo documento | `assinatura-envelope-novo.md` |
| Detalhe | `/app/assinatura-de-documentos/$id` | Abas **Resumo** (signatários com situação, próximo passo), **Trilha** (linha do tempo dos eventos), **Documentos** (original, assinado, vínculos) | `assinatura-envelope.md`, `assinatura-envelope-trilha.md`, `assinatura-envelope-documentos.md` |
| Modelos | `/app/assinatura-de-documentos/modelos` | Lista e formulário | `assinatura-modelos.md`, `assinatura-modelo.md` |
| Configurações | `/app/configuracoes/assinatura-de-documentos` | Nível padrão, prazo, lembretes, texto de privacidade, retenção, provedor externo (com 2FA) | `configuracoes-assinatura-de-documentos.md` |
| Botão nos documentos | orçamento, contrato, aditivo, OS, termo de aceite, pedido de compra, romaneio e os demais | "Enviar para assinatura" abre o Novo envelope já no passo 2. Aba ou bloco "Assinaturas" com a situação e o link do envelope | atualizar as ajudas "documentos" de cada tela no mesmo commit |
| Página do signatário | `/assinar` (tela dedicada, sem menu) | Seção 7.4. Celular primeiro; botões de 56 px; tema claro; marca do tenant | `assinar.md` (ajuda pública, sem termo interno) |
| Verificação pública | `/verificar/$codigo` | Situação, datas, nomes mascarados, "Conferir arquivo" | `verificar.md` |

Verbos: "Enviar para assinatura" e "Enviado"; "Assinar" e "Assinado"; "Recusar" e "Recusado"; "Cancelar envelope" e "Cancelado"; "Reenviar convite" e "Reenviado".

Propositivo: signatários sugeridos pelo documento (contato principal do cliente, representante da empresa); prazo e lembrete pelo padrão; ao concluir, o próximo passo do documento; ao recusar, "Revisar e enviar de novo"; alerta de prazo leva direto ao "Reenviar convite".

`<Dica>` planejadas: nível de assinatura, testemunha, ordem sequencial, hash, código de verificação, página de assinaturas.

## 11. Riscos e segurança

| # | Risco | Tratamento |
|---|---|---|
| R-1 | **Validade jurídica contestada** (a BemAqui como provedor de assinatura) | Trilha encadeada, selo no arquivo final, cláusula de aceite do meio eletrônico, termo de uso e aviso de privacidade revistos por advogado **antes da produção**; nível qualificado disponível pelo provedor |
| R-2 | **Falsificação do PDF assinado** | Hash do original no manifesto, selo digital no arquivo final, verificação pública por código e por hash |
| R-3 | **Alguém assina no lugar do signatário** (e-mail encaminhado, link vazado) | Código de uso único no nível padrão; CPF confirmado; link pessoal; aviso "não encaminhe"; sessão curta; nível 3 e 4 para risco alto |
| R-4 | **Reenvio e reuso de token** | Um token vivo por signatário; reenviar mata o anterior; token morre ao assinar, recusar, trocar ou cancelar |
| R-5 | **Enumeração** de tokens, localizadores e códigos de verificação | 32 bytes aleatórios; resposta e tempo uniformes; rate limit por IP, por token e por tenant; código de verificação com 16 caracteres e resposta sem dado pessoal |
| R-6 | **Força bruta no código de 6 dígitos** | 5 tentativas por código, 3 códigos por hora por signatário, bloqueio temporário e evento na trilha |
| R-7 | **PDF malicioso ou enorme** no upload | Só PDF por conteúdo (magic bytes), 25 MB, limite de páginas, antivírus com falha fechada, recusa de PDF cifrado, com JavaScript, com ação automática ou com arquivo embutido; leitura e montagem no worker isolado, sem rede (ADR 0043); download com `nosniff` e CSP `sandbox` |
| R-8 | **PDF que mostra uma coisa e assina outra** (camadas, formulários, atualização incremental) | O worker normaliza o arquivo (achata formulário, recusa conteúdo dinâmico) e o hash é do arquivo normalizado; o signatário vê o mesmo arquivo que será selado |
| R-9 | **IDOR entre tenants e entre signatários** | Tenant pelo host, banco por tenant, envelope conferido com o tenant, sessão do signatário presa ao envelope; teste de IDOR em toda story com rota nova |
| R-10 | **Dado pessoal exposto** (CPF, e-mail, IP) | `[PersonalData]`, máscara na tela e no PDF, `view_all` para o inteiro, avisos de saída sem dado pessoal, retenção definida, exportação e eliminação do titular |
| R-11 | **Uso da página pública para phishing ou spam** (envelope com texto malicioso, envio em massa) | Mensagem sem HTML, teto diário de e-mail e WhatsApp, remetente identificado, auditoria de quem enviou |
| R-12 | **Vazamento do documento pelo link** | Nada aparece sem sessão; documento servido só à sessão do signatário; `Cache-Control: no-store`; link expira no prazo |
| R-13 | **Ver documento de outro módulo pela lista de envelopes** (holerite, contrato) | Ver exige a permissão de leitura do documento de origem |
| R-14 | **Licença de biblioteca de PDF** | Spike SIG-00; só licença permissiva |
| R-15 | **Custo do provedor externo sem controle** | Medição por envelope, teto mensal configurável, aviso ao chegar em 80% |
| R-16 | **Relógio do servidor** como prova de data | NTP monitorado; carimbo do tempo de autoridade opcional (SIG-24) |

## 12. Backlog

Escala do repositório: P = até 1 sessão; M = 2 a 3 sessões; G = 4 ou mais. E2E só no fechamento de cada entrega. Nenhuma story repete teste de padrão (três camadas, rota anônima, cobertura de ajuda).

### Entrega 1 — Núcleo: documento externo, orçamento e contrato (13 stories: 3 P, 7 M, 3 G)

| Ordem | Story | Tam. | Depende de |
|---|---|---|---|
| 1 | [SIG-00](../stories/SIG-00-spike-pdf-selo-e-cotacao.md) Spike: PDF (manifesto, selo, normalização) e cotação de provedores | P | — |
| 2 | [SIG-01](../stories/SIG-01-modulo-signature-e-configuracoes.md) Módulo `signature`, permissões, perfis e Configurações | M | ADR 0062 aceita |
| 3 | [SIG-02](../stories/SIG-02-envelope-com-pdf-externo.md) Envelope em rascunho com PDF externo e vínculos | M | 00, 01 |
| 4 | [SIG-03](../stories/SIG-03-signatarios-ordem-e-envio.md) Signatários, ordem, papéis e envio por e-mail | M | 02 |
| 5 | [SIG-04](../stories/SIG-04-pagina-do-signatario.md) Página do signatário: sessão, código, assinar e recusar | G | 03 |
| 6 | [SIG-05](../stories/SIG-05-trilha-conclusao-e-pdf-assinado.md) Trilha encadeada, conclusão e PDF assinado com manifesto e selo | G | 00, 04 |
| 7 | [SIG-06](../stories/SIG-06-verificacao-publica.md) Verificação pública por código, QR e hash | M | 05 |
| 8 | [SIG-07](../stories/SIG-07-lista-e-detalhe-de-envelopes.md) Lista e detalhe: reenviar, trocar signatário e cancelar | M | 03 |
| 9 | [SIG-08](../stories/SIG-08-lembretes-prazo-e-expiracao.md) Lembretes, prazo e expiração | P | 03 |
| 10 | [SIG-09](../stories/SIG-09-documentos-do-erp-orcamento-contrato-aditivo.md) Documentos do ERP: orçamento, contrato e aditivo, com congelamento e invalidação | G | 05 |
| 11 | [SIG-10](../stories/SIG-10-efeitos-propositivos-comercial.md) Efeitos propositivos no Comercial | M | 09 |
| 12 | [SIG-11](../stories/SIG-11-assinatura-interna-e-representante.md) Assinatura de usuário interno e do representante da empresa | M | 05 |
| 13 | [SIG-E1](../stories/SIG-E1-fechamento-da-entrega-1.md) Fechamento da Entrega 1 | P | todas |

### Entrega 2 — Demais documentos, canais e gestão (10 stories: 1 P, 9 M)

| Ordem | Story | Tam. | Depende de |
|---|---|---|---|
| 14 | [SIG-12](../stories/SIG-12-termos-de-aceite.md) Termos de aceite: instalação e projeto de serviço | M | 09 |
| 15 | [SIG-13](../stories/SIG-13-compras-expedicao-manutencao-qualidade.md) Pedido de compra, romaneio, OS de manutenção e qualidade | M | 09 |
| 16 | [SIG-14](../stories/SIG-14-pedido-de-venda.md) Pedido de venda: PDF do pedido e assinatura | M | 09 |
| 17 | [SIG-15](../stories/SIG-15-whatsapp-pelo-conecta.md) Convite e código por WhatsApp (Conecta) | M | 04 |
| 18 | [SIG-16](../stories/SIG-16-modelos-lote-e-presencial.md) Modelos, envio em lote e assinatura presencial | M | 07 |
| 19 | [SIG-17](../stories/SIG-17-avisos-de-saida-e-api.md) Avisos de saída e API de integração | M | 05 |
| 20 | [SIG-18](../stories/SIG-18-lgpd-retencao-e-titular.md) LGPD: retenção, exportação e eliminação | M | 05 |
| 21 | [SIG-19](../stories/SIG-19-consumo-e-limites.md) Consumo por envelope e limites | M | 05 |
| 22 | [SIG-20](../stories/SIG-20-documentos-do-rh.md) Documentos do RH | M | 11 |
| 23 | [SIG-E2](../stories/SIG-E2-fechamento-da-entrega-2.md) Fechamento da Entrega 2 | P | todas |

### Entrega 3 — Níveis superiores (6 stories: 3 P, 1 M, 2 G)

| Ordem | Story | Tam. | Depende de |
|---|---|---|---|
| 24 | [SIG-21](../stories/SIG-21-provedor-externo.md) Provedor externo atrás do `IDocumentSigner` | G | 00 (cotação), decisão P7 |
| 25 | [SIG-22](../stories/SIG-22-assinatura-qualificada-icp-brasil.md) Assinatura qualificada ICP-Brasil | G | 21 |
| 26 | [SIG-23](../stories/SIG-23-selfie-e-biometria.md) Selfie com documento e biometria | M | 21 |
| 27 | [SIG-24](../stories/SIG-24-carimbo-do-tempo.md) Carimbo do tempo de autoridade | P | 05, cotação |
| 28 | [SIG-25](../stories/SIG-25-assinar-pelo-portal-do-cliente.md) Assinar pelo Portal do cliente | P | Portal (POR-01) |
| 29 | [SIG-E3](../stories/SIG-E3-fechamento-da-entrega-3.md) Fechamento da Entrega 3 | P | todas |

### Totais

| | P | M | G | Stories | Sessões (P = 1, M = 2,5, G = 4,5) |
|---|---|---|---|---|---|
| Entrega 1 | 3 | 7 | 3 | 13 | 34 |
| Entrega 2 | 1 | 9 | 0 | 10 | 23,5 |
| Entrega 3 | 3 | 1 | 2 | 6 | 14,5 |
| **Total** | **7** | **17** | **5** | **29** | **72** |

A conversão em sessões é uma estimativa de planejamento, não medida. Pelo ritmo do Configurador (11 stories em 6 a 8 semanas), a Entrega 1 fica em 6 a 8 semanas, a 2 em 4 a 5 e a 3 em 3 a 4, esta última dependendo do contrato com o provedor.

## 13. O que fica fora
- Posicionar campo de assinatura dentro da página do PDF (pergunta 12).
- Certificado A3 e guarda de certificado de signatário externo.
- Anexo pedido ao signatário (pergunta 13).
- Reconhecimento de firma, registro em cartório e atos com forma especial.
- SMS no motor próprio.
