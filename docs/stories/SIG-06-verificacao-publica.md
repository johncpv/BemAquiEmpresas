# SIG-06 — Verificação pública por código, QR code e hash

| Campo | Valor |
|---|---|
| ID | SIG-06 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-05 |
| Bloqueia | — |
| Ordem de execução | 7 de 29 (Entrega 1) |

## User story
Como **qualquer pessoa que recebeu um documento assinado**, quero **conferir se ele é verdadeiro**, para **confiar no que estou lendo.**

## Contexto e referências
- Rota anônima nova (adendo à ADR 0009).
- A conferência do arquivo acontece no navegador: o PDF não é enviado.

## Critérios de aceite
1. **Dado** o QR code ou o código do manifesto, **quando** abro `/verificar/<código>`, **então** vejo situação, data de conclusão, quantidade de signatários e nomes mascarados ("M*** S***"), sem CPF, e-mail nem conteúdo.
2. **Dado** um PDF no meu aparelho, **quando** uso "Conferir arquivo", **então** o navegador calcula o SHA-256 e o servidor responde só "confere" ou "não confere" com aquele envelope.
3. **[Segurança]** **Dado** código inexistente, **quando** consulto, **então** a resposta é uniforme ("Não encontramos este código") e há rate limit por IP.
4. **Dado** um envelope cancelado, recusado ou expirado, **quando** verifico, **então** a página diz que o documento **não foi concluído**.
5. **Dado** o módulo desligado no tenant, **quando** verifico um envelope já concluído, **então** a verificação continua funcionando.
6. **Dado** a página, **quando** abro no celular, **então** ela é legível, com a marca da empresa e sem menu.

## Permissões, eventos e tabelas
- **Rotas:** `GET /api/v1/public/signing/verify/{code}`, `POST /api/v1/public/signing/verify`.

## Telas e estados
Tela dedicada `/verificar/$codigo`: carregando, encontrado, não encontrado, confere, não confere. **Ajuda:** `verificar.md`.

## Plano de testes
- **Integração:** máscara, uniformidade, rate limit, situação não concluída.
- **Front:** cálculo do hash no navegador com arquivo grande.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
