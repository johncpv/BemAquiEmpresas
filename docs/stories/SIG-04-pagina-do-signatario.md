# SIG-04 — Página do signatário: sessão por link, código, assinar e recusar

| Campo | Valor |
|---|---|
| ID | SIG-04 |
| Tamanho | G |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-03 |
| Bloqueia | SIG-05, SIG-15 |
| Ordem de execução | 5 de 29 (Entrega 1) |

## User story
Como **pessoa que recebeu um documento para assinar**, quero **ler e assinar pelo celular, sem criar conta**, para **resolver em dois minutos.**

## Contexto e referências
- Rotas anônimas novas: **adendo à ADR 0009** nesta story, com a lista versionada do teste de arquitetura.
- Altera a ADR 0040 §4 só dentro deste módulo (ADR 0062).
- Padrão do Painel da TV (ADR 0030): token no fragmento, trocado por cookie.

## Critérios de aceite
1. **Dado** o link `/assinar#token`, **quando** abro, **então** a página troca o token por uma sessão de 30 minutos (`__Host-bq_sig`) e mostra a marca da empresa, quem enviou, o documento e o aviso de privacidade.
2. **[Segurança]** **Dado** token inválido, expirado, de envelope cancelado ou de signatário trocado, **quando** abro, **então** a resposta e o tempo são os mesmos ("Este link não vale mais. Peça um novo a quem enviou.") e nada do envelope é revelado.
3. **[Segurança]** **Dado** muitas tentativas do mesmo IP, do mesmo token ou no mesmo tenant, **quando** passo do limite, **então** recebo 429 com `Retry-After` (política própria de rate limit).
4. **Dado** a sessão, **quando** leio o documento, **então** ele é servido só à minha sessão, com `Cache-Control: no-store`, e a trilha registra "abriu" uma vez por sessão.
5. **Dado** o nível Avançado, **quando** clico em "Assinar", **então** confirmo nome e CPF, marco o aceite do meio eletrônico e peço o código; o código de 6 dígitos chega por e-mail, vale 10 minutos e 5 tentativas; no máximo 3 códigos por hora.
6. **Dado** o código certo, **quando** confirmo, **então** a assinatura é gravada com data e hora UTC, IP, agente do navegador e hash do documento; o token morre; vejo "Assinado" e o que acontece depois.
7. **Dado** o nível Simples, **quando** assino, **então** não há código: confirmo nome e aceite.
8. **Dado** que não concordo, **quando** clico em "Recusar" e informo o motivo, **então** o envelope vai a `Recusado` (se sou Parte ou Aprovador), o remetente é avisado e o token morre.
9. **Dado** que não é a minha vez (ordem em sequência), **quando** abro o link, **então** vejo "Aguardando a assinatura de quem vem antes", sem o botão de assinar.
10. **[Segurança]** **Dado** a sessão de um signatário, **quando** tento ler outro envelope ou outro signatário pela API, **então** recebo 404.
11. **Dado** celular, tablet e computador, **quando** uso a página, **então** os botões têm 56 px, o documento rola e amplia, e a página funciona com leitor de tela (rótulos e foco).
12. **[Segurança]** A página não carrega recurso de terceiro, tem CSP estrita e não guarda o token em `localStorage`.

## Permissões, eventos e tabelas
- **Rotas:** `POST /api/v1/public/signing/session`; `GET .../document`, `POST .../code`, `POST .../sign`, `POST .../refuse` com o esquema `Signing`.
- **Tabelas:** `signer_sessions`, `signer_codes`.
- **E-mail:** modelo `signature-code`.

## Telas e estados
Tela dedicada `/assinar` (sem menu): carregando, link inválido, aguardando a vez, ler, assinar, recusar, assinado. **Ajuda:** `assinar.md`.

## Plano de testes
- **Unidade:** código (validade, tentativas), sessão.
- **Integração:** fluxo completo, uniformidade de resposta, rate limit, IDOR entre signatários, token morto após uso.
- **Front:** estados da página e acessibilidade.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Texto do aviso de privacidade e da cláusula de aceite: depende da revisão jurídica (P16).

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
