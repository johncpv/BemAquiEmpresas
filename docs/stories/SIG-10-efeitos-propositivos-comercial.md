# SIG-10 — Efeitos propositivos no Comercial: orçamento, contrato e aditivo

| Campo | Valor |
|---|---|
| ID | SIG-10 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-09 |
| Bloqueia | — |
| Ordem de execução | 11 de 29 (Entrega 1) |

## User story
Como **vendedor e aprovador**, quero **que o sistema me avise que o cliente assinou e me leve ao próximo passo**, para **não perder tempo entre a assinatura e a aprovação.**

## Contexto e referências
- O sistema sugere, não decide: aprovar continua com `quotes.approve` e as regras atuais.
- Consumidores de `EnvelopeCompleted` e `EnvelopeRefused` no Commercial, idempotentes.

## Critérios de aceite
1. **Dado** o orçamento com envelope concluído, **quando** abro, **então** vejo o chip "Assinado pelo cliente" e a ação "Aprovar orçamento" com a data de assinatura preenchida com a data da última assinatura.
2. **Dado** a conclusão, **quando** olho a Minha pauta de quem tem `quotes.approve`, **então** há o item "Cliente assinou ORC-…: aprovar orçamento", que some quando o orçamento é aprovado ou revisado.
3. **Dado** a assinatura concluída, **quando** ninguém confirma, **então** o orçamento **não** é aprovado sozinho: nenhum contrato, projeto ou título nasce.
4. **Dado** o contrato com envelope concluído, **quando** abro, **então** o PDF assinado aparece como "Contrato assinado" e o chip "Assinado digitalmente"; a situação do contrato não muda (premissa P5).
5. **Dado** o aditivo com envelope concluído, **quando** abro, **então** a tela sugere "Aprovar aditivo".
6. **Dado** um envelope recusado, **quando** abro o documento, **então** vejo "Recusado pelo cliente" com o motivo e a sugestão "Revisar".
7. **Dado** o parâmetro "Exigir assinatura do cliente antes de aprovar o orçamento" ligado, **quando** tento aprovar sem envelope concluído na revisão atual, **então** recebo 409 com a mensagem e o atalho para enviar.
8. **Dado** o evento repetido ou fora de ordem, **quando** o consumidor roda, **então** o resultado é o mesmo (idempotente).

## Permissões, eventos e tabelas
- **Commercial:** campo de referência ao envelope no orçamento, no contrato e no aditivo (id, sem ler tabela do Signature).
- **Parâmetro** novo do tenant, desligado por padrão.

## Telas e estados
Chips e sugestões nas telas existentes. **Ajuda:** atualizar as ajudas de orçamento, contrato e aditivo.

## Plano de testes
- **Integração:** sugestão sem efeito automático, parâmetro de exigência, idempotência.
- **Front:** chips e pauta.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- P5: se o PO quiser contrato "Aguardando assinatura", vira story e ADR próprias.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
