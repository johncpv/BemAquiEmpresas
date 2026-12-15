# SIG-E2 — Fechamento da Entrega 2

| Campo | Valor |
|---|---|
| ID | SIG-E2 |
| Tamanho | P |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-12 a SIG-20 |
| Bloqueia | deploy da Entrega 2 |
| Ordem de execução | 23 de 29 (Entrega 2) |

## User story
Como **PO**, quero **a prova dos fluxos novos de ponta a ponta**, para **liberar a entrega.**

## Contexto e referências
- E2E por feature.

## Critérios de aceite
1. **Dado** o E2E "termo de aceite da instalação", **quando** rodo, **então** passa: enviar, assinar, sugerir e confirmar o aceite.
2. **Dado** o E2E "envio em lote do espelho de ponto", **quando** rodo, **então** passa.
3. **Dado** a rodada completa do CI, **quando** termina, **então** está verde.
4. **Dado** as ajudas da entrega, **quando** reviso, **então** toda tela nova e alterada tem a ajuda atualizada.

## Permissões, eventos e tabelas
- Sem código de produto além de correções.

## Telas e estados
Revisão das ajudas.

## Plano de testes
- **E2E:** os dois fluxos.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
