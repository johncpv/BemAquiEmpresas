# FIS-07 — NFS-e mensal consolidada por cliente, a partir do fechamento de competência do aplicativo

| Campo | Valor |
|---|---|
| ID | FIS-07 |
| Título | "Notas do mês": o sistema sugere uma NFS-e por cliente e competência, com a base das categorias marcadas "entra na base da NFS-e" no mapa de contas do aplicativo; a pessoa com `fiscal.create` confirma; a emissão vai pelo `IFiscalEmitter` (Emissor Nacional em São José dos Campos); nada sai sozinho |
| Tamanho | G |
| Status | Ready (revisada 08/12/2026: revisão de segurança aplicada; P1 a P5 confirmadas pelo PO) |
| Requisitos | [ADR 0058](../adr/0058-api-de-integracao-financeira-para-aplicativos-parceiros.md) §20 · [plano](../integracoes/api-financeira/00-plano.md) §4.3 e §13 · [ADR 0027](../adr/0027-integracao-emissorfiscal.md) e adendos · [FIS-06](FIS-06-nfse-instalacao.md) · [INT-09a](INT-09a-fechamento-de-competencia-entrada.md) · [INT-09b](INT-09b-fechamento-aceite-trava-dre.md) · [INT-13](INT-13-mapa-de-contas-do-aplicativo.md) · R-FIS-7 · R-SEC-5 |
| Dependências | INT-09b (Done), INT-13 (Done), FIS-06 (Done), FIS-01 (`IFiscalEmitter.IssueNfseAsync`), FIS-02a/02b (NFS-e em Configurações → Fiscal; regra de prestação de serviço). **Lacunas no EmissorFiscal (produto separado), em andamento (autorizado em 08/12/2026):** (1) competência (`dCompet`) no `NfseIssueRequest` (A3); (2) evento de cancelamento e substituição (`chSubstda`) do padrão Nacional (M5). A story não fecha sem as duas |
| Bloqueia | — (nada depende dela; SQD-00b opera sem ela até a primeira nota consolidada) |
| Repositórios | ERP (e configuração do município no EmissorFiscal, produto separado) |
| Ordem | Fora da ordem do marco M5; entra quando o PO liberar (depois de INT-99) |

## User story
Como **financeiro**, quero **emitir uma nota de serviço por cliente e por mês, com a receita do fechamento aceito**, para **faturar a operação do aplicativo sem nota por transação e sem digitar valor**.

## Contexto
- **Desbloqueio (PO, 07/12/2026).** A story estava bloqueada esperando a contadora (P-31 e P-32). Agora a **base da nota é configuração**: no mapa de contas do aplicativo (INT-13), cada categoria tem a marca **"entra na base da NFS-e"**. Padrão: `receita_propria` sim, `repasse_terceiros` não (premissa da ADR 0058 §20). A resposta da contadora vira ajuste dessa marca, não código. P-31 e P-32 deixam de bloquear.
- **Município do primeiro integrador.** São José dos Campos/SP (IBGE 3549904) usa o **Emissor Nacional (padrão NACIONAL)** desde 01/10/2026. O EmissorFiscal (produto separado) já tem o `NfseNacionalProvider`; o município é configuração lá (`Nfse:PadraoPorMunicipio`). O BemAqui não sabe de padrão de município: chama `IssueNfseAsync` e o `GET /me` informa se o município está habilitado (FIS-06 CA 3).
- **Reaproveitado da FIS-06** (código em `src/Modules/Fiscal/BemAqui.Fiscal.Application/Invoices/Nfse/`): `OutgoingInvoice` com `type = NFSe`; envio pelo `IFiscalEmitter.IssueNfseAsync` com `Idempotency-Key` e `payload_hash`; acompanhamento pelo `fiscal-pending-check` e webhook; XML e PDF como anexos de sistema; e-mail ao cliente pela fila; cancelamento (pelo Emissor ou registrado, com 2FA); `InvoiceAuthorized`/`InvoiceCancelled`; regra de prestação de serviço (FIS-02b) para ISS, retenções e IBS/CBS; `ReadinessAsync` (campos da NFS-e conferidos em produção).
- **O que é novo.** Hoje a NFS-e só nasce de OS de instalação (`CreateNfseRequest(InstallationOrderId, ProjectId?)`). A FIS-07 cria uma **nova origem: fechamento + cliente + competência**, uma sugestão calculada (a "nota do mês") e a ligação da nota com o fechamento.
- **Fonte da base.** O fechamento aceito (INT-09b) e a composição dos títulos (`receita_propria` e `repasse_terceiros`, INT-08a), por contrato e, daí, por cliente (o contrato pertence a um cliente de `Parties`).

