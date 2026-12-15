# MKT-00h — Preço publicado: tabela de preço da conta, mínimo, disjuntor e envio

| Campo | Valor |
|---|---|
| ID | MKT-00h |
| Título | A tabela de preço do canal **Marketplace**, hoje bloqueada, passa a ser criável; a **Conta do canal** aponta a sua tabela (uma fonte só, na conta) e, com "Enviar preço" ligada, cada anúncio vinculado recebe o preço dessa tabela, nunca abaixo do preço mínimo, nunca sem mínimo cadastrado, e com queda acima do limite retida até aprovação |
| Tamanho | M |
| Entrega | M3 — Estoque e preço |
| Status | Em revisão (implementada em 09/12/2026, PR aberto; premissas de duvidas.md e as do PR valem como decisão do PO até a revisão) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.1, S-4, U-1, §6 e §7 · [Plano](../integracoes/marketplaces/00-plano.md) §1.2, §2.2 (princípios 2, 5 e 6), §5 e §8 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §1, §2.1, §2.3, §4, §5.4 e §6 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §7 · [telas](../integracoes/marketplaces/04-telas.md) §3.2, §5, §6 e §14 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §3 (item 4) · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §6 · [duvidas](../integracoes/marketplaces/duvidas.md) D-08, D-16 e decisão 6 · stories CAT-03a e PRC-04 |
| Dependências | MKT-000, MKT-00e1 e MKT-00e2 (anúncios e vínculos), MKT-00d1 (fila de chamadas), MKT-00g1 (as três chaves e a prévia agrupada), MKT-00g2 (retidos e `marketplaces.approve` em uso) |
| Bloqueia | MKT-01d |
| Repositórios | ERP |
| Ordem | 4 do M3 |

> **Texto de tela.** Na tela do anúncio os três valores aparecem com rótulo: **Publicado**, **Tabela da conta** e **Mínimo**. Os estados são **"Em dia"**, **"Aguardando envio"**, **"Abaixo do mínimo, não atualizado"**, **"Sem preço mínimo, não publicado"**, **"Retido: aguarda aprovação"** e **"Recusado pelo canal"**. A chave chama-se **"Enviar preço"**.

## User story
Como **dono de uma loja que vende em marketplace**, quero **manter o preço do canal numa tabela minha, separada da do balcão, e ter certeza de que o sistema nunca publica abaixo do meu mínimo nem derruba um preço sem alguém olhar**, para **cobrir as tarifas do canal sem digitar preço em dois lugares e sem vender no prejuízo por engano**.

## Contexto (conferido no código em 03/12/2026)
- O canal `Marketplace` já existe nos dois enums de preço: `PriceChannel` (`src/Modules/Catalog/BemAqui.Catalog.Domain/Catalog.cs:132-145`, com o comentário "marketplace (reservado ao MKT-00)") e `SalesChannel` (`Catalog.Contracts/CatalogContracts.cs:211-221`).
- **Criar a tabela está bloqueado:** `PriceListService.cs:599-602` recusa `channel == PriceChannel.Marketplace` com "Tabela de marketplace chega com a integração de marketplaces.", tanto para tabela de canal quanto para promoção de um canal só.
- A tabela (`PriceList`, `Catalog.cs:175-226`) tem `StoreId` (canal PDV) e `AppId` (canal Aplicativo conectado); **não tem conta de canal**, e pela revisão (§7) não vai ter: quem aponta a tabela é a conta (`channel_accounts.price_list_id`, 02 §2.1).
- O contexto do resolvedor é `PriceContext(Channel, CustomerId, StoreId, AppId, On)` (`CatalogContracts.cs:233-237`); a escolha das tabelas de canal filtra por loja e por aplicativo (`Catalog.Application/PriceResolver.cs:49-60`). A ordem é promoção > cliente > canal > padrão (`CatalogContracts.cs:245-254`); produto sem preço em tabela alguma fica fora do resultado.
- Mudança de preço avisa por `PriceChanged(PriceListId, ProductId, …, Version, At)` e `PriceListRepriced(PriceListId, Version)` (`CatalogContracts.cs:130-140`).
- O mínimo vem de `IMinimumPrices.ForItemsAsync(itemIds)` (`Pricing.Contracts/PricingContracts.cs:64-72`): **só os itens que têm mínimo**; nunca devolve custo. A regra de comparação é `PriceFloor.IsBelow` (`BuildingBlocks/BemAqui.SharedKernel/PriceFloor.cs:14`): abaixo quando o líquido é menor; igual passa.
- Os índices de `catalog_products.price_lists` hoje são só `seed_key` e `base_list_id` (`Catalog.Infrastructure/CatalogConfigurations.cs:90-109`).

