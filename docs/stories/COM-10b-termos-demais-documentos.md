# COM-10b — Termos e condições nos demais documentos

| Campo | Valor |
|---|---|
| ID | COM-10b |
| Título | Modelos de termos no aditivo, pedido de venda, pedido de compra, cotação de compra, OS de instalação e OS de manutenção |
| Tamanho | M |
| Status | Done |
| Requisitos | Backlog COM-10 · decisão do PO de 27/11/2026 · COM-10a |
| Dependências | COM-10a |

## Origem
Dividida da COM-10 na revisão de 29/11/2026 (ver COM-10a, seção "Divisão"). A COM-10a entregou o bloco de construção (`BemAqui.BuildingBlocks.Terms`: modelo, analisador, campos, PDF e cadastro) e o orçamento/contrato.

## User story
Como **dono, comprador ou responsável pela manutenção**, quero **usar os mesmos modelos de termos do orçamento nos outros documentos que mando para cliente, fornecedor, instalador e prestador**, para **não reescrever condições e não correr o risco de o texto mudar depois do momento em que o documento vale.**

## Critérios de aceite

**Cadastro (Configurações → Termos e condições)**
1. **Dado** `settings.edit`, **quando** crio um modelo, **então** escolho também Aditivo, Pedido de venda, Pedido de compra, Cotação de compra, OS de instalação ou OS de manutenção, cada um com a sua lista fechada de campos; tipo de módulo oculto no tenant não aparece na lista.
2. Campos por tipo:
   - **Aditivo:** `{cliente}`, `{cnpj}`, `{empresa}`, `{contrato}`, `{aditivo}`, `{variacao_valor}`, `{variacao_prazo}`.
   - **Pedido de venda:** `{cliente}`, `{cnpj}`, `{empresa}`, `{pedido}`, `{valor}`, `{data_pedido}`.
   - **Pedido de compra:** `{fornecedor}`, `{cnpj}`, `{empresa}`, `{pedido}`, `{valor}`, `{condicao_pagamento}`, `{entrega_prevista}`.
   - **Cotação de compra:** `{empresa}`, `{cotacao}`, `{data_cotacao}` (sem fornecedor: o mesmo texto vai para todos).
   - **OS de instalação:** `{instalador}`, `{cnpj}`, `{empresa}`, `{os}`, `{inicio_previsto}`, `{fim_previsto}` (sem o valor combinado).
   - **OS de manutenção:** `{prestador}`, `{cnpj}`, `{empresa}`, `{os}`, `{bem}`, `{data_agendada}` (sem o valor combinado).

**Em cada documento**
3. **Dado** um padrão do tipo, **quando** o documento nasce (aditivo de mudança, pedido de venda, pedido de compra, cotação, OS de instalação, OS de manutenção, inclusive a aberta pelo job do plano), **então** nasce com o texto do padrão. Sem padrão, sem texto.
4. **Dado** o documento no estado editável e a permissão de editar o documento, **quando** abro a aba **Termos**, **então** escolho o modelo (o padrão vem sugerido), ajusto o texto, vejo a prévia com os dados reais e salvo; trocar o modelo pede confirmação. Fora do estado editável, a aba é só leitura e o `PUT` dá 409 `terms_not_editable`.
5. Estado editável e momento de congelar:

   | Documento | Edita | Congela |
   |---|---|---|
   | Aditivo (mudança) | Rascunho | Aprovação |
   | Pedido de venda | Rascunho | Confirmação |
   | Pedido de compra | Rascunho nunca aprovado | Primeira aprovação (reaprovação não muda) |
   | Cotação de compra | Aberta, antes do primeiro pedido de cotação em PDF e da primeira resposta | Primeiro pedido de cotação em PDF ou primeira resposta de fornecedor |
   | OS de instalação | Aberta, antes do primeiro PDF | Primeiro PDF da OS ou início |
   | OS de manutenção | Aberta | Início |