## Critérios de aceite
**Sugestão ("Notas do mês")**
1. **Dado** um fechamento aceito (INT-09b) de um aplicativo, **quando** abro Fiscal → "Notas do mês" e escolho a competência, **então** o sistema **sugere uma nota por cliente** com a base = soma das linhas de resultado do fechamento (por contrato do cliente) cuja categoria tem a marca "entra na base da NFS-e" no mapa, e mostra ao lado, por cliente, o que **ficou de fora** (por exemplo, `repasse_terceiros`) com a categoria e o valor.
2. **Dado** a sugestão, **quando** abro o cliente, **então** vejo o rascunho completo: tomador, serviço pela regra de prestação de serviço (FIS-02b), discriminação sugerida ("Intermediação de {aplicativo}, competência {mm/aaaa}", saneada como na FIS-03a CA 4), base, ISS, retenções e IBS/CBS calculados pela regra (nada digitado) e as linhas que compõem a base, com drill-down até o fechamento e o contrato.
3. **Dado** a sugestão, **quando** a pessoa altera o valor ou tenta incluir categoria não marcada, **então** não pode: a base só muda pela marca no mapa (D2). Pode excluir um cliente da emissão do mês, com motivo.

**Confirmação e emissão**
4. **Dado** `fiscal.create` e uma sugestão válida, **quando** clico "Emitir notas selecionadas" e confirmo no `ConfirmDialog` grande (clientes, bases, impostos e total), **então** cada nota vai pelo `IFiscalEmitter.IssueNfseAsync` com `Idempotency-Key` `nfse-fechamento-{closingId}-{customerId}-{tentativa}` e o `payload_hash` (FIS-01 CA 5); **nada é emitido sozinho**, nem por job, nem na chegada do fechamento.
5. **Dado** a nota enviada, **quando** o Emissor autoriza (webhook ou `fiscal-pending-check`), **então** a nota guarda número, código de verificação, XML e PDF, o e-mail ao cliente sai pela fila e a tela mostra "Enviado / Aguardando / Demorando / Confirmado / Recusado" (padrão 6); recusada, mostra o motivo e permite corrigir e reenviar.
6. **Dado** a nota autorizada, **quando** o `InvoiceAuthorized` é publicado, **então** sai também o aviso `invoice.authorized` **só ao aplicativo dono do fechamento** (`OwnerAppId` = app do fechamento; o fix do vazamento do aviso `invoice.*` a todos os apps é o PR #416, fora desta story), com `number`, `verification_code`, `competence` e o link; sem dado pessoal do tomador além do já tratado na ADR 0058. Os três campos novos entram declarados no `OutboundWebhookCatalog` e no changelog público da INT-16, e a nota fica **ligada ao fechamento, ao cliente e à competência**: do fechamento abro as notas; da nota abro o fechamento.

**Situações que ficam de fora ou não repetem**
7. **Dado** um cliente sem dado fiscal completo (CPF/CNPJ, endereço e município com IBGE, e-mail para o envio), **quando** a sugestão é montada, **então** a nota dele **fica de fora** com o motivo ("Falta o município do endereço") e o atalho "Abrir cadastro do cliente" (`parties`); a lista mostra os incompletos separados, e o cliente completado reaparece sem refazer nada.
8. **Dado** uma competência já faturada para o cliente (nota ativa: rascunho enviado, em processamento ou autorizada), **quando** abro "Notas do mês", **então** o sistema **não sugere de novo** esse cliente; mostra "Faturada em {data}, nota {número}" com o link. Idempotência por **aplicativo (`AppId`, Guid) + cliente + competência**, só entre notas ativas (`Draft`, `Processing`, `Authorized`): duas emissões simultâneas ou um duplo clique geram uma só nota. Rascunho abandonado pode ser descartado e libera a competência (M3).
9. **Dado** a competência sem nenhuma categoria marcada na base, ou com base zero para o cliente, **quando** abro a tela, **então** o cliente não gera nota e a tela explica ("Nenhuma categoria do fechamento entra na base. Confira o mapa de contas") com o atalho para a aba "Mapa de contas". **Base menor ou igual a zero não gera nota** (M2): a tela mostra o crédito ("Base negativa de R$ X: sem nota neste mês"); a correção é cancelar a nota e emitir de novo, nesta story. Substituição pelo padrão Nacional é story própria.

**Cancelamento**
10. **Dado** uma nota autorizada, **quando** alguém com `fiscal.approve` cancela (motivo, 2FA de novo, D6 da revisão pré-Fases 4 a 8), **então** segue o fluxo da FIS-03b/FIS-06 (pelo Emissor ou registrado do portal), a nota fica `Cancelled`, publica `InvoiceCancelled`, o aplicativo recebe o aviso do cancelamento e a competência do cliente **volta a ser sugerida** como "Cancelada: emitir de novo"; a nova nota usa nova tentativa na chave de idempotência. Nada é apagado. **Em modo Emissor** (M5), como o `IFiscalEmitter` ainda não cancela NFS-e, o sistema só volta a sugerir a competência depois que o `ForceConsultNfseAsync` confirmar o cancelamento no Emissor; a nota nova grava `replaces_invoice_id` apontando para a cancelada. O evento de cancelamento e substituição (`chSubstda`) do padrão Nacional é lacuna do EmissorFiscal (ver Dependências).

**Marca "entra na base da NFS-e" no mapa de contas**
11. **Dado** `partner_apps.edit` e `finance.edit` (as mesmas do mapa, INT-13), **quando** abro a aba "Mapa de contas" do aplicativo, **então** cada linha de categoria dos caminhos Título e Fechamento tem a marca "Entra na base da NFS-e"; o padrão vem `receita_propria` marcada e `repasse_terceiros` desmarcada, com o texto "A confirmar com a contadora" até o "Marcar como conferido" (INT-13 CA 8).
12. **Dado** a mudança da marca, **quando** salvo, **então** a mudança é auditada (antes e depois, quem e quando) e vale **por competência** (D3, M1): a marca tem `effective_from` (competência); a base de um fechamento é resolvida pela **competência do fechamento**, não pela data de hoje; a marca fica **congelada depois da primeira nota ativa da competência**; nota já autorizada nunca é recalculada. A tela avisa "Notas já emitidas não mudam" e, se há sugestão aberta, "A sugestão do mês será recalculada". **Alterar a marca exige também `fiscal.edit`**, além de `partner_apps.edit` e `finance.edit`.
13. **Dado** a marca ligada em categoria cuja conta é Fora da DRE (transitória de terceiros), **quando** salvo, **então** a tela avisa "Esta categoria é dinheiro de terceiros; entrar na base da nota costuma estar errado" e pede confirmação explícita (`confirmNfseBase`), gravada na auditoria.

**Segurança e acesso**
14. **Dado** o módulo `fiscal` ou `partner_apps` não liberado, **quando** chamo, **então** 403 `module_not_released`; sem grupo, 403 `forbidden`; ver "Notas do mês" exige `fiscal.view` e `finance.view`; emitir exige `fiscal.create`; cancelar, `fiscal.approve`; o aplicativo parceiro só **lê** a nota ligada ao seu fechamento (`fiscal.view` do escopo da API), nunca emite nem cancela. IDOR: nota e sugestão de outro aplicativo ou cliente respondem 404 sempre igual.
15. **[Segurança]** **Dado** dois usuários (ou um duplo clique) emitindo o mesmo cliente e competência, **quando** as chamadas chegam juntas, **então** só uma grava (índice único parcial de nota ativa por `AppId` + competência + cliente, `xmin` e `Idempotency-Key` no formato já usado `nfse-{id}-{tentativa}`); a outra recebe 409 `invoice_already_exists` com o link da nota.
16. **[Segurança]** **Dado** a sugestão calculada, **quando** a pessoa confirma, **então** o servidor **recalcula** a base na hora da confirmação a partir do fechamento e do mapa (nunca confia no valor que a tela mostrou) e, se mudou desde que a tela abriu, recusa com 409 `base_changed` e mostra a diferença para nova confirmação.
17. **[Segurança]** **Dado** nota emitida, **quando** o mapa ou a marca mudam depois, **então** a nota guarda um **retrato da base** (linhas, categorias, marca vigente e valores no momento da emissão, `base_snapshot` imutável); a mudança no meio do mês só vale para sugestões futuras e nunca reescreve nota ou fechamento aceito.
18. **[Segurança]** **Dado** a nota consolidada, **quando** existe com número, **então** nunca é apagada; XML e PDF guardados 5 anos; histórico com quem sugeriu, confirmou e cancelou; credenciais do município ficam no Emissor (ADR 0027, FIS-06 CA 11).

**Antes da primeira nota real**
19. **Dado** o tenant do primeiro integrador (Squad, SQD-00a), **quando** vai emitir a primeira NFS-e real, **então** o `ReadinessAsync` recusa a emissão em produção enquanto não houver o registro "Emissão em produção restrita do Emissor Nacional conferida" **na plataforma** (A4, D6; não em arquivo de roteiro), por município (IBGE 3549904) e por emitente, com data, quem conferiu e número da nota de teste; o botão mostra o motivo. Só o **operador da plataforma** registra, e o registro é auditado. "Em produção" vem do **ambiente informado pelo `GET /me` do Emissor**, não de configuração do tenant. Em sandbox e com o `FakeFiscalEmitter`, não se aplica. Teste: tenant sem registro tenta emitir em produção e é recusado; usuário do tenant não consegue gravar o registro.

**Revisão de segurança (08/12/2026)**
20. **[Segurança] A1 — Nota consolidada não mexe no corte fiscal do projeto.** **Dado** uma nota com `origin_kind = PartnerClosing`, **quando** é autorizada, **então** ela **não chama** `StartProjectTaxCutover`; fica **fora** de `Counted()`, `RevenueAsync` e `InvoicedByProjectAsync`; o `InvoiceAuthorized` sai com `ProjectTaxApplies = false` e **sem `ProjectId`**; o "faturado" do fechamento vem de **consulta própria** (D4). Código a tocar: `OutgoingInvoiceEffects.cs` (linhas 98 a 110), `InvoiceRevenueRecognition.cs` e `RevenueRecognition.cs`. Teste de integração: tenant **sem data de corte** emite a nota em produção; o corte continua nulo e o DRE fica igual ao de antes.
21. **[Segurança] A2 (parte da FIS-07) — Aviso só ao app dono; IDOR com 2 apps.** **Dado** dois aplicativos no mesmo tenant, **quando** a nota do fechamento do app A é autorizada ou cancelada, **então** só o app A recebe o aviso e só o app A lê a nota; o app B recebe 404 sempre igual. Nota sem fechamento ou sem app não vai a aplicativo nenhum. Teste IDOR com 2 apps.
22. **A3 — Competência da DPS.** **Dado** a emissão, **quando** o `NfseIssueRequest` é montado, **então** leva `Competence` = **último dia do mês** do fechamento (`dCompet`). Depende da lacuna no EmissorFiscal. Teste: a competência vai no payload e no `payload_hash`.
23. **A5 — Sem "Registrar do portal" na consolidada.** **Dado** uma nota consolidada, **quando** alguém tenta "Registrar do portal" (FIS-06), **então** 409 (a consolidada só nasce e se confirma pelo Emissor). Teste de integração do 409.
24. **M3 — Índice por aplicativo.** O índice único usa `AppId` (Guid), cliente e competência, só nos status ativos. Teste: cancelada e rascunho descartado liberam a competência; autorizada não.
25. **M4 — Tomador gravado.** **Dado** o fechamento, **quando** a nota é sugerida, **então** o tomador é o **vínculo contrato → parte gravado no fechamento** (não o contrato de hoje). Linhas `receita_propria` **sem contrato** vão a um bloco **"Sem cliente"** visível, que não gera nota e leva ao ajuste. Teste: trocar o cliente do contrato depois do fechamento não muda o tomador da sugestão.
26. **M6 — Produção só com mapa e código conferidos.** **Dado** emissão em produção, **quando** o mapa de contas (marcas) ou o código do serviço (LC 116 e NBS) não estão "conferidos" (INT-13 CA 8), **então** a emissão é recusada com o motivo. Teste para os dois casos.
27. **M7 — Diferença com o fechamento.** **Dado** o rascunho, **quando** abro o cliente, **então** a tela mostra a **diferença entre a `TaxDeduction` do fechamento e o ISS calculado**, com aviso se passar de um limite configurável. É só informação: a nota segue o cálculo da regra de prestação de serviço.
28. **Lote com resultado por nota.** **Dado** "Emitir notas selecionadas", **quando** o lote termina, **então** a tela mostra o **resultado por nota** (enviada, recusada, 409, falha), e uma falha não derruba as outras.
29. **Confirmação forte.** O `ConfirmDialog` do lote pede **aceite automático marcado** (caixa "Conferi clientes, bases e impostos") antes de habilitar "Emitir".
30. **Excluir cliente do mês.** Exige `fiscal.create` + **motivo** (auditado) e aparece como aviso na pauta "Notas do mês a emitir" enquanto a exclusão valer.
31. **Aviso de prazo.** A tela mostra o prazo para emitir a nota da competência, **informado pela empresa nas configurações fiscais** (opcional; sem prazo, sem alerta); passado o prazo, o alerta fica crítico.

## Regras de negócio e técnicas
- **Tabelas (`fiscal`, só aditivas, migration não destrutiva):**
  - `fiscal.outgoing_invoices`: novas colunas `partner_client_id` (texto, sem FK; `AppId` Guid no índice, M3), `replaces_invoice_id` (M5), `closing_id`, `competence` (`date`, primeiro dia do mês), `customer_party_id`, `base_snapshot` (jsonb) e `origin_kind` (`Installation`/`PartnerClosing`); índice único parcial de nota ativa por (`partner_client_id`, `competence`, `customer_party_id`).
  - `fiscal.nfse_monthly_exclusions`: cliente excluído do mês com motivo (auditada).
  - `finance.partner_account_rules`: nova coluna `bills_nfse` (bool, padrão `true` para `receita_propria`, `false` para o resto) e `effective_from` (competência de vigência, M1), auditadas (INT-13 já é `IAuditable`).
  - **Registro de produção restrita (A4):** tabela no **catálogo da plataforma**, por município (IBGE) e emitente, só o operador da plataforma grava, auditado.
- **Contratos entre módulos:** o Fiscal não lê tabela do Finance. Novo `IPartnerClosingBase` em `Finance.Contracts` devolve, por fechamento aceito e por cliente, as linhas da base (categoria, valor, contrato) e o que ficou de fora; o cliente do contrato vem do Commercial/Parties pelos Contracts.
- **Base (D1, D2):** soma das linhas do fechamento aceito cuja categoria tem `bills_nfse = true`, em `decimal(18,2)`, por cliente. As linhas `repasse_terceiros` e as demais ficam em "fora da base". Linha `ajuste` entra pela competência do fechamento (INT-09b CA 7) e segue a marca da sua categoria.
- **Quem pode ser sugerido:** só fechamento `Accepted` (INT-09b); fechamento recusado ou aguardando aceite não gera sugestão.
- **Valor da nota** = base; ISS, retenções e IBS/CBS pela regra de prestação de serviço (FIS-02b); município da prestação = o do tomador/prestador conforme a regra do município no Emissor; o BemAqui não calcula padrão de município.
- **Eventos:** consome `PeriodClosingAccepted` (para a pauta "Notas do mês a emitir"); publica `InvoiceAuthorized`/`InvoiceCancelled` com `type = NFSe` e o vínculo ao fechamento; o aviso ao aplicativo reaproveita o `invoice.authorized` já existente (plano §10).
- **Ligação com o resultado (D4, com os CAs da A1, CA 20):** a nota é faturamento, não receita nova: a receita do DRE já entrou pelo aceite do fechamento (INT-09b). A nota consolidada não entra em `Counted()`, `RevenueAsync` nem `InvoicedByProjectAsync`; o "faturado" vem de consulta própria.

## Escopos e permissões
`fiscal.view`, `fiscal.create` (emitir), `fiscal.approve` (cancelar), `fiscal.edit` (rascunho) e, para a marca no mapa, `partner_apps.edit` + `finance.edit` (INT-13) + `fiscal.edit` (CA 12). **Nenhuma permissão nova** no `ModuleCatalog`. Escopo da API do aplicativo: leitura da nota ligada ao seu fechamento (`GET /api/v1/integration/period-closings/{externalId}` ganha o bloco `invoices`, aditivo).

## Auditoria
Marca "entra na base" alterada (antes e depois), sugestão confirmada (clientes, bases, totais), cliente excluído do mês, nota emitida, recusada e cancelada, `base_snapshot` gravado, confirmação `confirmNfseBase`.

## Telas e estados
- **Fiscal → Notas do mês** (`/app/fiscal/notas-do-mes`): seletor de aplicativo e competência; lista por cliente com base, "fora da base", impostos e situação; separação "Incompletos" (CA 7) e "Já faturados" (CA 8); botão "Emitir notas selecionadas".
- **Estados:** carregando; vazio ("Nenhum fechamento aceito para faturar. Aceite o fechamento em Financeiro → Fechamentos do aplicativo"); erro com "Tentar de novo"; competência já faturada; município não habilitado/produção restrita não conferida (CA 19); processando; recusada com motivo.
- **Verbos:** "Emitir notas selecionadas" / "Notas enviadas"; "Cancelar NFS-e" / "NFS-e cancelada".
- **Propositivo:** o aceite do fechamento oferece "Emitir as notas do mês" no `NextSteps` e a pauta mostra "Notas do mês a emitir"; formulário vem com todos os clientes completos marcados; o sistema sugere, a pessoa confirma.
- **400 px:** lista em cartões; o diálogo grande vira tela cheia.
- **Ajuda:** `Ajuda/fiscal-notas-do-mes.md` (rota, aba, `modulo: fiscal`), `<Dica>` em "Entra na base da NFS-e", "Fora da base" e "Competência"; `Ajuda/configuracoes-integracoes-mapa-de-contas.md` e `Ajuda/financeiro-fechamentos.md` atualizadas no mesmo commit.

## Plano de testes
- **Unidade:** base por cliente (marcada e não marcada, ajuste, base zero); recalculo na confirmação (CA 16); `base_snapshot`.
- **Integração (Testcontainers + `FakeFiscalEmitter`):** sugestão a partir de fechamento aceito e recusado (CA 1, 2); alteração da base só pela marca (CA 3); emissão, autorização e e-mail (CA 4, 5); `invoice.authorized` ao aplicativo e ligação ao fechamento (CA 6); cliente incompleto (CA 7); competência já faturada e concorrência (CA 8, 15); cancelamento e nova sugestão (CA 10); marca auditada, vale só adiante, categoria Fora da DRE (CA 11 a 13); `base_changed` (CA 16); mudança de mapa depois da emissão (CA 17); bloqueio sem registro da produção restrita (CA 19). Acesso só para regra própria (IDOR, aplicativo só lê); as três camadas já são varridas.
- **Homologação (manual):** uma NFS-e em **produção restrita do Emissor Nacional** para o município 3549904, conferida e registrada no roteiro (CA 19).
- **E2E:** só no fechamento da feature, não por story.

## Não faz
- NF-e (venda de produto); retenções além das que o Emissor já calcula; nota por operação ou por transação; editar valor da nota à mão; emitir sozinho; recalcular nota já emitida; gerar nota de fechamento recusado; NFS-e de outros municípios além do configurado no Emissor (cada município novo é configuração lá e conferência em produção restrita); reabrir competência (INT-09b).

## Decisões (D1 a D6)
- **D1 (PO, 07/12/2026).** Story desbloqueada; a base da nota é configurável por categoria no mapa de contas; a resposta da contadora a P-31 e P-32 vira configuração.
- **D2 — Valor da nota não é editável (pendente de confirmação do PO).** A base só muda pela marca do mapa; ajuste pontual é por ajuste no fechamento seguinte. Evita nota divergente do resultado aceito.
- **D3 — Marca vale por competência (revisada 08/12/2026; P1 confirmada pelo PO).** A marca tem vigência por competência (`effective_from`); a base é resolvida pela competência do fechamento e congela depois da primeira nota ativa da competência; `base_snapshot` imutável (CA 12 e 17).
- **D4 — Nota é faturamento, não receita (confirmada; CAs da A1).** A receita do DRE entra no aceite do fechamento; a nota não lança receita, não inicia corte fiscal e não entra em `Counted()` (CA 20).
- **D5 — Uma nota por cliente, competência e aplicativo (pendente de confirmação do PO).** Cliente com contratos em mais de um aplicativo recebe uma nota por aplicativo; consolidar entre aplicativos fica fora.
- **D6 — Trava de produção restrita (mecanismo da A4, CA 19).** Registro na plataforma, por município e emitente, só pelo operador da plataforma (P5 confirmada), auditado; "em produção" vem do `GET /me` do Emissor.

## Perguntas ao PO (confirmadas em 08/12/2026)
- **P1 — Vigência por competência:** sim (D3).
- **P2 — Base negativa:** bloquear a nota; correção é cancelar e emitir de novo (CA 9).
- **P3 — Contadora:** tomador, prazos do município, competência de mês anterior e prazo de cancelamento. **Decisão do PO (08/12/2026): fica com a empresa cliente, na área dela** (com a contadora dela). Não é pré-condição nossa: o sistema deixa configurável o que varia (prazo) e mostra a recusa da prefeitura ou da Sefin com o motivo e o próximo passo.
- **P4 — Produção travada até mapa e código do serviço conferidos:** sim (CA 26).
- **P5 — Só o operador da plataforma registra a produção restrita:** sim (CA 19).

## Pontos em aberto
- Código do serviço (item da LC 116 e NBS) para intermediação no Emissor Nacional: pré-configurado em Configurações → Fiscal e **a confirmar com a contadora** (não bloqueia; é configuração).
- Rótulo padrão das categorias que entram na base: "A confirmar com a contadora" (P-31).

## Definition of Done
- [ ] Critérios de aceite atendidos, com os de segurança (CA 15 a 31).
- [ ] Testes de unidade e integração passando; produção restrita conferida e registrada (CA 19).
- [ ] Migration aditiva criada; permissões só do `ModuleCatalog`.
- [ ] Telas com carregando, vazio e erro, inclusive a 400 px; ajuda escrita e teste de cobertura passando.
- [ ] Efeito fiscal com confirmação; próximo passo propositivo; auditoria ligada.
- [ ] OpenAPI e cliente Orval regenerados; guia público da API financeira atualizado (bloco `invoices` do fechamento).
- [ ] `docs/03-modelo-dados.md`, `docs/04-fluxos-estados.md` e `docs/operacao/emissor-fiscal.md` atualizados; story marcada no backlog.

## Quality gates
- Agentes previstos: @dev, @qa, revisão de segurança (cyber), contadora (conferência dos códigos e da base).
- Gate: CA 1, 4, 8, 12, 15, 16, 17, 19, 20, 21 e 26 obrigatórios.