## Glossário
- **Tabela da conta:** a tabela de preço que a conta do canal aponta em `channel_accounts.price_list_id`.
- **Alvo de preço:** preço resolvido × quantidade por unidade vendida (`price_target`).
- **Mínimo:** o preço mínimo do item (PRC-04) × quantidade por unidade vendida.
- **Abaixo do mínimo:** alvo menor que o mínimo; o canal não é atualizado.
- **Retido:** envio de preço calculado e não feito, à espera de `marketplaces.approve`.
- **Recusado pelo canal:** o canal não aceita a mudança por uma regra dele; é estado, não falha.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** a varredura única "módulo desligado, nada muda" da MKT-00a (A-13), **quando** esta história entra, **então** a varredura ganha o caso "preço publicado": sem `marketplaces` liberado, criar tabela ou promoção do canal Marketplace é recusado com a mensagem de hoje, a lista de canais da tela de tabelas não muda e pedido do backoffice, pedido da API de integração e venda do PDV resolvem os mesmos preços; a migration é só aditiva, **sem coluna nova no Catálogo**, e nenhuma tabela existente muda de preço nem de versão (teste: caso novo na varredura da MKT-00a, sem retrato próprio; migration sobre cópia).
2. **Dado** `PriceContext` sem a tabela da conta, **quando** qualquer chamador de hoje resolve preço (inclusive com `Channel = Marketplace`), **então** o resultado é o de hoje: tabela do canal Marketplace **nunca** é escolhida sem ser apontada no contexto (teste: unidade do resolvedor).

### Tabela da conta (uma fonte só, na conta)
3. **Dado** `marketplaces` liberado, **quando** crio tabela do canal Marketplace em Catálogo → Tabelas de preço, **então** ela nasce com as regras de qualquer tabela de canal (fixa, derivada da base, pelo custo) e **sem campo de conta**: a tabela não sabe quem a usa (teste: integração).
4. **Dado** a aba Parâmetros da conta, **quando** escolho a "Tabela de preço" (`marketplaces.edit`), **então** a escolha fica em `channel_accounts.price_list_id`, a única fonte; aceita tabela ativa do canal Marketplace ou a tabela padrão, escolhida de forma explícita; a mesma tabela pode servir a mais de uma conta; o módulo confere a tabela pelo contrato do Catálogo (existe, ativa, da empresa), sem o Catálogo referenciar `Marketplaces` (teste: integração; teste de arquitetura).
5. **Dado** a tabela da conta desativada ou excluída no Catálogo, **quando** o módulo consome o evento, **então** "Enviar preço" daquela conta é **desligada sozinha**, os preços publicados ficam como estão e nasce o alerta "A tabela de preço desta conta foi desativada: escolha outra" (teste: integração do consumidor).
6. **Dado** o resolvedor com `Channel = Marketplace` e a tabela da conta no contexto, **quando** resolve, **então** escolhe promoção vigente do canal > tabela da conta > padrão; produto sem preço em nenhuma fica fora; não usa tabela de cliente (teste: unidade com as combinações).

### Chave "Enviar preço" (U-1)
7. **Dado** uma conta, **quando** é criada, **então** "Enviar preço" nasce **desligada**; para ligar (`marketplaces.edit`) a conta precisa ter tabela escolhida (422 "Escolha a tabela de preço desta conta.") e a pessoa confirma a prévia completa e agrupada: "12 caem · 30 sobem · 5 abaixo do mínimo, não serão atualizados · 8 sem preço mínimo, não serão publicados · 140 ficam iguais"; a chave não depende de "Enviar estoque"; a confirmação aponta a prévia vista (409 `preview_stale` se mudou) (teste: integração; Vitest).
8. **Dado** conta "Pausada", com "Acesso vencido", com "Canal não liberado" ou com "Enviar preço" desligada, **quando** o preço muda, **então** o alvo fica `Pending` e nada sai (teste: integração por situação).

