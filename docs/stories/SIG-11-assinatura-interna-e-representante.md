# SIG-11 — Assinatura de usuário interno e do representante da empresa

| Campo | Valor |
|---|---|
| ID | SIG-11 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-05 |
| Bloqueia | SIG-20 |
| Ordem de execução | 12 de 29 (Entrega 1) |

## User story
Como **representante da empresa**, quero **assinar dentro do sistema, com a minha conta**, para **não receber link no e-mail para assinar o que eu mesmo enviei.**

## Contexto e referências
- `signature.sign_as_company` vincula a empresa: está em `TwoFactorActions`.

## Critérios de aceite
1. **Dado** que sou signatário interno, **quando** abro a Minha pauta, **então** vejo "Assinar ASD-…", que leva ao documento.
2. **Dado** o documento aberto, **quando** assino, **então** confirmo com o código do aplicativo autenticador no ato; a trilha registra o usuário, o método e a data.
3. **Dado** o papel "representante da empresa", **quando** quem assina não tem `signature.sign_as_company`, **então** recebo 403 `forbidden` e a mensagem diz quem pode assinar.
4. **Dado** um usuário sem 2FA configurado, **quando** tenta assinar como representante, **então** é levado a configurar antes.
5. **Dado** o representante padrão em Configurações, **quando** monto um envelope, **então** ele vem sugerido.
6. **[Segurança]** Quem enviou o envelope pode assinar como representante só se tiver a ação; a trilha mostra que remetente e signatário são a mesma pessoa.
7. **Dado** o usuário desligado ou desativado antes de assinar, **quando** o envelope está pendente nele, **então** o remetente é avisado para trocar o signatário.

## Permissões, eventos e tabelas
- **Rotas:** `POST /api/v1/signature/envelopes/{id}/sign` (autenticada, 2FA no ato).

## Telas e estados
Tela de assinar interna (dentro do `/app`). **Ajuda:** `assinatura-assinar.md`.

## Plano de testes
- **Integração:** 2FA no ato, ação específica, usuário desativado.
- **Front:** fluxo de assinar.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
