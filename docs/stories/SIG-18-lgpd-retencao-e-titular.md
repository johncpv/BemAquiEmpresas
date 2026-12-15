# SIG-18 — LGPD: retenção, exportação e eliminação

| Campo | Valor |
|---|---|
| ID | SIG-18 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-05 |
| Bloqueia | — |
| Ordem de execução | 20 de 29 (Entrega 2) |

## User story
Como **encarregado de dados da empresa**, quero **prazo de guarda definido e resposta ao pedido do titular**, para **cumprir a LGPD sem perder prova.**

## Contexto e referências
- Adendo às ADR 0018 e 0037.
- Evidência de documento vigente é guardada para exercício regular de direitos.

## Critérios de aceite
1. **Dado** as regras de retenção, **quando** o tenant é semeado, **então** existem as regras do envelope: documento vinculado segue o prazo do documento de origem; documento externo sem vínculo, 10 anos (premissa P11), configurável com mínimo de 5.
2. **Dado** um envelope cancelado, expirado ou recusado há mais de 1 ano, **quando** o job roda, **então** IP, agente e CPF da trilha são reduzidos e o conteúdo do PDF é removido (`RemoveContentAsync`); número, datas e situação ficam.
3. **Dado** um pedido de exportação do titular, **quando** é atendido, **então** inclui os envelopes em que a pessoa é signatária, com datas e situação.
4. **Dado** um pedido de eliminação, **quando** a pessoa é signatária de documento dentro do prazo de guarda, **então** o sistema explica que a evidência é mantida e por quê, e anonimiza o que não é necessário.
5. **Dado** a página do signatário, **quando** abro, **então** o aviso de privacidade mostra controlador, dados coletados, finalidade e prazo.
6. **Dado** a auditoria, **quando** consulto, **então** nome, e-mail, telefone e CPF do signatário aparecem mascarados.

## Permissões, eventos e tabelas
- **Identity:** regras novas no `RetentionRulesSeeder`.
- **Job:** `SignatureRetentionJob(tenantId)`.

## Telas e estados
Bloco de retenção em Configurações. **Ajuda:** atualizar `configuracoes-assinatura-de-documentos.md` e a de privacidade.

## Plano de testes
- **Integração:** redução de evidência, exportação, eliminação com guarda.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- P11.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
