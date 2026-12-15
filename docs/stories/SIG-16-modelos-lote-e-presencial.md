# SIG-16 — Modelos de envelope, envio em lote e assinatura presencial

| Campo | Valor |
|---|---|
| ID | SIG-16 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-07 |
| Bloqueia | — |
| Ordem de execução | 18 de 29 (Entrega 2) |

## User story
Como **quem envia muitos documentos iguais**, quero **modelos prontos, envio de vários de uma vez e assinatura na hora, no balcão**, para **ganhar tempo.**

## Contexto e referências
- Piso de mercado: modelos, lote e presencial (plano §3.3).

## Critérios de aceite
1. **Dado** `signature.edit`, **quando** crio um modelo, **então** defino tipo de documento, nível, ordem, prazo, lembrete, papéis dos signatários e mensagem; modelo tem soft delete.
2. **Dado** um modelo para "Orçamento", **quando** envio um orçamento, **então** o envelope vem com o modelo aplicado e eu ainda posso mudar.
3. **Dado** a lista de um documento (ex.: espelhos de ponto do mês, até 200), **quando** marco vários e clico em "Enviar para assinatura", **então** nasce um envelope por documento, em fila, com o progresso na tela e o resumo do que falhou.
4. **Dado** o signatário na minha frente, **quando** escolho "Assinar agora, presencial", **então** a tela mostra um QR code que abre a página de assinatura no celular dele; o código vai para o celular ou e-mail dele, nunca aparece na minha tela.
5. **Dado** o envio em lote, **quando** o teto diário de e-mail seria ultrapassado, **então** o sistema avisa antes de começar quantos sairão hoje e quantos amanhã.
6. **Dado** um modelo inativo, **quando** monto um envelope, **então** ele não aparece.

## Permissões, eventos e tabelas
- **Tabelas:** `envelope_templates`.
- **Job:** `BulkSendJob(tenantId, batchId)`.

## Telas e estados
Modelos (lista e formulário), diálogo de lote, diálogo presencial. **Ajuda:** `assinatura-modelos.md`, `assinatura-modelo.md`.

## Plano de testes
- **Integração:** modelo aplicado, lote com falha parcial, presencial sem expor o código.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
