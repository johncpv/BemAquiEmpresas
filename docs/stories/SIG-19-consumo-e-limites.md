# SIG-19 — Consumo por envelope e limites

| Campo | Valor |
|---|---|
| ID | SIG-19 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-05 |
| Bloqueia | — |
| Ordem de execução | 21 de 29 (Entrega 2) |

## User story
Como **administrador da plataforma e proprietário**, quero **ver quantos envelopes foram usados no mês e definir um teto**, para **cobrar e controlar custo.**

## Contexto e referências
- Premissa P4: medir desde a Entrega 1 (`envelope_usage` nasce na SIG-05); esta story entrega a tela, o teto e a leitura pela plataforma.

## Critérios de aceite
1. **Dado** os envelopes enviados, **quando** abro Configurações → Assinatura de documentos → Consumo, **então** vejo, por mês, envelopes enviados, concluídos, documentos, signatários e mensagens de WhatsApp, separados em motor próprio e provedor.
2. **Dado** um teto mensal definido, **quando** o consumo chega a 80%, **então** o proprietário é avisado; a 100%, novos envios são recusados com a mensagem e o que fazer; envelopes em andamento continuam.
3. **Dado** o super admin, **quando** abre o tenant, **então** vê o consumo do mês e pode definir a franquia do plano.
4. **Dado** um envelope cancelado antes de qualquer assinatura, **quando** confiro, **então** a regra de contagem (conta ou não) é a definida pelo PO e está escrita na ajuda.
5. **Dado** a exportação do consumo, **quando** baixo, **então** sai em planilha, sem dado pessoal.

## Permissões, eventos e tabelas
- **Platform:** leitura do consumo pelo contrato do Signature.

## Telas e estados
Aba Consumo. **Ajuda:** `configuracoes-assinatura-de-documentos-consumo.md`.

## Plano de testes
- **Integração:** contagem, teto, aviso.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Preço e franquia (P4).

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
