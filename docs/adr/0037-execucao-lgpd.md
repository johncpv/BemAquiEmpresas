# ADR 0037: Execução da LGPD

- Status: Aceito (21/10/2026). O PO (John) aprovou as seções 4.2 e 4.3 (LGPD-01) da revisão pré-Fases 4 a 8 (`docs/revisoes/2026-10-21-revisao-pre-fases4-8.md`), os pontos 31 a 39 da tabela 3.3 e a anonimização de titular com 2FA de novo (D6).
- Contexto: a ADR 0018 decidiu a retenção, o conflito entre auditoria imutável e eliminação (nenhum dado pessoal em claro na auditoria) e que o pedido do titular é atendido pelo Proprietário. As stories LGPD-01a (pedido e exportação) e LGPD-01b (anonimização) dependem de cada módulo saber exportar e anonimizar o que é dele. A revisão encontrou dado pessoal fora das entidades de cadastro, que nenhum provedor cobria: `idempotency_records` (corpo do comando), `webhook_events` (corpo do aviso), `email_logs` (destinatário e modelo), notificações, usuários do portal, payload do outbox, argumentos do Hangfire e backups. O teste `PersonalDataTests` de hoje cobre só Parties e HR.
- Complementa as ADRs 0006 (fronteiras, outbox), 0009 (`[PersonalData]`), 0016 (expurgo controlado, `SensitiveRead`), 0018 (retenção e titular) e 0031 (retenção do webhook).

## Decisão

### 1. Provedor por módulo
- Contrato **`IPersonalDataProvider`** (BuildingBlocks): `ExportAsync(subject)`, `PlanAnonymizationAsync(subject, today)` e `AnonymizeAsync(subject, requestNumber)`. Cada módulo exporta e anonimiza **só o que é dele**, sem ler tabela de outro (ADR 0006).
- Titulares: terceiro PF, contato, funcionário, **usuário do sistema** e usuário do portal. Dependentes do funcionário entram só como informados pelo titular, com o CPF de terceiros mascarado.

### 2. Inventário de onde há dado pessoal
| Onde | Tratamento |
|---|---|
| Entidades de cadastro e documentos (Parties, HR, Identity, Portal, Assets com responsável) | `IPersonalDataProvider` do módulo dono |
| `idempotency_records` | Expurgo de 30 dias (D19), com o usuário no escopo da chave; do pedido fica só o hash, e a resposta guardada sai junto no expurgo |
| `shared.webhook_events` | Corpo apagado em 90 dias (ADR 0031) |
| `email_logs` | Destinatário `[PersonalData]`; modelo dos e-mails de convite e redefinição apagado depois do envio (D19); expurgo do conteúdo em 90 dias, mantendo data, tipo e situação |
| Notificações | Texto sem dado pessoal além do primeiro nome; expurgo das lidas em 180 dias |
| Payload do outbox e da inbox | Eventos só com ids, sem texto livre (teste de allowlist dos eventos); mensagens processadas expurgadas em 30 dias |
| Argumentos do Hangfire | Só `tenantId` e ids (teste de arquitetura sobre os `TenantJob<TArgs>`); histórico de jobs expurgado em 30 dias |
| Auditoria | Campo `[PersonalData]` só mascarado (ADR 0018), sem mudança |
| Backups | Não são editados: a anonimização vale para o banco vivo; um backup restaurado reaplica as anonimizações registradas em `privacy_requests` antes de voltar ao uso (passo do runbook de restauração); backups expiram pela política de retenção do bucket |
- Cada item novo com dado pessoal entra ou no provedor do módulo, ou ganha expurgo com prazo nesta tabela.

### 3. Testes
- O **`PersonalDataTests`** (arquitetura) passa a cobrir **todos os módulos**: toda entidade com propriedade `[PersonalData]` pertence a um provedor registrado; entidade nova com dado pessoal e sem provedor reprova o CI.
- **Texto livre do RH** (observações, justificativas de ponto, motivos de afastamento) é marcado `[PersonalData]`.
- Teste de canário: o dado de um titular anonimizado não aparece em nenhuma tabela do inventário depois da anonimização (exceto os retidos por obrigação legal, listados no resumo).

