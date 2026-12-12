# SIG-08 — Lembretes, prazo e expiração

| Campo | Valor |
|---|---|
| ID | SIG-08 |
| Tamanho | P |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-03 |
| Bloqueia | — |
| Ordem de execução | 9 de 29 (Entrega 1) |

## User story
Como **quem enviou o documento**, quero **que o sistema lembre os signatários e feche o que venceu**, para **não esquecer nenhum documento parado.**

## Contexto e referências
- Job do Hangfire sempre com `tenantId`.

## Critérios de aceite
1. **Dado** um signatário pendente, **quando** passa a cadência do envelope (padrão 3 dias), **então** ele recebe um lembrete, até o máximo configurado (padrão 5), e a trilha registra.
2. **Dado** um envelope a 2 dias do prazo, **quando** o job roda, **então** o remetente recebe o aviso com o atalho "Reenviar convite".
3. **Dado** o prazo vencido, **quando** o job roda, **então** o envelope vai a `Expirado`, os tokens morrem e o remetente recebe o próximo passo "Enviar de novo com novo prazo".
4. **Dado** o job rodando duas vezes no mesmo dia, **quando** confiro, **então** não há lembrete duplicado.
5. **Dado** o teto diário de e-mail atingido, **quando** o job roda, **então** os lembretes ficam para o dia seguinte e a expiração acontece mesmo assim.
6. **Dado** um envelope sem prazo, **quando** passam 90 dias, **então** ele expira (padrão configurável).

## Permissões, eventos e tabelas
- **Job:** `SignatureRemindersJob(tenantId)`, diário.
- **Evento:** `EnvelopeExpired`. **E-mail:** `signature-reminder`, `signature-expired`.

## Telas e estados
Sem tela nova. **Ajuda:** atualizar `assinatura-envelope.md` e `configuracoes-assinatura-de-documentos.md`.

## Plano de testes
- **Unidade:** cálculo do próximo lembrete.
- **Integração:** lembrete, expiração, idempotência.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
