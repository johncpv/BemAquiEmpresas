# SIG-09 — Documentos do ERP: orçamento, contrato e aditivo, com congelamento e invalidação

| Campo | Valor |
|---|---|
| ID | SIG-09 |
| Tamanho | G |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-05 |
| Bloqueia | SIG-10, SIG-12, SIG-13, SIG-14 |
| Ordem de execução | 10 de 29 (Entrega 1) |

## User story
Como **vendedor**, quero **clicar em "Enviar para assinatura" no orçamento, no contrato e no aditivo**, para **não baixar o PDF e subir de novo.**

## Contexto e referências
- Registro `ISignableDocument` no BuildingBlocks (como o `AddAttachmentOwner`): descreve, gera o PDF congelado, devolve a chave de revisão e sugere signatários.
- Os termos do documento (`DocumentTermsHandler`) congelam no envio para assinatura.

## Critérios de aceite
1. **Dado** o módulo liberado e `signature.create`, **quando** abro um orçamento enviado, um contrato ou um aditivo, **então** vejo "Enviar para assinatura"; com o módulo desligado ou sem a permissão, o botão não aparece.
2. **Dado** o clique, **quando** o Novo envelope abre, **então** o documento já está escolhido, os vínculos (documento, projeto, cliente) preenchidos e os signatários sugeridos: o contato principal do cliente como Parte e o representante da empresa.
3. **Dado** o envio, **quando** confiro, **então** o PDF foi gerado uma vez, guardado e ligado à revisão do documento; gerar o PDF de novo pela tela do documento não muda o arquivo do envelope.
4. **Dado** um envelope em andamento, **quando** o orçamento ganha revisão nova (ou o aditivo é editado), **então** o envelope vai a `Cancelado` com o motivo "documento alterado", os signatários são avisados e a tela do documento oferece "Enviar a nova versão" com os mesmos signatários.
5. **Dado** um envelope concluído, **quando** o documento ganha revisão nova, **então** o envelope continua concluído e a tela mostra "Assinado na revisão N. Existe a revisão N+1, ainda sem assinatura."
6. **Dado** um signatário abrindo o link, **quando** a chave de revisão do documento não é mais a do envelope, **então** ele vê "O documento foi atualizado; você receberá um novo link" e não consegue assinar.
7. **Dado** o documento, **quando** abro a aba Documentos dele, **então** vejo o bloco "Assinaturas" com a situação de cada envelope e o link do detalhe (só com `signature.view`).
8. **Dado** o PDF do contrato e do aditivo gerado para assinatura, **quando** abro, **então** as linhas em branco de assinatura dão lugar ao texto "Assinado eletronicamente; ver página de assinaturas"; o PDF comum, fora do envelope, não muda byte a byte.
9. **[Arquitetura]** Signature não referencia Commercial: tudo passa pelo registro do BuildingBlocks e por contratos; o teste de arquitetura cobre.

## Permissões, eventos e tabelas
- **BuildingBlocks:** `ISignableDocument`, `AddSignableDocument`.
- **Commercial:** três registros e os eventos de mudança de revisão.

## Telas e estados
Botão e bloco "Assinaturas" em orçamento, contrato e aditivo. **Ajuda:** atualizar `comercial-orcamento-documentos.md`, `comercial-contrato-documentos.md` e a do aditivo no mesmo commit.

## Plano de testes
- **Integração:** congelamento, invalidação por revisão, concluído preservado, botão por permissão, PDF comum inalterado.
- **Front:** botão e bloco.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Contrato externo (`ExternalOrigin`) não tem PDF: usa o fluxo de PDF externo com o vínculo ao contrato.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
