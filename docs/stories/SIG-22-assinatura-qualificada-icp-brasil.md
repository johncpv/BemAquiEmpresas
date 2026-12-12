# SIG-22 — Assinatura qualificada ICP-Brasil

| Campo | Valor |
|---|---|
| ID | SIG-22 |
| Tamanho | G |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-21 |
| Bloqueia | — |
| Ordem de execução | 25 de 29 (Entrega 3) |

## User story
Como **empresa que assina com órgão público ou com cliente que exige certificado**, quero **que o signatário assine com o certificado digital dele**, para **ter a presunção legal da MP 2.200-2, art. 10 §1º.**

## Contexto e referências
- Pelo provedor externo: certificado em nuvem e A1 do signatário.
- Certificado A1 da empresa: decisão P8. A3 fica fora.

## Critérios de aceite
1. **Dado** um envelope no nível Qualificada, **quando** o signatário abre, **então** é levado a assinar com o certificado dele pelo fluxo do provedor.
2. **Dado** o PDF concluído, **quando** valido no verificador do ITI, **então** as assinaturas aparecem como conformes.
3. **Dado** a página de assinaturas, **quando** abro, **então** cada signatário mostra o titular e a autoridade certificadora do certificado.
4. **Dado** um signatário sem certificado, **quando** abre o link, **então** vê como obter um e pode recusar com o motivo "não tenho certificado".
5. **Dado** a tela de novo envelope, **quando** escolho Qualificada, **então** a `<Dica>` explica quando ela é exigida e o custo por assinatura, se houver.
6. **Dado** a decisão P8 por guardar o A1 da empresa, **quando** implementado, **então** segue ADR própria de guarda de certificado; sem a decisão, a empresa assina com certificado em nuvem do representante.

## Permissões, eventos e tabelas
- **Spike** antes de codar: certificado em nuvem pelo provedor escolhido e validação no ITI.

## Telas e estados
Nível Qualificada no passo "Enviar" e na página do signatário. **Ajuda:** atualizar `assinatura-envelope-novo.md` e `assinar.md`.

## Plano de testes
- **Integração:** com o ambiente de teste do provedor.
- **Manual:** validação no verificador do ITI, registrada na story.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- P8.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
