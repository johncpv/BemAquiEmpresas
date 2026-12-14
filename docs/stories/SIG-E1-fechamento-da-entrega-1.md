# SIG-E1 — Fechamento da Entrega 1

| Campo | Valor |
|---|---|
| ID | SIG-E1 |
| Tamanho | P |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-00 a SIG-11 |
| Bloqueia | deploy da Entrega 1 |
| Ordem de execução | 13 de 29 (Entrega 1) |

## User story
Como **PO**, quero **a prova de que o fluxo principal funciona de ponta a ponta**, para **liberar o módulo ao primeiro cliente.**

## Contexto e referências
- E2E por feature (regra do `CLAUDE.md`).
- Revisão jurídica (P16) antes de produção.

## Critérios de aceite
1. **Dado** o ambiente de teste, **quando** rodo o E2E "PDF externo com dois signatários em sequência", **então** ele passa: enviar, assinar pelo link com código, concluir, baixar e verificar pelo código.
2. **Dado** o E2E "orçamento", **quando** rodo, **então** ele passa: enviar o orçamento, assinar, ver a sugestão e aprovar com confirmação.
3. **Dado** a rodada completa do CI (`workflow_dispatch`), **quando** termina, **então** está verde, com E2E e carga.
4. **Dado** a revisão de segurança das rotas anônimas, **quando** fecha, **então** os achados altos e críticos estão resolvidos.
5. **Dado** a revisão jurídica, **quando** fecha, **então** o termo de uso, o aviso de privacidade e a cláusula de aceite aprovados estão na página e na ajuda.
6. **Dado** o roteiro `docs/operacao/assinatura-implantacao.md`, **quando** sigo, **então** consigo ligar o módulo para um tenant e conferir o primeiro envelope.

## Permissões, eventos e tabelas
- Sem código de produto além de correções.

## Telas e estados
Revisão de todas as ajudas da entrega.

## Plano de testes
- **E2E (Playwright):** os dois fluxos.
- **Carga:** página do signatário e verificação pública (`LoadTest`).
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
