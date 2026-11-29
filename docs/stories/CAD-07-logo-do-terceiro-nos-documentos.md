# CAD-07 — Logo do cliente e do fornecedor nos documentos

| Campo | Valor |
|---|---|
| ID | CAD-07 |
| Título | Logo opcional no cadastro do terceiro (ficha e lista), no cabeçalho do orçamento, do contrato e do aditivo (cliente) e do pedido de compra e da cotação (fornecedor), ao lado do logo da empresa, congelado no documento aprovado |
| Tamanho | P |
| Status | Done |
| Requisitos | Backlog "Pós-go-live: melhorias", CAD-07 · decisões do PO de 29/11/2026 · ADR 0045 (modelo único de PDF) · ADR 0006 (módulos só por contratos) |
| Dependências | UX-01 (componente e regras de imagem), CAD-01a (terceiros), COM-03/COM-04a/EXP-04 (PDFs do comercial), CMP-03b/EXP-03 (PDFs de compras) |
| Bloqueia | — |

## User story
Como **vendedor ou comprador**, quero **que o orçamento, o contrato e o pedido saiam com o logo do cliente ou do fornecedor ao lado do nosso**, para **o documento parecer feito para ele, sem montar nada à mão**.

## Critérios de aceite
**Cadastro**
1. **Dado** `parties.edit`, **quando** abro a aba Dados do terceiro, **então** vejo o quadro "Logo" com o componente da UX-01 (ajuste automático e prévia) e posso enviar, trocar ou remover o logo ("Remover logo", com confirmação "Logo removido"). Sem `parties.edit`, só vejo o logo.
2. **Dado** um logo limpo pelo antivírus, **quando** abro a ficha ou a lista de terceiros, **então** ele aparece ao lado do nome (miniatura na lista); sem logo, a lista mostra só o nome, como hoje.
3. **[Segurança]** **Dado** o dono `PartyLogo`, **quando** registrado, **então** declara módulo `parties` (ler `parties.view`, gravar `parties.edit`), PNG/JPG/WebP (SVG não: o navegador converte; revisão de segurança), 1 MB, 1024 px, 1.048.576 px, conferência de que o terceiro existe e não está excluído, e só aceita envio pela rota do terceiro (as rotas genéricas de anexos recusam). O download do logo é pela rota do terceiro (`GET /parties/{id}/logo/{logoId}`): logo de outro terceiro responde 404 (IDOR) e o arquivo sai com `nosniff` e CSP `sandbox`.
4. **[LGPD]** Cadastro anonimizado não aceita logo (409 `party_anonymized`); a anonimização remove o logo do terceiro e apaga o conteúdo de todos os logos dele; o download do logo de terceiro anonimizado responde 404 e o documento congelado sai sem o logo. *(M1 da revisão de segurança.)*
5. **Auditoria:** trocar ou remover o logo fica no histórico do terceiro (`Party.LogoAttachmentId`).

**Documentos**
6. **Dado** um cliente com logo, **quando** gero o PDF do orçamento (rascunho ou enviado), **então** o cabeçalho mostra o logo da empresa e, ao lado, o logo do cliente.
7. **Dado** o orçamento aprovado, **quando** o cliente troca o logo depois, **então** o PDF do orçamento aprovado, do contrato e do aditivo aprovado continuam com o logo da aprovação (congelado: `PartyLogoId` gravado na aprovação, que aponta para um anexo que nunca muda).
8. **Dado** um fornecedor com logo, **quando** gero o PDF do pedido de compra ou o pedido de cotação para ele, **então** o cabeçalho mostra o logo do fornecedor; o pedido aprovado fica com o logo da primeira aprovação.
9. **Dado** um terceiro sem logo, ou um documento aprovado antes desta story, **quando** gero o PDF, **então** ele sai exatamente como hoje (regressão Konebras).
10. Nota fiscal (DANFE do emissor) e boleto seguem o padrão oficial: nunca recebem o logo do terceiro.
11. Logo pendente ou infectado nunca sai no PDF.

**Ajuda**
12. A ajuda da ficha do terceiro (aba Dados) explica o logo, onde ele aparece e o congelamento.

## Permissões, eventos e tabelas
- Sem permissão nova (`parties.view`/`parties.edit`).
- Colunas novas (migration aditiva `PartyLogos`): `parties.parties.logo_attachment_id`, `commercial.quotes.party_logo_id`, `commercial.contracts.party_logo_id`, `commercial.contract_amendments.party_logo_id`, `purchasing.purchase_orders.party_logo_id` (todas `uuid null`).
- Contrato novo `IPartyLogos` (Parties.Contracts): logo atual de um terceiro e conteúdo de um logo **daquele** terceiro, só limpo.

## Telas e estados
- Aba Dados do terceiro: quadro "Logo" (vazio com ação, carregando, erro ao carregar a imagem, aguardando verificação).
- Lista de terceiros: miniatura 32 px na coluna Nome.

## Plano de testes
- Integração `PartyLogoTests`: envio pela rota do terceiro (com ajuste já feito), IDOR de leitura, rota genérica recusada, sem permissão (403 vem da varredura), anonimizado, remover, lista com `logoId`, PDF do orçamento com e sem logo (regressão), congelamento na aprovação do orçamento (troca depois não muda o id congelado), pedido de compra.
- Unidade: cabeçalho do PDF com e sem logo do terceiro (`PdfDocumentFrame` renderiza nos dois casos).
- Vitest: quadro de logo do terceiro.

