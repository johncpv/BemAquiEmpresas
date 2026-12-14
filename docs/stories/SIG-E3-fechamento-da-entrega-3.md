# SIG-E3 — Fechamento da Entrega 3

| Campo | Valor |
|---|---|
| ID | SIG-E3 |
| Tamanho | P |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-21 a SIG-25 |
| Bloqueia | deploy da Entrega 3 |
| Ordem de execução | 29 de 29 (Entrega 3) |

## User story
Como **PO**, quero **a prova dos níveis superiores**, para **oferecer o módulo completo.**

## Contexto e referências
- E2E por feature; os fluxos com provedor rodam contra o ambiente de teste dele.

## Critérios de aceite
1. **Dado** o E2E "contrato com assinatura qualificada no ambiente de teste do provedor", **quando** rodo, **então** passa.
2. **Dado** a rodada completa do CI, **quando** termina, **então** está verde.
3. **Dado** a comparação com o benchmark (plano §3.3), **quando** reviso, **então** cada linha do piso de mercado está entregue ou tem a decisão do PO registrada.

## Permissões, eventos e tabelas
- Sem código de produto além de correções.

## Telas e estados
Revisão das ajudas.

## Plano de testes
- **E2E:** o fluxo com provedor.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