### 4. Atendimento
- **Configurações → Privacidade**, só membros do Proprietário (conferido no servidor). Prazo de resposta de **15 dias corridos**.
- **Identidade do titular conferida e registrada** (como, por quem, quando) antes de exportar.
- Exportação em JSON e PDF, guardada **30 dias** e baixada por download autenticado com expiração.
- **Eliminação atendida por anonimização**, mantendo os documentos com movimento (marcador no lugar do dado); o que tem obrigação legal fica retido pela tabela de retenção por campo (ADR 0018, conferida com a contadora e o jurídico).
- **Anonimizar exige 2FA de novo** (ADR 0008, adendo, D6) e **confirmação digitada** do nome do titular (padrão 7 das Fases 4 a 8).
- **Uma transação por módulo**, com etapas idempotentes e retomáveis (cada etapa registrada no pedido); `SubjectAnonymized` (só ids) avisa os módulos que guardam cópia (ex.: retrato do favorecido da OP).
- Anonimização automática ao fim da retenção fica depois do MVP.

## Consequências
- **LGPD-01a** implementa o contrato com `ExportAsync`, o inventário e o `PersonalDataTests` ampliado; **LGPD-01b** o planejamento, a anonimização e o passo do runbook de restauração.
- As stories que criam dado pessoal novo (POR-01a, WPP-01, FND-16, RH-01a a RH-02c, PAT-01a) registram o provedor ou o expurgo na própria story.
- Os expurgos apagam dado de propósito e estão cobertos por esta ADR e pela ADR 0031 (não são migrations destrutivas).

## Adendo de 08/12/2026: nome e endereço do terceiro são dado pessoal (S-7 dos Marketplaces)

- Status: Aceito (08/12/2026). Decisão do PO (John) sobre a S-7 da revisão dos Marketplaces (`docs/integracoes/marketplaces/05-revisao.md`), tomada antes da MKT-00j2, que importa o comprador do canal com nome e endereço.
- Contexto: no cadastro de terceiros, só documento, e-mail, telefone e notas eram `[PersonalData]`. O nome (`LegalName` e o nome fantasia) e o endereço (`PartyAddress`) ficavam em claro na auditoria e fora da anonimização. Com a importação de pedidos dos canais, cada comprador pessoa física vira terceiro com nome e endereço.

### Decisão
1. **Nome do terceiro** (razão social ou nome, e nome fantasia) e **endereço** (logradouro, número, complemento, bairro e CEP) passam a ser `[PersonalData]`. **Cidade, UF e código IBGE** ficam em claro: servem para relatório e frete e, sozinhos, não identificam o titular.
2. A marcação vale para **todo terceiro**, PF e PJ, porque o atributo é do campo e não do registro. Consequência aceita: na auditoria, o nome e o endereço de uma empresa também aparecem mascarados no "antes e depois". A tela de Cadastros continua mostrando o dado a quem tem `parties.view`; mascarar na leitura para quem não tem a ação própria é regra da MKT-00o, só para terceiros de origem `marketplace`.
3. **Exportação e anonimização** do titular PF passam a incluir o nome e o endereço (provedor do Parties, ADR 0037 §1). Na anonimização, o nome vira o marcador padrão e o endereço é apagado, mantendo cidade, UF e IBGE. Os documentos fiscais já emitidos não mudam: o XML autorizado é retido pela obrigação legal (ADR 0018).
4. **Endereço de entrega do pedido pago fora** (MKT-00i2), confirmado pelo PO em 08/12/2026: o endereço é tratado como de pedido encerrado (elegível à anonimização) 90 dias depois do envio, 90 dias depois do pagamento no pedido enviado pelo próprio canal, e 180 dias depois do último movimento no pedido parado em pago, separado ou faturado.

### Consequências
- A **MKT-00j2** aplica a marcação no `Party` (com teste de auditoria sem nome nem endereço em claro) e grava o comprador seguindo esta regra; a **MKT-00o** usa a marcação para mascarar a leitura sem as ações próprias.
- O `PersonalDataTests` continua conferindo que todo campo marcado pertence a um provedor registrado.
- Nenhuma migration destrutiva: a marcação muda o mascaramento e o provedor, não o dado gravado.

## Adendo de 09/12/2026: o comprador do canal fora do módulo de canais (revisão da MKT-00o)

