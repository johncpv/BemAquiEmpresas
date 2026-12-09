# MKT-00g1 — Estoque publicado: cálculo, chaves e prévia

| Campo | Valor |
|---|---|
| ID | MKT-00g1 |
| Título | Cada anúncio vinculado ganha o **estoque publicado** calculado (disponível do local da conta menos a reserva de segurança em unidades, dividido pela quantidade por unidade vendida); a conta ganha as três chaves, em ordem ("Importar pedidos", "Enviar estoque", "Enviar preço"), e ligar "Enviar estoque" exige a prévia completa e agrupada, com confirmação própria para os anúncios que zeram |
| Tamanho | M |
| Entrega | M3 — Estoque e preço |
| Status | Review (implementada em 08/12/2026; PR aberto, aguarda revisão) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.1, §2.2, U-1, U-12, S-4 e §6 · [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípios 2, 3 e 6), §2.3, §5 e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.1, §2.3 e §10 (pontos 3 e 16) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §5 e §6 · [telas](../integracoes/marketplaces/04-telas.md) §2, §3.2, §5, §6 e §14 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §6 e §7 · [duvidas](../integracoes/marketplaces/duvidas.md) D-09, D-15, D-16 · CAT-09 (kit) |
| Dependências | MKT-000, MKT-00a (módulo e contas), MKT-00e1 (anúncios importados, com a quantidade que o canal mostra), MKT-00e2 (vínculos), MKT-00j1 (chave "Importar pedidos") |
| Bloqueia | MKT-00g2, MKT-00h, MKT-01d |
| Repositórios | ERP |
| Ordem | 2 do M3 |

> **Texto de tela.** Diz-se **Estoque publicado**, **Reserva de segurança**, **Conta do canal**, **Anúncio** e **Vínculo** (plano §2.3; telas §0). As chaves são **"Importar pedidos"**, **"Enviar estoque"** e **"Enviar preço"**. Não se diz "estoque do canal", "quota", "buffer" nem "sincronização". Situação da conta: **"Pausada"** só quando uma pessoa pausou; **"Acesso vencido"** quando falta reautorizar; **"Canal não liberado"** quando o módulo do canal não está na versão (revisão §6).

> **Nesta história nenhuma chamada sai para o canal.** Ela calcula, mostra e guarda a decisão de ligar. Quem envia é a MKT-00g2.

## User story
Como **dono de uma loja que vende no balcão e em marketplace**, quero **ver, antes de ligar, o que o sistema vai mostrar ao canal em cada anúncio, com uma folga que eu escolho**, para **não zerar nem inflar anúncio por engano e não vender o que não tenho**.

## Contexto (conferido no código em 03/12/2026)
- O disponível por local vem de `IStockBalances.GetAsync(itemIds, locationId)` (`Inventory.Contracts/Stock.cs:131-138`): `Available = OnHand − Reserved`. Não há estoque por canal nem reserva de segurança em lugar algum.
- O kit não tem saldo próprio: `IKits.ForItemsAsync` devolve a composição, `IKits.UsingComponentsAsync` os kits que usam um componente e `KitStock.Available` os kits inteiros pelo menor componente, para baixo, nunca negativo (`Catalog.Contracts/KitContracts.cs:19-32` e `:41-58`).
- Módulo fora de todos os perfis, ligado por exceção manual, tem precedente no `conecta` (`BuildingBlocks/Modules/ModuleCatalog.cs:167-172`).
- O modelo (02 §2.1) dá à conta `stock_location_id`, `safety_stock_kind` e `safety_stock_value`, e **não tem coluna para as chaves**, que as telas exigem (04 §2: "nada é enviado ao canal antes de a pessoa ligar"). A revisão (U-1) fixou três chaves; `safety_stock_kind` deixa de existir (U-12).
- O vínculo guarda o **produto** (`listing_links.product_id`) e a quantidade por unidade vendida, que a MKT-00e2 garante inteira e maior ou igual a 1 (S-4).
- A quantidade que o canal mostra hoje em cada anúncio é lida e guardada pela MKT-00e1 (importação), com a hora da leitura.

## Glossário
- **Estoque publicado:** o número que o ERP manda ao canal para um anúncio ou variação.
- **Alvo:** o estoque publicado calculado agora (`stock_target`). **Publicado:** o último aceito pelo canal (`stock_published`).
- **Reserva de segurança:** folga que nunca é publicada, **em unidades**, da conta, com exceção por produto.
- **Chave:** uma das três decisões da conta. Desligada, o que ela governa não acontece.
- **Prévia:** a comparação, anúncio por anúncio, entre o que o canal mostra hoje e o alvo.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** a varredura única "módulo desligado, nada muda" da MKT-00a (A-13), **quando** esta história entra, **então** a varredura ganha o caso "estoque publicado": sem `marketplaces` liberado, vender no balcão, confirmar e pagar pedido e movimentar estoque não grava alvo, não enfileira job e não muda resposta alguma; a migration é só aditiva, no schema `marketplaces` (teste: caso novo na varredura da MKT-00a, sem retrato próprio; migration sobre cópia).