### Cálculo, mínimo e envio
9. **Dado** um vínculo confirmado com `publish_price`, **quando** a fila executa `PublishPrice`, **então** o alvo é o preço resolvido × quantidade por unidade vendida, em 2 casas, com a versão da tabela usada gravada em `price_list_version` (teste: unidade e integração).
10. **Dado** o alvo **abaixo do mínimo**, **quando** executo, **então** o canal **não é chamado**: grava `price_status = BelowMinimum`, o alvo e o mínimo, e abre o alerta `PriceBelowMinimum` com a ação "Ver tabela de preço"; o anúncio fica com o preço que tinha; alvo **igual** ao mínimo publica (teste: integração com o conector de teste contando chamadas; unidade).
11. **Dado** um produto **sem preço mínimo** cadastrado (S-4), **quando** executo, **então** o preço **não é publicado**: `price_status = Skipped` com o motivo `NoMinimumPrice`, o chip "Sem preço mínimo, não publicado" e o alerta agrupado "N anúncios sem preço mínimo" com a ação "Definir o mínimo" (`pricing.edit`, leva à Precificação com o produto escolhido); definido o mínimo, o envio é refeito sozinho (teste: integração; consumidor da mudança do mínimo).
12. **Dado** produto sem preço em tabela alguma, **quando** executo, **então** `price_status = Skipped` com o motivo e o alerta "Sem preço na tabela" (teste: integração).
13. **Dado** o alvo igual ao publicado, **quando** executo, **então** `InSync`, sem chamada; diferente, dentro dos limites do disjuntor, `SetPriceAsync` com o valor absoluto e, aceito, grava `price_published` e a hora (teste: repetir não gera segunda chamada).
14. **Dado** `PriceChanged` de um produto em **qualquer** tabela, **quando** o consumidor roda, **então** enfileira `PublishPrice` dos vínculos daquele produto (`coalesce_key = price:<link_id>`) e não calcula no consumidor; `PriceListRepriced` enfileira **uma** conferência de preço por conta afetada (as que apontam a tabela, ou todas quando a tabela é a padrão ou uma promoção), e não um pedido por produto (teste: integração: mudança na tabela padrão afeta a conta sem preço próprio; tabela de 500 produtos).
15. **Dado** promoção que começa ou termina por data, ou mínimo que mudou sem mudança de preço, **quando** a varredura diária roda, **então** recalcula os alvos e marca `BelowMinimum` o que passou a ficar abaixo; **o ERP não muda o preço já publicado para corrigir**, só alerta (teste: integração virando a data).

### Disjuntor de preço (S-4)
16. **Dado** um alvo que **cai** em relação ao publicado mais do que o limite da conta (em percentual; padrão proposto 20%), **quando** a execução roda, **então** o envio fica **retido** (`price_status = Held`, com o publicado, o alvo e a causa), nenhuma chamada sai e o alerta "N preços retidos: confira antes de publicar" vai a quem tem `marketplaces.approve`; alvo que **sobe** não é retido (teste: integração com queda acima e abaixo do limite e com alta grande).
17. **Dado** uma mesma causa (troca da tabela da conta, `PriceListRepriced`, virada de promoção) que mudaria o preço de **mais de N anúncios** (o limite de lote da conta, MKT-00g2), **quando** a execução roda, **então** o lote inteiro fica retido com a prévia agrupada; em "Retidos", quem tem `marketplaces.approve` aprova (um, vários ou todos) ou descarta; aprovar **recalcula o alvo e confere o mínimo de novo** antes de enviar; tudo auditado com quem, quando e os valores; sem a ação, 403 `forbidden` (teste: integração; mínimo que sobe entre a retenção e a aprovação).

### Recusa do canal e falha
18. **Dado** recusa do canal por regra dele (preço automatizado, promoção do canal ativa, faixa da categoria), **quando** o conector devolve `Rejected(code, safeMessage)`, **então** o vínculo fica **"Recusado pelo canal"** (`price_status = RejectedByChannel`, com o código do motivo): não é falha, não gera nova tentativa nem alerta crítico, não conta como erro de integração na Saúde, e só volta a tentar quando o alvo muda, o anúncio muda no canal ou a pessoa aciona "Reenviar preço"; falha transitória segue a nova tentativa da fila e, esgotada, `Failed` (teste: conector de teste contando chamadas depois da recusa; contagem da Saúde).

