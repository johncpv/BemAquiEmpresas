# SIG-21 — Provedor externo atrás do `IDocumentSigner`

| Campo | Valor |
|---|---|
| ID | SIG-21 |
| Tamanho | G |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-00 (cotação), decisão P7 |
| Bloqueia | SIG-22, SIG-23 |
| Ordem de execução | 24 de 29 (Entrega 3) |

## User story
Como **empresa que precisa de um nível mais alto de assinatura**, quero **usar um provedor de assinatura sem sair do ERP**, para **ter selfie, biometria e ICP-Brasil no mesmo fluxo.**

## Contexto e referências
- Padrão do `IFiscalEmitter`: o módulo não conhece o provedor.
- Webhook do provedor pela ADR 0031 (validador de origem obrigatório).
- Credencial por tenant, cifrada, informada só pela tela, com 2FA.

## Critérios de aceite
1. **Dado** `signature.edit` e 2FA no ato, **quando** informo a credencial do provedor em Configurações, **então** ela é guardada cifrada, nunca volta para a tela e o botão "Testar conexão" diz se funcionou.
2. **Dado** um envelope no nível 3 ou 4, **quando** envio, **então** ele é criado no provedor com o mesmo PDF congelado e o `provider_envelope_id` é guardado.
3. **Dado** o webhook do provedor com assinatura válida, **quando** chega um evento, **então** a trilha e a situação do envelope são atualizadas; evento repetido não duplica; assinatura inválida é recusada e registrada.
4. **Dado** o envelope concluído no provedor, **quando** o ERP baixa o PDF assinado, **então** ele é guardado como anexo de sistema com SHA-256, e os efeitos da SIG-10 em diante valem igual.
5. **Dado** o provedor fora do ar, **quando** envio, **então** recebo a mensagem com o que fazer e o envelope continua rascunho; cancelar e reenviar funcionam pela mesma tela.
6. **Dado** o provedor em ambiente de teste, **quando** o tenant é sandbox, **então** só o ambiente de teste é usado.
7. **[Segurança]** O que vai ao provedor é só o necessário (documento e signatários); o registro de operadores da LGPD ganha o provedor.

## Permissões, eventos e tabelas
- **Signature.Infrastructure:** adaptador do provedor escolhido.
- **SecretKind** novo.
- **Webhook:** `POST /webhooks/{provider}/{tenantKey}`.

## Telas e estados
Bloco "Provedor externo" em Configurações. **Ajuda:** `configuracoes-assinatura-de-documentos-provedor.md`.

## Plano de testes
- **Integração:** adaptador com servidor falso do provedor; webhook; falha do provedor.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Provedor (P7).

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
