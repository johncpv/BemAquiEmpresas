# SIG-25 — Assinar pelo Portal do cliente

| Campo | Valor |
|---|---|
| ID | SIG-25 |
| Tamanho | P |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | Portal do cliente (POR-01) |
| Bloqueia | — |
| Ordem de execução | 28 de 29 (Entrega 3) |

## User story
Como **contato do cliente com acesso ao portal**, quero **ver e assinar os meus documentos no portal**, para **não depender do e-mail.**

## Contexto e referências
- O portal (ADR 0040) é mais um caminho; o link por e-mail continua.
- A POR-02 (aceite de orçamento com código) passa a usar o envelope em vez de tabela própria: decidir com o PO quando o portal entrar.

## Critérios de aceite
1. **Dado** que estou no portal, **quando** abro "Documentos para assinar", **então** vejo os envelopes em que sou signatário pelo meu e-mail de acesso.
2. **Dado** um envelope pendente, **quando** assino, **então** o código por e-mail é pedido mesmo com a sessão do portal (ADR 0040 §3).
3. **Dado** os concluídos, **quando** abro, **então** baixo o PDF final.
4. **[Segurança]** Só aparecem envelopes do meu contato; envelope de outro contato do mesmo cliente não aparece sem regra explícita.

## Permissões, eventos e tabelas
- **Portal:** leitura pelo contrato do Signature.

## Telas e estados
Página do portal. **Ajuda:** ajuda do portal.

## Plano de testes
- **Integração:** visibilidade por contato.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Depende do cronograma do portal.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