### Segurança
19. **[Segurança]** **Dado** a escolha da tabela da conta, a chave, a prévia, "Reenviar preço", "Retidos" e a leitura do preço publicado, **quando** recebem tabela, conta, vínculo ou anúncio de **outra empresa** ou de **outra conta** que não a da rota, **então** respondem 404 igual ao de id inexistente (tabela inexistente, inativa ou de outra empresa: 422 "Escolha uma tabela de preço."); o módulo não confia no id enviado e confere pelo contrato do Catálogo; mudar o limite de queda exige `marketplaces.approve` e o limite não pode ser desligado (teste: integração de IDOR entre contas e entre empresas).
20. **[Segurança]** **Dado** a tela e a API do preço publicado, **quando** quem lê não tem `catalog.view_cost`, **então** vê preço publicado, tabela e mínimo, e **nunca custo nem margem** (o contrato do mínimo não os traz); criar e editar a tabela exige as ações de hoje do Catálogo (`catalog.edit_price` para preço) mais o módulo `marketplaces` liberado; e o que o canal devolve (preço atual, mensagem de recusa) é não confiável: valor negativo, com mais de 2 casas ou fora de faixa é descartado com registro, a mensagem guardada é a `safeMessage`, limitada e sem HTML; nada do comprador entra em fila, saúde, evento ou log; publicar preço **não cria efeito fiscal nem financeiro** no ERP (teste: resposta da API nos dois perfis; respostas montadas malformadas).

### Telas, ajuda e acessibilidade
21. **Dado** o detalhe do anúncio e a lista, **quando** abro, **então** vejo **Publicado**, **Tabela da conta** e **Mínimo** lado a lado, com rótulo e chip com texto, e a frase do caso ("O preço da tabela (R$ 68,00) está abaixo do mínimo (R$ 72,00). O canal continua com R$ 89,90."; "Este produto não tem preço mínimo. Defina o mínimo para o sistema publicar o preço."); estados de carregando, vazio ("Esta conta ainda não tem tabela de preço", com "Criar tabela desta conta") e erro ("Não foi possível carregar o preço publicado", com "Tentar de novo"); a 400 px os três valores empilham em cartão; `Ajuda/canais-estoque-preco.md`, `Ajuda/canais-contas.md` e `Ajuda/catalogo-tabelas-de-preco.md` atualizadas no mesmo commit, com `<Dica>` em "Mínimo", "Retido" e "Recusado pelo canal"; criada a tabela, o próximo passo oferecido é "Escolher esta tabela na conta" e, escolhida, "Conferir os preços antes de publicar" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O ERP é a verdade do preço** que ele publica; o canal pode recusar, e a recusa é estado visível, não falha.
- **Nunca abaixo do mínimo, e nunca sem mínimo (S-4).** A trava é no envio, com `PriceFloor.IsBelow` sobre o alvo (sem desconto, porque anúncio não tem desconto do ERP). O pedido que chega do canal abaixo do mínimo é outro assunto (D-08, MKT-00i1 e 00j2).
- **Uma fonte só, na conta (revisão §7).** `channel_accounts.price_list_id` é a verdade. A tabela não guarda conta; não existe `price_lists.channel_account_id` nem contrato do Catálogo implementado pelo módulo de canais.
- **Cair é a direção perigosa.** O disjuntor retém queda acima do limite e lote acima de N; alta nunca é retida.
- **O Catálogo continua dono da tabela** e não referencia `Marketplaces`. Ele só deixa de recusar a tabela do canal Marketplace quando o módulo `marketplaces` está liberado (lido do catálogo de módulos, sem contrato entre os dois).
- **`PriceContext` ganha `ChannelPriceListId` opcional, no fim da lista**, para nenhum chamador de hoje mudar.
- **Calcula na execução, valor absoluto, só chama quando difere.** Jobs com `tenantId`, fila `channels`.
- **Migration só aditiva.**

