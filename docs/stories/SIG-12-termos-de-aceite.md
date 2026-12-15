# SIG-12 — Termos de aceite: instalação e projeto de serviço

| Campo | Valor |
|---|---|
| ID | SIG-12 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-09 |
| Bloqueia | — |
| Ordem de execução | 14 de 29 (Entrega 2) |

## User story
Como **responsável pela entrega**, quero **que o cliente assine o termo de aceite pelo celular**, para **registrar o aceite sem papel.**

## Contexto e referências
- Aceite técnico da instalação conclui a OS e confirma o título do instalador; aceite do projeto de serviço pode liberar parcela. Os dois têm efeito financeiro: exigem confirmação.

## Critérios de aceite
1. **Dado** a OS de instalação pronta para o aceite, **quando** clico em "Enviar termo para assinatura", **então** o envelope nasce com o termo de aceite técnico e o contato do cliente sugerido.
2. **Dado** o envelope concluído, **quando** abro a OS, **então** a tela sugere "Registrar aceite técnico" com o nome de quem aceitou e a data preenchidos; a OS só conclui quando alguém com `production.approve` confirma.
3. **Dado** o projeto de serviço entregue, **quando** envio o termo de aceite, **então** o envelope usa o PDF do `AcceptanceTermService`.
4. **Dado** o envelope concluído, **quando** abro o projeto, **então** a tela sugere "Registrar aceite do cliente" com nome, cargo, data e o PDF assinado como evidência; registrar exige `projects.register_acceptance` e 2FA.
5. **Dado** a assinatura concluída sem confirmação, **quando** confiro o financeiro, **então** nenhum título foi confirmado nem parcela liberada.
6. **Dado** o aceite desfeito, **quando** olho o envelope, **então** ele continua concluído e a tela mostra que o aceite foi desfeito.
7. **Dado** o instalador como signatário, **quando** monto o envelope da OS, **então** ele vem sugerido como Parte pelo cadastro do terceiro.

## Permissões, eventos e tabelas
- **Production e Commercial:** registros `ISignableDocument` e consumidores de `EnvelopeCompleted`.

## Telas e estados
Botão e bloco "Assinaturas" na OS de instalação e no projeto. **Ajuda:** atualizar `producao-instalacao-documentos.md` e as do projeto de serviço.

## Plano de testes
- **Integração:** sugestão sem efeito financeiro, confirmação, aceite desfeito.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
