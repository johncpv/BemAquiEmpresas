# SIG-01 — Módulo `signature`: catálogo, permissões, perfis e Configurações

| Campo | Valor |
|---|---|
| ID | SIG-01 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | ADR 0062 aceita; perguntas P1, P2, P3 e P14 respondidas |
| Bloqueia | todas as demais |
| Ordem de execução | 2 de 29 (Entrega 1) |

## User story
Como **administrador da plataforma**, quero **ligar ou desligar a Assinatura de documentos por cliente**, para **vender o módulo a quem precisa sem aparecer para quem não contratou.**

## Contexto e referências
- Módulo novo `signature` ("Assinatura de documentos", área Comercial), projeto `src/Modules/Signature` nas cinco camadas, esquema `signature`.
- "Assinaturas" já é o módulo de planos mensais (`subscriptions`, ADR 0056): nome, rota e ícone diferentes.
- Liberação efetiva pela ADR 0046: no plano E no perfil, ou exceção manual.

## Critérios de aceite
1. **Dado** o `ModuleCatalog`, **quando** o tenant é semeado, **então** existem `signature.view`, `create`, `edit`, `delete`, `cancel`, `sign_as_company` e `view_all`; `sign_as_company` está em `TwoFactorActions`; `view_all` e `sign_as_company` nascem só com o Proprietário (sem seed patch).
2. **Dado** os perfis de negócio, **quando** o catálogo carrega, **então** `signature` está nos perfis definidos pela decisão P2 e o teste do perfil `factory` foi atualizado com a decisão registrada.
3. **Dado** os planos já gravados, **quando** a migration do catálogo roda, **então** nenhum plano recebe `signature` (decisão P3) e o retrato de `GET /me/permissions` da Konebras é idêntico ao de antes, inclusive a versão.
4. **Dado** um tenant com o módulo no perfil e fora do plano, **quando** abro o menu, **então** "Assinatura de documentos" aparece com cadeado e a rota mostra `ModuleNotReleased` com a mensagem exata e a linha do que o módulo faz.
5. **Dado** o módulo liberado e um grupo com `signature.view`, **quando** abro a rota, **então** vejo a lista vazia com a ação "Enviar o primeiro documento" (que só aparece com `signature.create`).
6. **Dado** `signature.edit`, **quando** abro Configurações → Assinatura de documentos, **então** edito nível padrão, prazo padrão, cadência de lembretes, texto de privacidade e retenção, com os padrões do plano já preenchidos; cada mudança fica na auditoria.
7. **[Segurança]** **Dado** o módulo desligado depois de envelopes enviados, **quando** um signatário abre o link, **então** vale a decisão P14; criar e enviar respondem 403 `module_not_released`.
8. **Dado** o prefixo novo `ASD`, **quando** abro Configurações → Numeração, **então** "Envelope de assinatura" aparece e pode ser configurado como os demais.

## Permissões, eventos e tabelas
- **Tabelas:** `signature.signature_settings`. **Migration:** do tenant e do catálogo (só acréscimo).
- **Front:** `MODULE_UI.signature` (slug `assinatura-de-documentos`), rota com `gated('signature', ...)`.

## Telas e estados
Lista (vazio, carregando, erro) e Configurações. **Ajuda:** `assinatura-envelopes.md`, `configuracoes-assinatura-de-documentos.md`.

## Plano de testes
- **Unidade:** catálogo e perfis.
- **Integração:** regressão de `/me/permissions` da Konebras; configurações com auditoria.
- **Front (Vitest):** cadeado, lista vazia, formulário de configurações.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
