# SIG-17 — Avisos de saída (webhooks) e API de integração

| Campo | Valor |
|---|---|
| ID | SIG-17 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-05 |
| Bloqueia | — |
| Ordem de execução | 19 de 29 (Entrega 2) |

## User story
Como **integrador**, quero **saber por aviso quando um envelope muda e consultar pela API**, para **ligar a assinatura a outro sistema.**

## Contexto e referências
- Catálogo v1 de avisos (`OutboundWebhookCatalog`): campo novo é compatível; `ForbiddenFields` barra dado pessoal.
- O `resource` do aviso aponta para rota de `integration-v1` (há teste contra o OpenAPI de integração).

## Critérios de aceite
1. **Dado** um aplicativo conectado com o escopo `signature.view`, **quando** um envelope é enviado, assinado por alguém, concluído, recusado, expira ou é cancelado, **então** recebe `signature_envelope.sent`, `.signed`, `.completed`, `.refused`, `.expired` ou `.cancelled`, assinado como os demais avisos.
2. **Dado** o `data` do aviso, **quando** confiro, **então** traz id, número, situação, datas e vínculos, **sem** nome, e-mail, telefone ou CPF.
3. **Dado** o escopo `signature.view`, **quando** chamo `GET /integration/v1/signature-envelopes/{id}`, **então** recebo o envelope com signatários mascarados; com `signature.create`, posso criar e enviar um envelope com PDF externo.
4. **Dado** `signature.sign_as_company` e `signature.view_all`, **quando** um aplicativo pede esses escopos, **então** são recusados (ações reservadas).
5. **Dado** o OpenAPI de integração, **quando** o teste roda, **então** as rotas novas estão documentadas.
6. **[Segurança]** Envelope de outro tenant pela API responde 404.

## Permissões, eventos e tabelas
- **Catálogo:** seis tipos novos; `ReservedActions` ganha as duas ações.
- **Docs:** `docs/integracoes/openapi-integration-v1.json`.

## Telas e estados
Os tipos aparecem em Integrações → avisos. **Ajuda:** atualizar a ajuda de avisos de saída.

## Plano de testes
- **Integração:** avisos sem dado pessoal, escopos, IDOR.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
