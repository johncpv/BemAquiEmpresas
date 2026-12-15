# SIG-03 — Signatários, ordem, papéis e envio por e-mail

| Campo | Valor |
|---|---|
| ID | SIG-03 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-02 |
| Bloqueia | SIG-04, SIG-07, SIG-08 |
| Ordem de execução | 4 de 29 (Entrega 1) |

## User story
Como **usuário do comercial**, quero **dizer quem assina, em que ordem e com que papel, e enviar**, para **cada pessoa receber o próprio link na hora certa.**

## Contexto e referências
- Signatário pode ser usuário interno, contato de terceiro ou pessoa de fora (só nome e e-mail).
- Token `OpaqueToken` (só o hash), link por `TenantLinks`.

## Critérios de aceite
1. **Dado** o rascunho, **quando** adiciono signatários, **então** escolho entre usuário, contato de um terceiro (busca) ou pessoa de fora, com papel Parte, Testemunha, Aprovador ou Cópia; e-mail é obrigatório e CPF é obrigatório no nível Avançado para quem assina.
2. **Dado** a ordem "em sequência", **quando** arrasto os signatários, **então** formo grupos; o mesmo grupo assina em paralelo.
3. **Dado** o envelope sem signatário do tipo Parte, sem documento limpo ou com e-mail repetido, **quando** tento enviar, **então** recebo 422 com o campo e o motivo.
4. **Dado** o envelope válido, **quando** clico em "Enviar para assinatura", **então** a situação vai a `Enviado`, o PDF fica congelado, cada signatário do primeiro grupo recebe o e-mail com o link pessoal e a trilha registra "enviado" para cada um.
5. **[Segurança]** **Dado** o envio, **quando** olho o banco e os logs, **então** só existe o hash do token; o token não aparece em log, auditoria nem resposta de API.
6. **Dado** a ordem em sequência, **quando** o primeiro grupo termina, **então** o grupo seguinte é avisado (evento no outbox, uma vez só).
7. **Dado** o teto diário de e-mail do tenant atingido, **quando** envio, **então** o envio é recusado com a mensagem e o envelope continua rascunho.
8. **Dado** nível, prazo, lembrete e mensagem, **quando** abro o passo "Enviar", **então** vêm preenchidos pelas Configurações; a mensagem é texto puro (sem HTML).

## Permissões, eventos e tabelas
- **Tabelas:** `signers`, `signature_events` (primeiros tipos).
- **E-mail:** modelo `signature-request` (assunto, HTML e texto).
- **Eventos:** `EnvelopeSent` em `Signature.Contracts`, sem dado pessoal.

## Telas e estados
Novo envelope, passos 2 (Quem assina) e 3 (Enviar). **Ajuda:** `assinatura-envelope-novo.md` (aba e `<Dica>` de testemunha e ordem).

## Plano de testes
- **Unidade:** máquina de estados do envelope e do signatário; ordem por grupos.
- **Integração:** envio, hash do token, teto de e-mail, sequência.
- **Front:** arrastar, validações, prévia.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
