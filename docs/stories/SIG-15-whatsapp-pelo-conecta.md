# SIG-15 — Convite e código por WhatsApp (Conecta)

| Campo | Valor |
|---|---|
| ID | SIG-15 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-04; Conecta ligado no tenant |
| Bloqueia | — |
| Ordem de execução | 17 de 29 (Entrega 2) |

## User story
Como **quem enviou o documento**, quero **que o signatário receba o convite e o código no WhatsApp**, para **assinar mais rápido.**

## Contexto e referências
- Adendo à ADR 0041: modelo novo `signature_request`.
- O link do WhatsApp não pode levar token (`WhatsAppRules.IsSafeLinkPath`): usa o localizador não secreto e exige o código.
- Sem o Conecta, o módulo segue só com e-mail.

## Critérios de aceite
1. **Dado** o tenant com o Conecta autorizado e o signatário com celular e opt-in, **quando** envio, **então** posso escolher WhatsApp como canal do convite; sem o Conecta, a opção não aparece.
2. **Dado** o convite por WhatsApp, **quando** o signatário abre `/assinar/c/{localizador}`, **então** a página não mostra nada do envelope até ele digitar o código enviado ao mesmo número.
3. **[Segurança]** **Dado** um localizador, **quando** alguém tenta sem o código, **então** não descobre se o envelope existe, quem enviou nem o documento; os limites de código da SIG-04 valem.
4. **Dado** o signatário com opt-out, **quando** envio, **então** o sistema usa o e-mail e avisa o remetente.
5. **Dado** os tetos diários do WhatsApp, **quando** são atingidos, **então** o convite cai para o e-mail e a trilha registra o canal usado.
6. **Dado** a trilha, **quando** confiro, **então** o canal e o número mascarado de cada envio estão registrados.

## Permissões, eventos e tabelas
- **WhatsApp:** `WhatsAppTemplates.All` ganha `signature_request`; `identity_code` é reusado para o código.
- **Signers:** campo `locator`.

## Telas e estados
Opção de canal no passo "Quem assina"; página `/assinar/c/$localizador`. **Ajuda:** atualizar `assinatura-envelope-novo.md` e `assinar.md`.

## Plano de testes
- **Integração:** localizador sem vazamento, opt-out, teto, queda para e-mail.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Aprovação do modelo de mensagem na Meta: prazo fora do nosso controle.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