### Cálculo
2. **Dado** um vínculo confirmado com `publish_stock`, **quando** o alvo é calculado, **então** vale `piso( max(0, disponível do local da conta − reserva de segurança) ÷ quantidade por unidade vendida )`, com o disponível lido pelo `IStockBalances` **na hora do cálculo** (teste: unidade com tabela de casos; integração).
3. **Dado** a reserva de segurança (U-12), **quando** edito, **então** ela é **só em unidades**: inteiro maior ou igual a zero, da conta (padrão 0), com exceção por produto (`safety_stock_overrides`) que vence a da conta; não existe opção em percentual na tela nem na API, e o resultado nunca é negativo (teste: unidade: 10 disponíveis e 2 de reserva dá 8; 1 disponível e 2 de reserva dá 0; API recusa valor fracionário, negativo e o campo de tipo).
4. **Dado** um vínculo com quantidade por unidade vendida 6 e 20 disponíveis, **quando** calculo com reserva 0, **então** o alvo é 3 (teste: unidade).
5. **Dado** um produto que é **kit**, **quando** calculo, **então** o disponível é o de `KitStock.Available` (kits inteiros pelo menor componente no local da conta), a reserva de segurança é aplicada sobre os kits, e a tela mostra o componente que limita (teste: integração com kit de dois componentes).
6. **Dado** duas contas no mesmo local e um produto em três anúncios, **quando** calculo, **então** todos partem do **mesmo** disponível (não há quota por canal) e cada um aplica a sua reserva e a sua quantidade por unidade (teste: integração).
7. **Dado** anúncio sem vínculo confirmado, vínculo com `publish_stock = false`, anúncio atendido pelo centro do canal (`fulfillment = Channel`, D-15) ou produto desativado ou excluído, **quando** calculo, **então** não há alvo a enviar: `stock_status = Skipped` com o motivo (`Unlinked`, `Disabled`, `ChannelFulfillment`); produto desativado ou excluído leva o alvo a **zero** e abre a pendência do vínculo (teste: integração por motivo; consumidor de `ProductChanged`).

### As três chaves (U-1)
8. **Dado** a aba Parâmetros da conta, **quando** abro, **então** vejo as três chaves **nesta ordem**: "Importar pedidos", "Enviar estoque" e "Enviar preço", cada uma com uma linha dizendo o que passa a acontecer; conta nova nasce com "Enviar estoque" e "Enviar preço" **desligadas**; a chave "Enviar preço" só fica operável com a MKT-00h (antes, aparece desabilitada com "Chega com o preço publicado") (teste: Vitest; integração do padrão das colunas).
9. **Dado** "Importar pedidos" desligada, **quando** tento ligar "Enviar estoque", pela tela ou pela API, **então** responde 409 `orders_import_required` com "Ligue 'Importar pedidos' antes: sem os pedidos, o sistema devolveria ao canal a unidade que já foi vendida lá." (teste: integração).
10. **Dado** "Enviar estoque" ligada, **quando** desligo "Importar pedidos", **então** a confirmação diz "Isto também desliga 'Enviar estoque'" e as duas são desligadas na mesma gravação; nunca fica "Enviar estoque" ligada sem "Importar pedidos" (teste: integração; restrição conferida no domínio).
11. **Dado** qualquer chave, **quando** muda, **então** exige `marketplaces.edit`, é auditada com antes e depois e com quem ligou, e conta em situação "Pausada", "Acesso vencido" ou "Canal não liberado" guarda a decisão mas não a exerce (o alvo fica `Pending`) (teste: integração por situação).

