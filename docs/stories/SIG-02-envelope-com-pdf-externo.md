# SIG-02 — Envelope em rascunho com PDF externo e vínculos

| Campo | Valor |
|---|---|
| ID | SIG-02 |
| Tamanho | M |
| Status | Draft (12/12/2026). Aguardando início, depois dos Marketplaces, e a aceitação da ADR 0062 |
| Requisitos | [Plano](../assinatura/00-plano.md) · [ADR 0062 (proposta)](../adr/0062-assinatura-digital-de-documentos.md) · [Perguntas ao PO](../assinatura/perguntas-po.md) |
| Dependências | SIG-00, SIG-01 |
| Bloqueia | SIG-03 |
| Ordem de execução | 3 de 29 (Entrega 1) |

## User story
Como **usuário do comercial**, quero **enviar um PDF que não nasceu no sistema e ligá-lo a um projeto, orçamento, contrato, OS, pedido ou terceiro**, para **o documento assinado ficar junto do que ele trata.**

## Contexto e referências
- Anexo com dono `SignatureEnvelope` (`AddAttachmentOwner`): só PDF, até 25 MB, antivírus com falha fechada.
- O vínculo é opcional e pode ser mais de um.

## Critérios de aceite
1. **Dado** `signature.create`, **quando** crio um envelope e envio um PDF válido, **então** nasce um rascunho com número `ASD-AAAA-NNNN`, o arquivo normalizado, o SHA-256 e a quantidade de páginas.
2. **Dado** um arquivo que não é PDF pelo conteúdo, maior que 25 MB, com senha, com JavaScript ou com mais páginas que o limite, **quando** envio, **então** recebo 422 em português com o motivo e nada é guardado.
3. **[Segurança]** **Dado** um arquivo que o antivírus marca como infectado ou que não pôde ser verificado, **quando** envio, **então** o envelope não pode ser enviado para assinatura e a tela explica o que fazer.
4. **Dado** o rascunho, **quando** escolho vínculos (projeto, orçamento, contrato, aditivo, OS, pedido de venda, pedido de compra, terceiro), **então** só aparecem registros que eu posso ver, e cada vínculo é conferido no servidor pelo contrato público do módulo dono.
5. **Dado** que escolhi um orçamento, **quando** salvo, **então** o sistema sugere também o projeto e o cliente dele como vínculos (propositivo), e eu confirmo ou tiro.
6. **Dado** um envelope com até 10 documentos, **quando** reordeno ou removo, **então** a ordem é guardada.
7. **[Segurança]** **Dado** o id de um envelope de outro tenant ou de outro usuário sem `view_all`, **quando** consulto, **então** recebo 404.
8. **Dado** `signature.delete`, **quando** excluo um rascunho, **então** ele some e os arquivos são removidos; envelope enviado não pode ser excluído.

## Permissões, eventos e tabelas
- **Tabelas:** `envelopes`, `envelope_documents`, `envelope_links`.
- **Contratos:** leitura dos donos pelos `*.Contracts` existentes; nenhum módulo lê tabela de outro.

## Telas e estados
Novo envelope, passo 1 (Documento) e bloco de vínculos. **Ajuda:** `assinatura-envelope-novo.md`.

## Plano de testes
- **Unidade:** regras do arquivo e dos vínculos.
- **Integração:** upload válido e recusado, antivírus, IDOR.
- **Front:** passo 1 com estados de erro por arquivo.
- Não repetir teste de padrão: três camadas de acesso, rotas anônimas e cobertura de ajuda já são verificadas por varredura.

## Pontos em aberto
- Limite de páginas por documento: proposta de 300, a confirmar com o resultado da SIG-00.

## Histórico
| Data | Versão | Mudança | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | Story escrita no plano da Assinatura de documentos (proposta). | Claude (planejamento) |
