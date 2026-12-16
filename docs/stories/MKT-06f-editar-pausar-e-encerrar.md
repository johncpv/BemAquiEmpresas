# MKT-06f — Editar, pausar, reativar e encerrar; "Alterado no canal" sem sobrescrever calado

| Campo | Valor |
|---|---|
| ID | MKT-06f |
| Título | O anúncio publicado pelo ERP é editado pela ficha (**"Enviar alterações"**, com o que muda no canal à vista e as travas do canal respeitadas); qualquer anúncio da conta pode ser **pausado**, **reativado** e **encerrado** (com 2FA, definitivo); edição feita no painel do canal vira **"Alterado no canal"**, com "Trazer para a ficha" ou "Reenviar a ficha", nunca sobrescrita calada |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio |
| Status | Done (16/12/2026; P6-05 e P6-12 decididas) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §5, §6 e §7 (R-04, R-21, R-22, R-23) · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §2, §4 e §7 · [épico MKT-06](../integracoes/marketplaces/06-epicos-outros-canais.md) ("o que o ERP publicou, o ERP edita") · MKT-00g2, MKT-00h (estoque e preço continuam pelas chaves) |
| Dependências | MKT-06d (MKT-06e para variações) |
| Bloqueia | MKT-06h2 |
| Repositórios | ERP |
| Ordem | 8 do M6 |

> **Texto de tela.** Ações: **"Enviar alterações"** → "Alterações enviadas"; **"Pausar"** → "Anúncio pausado"; **"Reativar"** → "Anúncio reativado"; **"Encerrar"** → confirmação "Encerrar o anúncio? Ele sai do canal de vez e não volta a ficar ativo." → "Anúncio encerrado". Chips: **"Alterado no canal"**, **"O produto mudou"**, **"Alteração recusada pelo canal"**.

## User story
Como **dono de uma loja**, quero **mudar foto, descrição e ficha técnica do anúncio no sistema, pausar e encerrar sem abrir o canal**, e **saber quando alguém mexeu no anúncio direto no canal**, para **manter um lugar só de verdade sem perder o que foi feito lá**.