### Prévia antes de ligar (U-1)
12. **Dado** que peço para ligar "Enviar estoque", **quando** a prévia abre, **então** ela é **completa e agrupada**, com os totais no topo ("37 vão a zero · 12 caem mais da metade · 45 sobem · 210 ficam iguais") e, em cada grupo, a lista paginada com anúncio, produto, "No canal hoje" e "Seria publicado"; os anúncios que não entram ("Sem vínculo", "Enviado pelo canal (Full)") aparecem num grupo à parte, com o motivo (teste: integração do agrupamento com os limites de cada grupo; Vitest).
13. **Dado** a prévia com anúncios que **vão a zero**, **quando** confirmo, **então** esse grupo tem **confirmação própria**: o botão "Ligar e enviar" só habilita depois de eu escolher, para o grupo, "Zerar estes 37 anúncios" ou "Deixar estes 37 fora por enquanto" (que desliga o envio de estoque desses vínculos, com o motivo visível no anúncio); os demais grupos seguem com a confirmação geral (teste: Vitest dos dois caminhos; integração conferindo `publish_stock` dos que ficaram fora).
14. **Dado** a prévia, **quando** é montada, **então** mostra de quando é a leitura do canal ("Quantidades do canal lidas hoje às 14h10") com "Atualizar"; e a confirmação leva o identificador da prévia: se os grupos mudaram desde que ela foi vista (alvo ou leitura novos), a API responde 409 `preview_stale` com "O estoque mudou desde a prévia. Confira de novo." e nada é ligado (teste: integração alterando o saldo entre a prévia e a confirmação).
15. **Dado** o diálogo de ligar "Enviar estoque", **quando** abre, **então** pergunta **"Outro sistema atualiza o estoque desta conta? Desligue lá antes de ligar aqui."**, com as respostas "Não", "Sim, já desliguei" e "Não sei"; a resposta fica gravada na conta e na auditoria; com "Não sei", a tela explica o risco (dois sistemas brigando pelo número) e exige marcar "Entendi" para seguir (teste: Vitest; integração da gravação).
16. **Dado** a prévia acima do limite de lote do disjuntor de publicação (S-4, parâmetro da conta, definido na MKT-00g2), **quando** quem confirma **não** tem `marketplaces.approve`, **então** a chave fica "Aguardando aprovação" e nada é enviado até alguém com a ação aprovar; quem tem a ação confirma e aprova no mesmo passo (teste: integração nos dois perfis).
17. **Dado** "Enviar estoque" já ligada, **quando** mudo o local de estoque, a reserva de segurança ou uma exceção por produto, **então** a tela mostra a mesma prévia agrupada ("Isto muda o estoque publicado de N anúncios") e só grava com "Aplicar e reenviar"; a mudança é auditada com antes e depois (teste: integração; Vitest).

### Segurança
18. **[Segurança]** **Dado** as rotas de parâmetros, chaves, exceção por produto, prévia e leitura do estoque publicado, **quando** recebem o id de conta, vínculo ou anúncio de **outra empresa** ou de **outra conta** que não a da rota, **então** respondem 404 igual ao de id inexistente; o local escolhido precisa existir e estar ativo na empresa (422); a prévia de uma conta nunca confirma a chave de outra (teste: integração de IDOR entre contas e entre empresas).
19. **[Segurança]** **Dado** a quantidade "No canal hoje" (lida do canal pela MKT-00e1), **quando** entra na prévia, **então** é tratada como não confiável: número negativo, não numérico ou fora de faixa aparece como "Não lido" e o anúncio vai para um grupo próprio, nunca para "ficam iguais"; a prévia e o alvo levam só ids e números, **sem dado do comprador**; nada desta história cria efeito fiscal, financeiro ou de estoque no ERP (teste: leituras montadas malformadas; varredura dos campos gravados).

### Telas, ajuda e acessibilidade
20. **Dado** o detalhe do anúncio, a lista de anúncios e o passo 3 dos Primeiros passos, **quando** abro, **então** vejo o bloco **"O que o canal enxerga"** com a conta feita ("Físico 14 − reservado 4 = disponível 10 · − reserva de segurança 2 = 8 no canal"), a coluna "8 no canal · 10 disponíveis", o chip da situação (texto e ícone, nunca só cor) e, com a chave desligada, a legenda "Seria publicado: ainda não enviado ao canal"; estados de carregando (esqueleto), vazio ("Vincule o anúncio para publicar o estoque", com "Vincular") e erro ("Não foi possível carregar o estoque publicado", com "Tentar de novo"); a 400 px a tabela e a prévia viram cartões, com os totais dos grupos no topo; `Ajuda/canais-estoque-preco.md` e `Ajuda/canais-contas.md` escritas ou atualizadas no mesmo commit, com `<Dica>` em "Estoque publicado", "Reserva de segurança" e em cada chave; depois de salvar a reserva de segurança, o próximo passo oferecido é "Conferir o estoque publicado"; depois de ligar, "Ver o envio" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Um estoque só.** O disponível é o do local da conta; nenhuma tabela guarda saldo por canal. `published_states` guarda o que foi calculado e o que foi aceito, não saldo.
- **Reserva de segurança só em unidades (U-12).** Em percentual, a última unidade nunca venderia.
- **Três chaves, em ordem (U-1).** "Enviar estoque" depende de "Importar pedidos": sem os pedidos, a conferência devolveria ao canal a unidade já vendida. "Enviar preço" é independente e nasce desligada.
- **Ninguém liga sem ver.** A prévia é do servidor; a confirmação aponta a prévia vista.
- **Zerar é decisão à parte.** Anúncio que iria a zero sai do ar no canal: por isso a confirmação própria e a saída "deixar fora".
- **Esta história não chama o canal.** O alvo fica `Pending` até a MKT-00g2 enviar.
- **Migration só aditiva**, no schema `marketplaces`.

