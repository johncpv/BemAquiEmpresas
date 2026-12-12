# SIG-23 — Selfie com documento e biometria

| Campo | Valor |
|---|---|
| ID | SIG-23 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-21 |
| Bloqueia | — |
| Ordem de execução | 26 de 29 (Entrega 3) |

## User story
Como **empresa com contrato de valor alto**, quero **exigir selfie com documento do signatário**, para **reduzir o risco de alguém assinar no lugar de outro.**

## Contexto e referências
- Dado biométrico é sensível (LGPD art. 11). Só pelo provedor; o ERP guarda o resultado, não a imagem.

## Critérios de aceite
1. **Dado** um envelope no nível "Avançada com reforço", **quando** o signatário assina, **então** o provedor pede a selfie com documento ou a biometria.
2. **Dado** a conferência concluída, **quando** olho a trilha, **então** vejo o método e o resultado (aprovado ou reprovado), sem a imagem.
3. **Dado** a página do signatário, **quando** o método é pedido, **então** o aviso de privacidade explica o dado sensível, a finalidade e quem trata.
4. **Dado** a conferência reprovada, **quando** o signatário tenta de novo além do limite, **então** o remetente é avisado para falar com ele.
5. **Dado** Configurações, **quando** defino o nível padrão por tipo de documento, **então** posso exigir o reforço só para contrato, por exemplo.

## Permissões, eventos e tabelas
- Sem tabela nova: campos de método e resultado no evento da trilha.

## Telas e estados
Opção no passo "Enviar". **Ajuda:** atualizar as ajudas do envelope.

## Plano de testes
- **Integração:** com o ambiente de teste do provedor.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Nenhum.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
