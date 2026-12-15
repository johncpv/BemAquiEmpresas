# SIG-14 — Pedido de venda: PDF do pedido e assinatura

| Campo | Valor |
|---|---|
| ID | SIG-14 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-09 |
| Bloqueia | — |
| Ordem de execução | 16 de 29 (Entrega 2) |

## User story
Como **vendedor**, quero **mandar o pedido de venda para o cliente assinar**, para **ter o aceite antes de separar.**

## Contexto e referências
- Hoje não existe PDF do pedido de venda, só a lista de separação. Esta story cria o PDF.

## Critérios de aceite
1. **Dado** um pedido de venda, **quando** gero o PDF, **então** ele sai no modelo único (`PdfDocumentFrame`), com itens, valores, condições, entrega e os termos congelados do pedido.
2. **Dado** o pedido, **quando** envio para assinatura, **então** o cliente vem sugerido como signatário.
3. **Dado** o envelope concluído, **quando** abro o pedido, **então** vejo "Aceito pelo cliente" e a sugestão do próximo passo do pedido; nada é separado nem faturado sozinho.
4. **Dado** o pedido alterado depois do envio, **quando** o envelope está em andamento, **então** ele é invalidado como na SIG-09.
5. **Dado** um pedido de canal de venda (marketplace), **quando** abro, **então** o botão não aparece (o aceite é do canal).
6. **Dado** o PDF do pedido, **quando** baixo, **então** o download fica na auditoria.

## Permissões, eventos e tabelas
- **Sales:** `SalesOrderPdfDocument`, endpoint do PDF, registro `ISignableDocument`.

## Telas e estados
Botão "PDF" e "Enviar para assinatura" no pedido. **Ajuda:** ajuda do pedido, aba documentos.

## Plano de testes
- **Integração:** PDF, invalidação, pedido de canal sem botão.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Conferir com as stories de Marketplaces em curso se o pedido de canal ganha PDF próprio.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
