# SIG-24 — Carimbo do tempo de autoridade

| Campo | Valor |
|---|---|
| ID | SIG-24 |
| Tamanho | P |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-05; cotação de Autoridade de Carimbo do Tempo |
| Bloqueia | — |
| Ordem de execução | 27 de 29 (Entrega 3) |

## User story
Como **empresa que quer prova de data independente**, quero **carimbo do tempo ICP-Brasil no documento concluído**, para **a data não depender do relógio do sistema.**

## Contexto e referências
- RFC 3161. O preço das autoridades não é público (benchmark): depende de cotação.

## Critérios de aceite
1. **Dado** o carimbo ligado em Configurações, **quando** um envelope conclui, **então** o selo do PDF final leva o carimbo do tempo da autoridade.
2. **Dado** a autoridade fora do ar, **quando** o job roda, **então** o PDF é selado sem o carimbo, o envelope conclui, a trilha registra a falta e o job tenta carimbar depois, sem bloquear o usuário.
3. **Dado** a página de assinaturas, **quando** abro, **então** ela diz se há carimbo do tempo e de qual autoridade.
4. **Dado** o consumo, **quando** abro, **então** os carimbos do mês aparecem.

## Permissões, eventos e tabelas
- **Signature.Infrastructure:** cliente RFC 3161.

## Telas e estados
Opção em Configurações. **Ajuda:** atualizar a de configurações.

## Plano de testes
- **Integração:** com servidor falso de carimbo.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Fornecedor e preço.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