- Status: Aceito (09/12/2026). Decisões do coordenador na revisão da MKT-00o (PR #440).

### Decisão
1. **Máscara no contrato de Terceiros.** `IParties.FindAsync`, `FindManyAsync` e `SearchAsync` (e a busca por documento e por telefone) mascaram o comprador do canal conforme quem chama: pessoa ou aplicativo sem `marketplaces.view_buyer_data` recebe o nome reduzido e o documento com os 2 últimos dígitos (`BuyerDataMask`), e a busca não o acha pelo nome nem pelo documento. Job e evento (sem quem chama) recebem o dado inteiro. O fluxo de sistema que precisa do dado sem mostrá-lo a uma pessoa usa `FindUnmaskedAsync`/`FindManyUnmaskedAsync`: registro do boleto no banco, conciliação pelo documento, envio e estorno do pagamento ao banco e os dados fiscais do destinatário da nota. **Regra (segunda revisão):** documento gravado, PDF, e-mail ao cliente, texto congelado e snapshot usam sempre o dado inteiro; a máscara vale só na resposta da API e no texto mostrado a pessoa sem a ação (prévia e aba de termos mascaram o texto já montado com `IParties.RedactForCallerAsync`). Endereço e contato (`DefaultAddressAsync`, `BillingContactAsync`, `ContactsAsync`, `AddressesAsync`) seguem a mesma regra, com versões `*UnmaskedAsync`. Aviso interno com o nome do cliente usa o nome reduzido do comprador do canal.
2. **Custódia fiscal fica de fora.** O livro de notas de saída e a exportação fiscal (`OutgoingInvoiceService` e `OutgoingInvoiceService.Export`) mostram o destinatário inteiro, como na nota autorizada: é documento fiscal sob guarda legal (ADR 0018), lido por quem tem a permissão do Fiscal.
3. **Marca do comprador no cadastro.** O terceiro criado pelo módulo de canais ganha a marca `channel_buyer`, que nunca sai: soltar o vínculo com o canal (`ReleaseOrigin`) ou eliminar o dado não tira a máscara.
4. **Proprietário com o módulo desligado.** Sem o módulo de canais na versão, a ação `view_buyer_data` some da permissão efetiva; o Proprietário vê e corrige o cadastro do comprador mesmo assim, e cada abertura grava `SensitiveRead`.
5. **Guarda fiscal decidida pelo Fiscal, com fim.** Na hora da eliminação, o módulo de canais pergunta ao Fiscal se há nota de produção autorizada e não cancelada do pedido de venda ou da venda (com ou sem imposto, com o módulo fiscal ligado ou não). Com nota, nome, documento e endereço fiscal ficam até 5 anos do fim do exercício da nota (a regra da tabela de retenção); a data fica gravada no pedido e uma segunda passada do job diário tira o dado e reavalia o terceiro. Nota de saída na guarda fiscal segura o terceiro (provedor de uso do Fiscal): ele não é excluído nem minimizado.
6. **Pedido que não termina** (item 4 do adendo S-7): o enviado sem entrega conta como encerrado 90 dias depois do envio e o parado (pago, separado, faturado ou aguardando pagamento) 180 dias depois do último movimento; o prazo da empresa conta a partir daí.
7. **Titular da LGPD.** O consumidor de `SubjectAnonymized` respeita a retenção decidida pelo provedor. O pedido encerrado sai na hora; o pedido em andamento guarda a entrega enquanto ela é necessária para cumprir o contrato (LGPD art. 16, II) e sai no dia em que chegar a uma situação final.
8. **Empresa suspensa.** O job de eliminação do dado do comprador é a única rotina que roda com a empresa suspensa: o prazo é obrigação legal e o job só apaga, nunca chama o canal nem cobra. A empresa de teste com o sandbox desligado aparece como suspensa no catálogo e também passa pela eliminação. Um teste de arquitetura impede outra rotina de ligar essa exceção.
9. **PIN.** `GET`/`PUT /delivery` e `POST /label` não têm `[PinSessionAllowed]`: ficam fora da sessão de PIN (só login completo), além de `view_buyer_data` estar em `ReservedActions`.

### Consequências
- Telas e APIs que usam o contrato de Terceiros passam a receber o comprador mascarado sem mudança no módulo (orçamentos, títulos, tabela de preços, patrimônio, seletor do favorecido na folha, termos do pedido de venda). O PDV, quando quem tem a ação acha o comprador, mostra o documento com os mesmos 2 últimos dígitos.
- Migration aditiva `BuyerDataReviewMkt00o`: `parties.channel_buyer` (com o preenchimento dos compradores já criados) e, no pedido do canal, o fim da guarda fiscal, o pedido do titular e a avaliação do terceiro.
- Endereço e contato do comprador do canal mascarados na resposta (seletores do orçamento, API de clientes); cobrança, nota, romaneio, PDFs e e-mails usam as versões inteiras.
