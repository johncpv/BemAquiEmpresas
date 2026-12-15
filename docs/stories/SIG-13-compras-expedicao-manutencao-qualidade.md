# SIG-13 — Pedido de compra, romaneio, OS de manutenção e qualidade

| Campo | Valor |
|---|---|
| ID | SIG-13 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-09 |
| Bloqueia | — |
| Ordem de execução | 15 de 29 (Entrega 2) |

## User story
Como **comprador, expedição e manutenção**, quero **colher o aceite do fornecedor, o recebimento do cliente e o visto da manutenção por assinatura**, para **ter o comprovante no documento.**

## Contexto e referências
- Nenhum destes muda estoque ou financeiro pela assinatura.

## Critérios de aceite
1. **Dado** o pedido de compra enviado, **quando** envio para assinatura, **então** o contato do fornecedor vem sugerido; concluído, o pedido mostra "Aceito pelo fornecedor".
2. **Dado** o romaneio confirmado, **quando** envio para assinatura, **então** uso o PDF já guardado; concluído, o romaneio mostra "Recebimento assinado" e guarda o comprovante; o estoque não muda.
3. **Dado** a OS de manutenção, **quando** envio para assinatura, **então** quem executou e quem conferiu vêm sugeridos; concluído, a tela sugere "Concluir OS".
4. **Dado** a inspeção de qualidade, **quando** o inspetor assina (interno, 2FA no ato), **então** o PDF da inspeção guarda a assinatura; a decisão de qualidade continua exigindo `production.approve_quality`.
5. **Dado** a não conformidade, **quando** envio para assinatura, **então** os responsáveis internos assinam o registro.
6. **Dado** o módulo desligado, **quando** abro qualquer uma dessas telas, **então** nada de assinatura aparece.
7. **[Segurança]** O romaneio leva nome de motorista e placa: o envelope herda a regra de quem pode ver o romaneio.

## Permissões, eventos e tabelas
- **Purchasing, Production e Assets:** registros `ISignableDocument`.

## Telas e estados
Botão e bloco "Assinaturas" em cada tela. **Ajuda:** atualizar `compras-pedido-documentos.md`, `producao-romaneio-documentos.md`, `patrimonio-manutencao-os-documentos.md`, `producao-nao-conformidade-documentos.md`.

## Plano de testes
- **Integração:** um caso por documento; romaneio sem efeito de estoque.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
