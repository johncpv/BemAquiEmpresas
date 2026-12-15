# SIG-20 — Documentos do RH: espelho de ponto, holerite, férias, rescisão e termo da folha paralela

| Campo | Valor |
|---|---|
| ID | SIG-20 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-11, SIG-16 |
| Bloqueia | — |
| Ordem de execução | 22 de 29 (Entrega 2) |

## User story
Como **RH**, quero **colher a ciência do funcionário pelo sistema**, para **parar de imprimir espelho de ponto e recibo.**

## Contexto e referências
- Dado sensível: o envelope herda `hr.view_sensitive` do documento de origem.
- Funcionário com usuário assina no autoatendimento; sem usuário, por link.
- Texto de "ciente" validado pela contadora (P15).

## Critérios de aceite
1. **Dado** os espelhos de ponto do período fechado, **quando** envio em lote, **então** cada funcionário recebe o próprio; com usuário, aparece em "Meu ponto" para assinar; sem usuário, recebe o link.
2. **Dado** o holerite, **quando** o funcionário assina o recibo, **então** o holerite mostra "Recebido em dd/mm".
3. **Dado** o aviso de férias e o termo de rescisão, **quando** envio, **então** o funcionário e o representante da empresa assinam.
4. **Dado** o termo da folha paralela, **quando** a contadora e o proprietário assinam, **então** o PDF assinado preenche o termo assinado e a tela sugere "Aceitar"; o aceite continua com a regra atual.
5. **[Segurança]** **Dado** um usuário com `signature.view_all` e sem `hr.view_sensitive`, **quando** abre a lista, **então** não vê os envelopes do RH nem o conteúdo deles.
6. **Dado** a lista do RH, **quando** filtro "pendentes de ciência", **então** vejo quem falta assinar no período.

## Permissões, eventos e tabelas
- **HR:** registros `ISignableDocument` e consumidores.

## Telas e estados
Botões nas telas do RH e bloco em "Meu ponto" e "Meus holerites". **Ajuda:** atualizar as ajudas do RH e do autoatendimento.

## Plano de testes
- **Integração:** herança de permissão sensível, autoatendimento, folha paralela.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- P15 e validação da contadora.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