## O que muda
- **Colunas (schema `marketplaces`):** `channel_accounts.price_list_id` (uuid null, 02 §2.1, se a MKT-00a não a tiver criado) e `price_drop_limit_percent` (com padrão); colunas de preço de `published_states` (02 §2.3), com os valores `Held` e `RejectedByChannel` em `price_status` (texto conferido no domínio, sem `CHECK` fechado) e o código do motivo. `channel_accounts.price_enabled` vem da MKT-00g1. **Nenhuma coluna no Catálogo.**
- **Catálogo:** sai a recusa de `PriceListService.cs:599-602` quando `marketplaces` está liberado; `PriceContext.ChannelPriceListId`; filtro pela tabela apontada no `PriceResolver`; evento de tabela desativada, se ainda não houver.
- **Marketplaces:** consumidores de `PriceChanged`, `PriceListRepriced`, da tabela desativada e da mudança do mínimo; execução de `PublishPrice`; conferência diária de preço; retidos de preço.
- **Eventos:** nenhum novo do módulo. Saúde: `PriceBelowMinimum`, `PriceWithoutMinimum`, `PricePublishHeld`, `CallFailed`.
- **Endpoints:** Catálogo (criar e editar tabela do canal Marketplace); `/api/v1/marketplaces` (tabela da conta, prévia e chave "Enviar preço", preço publicado por anúncio, "Reenviar preço", retidos de preço, limite de queda).
- **Permissões:** as de hoje (`catalog.edit`, `catalog.edit_price`, `catalog.view_cost`, `pricing.edit`; `marketplaces.view`, `marketplaces.edit`, `marketplaces.approve`). Nenhuma nova.
- **Front:** canal "Marketplace" em Tabelas de preço; "Tabela de preço", "Criar tabela desta conta" e a chave "Enviar preço" na conta; preço no detalhe e na lista de anúncios; retidos de preço; OpenAPI e cliente gerado.

## Telas e estados
- **Catálogo → Tabelas de preço:** canal "Marketplace" passa a aparecer só com `marketplaces` liberado, sem seletor de conta; a tabela mostra "Usada por: {contas}" (lido do módulo de canais pelo front).
- **Conta do canal → Parâmetros** (`/app/canais/contas/$id`): "Tabela de preço" (obrigatória para ligar "Enviar preço"), com a dica "O preço publicado vem desta tabela, nunca abaixo do mínimo" e o atalho "Criar tabela desta conta" (sugere derivar da padrão com um acréscimo em %); a chave "Enviar preço", a terceira da ordem; o limite de queda.
- **Anúncio** (`/app/canais/anuncios/$id`) e **lista** (`/app/canais/anuncios`): os três valores e o chip; ações "Ver tabela de preço" (leva ao Catálogo), "Definir o mínimo" e "Ajustar o mínimo" (`pricing.edit`, levam à Precificação), "Reenviar preço".
- **Retidos** (`/app/canais/retidos`): os de preço ao lado dos de estoque, com "De R$ 89,90 para R$ 61,00 (−32%)".
- **Primeiros passos, passo 3:** preço "Seria publicado" × tabela × mínimo.

## Plano de testes
- **Unidade:** resolvedor com e sem a tabela da conta; alvo com quantidade por unidade; comparação com o mínimo (abaixo, igual, sem mínimo); decisão do disjuntor (queda, alta, lote).
- **Integração (Testcontainers, conector de teste), `PublishedPriceTests`, `AccountPriceListTests` e `PriceBreakerTests`:** criar tabela do canal; escolher a tabela na conta; tabela desativada desliga a chave; chave e prévia; `PriceChanged` e `PriceListRepriced`; abaixo do mínimo sem chamada; sem mínimo sem chamada e reenvio ao definir; sem preço; queda retida, lote retido, aprovar com mínimo novo; recusa do canal sem nova tentativa; conta pausada; virada de vigência; IDOR entre contas e entre empresas; sem `view_cost`; respostas malformadas.
- **Regressão:** caso "preço publicado" na varredura única da MKT-00a; `PriceListTests`, `PriceResolverTests`, classes do pedido de venda e do PDV que resolvem preço.
- **Arquitetura:** `Catalog` sem referência a `Marketplaces`; nome de canal só na pasta do conector.
- **Vitest:** os três valores, chips, estados, prévia e confirmação, retidos e 400 px.