## O que muda
- **Tabelas (schema `marketplaces`):** `safety_stock_overrides` (02 §2.1, em unidades); colunas de estoque de `published_states` (02 §2.3; a tabela nasce na MKT-00e2); em `channel_accounts`: `stock_enabled` e `price_enabled` (bool, padrão `false`), `other_system_updates_stock` (texto curto null), `safety_stock_value` (inteiro, padrão 0). `safety_stock_kind` não é criada. `orders_enabled` vem da MKT-00j1.
- **Contratos consumidos:** `IStockBalances`, `IKits`, `KitStock`, `ISellableProducts`.
- **Eventos consumidos:** `ProductChanged` (para o alvo zero do produto desativado). **Publicados:** nenhum.
- **Jobs:** nenhum.
- **Endpoints (`/api/v1/marketplaces`):** parâmetros de estoque da conta (local, reserva de segurança), exceções por produto, chaves da conta, prévia (com identificador e paginação por grupo), confirmação da prévia, leitura do estoque publicado por anúncio.
- **Permissões (existentes do módulo):** `marketplaces.view` (ver), `marketplaces.edit` (parâmetros, exceções, chaves), `marketplaces.approve` (confirmar prévia acima do limite de lote).
- **Front:** as três chaves e a prévia agrupada na aba Parâmetros; bloco "O que o canal enxerga"; colunas da lista de anúncios; passo 3 do roteiro (simulação); OpenAPI e cliente gerado.

## Telas e estados
- **Conta do canal → Parâmetros** (`/app/canais/contas/$id`): as três chaves em ordem; Local de estoque (com o disponível total); Reserva de segurança (unidades); Reserva por produto; a prévia agrupada em diálogo de tela cheia no celular.
- **Anúncios e vínculos** (`/app/canais/anuncios`) e **detalhe do anúncio** (`/app/canais/anuncios/$id`): coluna Estoque, chip de situação ("Seria publicado", "Aguardando envio", "Fora do envio de estoque") e bloco "O que o canal enxerga".
- **Primeiros passos, passo 3** (`/app/canais/inicio`): a simulação "Seria publicado", com a legenda "Ainda não enviado ao canal".

## Plano de testes
- **Unidade:** a fórmula (unidades, exceção, quantidade por unidade, kit, nunca negativo); regra de dependência entre as chaves; agrupamento da prévia.
- **Integração (Testcontainers, conector de teste contando chamadas, que precisa ficar em zero), `PublishedStockTargetTests` e `ChannelAccountSwitchTests`:** cálculo por caso; kit e componente; produto desativado; chaves (ordem, dependência, auditoria, situação da conta); prévia (grupos, paginação, vencida, confirmação dos que zeram, deixar fora, acima do limite com e sem `approve`); mudança de parâmetro com a chave ligada; IDOR entre contas e entre empresas; leituras malformadas.
- **Regressão:** caso "estoque publicado" na varredura única da MKT-00a; classes do Estoque e do pedido de venda.
- **Arquitetura:** nada de nome de canal fora da pasta do conector; `Marketplaces` só fala com Estoque e Catálogo por `*.Contracts`.
- **Vitest:** as três chaves, a prévia e as duas confirmações, a pergunta do outro sistema, bloco "O que o canal enxerga", estados e 400 px.

## Fora do escopo
- Enviar ao canal, o consumidor do evento, a varredura de conferência e o disjuntor de publicação: **MKT-00g2**.
- O evento do Estoque (**MKT-00f**) e a fila de chamadas (**MKT-00d1**).
- Preço publicado e a chave "Enviar preço" operante (**MKT-00h**). O conector do Mercado Livre (**MKT-01d**).
- Reserva de segurança em percentual (U-12: fora desta fase).
- Estoque do centro do canal (Full): só lido (D-15).
- E2E (MKT-01z).