## Tarefas
1. [x] Domínio e migration (`Party.LogoAttachmentId`, `PartyLogoId` nos documentos).
2. [x] `PartyLogoService` (enviar, remover, baixar), rotas e dono `PartyLogo`; `IPartyLogos`.
3. [x] `PdfFrame.PartyLogo` e cabeçalho com os dois logos.
4. [x] Congelamento na aprovação do orçamento (e no contrato criado), do aditivo e do pedido de compra; uso nos PDFs (orçamento, contrato, aditivo, pedido de compra, pedido de cotação).
5. [x] Front: quadro de logo na aba Dados, miniatura na lista; ajuda.
6. [x] Testes.

## Dev Notes
- Congelar = gravar o **id do anexo** na aprovação. O anexo é imutável (trocar o logo cria outro anexo), então o PDF do aprovado sempre lê o mesmo arquivo. Documento aprovado antes desta story tem `PartyLogoId` nulo e sai sem logo do terceiro, como hoje.
- Regra por documento: orçamento `Approved` → congelado; contrato → sempre congelado (nasce na aprovação); aditivo com `ApprovedAt` → congelado; pedido de compra com `ApprovedAt` → congelado (o id é gravado só na primeira aprovação); pedido de cotação → sempre o atual (não tem aprovação).
- O Commercial e o Purchasing não leem `shared.attachments`: pedem o conteúdo ao `IPartyLogos`, que confere dono, terceiro e varredura.
- Removido ou trocado o logo, o terceiro fica sem ele; o arquivo antigo só fica se algum documento aprovado o congelou (`IPartyLogoReferences`, respondido pelo Commercial e pelo Purchasing); senão é apagado do storage (revisão de segurança B3).
- Anonimização (LGPD): o conteúdo de todos os logos do terceiro é apagado (`RemoveContentAsync`, como o HR), a rota do logo responde 404 e o documento congelado sai sem ele (revisão de segurança M1).

## Fora do escopo
- Logo no pedido de venda, nas OS e no termo de aceite (o backlog lista só orçamento, contrato, aditivo, pedido de compra e cotação).
- NF-e e boleto (padrão oficial, decisão do PO).

## Change Log
| Data | Autor | Mudança |
|---|---|---|
| 29/11/2026 | Claude (dev) | Story escrita a partir do backlog (CAD-07) e das decisões do PO de 29/11/2026. |
| 29/11/2026 | Claude (revisão de segurança) | IDOR: o logo só sai pela rota do terceiro, com o id do terceiro e o id do logo conferidos juntos (`DownloadCheckedAsync`); dono `CheckedOnly` para as rotas genéricas de anexo não servirem de atalho; `OwnerExists` recusa terceiro excluído. Upload com as regras da UX-01 (tipo pelo conteúdo, tamanho, lado, pixels, SVG limpo, ClamAV). Download com `nosniff` + CSP `sandbox`. Cadastro anonimizado não aceita logo e a anonimização limpa o vínculo. |
| 29/11/2026 | Claude (revisão de arquitetura) | Arquivo no `IFileStorage` (`Storage__Root`), linha em `shared.attachments` com dono `PartyLogo`/id do terceiro; o terceiro aponta o logo atual (`logo_attachment_id`, auditado). Documentos de outros módulos guardam só o id congelado e pedem o conteúdo ao contrato `IPartyLogos` (ADR 0006). Cabeçalho do PDF continua num lugar só (`PdfDocumentFrame`), com o logo do terceiro opcional no `PdfFrame`. |
| 29/11/2026 | Claude (revisão de UX) | Quadro do logo na aba Dados (onde estão os dados do terceiro), miniatura na lista só quando há logo (a lista não muda para quem não usa), remover com confirmação, ajuda explica onde aparece e o congelamento. |
| 29/11/2026 | Claude (decisão sem o PO, opção mais segura) | (1) Pedido de cotação não tem aprovação: usa sempre o logo atual. (2) Pedido de compra congela na **primeira** aprovação (a reaprovação por correção de preço mantém o logo). (3) Documento aprovado antes da story fica sem logo do terceiro (não "descongela" para o atual). (4) A anonimização remove o vínculo do logo (o anexo é dado do titular). |
| 29/11/2026 | Claude (dev) | Implementada. |
| 29/11/2026 | Claude (dev) | Verificação: .NET 58/58 (SvgSanitizer, PdfPartyLogo, PdfFrame, AttachmentPolicy, QuoteTests.Logo_do_cliente, PurchaseOrderPartyLogo, CompanySettings.Logo*, AssetTests.Foto_sai) e 11/11 (OpenApiDocument, EndpointAuthorization); Vitest 167/167 nas pastas tocadas; lint, tsc -b e build ok. Sem E2E (por feature). |
| 29/11/2026 | Claude (dev) | Revisão de segurança: SVG removido do servidor (ver UX-01; o `PartyLogo` aceita só PNG, JPG e WebP). (M1) Anonimização apaga o conteúdo dos logos do terceiro e o download responde 404 para o terceiro anonimizado; o documento congelado sai sem o logo. (B3) Logo removido ou trocado que nenhum documento aprovado congelou tem o arquivo apagado (`IPartyLogoReferences` no Commercial e no Purchasing). |