## Contexto (conferido no código em 12/12/2026)
- O anúncio publicado pela 06d tem `origin = PublishedBySystem`, `draft_id` e o hash do conteúdo publicado na ficha. O importado tem `origin = Imported` e não tem ficha.
- A importação e a reconsulta por aviso atualizam o anúncio pelo `raw_hash` (`Listing.cs:16-57`): só regrava quando o que o ERP usa mudou. O hash de conteúdo da ficha é outro: título (ou nome do grupo), descrição, fotos (ids no canal), categoria e ficha técnica.
- Estoque e preço já vão ao canal pelas chaves, com disjuntor e mínimo (MKT-00g2, 00h): **esta história não os toca**.
- No Mercado Livre ([08](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §7): ativo pode mudar quantidade, preço, vídeo, fotos, descrição e envio; **título só sem vendas**; tipo de anúncio troca **uma vez**; pausar e reativar por situação; `paused_by_seller` **não volta sozinho** com estoque e `out_of_stock` volta; **encerrar é definitivo** (o caminho é republicar); no modelo novo, a edição é replicada pelo canal a todos os anúncios do mesmo User Product.

## Glossário
- **Alterado no canal:** o conteúdo lido do canal difere do último publicado pelo ERP.
- **O produto mudou:** o produto (nome, descrição, fotos, embalagem, marca) mudou depois da publicação; nada é enviado sozinho.
- **Trava do canal:** campo que o canal não deixa mudar agora (título com vendas, tipo já trocado), com o motivo.

## Critérios de aceite

### Editar o que o ERP publicou
1. **Dado** um anúncio `PublishedBySystem` ativo ou pausado, **quando** abro a ficha, **então** ela fica editável (`marketplaces.edit`) como no Rascunho, com o bloco **"O que muda no canal"** comparando o publicado com a ficha ("Descrição: alterada · Fotos: 2 novas, 1 removida · Título: igual"); o conector devolve as **travas** do anúncio (`EditRules`) e a tela trava o campo com o motivo ("O título não pode mudar: o anúncio já tem vendas"); tipo de anúncio só troca uma vez e só para os tipos que o canal oferece ao anúncio (teste: integração com o conector de teste; Vitest).
2. **Dado** alterações sem pendência, **quando** clico "Enviar alterações" (`marketplaces.publish`) e confirmo, **então** a fila executa `listing.update` (chave `update:<anúncio>`, coalescida: só o último conteúdo vai) com **só os campos que mudaram**; fotos novas sobem pela 06c antes; aceito, o hash publicado é atualizado e a ficha mostra "Alterações enviadas"; recusa do canal vira **"Alteração recusada pelo canal: {motivo}"**, sem nova tentativa, e o publicado continua o de antes (teste: integração por campo, recusa e transitória).
3. **Dado** as variações (06e), **quando** acrescento ou tiro variação de um anúncio publicado, **então** vai pelo mesmo "Enviar alterações", com a prévia da 06d para a variação nova (preço, mínimo, estoque) e o vínculo nascendo ou saindo com ela; tirar variação **não apaga** o vínculo: ele fica como histórico, sem valer para estoque e preço (teste: integração nos dois formatos).

### Divergência (R-22) e produto que mudou (R-21)
4. **Dado** o anúncio `PublishedBySystem`, **quando** a importação ou a reconsulta por aviso trazem conteúdo cujo hash difere do último publicado, **então** o anúncio ganha **"Alterado no canal"** com o que mudou (campo a campo, texto do canal limpo e cortado), aviso a quem publicou e evento informativo na Saúde (`listing_changed_in_channel`); **nada é enviado** enquanto a pessoa não escolher (teste: integração com conteúdo montado diferente).
5. **Dado** "Alterado no canal", **quando** escolho **"Trazer para a ficha"** (`marketplaces.edit`), **então** a ficha passa a ter o conteúdo do canal (título, descrição, ficha técnica; fotos ficam como "do canal", sem baixar imagem, R-02) e o hash publicado vira o lido; quando escolho **"Reenviar a ficha"** (`marketplaces.publish`), segue o CA 2 com a confirmação "Isto desfaz no canal as mudanças feitas lá"; as duas auditadas (teste: integração).
6. **Dado** o produto mudando depois da publicação (`ProductChanged`), **quando** algo que a ficha usa mudou (nome, descrição de venda, galeria, marca, embalagem), **então** a ficha ganha **"O produto mudou"** com o que mudou e "Atualizar a ficha com o produto" (traz para a ficha, sem enviar); estoque e preço seguem pelas chaves, como hoje (teste: integração).

### Pausar, reativar e encerrar (qualquer anúncio da conta)
7. **Dado** um anúncio ativo da conta (publicado pelo ERP **ou importado**), **quando** clico "Pausar" (`marketplaces.publish`), **então** a fila executa `listing.status` (pausar) e o anúncio fica **"Pausado por você"**; o envio de estoque continua e **não reativa** o anúncio (a ajuda explica a diferença para "Pausado sem estoque", que volta sozinho) (teste: integração; Vitest da explicação).
8. **Dado** um anúncio pausado, **quando** clico "Reativar", **então** reativa; sem estoque publicado, a tela avisa "O anúncio fica pausado sem estoque até entrar estoque"; sem preço mínimo ou abaixo dele, reativar é recusado com o motivo (a mesma regra de publicar) (teste: integração).
9. **Dado** um anúncio, **quando** clico "Encerrar" (`marketplaces.publish` com **2FA no ato**, P6-12) e confirmo, **então** a fila executa `listing.status` (encerrar); aceito, o anúncio fica **"Encerrado"**, a ficha também, o vínculo para de valer (estoque e preço param) e fica como histórico; pedidos já importados seguem a cadeia de sempre; nunca há "Reativar" para encerrado; o próximo passo é "Criar outra ficha a partir desta" (teste: integração; `RequireRecentTwoFactor`).
10. **[Segurança]** **Dado** pausar, reativar ou encerrar **vários** anúncios de uma vez (seleção na lista), **quando** a seleção passa do limite de lote da conta (MKT-00g2), **então** o lote fica **retido** até alguém com `marketplaces.approve` confirmar, com a lista; encerrar em lote pede 2FA de quem pediu e de quem aprova; tudo auditado (R-04) (teste: integração).
11. **Dado** o conteúdo de um anúncio **importado** (P6-05), **quando** abro, **então** não há "Editar": o anúncio mostra "Feito no canal: edite o conteúdo lá" com "Ver no canal"; pausar, reativar e encerrar valem (teste: Vitest; integração recusando edição com 409 `not_published_by_system`).

### Segurança e telas
12. **[Segurança]** **Dado** anúncio, ficha ou conta de outra empresa ou de outra conta, **quando** edito, pauso, reativo, encerro, trago ou reenvio, **então** 404 igual ao de inexistente; sem `marketplaces.publish`, 403; conta parada ou módulo desligado: nada sai e o pedido fica "Aguardando a conta" (teste: integração de IDOR; caso na varredura "módulo desligado").
13. **Dado** a lista de anúncios e o detalhe, **quando** abro, **então** vejo as ações por situação (nunca "Reativar" em encerrado, nunca "Editar" em importado), os chips com texto e a faixa âmbar em "Alterado no canal" e "O produto mudou"; estados de carregando, vazio e erro; resultado em `aria-live`; a 400 px as ações vão para um menu; `Ajuda/canais-anuncios.md` e `Ajuda/canais-ficha-do-anuncio.md` atualizadas no mesmo commit, com `<Dica>` em "Pausado por você", "Encerrar" e "Alterado no canal" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O ERP edita o conteúdo do que publicou**; o importado só muda de situação (P6-05).
- **Nada é sobrescrito calado**, nos dois sentidos: o canal não sobrescreve a ficha e a ficha não sobrescreve o canal sem a pessoa.
- **Só o que mudou vai** ao canal; o conteúdo é coalescido por anúncio.
- **Encerrar é definitivo**: 2FA, confirmação com o mesmo verbo, vínculo como histórico.
- **Estoque e preço não passam por aqui.**

## O que muda
- **Colunas (schema `marketplaces`):** `listings.channel_content_hash`, `changed_in_channel_at`, `paused_by_user`; `listing_drafts.product_changed_at`, `changed_fields`.
- **Contrato do conector:** `UpdateListingAsync(call, listingId, ListingChanges)`, `SetListingStatusAsync(call, listingId, Paused | Active | Closed)`, `EditRules` na leitura do anúncio, hash de conteúdo calculado pelo conector sobre campos neutros.
- **Fila:** tipos `listing.update` e `listing.status`; retidos de situação ao lado dos de estoque e preço.
- **Saúde:** `listing_changed_in_channel`, `listing_update_rejected`.
- **Endpoints:** enviar alterações, trazer para a ficha, reenviar a ficha, pausar, reativar, encerrar (um e lote).

## Plano de testes
- **Unidade:** "o que muda no canal"; travas; divergência por hash; ações por situação.
- **Integração (Testcontainers, conector de teste), `ListingEditTests` e `ListingStatusTests`:** editar por campo; recusa; coalescer; variação acrescentada e tirada; alterado no canal; trazer e reenviar; produto mudou; pausar e estoque que não reativa; reativar sem estoque e sem mínimo; encerrar com 2FA; lote retido; importado sem edição; IDOR; conta parada.
- **Vitest:** bloco do que muda, travas, chips, menu no celular, estados.

## Fora do escopo
- Adotar anúncio importado para editar o conteúdo (P6-05, aprovada pelo PO em 14/12/2026: [MKT-06i](MKT-06i-adotar-anuncio-importado.md)).
- Republicar anúncio encerrado (o canal cria outro): "Criar outra ficha a partir desta" cobre.
- Estoque e preço (já entregues).

## Riscos
- Hash de conteúdo sensível a mudança feita pelo próprio canal (o canal ajusta título no modelo novo, migra categoria): o conector exclui do hash o que o canal monta (título no modelo novo) e a categoria migrada vira aviso, não divergência.
- Pausa pelo ERP e pausa pelo canal confundidas: chips diferentes e a ajuda com o exemplo.

## Perguntas [PO]
- **P6-05** Adotar anúncio importado? **Aprovada pelo PO em 14/12, MKT-06i** (a 06f segue sem editar o importado; a adoção entra depois da 06h2).
- **P6-12** Encerrar com 2FA? **Recomendação: sim.**

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do épico MKT-06, do plano do M6 e da leitura pública de publicação do Mercado Livre, com o contexto conferido no código. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): divergência nos dois sentidos sem sobrescrever (R-22); produto que mudou sem envio sozinho (R-21); travas do canal pelo conector (R-23); encerrar com 2FA e lote retido para `approve` (R-04); "Trazer para a ficha" sem baixar imagem (R-02); IDOR e conta parada (R-06, R-10). | Claude |
| 16/12/2026 | 1.0 | Implementada: núcleo neutro (contrato do conector com `UpdateListingAsync`, `SetListingStatusAsync`, `EditRules` e `ContentHash`; fila `listing.update` e `listing.status`), "O que muda no canal", "Alterado no canal" com trazer e reenviar, "O produto mudou", pausar, reativar (regra do mínimo), encerrar com 2FA (ficha e vínculo param), lote retido para `approve` (`listing_status_requests`), telas e ajuda. Adiado: acrescentar ou tirar variação de anúncio publicado (CA 3) e editar família (um anúncio por variação) ficam para depois; o conector do Mercado Livre implementa o contrato na MKT-06h2. | Claude |
| 16/12/2026 | 1.1 | Revisão de segurança do PR #498: disjuntor de lote somando os pedidos da mesma ação nas últimas 24 h (também na rota de um anúncio); "Enviar alterações" com confirmação e parado em "Alterado no canal" (409); a fila só envia o conteúdo confirmado (impressão digital na ficha); pedido e fila na mesma transação (fila cheia não deixa nada preso); `xmin` no anúncio (409 na corrida); reativar confere o mínimo na execução; encerrar atômico; quem pediu não aprova; retido expira em 7 dias. | Claude |
| 16/12/2026 | 1.2 | Conferência da revisão: o conteúdo confirmado usa a impressão digital base do plano (sem preço, quantidade e ids das fotos no canal; na grade, preço e estoque de variação não cancelam o envio); a fila tira do contexto o que o executor deixou quando ele falha (corrida pelo `xmin` não trava a fila). | Claude |