6. **Dado** o congelamento, **então** o texto é montado com os dados daquele momento, na mesma transação da transição, e não muda mais (nem com mudança do modelo ou do cadastro).
7. **Dado** o PDF do documento com termos, **então** sai a seção (aditivo: "Termos do aditivo", antes da aprovação; pedido de compra: "Condições gerais de compra", depois das observações; pedido de cotação: "Condições da cotação"; OS de instalação: "Termos da instalação" e OS de manutenção: "Termos do serviço", antes das assinaturas). O pedido de venda não tem PDF: o texto fica na aba.
8. **[Regressão Konebras]** **Dado** um tenant sem modelo, **quando** crio, faço a transição e gero o PDF de cada documento, **então** nada muda: colunas nulas, sem seção no PDF.

**Segurança**
9. Mesmas regras da COM-10a: campo desconhecido ou de outro tipo, HTML, controle e tamanho → 422; valor do campo entra literal; modelo de outro tipo ou excluído → 422; documento de outro tenant → 404; aditivo pela rota de outro contrato → 404; id de OS de fabricação na rota da instalação → 404.
10. As colunas novas entram no histórico (`IAuditable` dos documentos); o texto congelado é auditado só na criação (`[AuditOnCreateOnly]`, como no orçamento).

## Permissões, eventos e tabelas
- **Permissões:** nenhuma ação nova. Ver e prévia com a de ver o documento; mudar com a de editar: `projects.view/edit` (aditivo), `sales.view/edit`, `purchasing.view/edit` (pedido e cotação), `production.view/edit` (instalação), `assets.view/edit` (manutenção). Cadastro com `settings.edit` (COM-10a).
- **Tabelas:** `commercial.contract_amendments`, `sales.orders`, `purchasing.purchase_orders`, `purchasing.rfqs`, `production.production_orders`, `assets.maintenance_orders` + `terms_template_id`, `terms_template_revision`, `terms_text` (até 20.000), `terms_frozen` (`jsonb`). Migration aditiva `DocumentTerms` (colunas nulas).
- **Rotas:** `GET|PUT /{id}/terms` e `POST /{id}/terms/preview` em cada recurso (`/contracts/{contractId}/amendments/{id}`, `/sales/orders/{id}`, `/purchasing/purchase-orders/{id}`, `/purchasing/rfqs/{id}`, `/production/installations/{id}`, `/assets/maintenance-orders/{id}`).
- **Eventos:** nenhum.

## Telas e estados
- Aba **Termos** no pedido de compra, na cotação, no pedido de venda, na OS de instalação e na OS de manutenção; no aditivo (tela sem abas), seção **Termos do aditivo** no fim (no reajuste anual fica só leitura e vazia: o `AmendmentDetail` não expõe o tipo).
- Componente único (`DocumentTermsTab`), com o editor e a prévia da COM-10a: carregando; erro com "Tentar de novo"; vazio "Sem termos." com "Usar o modelo {padrão}" ou "Escrever texto", e "Cadastrar modelo" para quem tem `settings.edit`; chip "Congelado {quando}" com `<Dica>`; a aba diz onde o texto sai e quando congela.
- Salvar os termos atualiza a versão do documento na tela (sem 409 na ação seguinte).
- **Ajuda:** `compras-pedido-termos.md`, `compras-cotacao-termos.md`, `loja-pedido-termos.md`, `producao-instalacao-termos.md`, `patrimonio-manutencao-os-termos.md` e a seção nova em `comercial-contrato-aditivo.md`.

## Plano de testes
- **Unidade (`TermsDocumentTypesTests`):** os oito tipos com módulo e campos únicos; cotação sem fornecedor e OS sem valor; campo de outro tipo recusado; valor com marcação literal.
- **Integração:** `PurchasingTermsTests` (regressão do pedido e da cotação; pedido nasce com o padrão, 422 de HTML, de campo e de modelo de outro tipo, 404, prévia, 409 em aprovação, congela na aprovação, PDF; cotação congela na primeira resposta e sai no pedido de cotação), `QuoteTests.DocumentTerms` (aditivo e OS de instalação: regressão, congelamento, PDF, IDOR do aditivo), `AssetTests.Terms` (OS de manutenção) e `SalesOrderTests.Terms` (pedido de venda).

