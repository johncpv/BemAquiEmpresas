# COM-10b — Termos e condições nos demais documentos

| Campo | Valor |
|---|---|
| ID | COM-10b |
| Título | Modelos de termos no aditivo, pedido de venda, pedido de compra, cotação de compra, OS de instalação e OS de manutenção |
| Tamanho | M |
| Status | Draft |
| Requisitos | Backlog COM-10 · decisão do PO de 27/11/2026 · COM-10a |
| Dependências | COM-10a |

## Origem
Dividida da COM-10 na revisão de 29/11/2026 (ver COM-10a, seção "Divisão"). A COM-10a entregou o bloco de construção (`BemAqui.BuildingBlocks.Terms`: modelo, analisador, campos, PDF e cadastro) e o orçamento/contrato.

## Escopo
- Tipos novos em `TermsDocumentTypes` (aditivo, pedido de venda, pedido de compra, cotação de compra, OS de instalação, OS de manutenção), cada um com a sua lista fechada de campos.
- Em cada módulo: colunas próprias (modelo, revisão, texto e texto congelado), aba "Termos" no documento, seção no PDF e congelamento no momento próprio (aprovação do aditivo e do pedido, envio da cotação, emissão da OS).
- Regressão por módulo: sem modelo, o documento sai como hoje.

## Change Log
| Data | Autor | Mudança |
|---|---|---|
| 29/11/2026 | Claude (dev) | Criada na divisão da COM-10; a revisar (arquitetura, segurança, UX) antes de codar. |