## Pontos em aberto
- **Fechado (U-12): reserva de segurança (D-09).** Só em unidades, padrão zero, por conta, com exceção por produto.
- **Fechado (U-1): chave "sincronização ligada".** São três chaves por conta, em ordem; "Enviar estoque" só liga com "Importar pedidos" ligada; "Enviar preço" nasce desligada.
- **Fechado (U-1): limite da prévia do primeiro envio.** A prévia é sempre completa e agrupada, com confirmação própria para os que zeram; o limite de lote é o do disjuntor (S-4, MKT-00g2).
- **Fechado (revisão §6): "Pausada" para duas coisas.** "Pausada" só por pessoa; canal fora da versão é "Canal não liberado"; falta de reautorização é "Acesso vencido".
- **Padrão de "Importar pedidos" na conta nova.** A revisão fixa "Enviar preço" desligada e a dependência do estoque; não fixa o padrão da primeira chave. Premissa (a mais segura): nasce desligada e o roteiro de conexão propõe ligá-la (MKT-00j1).
- **Limites dos grupos da prévia.** "Caem mais da metade" segue o exemplo da revisão; o corte é configuração do módulo. A confirmar com o PO se "sobem" também merece um grupo de alta forte.
- **"Deixar fora por enquanto".** Premissa: desliga `publish_stock` do vínculo, com volta por "Enviar estoque deste anúncio". Alternativa: manter ligado e retido pelo disjuntor.
- **Estoque no centro do canal (D-15).** Premissa: nunca recebe estoque. **Mais de uma conta por canal (D-16).** Premissa: aceito; cada conta com o seu local e a sua reserva.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M2), como parte da MKT-00g, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): MKT-00g dividida em 00g1 (esta) e 00g2; entrega passa a M3; três chaves por conta em ordem, prévia completa e agrupada com confirmação própria para os que zeram e a pergunta sobre outro sistema (U-1); reserva de segurança só em unidades (U-12); prévia acima do limite de lote exige `marketplaces.approve` (S-4); vocabulário da revisão §6; retrato trocado por um caso na varredura única da MKT-00a (A-13). | Claude |
| 08/12/2026 | 1.0 | Implementada. Servidor: `published_states` e `safety_stock_overrides` (migration só aditiva), cálculo pelo `IStockBalances`/`IKits`, prévia agrupada com identificador sem estado (hash com a conta), chaves com auditoria e aprovação acima do lote (`Marketplaces:PublishedStock:BatchLimit`, provisório até a MKT-00g2), produto desativado leva o alvo a zero. Tela: as três chaves na aba Parâmetros, painel de ligar com a pergunta do outro sistema, a prévia e a escolha dos que zeram; reserva da conta e por produto com "Aplicar e reenviar"; coluna e detalhe do anúncio (`/app/canais/anuncios/$id`) com "O que o canal enxerga"; passo "Enviar estoque" nos Primeiros passos. Desvios: grupos extras "Caem menos da metade" e "Não lido"; conta com canal não liberado responde 403 `module_not_released` (padrão do módulo) em vez de guardar a decisão; o passo dos Primeiros passos mostra a simulação só da primeira conta conectada. | Claude |
| 09/12/2026 | 1.1 | Correções da revisão de segurança. (1) O lote conta os vínculos que passam a receber estoque numa janela de 24 h por conta (`published_states.sending_since`); religar um vínculo com a chave ligada exige a prévia daquele vínculo e "Zerar" se ele vai a zero; acima do limite, sem `approve`, a conta cai em "Aguardando aprovação" (decisão: a conta inteira, como ao ligar, em vez de reter só o vínculo). (2) "Aplicar e reenviar" segue a regra de ligar: escolha dos que zeram e aprovação acima do lote. (3) A aprovação recebe a escolha do aprovador; a escolha de quem pediu fica gravada (`stock_approval_zero_decision`) e aparece ao aprovador enquanto o grupo "vão a zero" for o mesmo; o "Deixar fora" só vale quando a chave liga. (4) Decisão: "Não lido" fica fora do envio até haver leitura válida, com o motivo "Quantidade no canal não lida" (nunca conta como "vão a zero"). (5) Desvincular e anúncio removido deixam o estado `Skipped`/"Sem vínculo" com alvo nulo; produto reativado recalcula; a MKT-00g2 recalcula na hora do envio, sem confiar no alvo gravado. (6) Prévia sem simulação para `view` e `approve`; simular exige `edit`. Baixos: sem `inventory.view` só o alvo; reserva obrigatória (422); desconectar desliga a chave e o pedido de aprovação; vínculo de conta desconectada recusa; aprovar sem prévia dá `preview_required`. Migration regenerada, só aditiva. | Claude |