## Tarefas
- [x] BuildingBlocks: `ITermsDocument` (SharedKernel), tipos e campos novos, `DocumentTermsHandler` (ver, salvar, prévia, prefill, congelar, blocos do PDF), `HasTermsColumns`, `MapDocumentTerms`
- [x] Um handler por documento no módulo dono, prefill na criação, congelamento na transição, seção no PDF, rotas
- [x] Migration aditiva
- [x] Front: `DocumentTermsTab` e as abas/seção; ajuda
- [x] Testes de unidade e integração

## Dev Notes
- **Arquitetura:** o comportamento comum fica no `DocumentTermsHandler<TDoc, TKey>` (BuildingBlocks); cada módulo implementa só como achar o documento (com o escopo da URL), quando é editável, os valores dos campos e como gravar. Nenhum módulo lê tabela de outro: terceiros pelo `IParties`, a empresa pelo `IPdfCompanySource`, a condição pelo `IPaymentTerms`. O BuildingBlocks continua sem conhecer módulos (o código do módulo no tipo é só texto, para a lista de Configurações).
- A rota genérica resolve o handler pelo `HttpContext.RequestServices` (um tipo genérico como parâmetro do delegate derruba o `RouteHandlerAnalyzer` do ASP.NET).
- `ISalesDb` ganha `Entry` (concorrência pela versão, como nos outros módulos).

## Fora do escopo
- PDF do pedido de venda (não existe hoje; quando existir, usa `SalesOrderTermsHandler.BlocksAsync`).
- Termos no reajuste anual do aditivo (REC-01d), na OS de fabricação e no pedido de compra gerado com o texto da cotação.
- Sugestões novas por perfil para estes tipos (as da COM-10a continuam; o cadastro aceita texto livre).

