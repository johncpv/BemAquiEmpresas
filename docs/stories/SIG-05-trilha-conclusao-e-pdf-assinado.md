# SIG-05 — Trilha encadeada, conclusão e PDF assinado com manifesto e selo

| Campo | Valor |
|---|---|
| ID | SIG-05 |
| Tamanho | G |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-00, SIG-04 |
| Bloqueia | SIG-06, SIG-09, SIG-11, SIG-17, SIG-18, SIG-19 |
| Ordem de execução | 6 de 29 (Entrega 1) |

## User story
Como **empresa que enviou o documento**, quero **um PDF final com a página de assinaturas e uma trilha que ninguém consegue alterar**, para **provar quem assinou, quando e o quê.**

## Contexto e referências
- Trilha só de inclusão, com hash encadeado (plano §6).
- PDF final = original + manifesto + selo (ADR 0062 §3). Montagem no worker isolado.

## Critérios de aceite
1. **Dado** qualquer evento do envelope, **quando** é gravado, **então** leva sequência, data e hora UTC, IP, agente, hash do documento, o hash do evento anterior e o próprio hash; o papel da aplicação no banco não tem `UPDATE` nem `DELETE` nessa tabela.
2. **Dado** a trilha, **quando** rodo a conferência, **então** qualquer evento alterado ou removido quebra a cadeia e a conferência aponta onde.
3. **Dado** a última assinatura obrigatória, **quando** ela é gravada, **então** o envelope vai a `Concluído` e um job (com `tenantId`) monta o PDF final; se o job falhar, o envelope fica "Concluído, gerando o PDF" e o job tenta de novo sem duplicar.
4. **Dado** o PDF final, **quando** abro, **então** as páginas originais estão intactas e a página de assinaturas traz número do envelope, hash SHA-256 do original, cada signatário (nome, papel, CPF mascarado, data e hora em Brasília e UTC, método, IP), o código de verificação, o QR code e a frase legal.
5. **Dado** o PDF final selado, **quando** altero um byte, **então** o leitor de PDF acusa a alteração e o hash não confere na verificação.
6. **Dado** o envelope concluído, **quando** o PDF fica pronto, **então** todos os signatários e as cópias recebem o e-mail com o link para baixar (não o anexo, se passar do limite do e-mail) e o remetente é avisado.
7. **Dado** `signature.view`, **quando** baixo o original, o assinado ou a trilha em PDF, **então** o download fica na auditoria (`RecordExportAsync`); a trilha completa exige `view_all`.
8. **[Segurança]** O original e o assinado são anexos de sistema distintos, com SHA-256, e nenhum fluxo sobrescreve um arquivo já guardado.

## Permissões, eventos e tabelas
- **Eventos:** `EnvelopeCompleted`, `EnvelopeRefused` em `Signature.Contracts` (sem dado pessoal).
- **Job:** `BuildSignedPdfJob(tenantId, envelopeId)`.
- **E-mail:** `signature-completed`.

## Telas e estados
Detalhe do envelope, abas Trilha e Documentos (base). **Ajuda:** `assinatura-envelope-trilha.md`, `assinatura-envelope-documentos.md`.

## Plano de testes
- **Unidade:** encadeamento e conferência da trilha.
- **Integração:** conclusão, repetição do job, PDF com manifesto, selo, download auditado.
- **Front:** linha do tempo da trilha.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Certificado do selo (P6).

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