## Fora do escopo
- Regra automática de preço por canal (custo mais tarifa do canal), simulador de margem antes da venda.
- Preço promocional do próprio canal e campanhas do canal.
- O conector do Mercado Livre e os motivos de recusa dele: **MKT-01d**.
- Preço do pedido importado: **MKT-00i1** e **MKT-00j1**.
- E2E (MKT-01z).

## Pontos em aberto
- **Fechado (revisão §7): duas fontes para "a tabela da conta".** Uma fonte só, na conta: `channel_accounts.price_list_id`. A coluna `price_lists.channel_account_id` e o contrato `IPriceChannelAccounts` da versão 0.1 saem.
- **Fechado (revisão §7): como o Catálogo valida a conta.** Não valida: a tabela não guarda conta; quem confere a tabela é o módulo de canais, pelo contrato do Catálogo.
- **Fechado (U-1): conta sem tabela própria.** "Enviar preço" nasce desligada e só liga com tabela escolhida de forma explícita, prévia e confirmação.
- **Fechado (S-4) [PO]: item sem mínimo.** Produto sem preço mínimo não tem preço publicado; aguarda a confirmação do PO em duvidas.md.
- **Fechado (S-4): estado "recusado pelo canal".** Estado próprio da base (`RejectedByChannel`), fora da contagem de erro da Saúde.
- **Limite de queda do disjuntor.** A revisão (S-4) decide a regra e não o número. Premissa: 20% por conta, com teto de configuração; o limite de lote é o da MKT-00g2. A confirmar com o PO.
- **Tabela padrão como tabela da conta.** Premissa: permitido, desde que escolhido de forma explícita; a alternativa é exigir sempre tabela do canal Marketplace.
- **Promoção de todos os canais (revisão B2, decisão do coordenador; premissa para o PO).** A promoção continua valendo para todas as contas, mas a prévia e "Retidos" mostram a origem "promoção" e a queda por promoção passa pelo disjuntor normal (limite de queda e lote).
- **Promoção do canal Marketplace.** Premissa: vale para todas as contas da empresa (a promoção não aponta conta, pela mesma razão da tabela).
- **Mínimo que sobe depois de publicado.** Premissa: o ERP só alerta ("Abaixo do mínimo"), não altera o preço do canal sozinho.
- **Arredondamento do alvo com quantidade por unidade** (caixa com 6). Premissa: 2 casas, metade para cima, depois de multiplicar.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M2), com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): entrega passa a M3; produto sem preço mínimo não publica e queda acima do limite fica retida até `marketplaces.approve` (S-4); chave "Enviar preço", desligada, com prévia agrupada (U-1); tabela de preço da conta com uma fonte só, na conta, sem coluna no Catálogo (revisão §7); estado "Recusado pelo canal" na base; vocabulário da revisão §6; retrato trocado por um caso na varredura única da MKT-00a (A-13); dependências com os ids novos. | Claude |
| 09/12/2026 | 1.0 | Implementada (PR #442). Premissas do PR para o PO: tabela padrão como tabela da conta, promoção para todas as contas, pré-aprovação na confirmação da prévia, só quedas retidas acima do lote, arredondamento depois das unidades, conferência de hora em hora (o mínimo não tem evento). | Claude |
| 09/12/2026 | 1.1 | Revisão de segurança: aprovar fica preso ao valor visto (A1, também no estoque), retido só sai por aprovação e guarda o motivo (queda ou lote, A2), tabela inativa ou fora da vigência não publica, desliga a chave e nunca cai na padrão (A3), troca de tabela com a chave ligada pede a prévia e a queda por parâmetro sem `marketplaces.approve` fica retida (M1), sem base legível retém e a queda é medida contra o maior entre o publicado e o lido (M3), alerta do preço no canal abaixo do mínimo mesmo com a chave desligada (M4), conflito do canal tenta de novo e a recusa vale 24 h com aviso informativo (M5), linha de `published_states` nasce num lugar só (M6), várias tabelas Marketplace ativas (B1), desligar apaga as aprovações (B3), teto de 90% no domínio (B4), origem "promoção" na prévia e em Retidos (B2). M2 vira a MKT-00h2. | Claude |