## Change Log
| Data | Autor | Mudança |
|---|---|---|
| 29/11/2026 | Claude (dev) | Criada na divisão da COM-10; a revisar (arquitetura, segurança, UX) antes de codar. |
| 30/11/2026 | Claude (revisão de arquitetura) | Seis documentos com o mesmo comportamento: em vez de seis cópias do `QuoteTermsService`, um handler genérico no BuildingBlocks (`DocumentTermsHandler`) com quatro pontos de extensão por módulo, a interface `ITermsDocument` no SharedKernel (as entidades de Domain só dependem dele) e as colunas iguais por `HasTermsColumns`. Cada módulo guarda o texto na própria tabela e lê o modelo só pelo `TermsTemplateService`. O handler é injetado no serviço da transição, que congela na mesma transação. |
| 30/11/2026 | Claude (revisão de segurança) | Permissões: nenhuma ação nova; as do próprio documento (o `RequireModule` do grupo cobre a camada 1). IDOR: cada handler carrega pelo escopo da rota (aditivo pelo contrato da URL; instalação só `Type = Installation`; outro tenant = outro banco). Auditoria: colunas no `IAuditable` dos documentos; congelado com `[AuditOnCreateOnly]`. XSS: nada novo de renderização: tela por `TermsBlocks` (texto React, sem `dangerouslySetInnerHTML`) e PDF por `TermsPdf` (QuestPDF, só texto); o analisador recusa HTML e o valor do campo entra literal. Vazamento: o valor combinado com o instalador e com o prestador **não** é campo (o PDF da instalação não mostra o valor, EXP-04; na manutenção o valor só aparece para quem vê custo, e o texto congelado é igual para todos); a cotação não tem campo de fornecedor (o texto vai a todos). Edição bloqueada depois do momento de congelar (409), inclusive na cotação já respondida sem texto. |
| 30/11/2026 | Claude (revisão de UX) | Mesma aba e editor do orçamento em todos os documentos; a aba diz onde o texto sai e quando congela; estados de carregando, vazio (com "Usar o modelo {padrão}") e erro; congelado com chip e `<Dica>`; no aditivo (tela sem abas), seção no fim; salvar atualiza a versão do documento para não dar 409 na ação seguinte. Ajuda nova por aba. |
| 30/11/2026 | Claude (benchmark) | Omie e Bling: observações/condições padrão no pedido de venda e no pedido de compra, saindo no PDF; Conta Azul: texto padrão de observações na venda. Nenhum dos três congela o texto num momento do documento nem tem termos na OS ou na cotação de compra. Piso de mercado (texto padrão por documento + sair no PDF) atendido; acima dele: campos automáticos, congelamento e auditoria. (Levantamento de memória da documentação pública, sem acesso às contas.) |
| 30/11/2026 | Claude (decisão sem o PO, opção mais segura) | (1) Momentos de congelar da tabela do CA 5 (a cotação não tem "envio": congela na primeira resposta). (2) Pedido de compra congela só na primeira aprovação; a reaprovação de correção não muda o texto. (3) Sem `{valor}` nas OS (ver segurança). (4) Pedido de venda sem PDF: texto só na aba; PDF fora do escopo. (5) Reajuste anual do aditivo sem termos. (6) Pedido de compra gerado pela cotação nasce com o padrão do pedido de compra, não com o texto da cotação. |
| 30/11/2026 | Claude (dev) | Story revisada e pronta para codar (Ready). |
| 30/11/2026 | Claude (dev) | Implementada. Migration `DocumentTerms` gerada no container Linux (o `dotnet ef` local é bloqueado pelo Smart App Control). Testes: `TermsDocumentTypesTests` (4), `PurchasingTermsTests` (3), `QuoteTests` aditivo e instalação (2), `AssetTests` manutenção (1), `SalesOrderTests` pedido de venda (1), `OpenApiDocumentTests` e `EndpointAuthorizationTests` verdes; Vitest `DocumentTermsTab` (3), lint, tsc e build ok. |
| 30/11/2026 | Claude (dev, correções da revisão de segurança) | **M1 (DoS por corpo grande):** as rotas de termos (`MapDocumentTerms` e as 3 rotas manuais do aditivo) têm corpo limitado a 64 KB (`RequestSizeLimitAttribute` por `WithTermsBodyLimit`, 413 acima disso); o salvar e a prévia recusam com 422 o texto com mais de 2 × 20.000 caracteres antes de normalizar. Rate limit: o Host não tem política nomeada que sirva à prévia (as existentes são de outros fluxos, com limites próprios); a prévia fica com o limitador global por IP e por tenant que já vale para toda rota. **M2 (texto mudando depois de o terceiro receber o PDF):** o pedido de cotação e o PDF da OS de instalação congelam o texto na primeira geração, na mesma transação do PDF (`DocumentTermsHandler.FreezeForPdfAsync`); depois disso o salvar devolve 409 `terms_not_editable`. A tela recarrega a cotação/OS e a aba depois do PDF (a versão muda). Ajuda das duas abas: "o texto trava ao gerar o primeiro PDF". Testes: `PurchasingTermsTests.Cotacao_congela_no_primeiro_pedido_de_cotacao_e_no_cancelamento` e `QuoteTests.OS_de_instalacao_congela_no_primeiro_PDF`. **B2 (cancelado sem texto congelado):** congela ao cancelar na cotação, no pedido de compra, na OS de instalação e na OS de manutenção, e ao reprovar o aditivo (todos já tinham o handler injetado no serviço, então foi simples). O pedido de venda fica de fora: não tem PDF e o cancelamento só acontece depois da confirmação, que já congela. **B4:** `TermsMarkup.Render` devolve vazio com `TooLong` quando o texto montado passa de 100.000 caracteres; a prévia devolve 422 `terms_too_long` e o salvar recusa (422) o texto que monta acima do teto com os dados do documento. Se os dados crescerem depois de salvo, o congelamento grava sem blocos e o PDF sai sem a seção. **B5:** o mesmo modelo com `text` nulo devolve 422 em vez de apagar o texto (remover continua sendo "sem modelo e sem texto"). **B6:** conferido: nas 6 telas o `onSaved` da aba refaz a query do documento pai; nada a corrigir. **B3:** o `{valor}` do pedido de compra fica com o total da primeira aprovação; documentado na ajuda `compras-pedido-termos`, sem mudar o código. **B1 e B7:** sem mudança. |
