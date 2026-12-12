# SIG-07 — Lista e detalhe de envelopes: reenviar, trocar signatário e cancelar

| Campo | Valor |
|---|---|
| ID | SIG-07 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-03 |
| Bloqueia | SIG-16 |
| Ordem de execução | 8 de 29 (Entrega 1) |

## User story
Como **quem enviou o documento**, quero **ver quem falta assinar e agir**, para **não ficar cobrando por fora.**

## Contexto e referências
- Ver envelope exige `signature.view` e a leitura do documento de origem (plano §9).

## Critérios de aceite
1. **Dado** `signature.view`, **quando** abro a lista, **então** vejo os envelopes que criei, os em que sou signatário e os de documentos que posso ver; com `view_all`, todos.
2. **Dado** a lista, **quando** filtro por situação, documento, signatário e período, **então** o filtro fica no endereço da página e a exportação respeita o filtro.
3. **Dado** um envelope que vence em até 2 dias ou vencido, **quando** olho a lista, **então** ele tem a faixa âmbar ou vermelha e o chip de situação.
4. **Dado** `signature.create`, **quando** clico em "Reenviar convite" de um signatário pendente, **então** um link novo é enviado, o anterior morre e a trilha registra.
5. **Dado** `signature.create`, **quando** troco um signatário que ainda não assinou, **então** o antigo fica `Substituído`, o token dele morre, o novo recebe o convite e a trilha guarda os dois.
6. **Dado** `signature.cancel`, **quando** cancelo um envelope enviado com o motivo, **então** a situação vai a `Cancelado`, os tokens morrem e os signatários são avisados; envelope concluído não pode ser cancelado.
7. **Dado** um envelope final, **quando** clico em "Enviar de novo", **então** nasce um rascunho novo com o mesmo documento e os mesmos signatários.
8. **[Segurança]** CPF e e-mail aparecem mascarados para quem não tem `view_all`.

## Permissões, eventos e tabelas
- **Eventos:** `EnvelopeCancelled`.
- **E-mail:** `signature-cancelled`.

## Telas e estados
Lista e detalhe (aba Resumo), com carregando, vazio, erro e confirmação com o mesmo verbo. **Ajuda:** `assinatura-envelopes.md`, `assinatura-envelope.md`.

## Plano de testes
- **Integração:** visibilidade por permissão, troca, reenvio, cancelamento.
- **Front:** filtros, faixas e ações.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
