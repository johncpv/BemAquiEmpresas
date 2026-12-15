# MKT-00j2 — Pedido do canal: comprador, linha sem vínculo, vendido sem saldo e carrinho

| Campo | Valor |
|---|---|
| ID | MKT-00j2 |
| Título | O pedido do canal ganha o comprador com o mínimo de dado (terceiro existente reaproveitado sem ser alterado; o dado do canal fica no pedido), a linha sem vínculo que aparece na lista de pedidos como "Aguardando vínculo" com prazo e duas saídas, as pendências "Vendido sem saldo" e "Vendido abaixo do mínimo" com saída, o carrinho como um pedido só e o pedido despachado pelo centro do canal como venda sem baixa de estoque |
| Tamanho | M |
| Entrega | M2 — Pedidos e resultado previsto |
| Status | Done (09/12/2026; premissas de duvidas.md como decisão do PO; desvios no Change Log) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.1, §2.2, S-7, S-8, A-4, A-6, A-10, U-10, U-13 e §7 · [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípios 1, 3, 4 e 7), §2.3, §5 e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.4, §5.2, §5.3, §5.7, §9 e §10 (pontos 6 e 13) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §8 · [telas](../integracoes/marketplaces/04-telas.md) §7.3, §8 e §13 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §8 e §11 · [duvidas](../integracoes/marketplaces/duvidas.md) D-07, D-08, D-10, D-11, D-15 |
| Dependências | MKT-000, MKT-00j1 (importação e espelho), MKT-00i2 (reserva do disponível e venda sem movimento de estoque), MKT-00e2 (vincular), **adendo de ADR sobre a marcação de nome e endereço do terceiro como dado pessoal (S-7): aceito em 08/12/2026 ([ADR 0037](../adr/0037-execucao-lgpd.md), adendo de 08/12/2026)** |
| Bloqueia | MKT-00k1, MKT-00l, MKT-00o, MKT-00p, MKT-01e |
| Repositórios | ERP |
| Ordem | 4 do M2 |

> **Texto de tela.** **Aguardando vínculo**, **Vendido sem saldo**, **Vendido abaixo do mínimo**, **Enviado pelo canal** (plano §2.3; telas §0). O que só se resolve no painel do canal segue o padrão **"… no {canal} (abre em outra aba)"** e, na volta, **"Já fiz"** (U-10).

## User story
Como **dono ou auxiliar de uma loja que vende em marketplace**, quero **que nenhum pedido do canal fique escondido e que cada problema dele venha com a saída ao lado**, para **não descobrir o pedido parado só quando o prazo de despacho venceu e não ter o meu cadastro de clientes mexido por um dado que veio de fora**.

## Contexto (conferido no código em 03/12/2026)
- A MKT-00j1 leva ao Vendas o pedido com todas as linhas vinculadas, com um **comprador provisório** sem dado pessoal, e deixa no espelho, visíveis, os casos desta história. As tabelas `channel_order_pendings` e `channel_order_members` nascem lá (A-10).
- A linha do pedido de venda exige produto e item (`src/Modules/Sales/BemAqui.Sales.Domain/SalesOrder.cs:215-217`): **não existe linha sem produto**. Por isso a linha de anúncio sem vínculo não entra no pedido de venda sem uma das saídas desta história.
- A reserva de documento é do `ISalesReservations` (`Inventory.Contracts/Reservations.cs:99-118`): `ReserveAsync`, `ReleaseAsync`, `SetExpiryAsync`, `ForSourceAsync`, mais `ReserveAvailableAsync` (MKT-00i2). **Não há como passar a reserva de um documento a outro.** A baixa da venda consome a reserva gravada com o tipo de origem do pedido (`SalesOrderRules.SourceType = "SalesOrder"`, `Sales.Domain/SalesOrderRules.cs:33`; `SaleStockConsumer.cs:86-94`).
- O cadastro de terceiros só marca como dado pessoal o documento, o e-mail, o telefone e as notas (`src/Modules/Parties/BemAqui.Parties.Domain/Party.cs:20-22`, `:45-49`, `:59-60`); **nome e endereço não são marcados** (`:24-28`, `:134-157`). É o que a S-7 manda decidir antes desta história.
- `IParties` é leitura mais `FillEmptyContactAsync` (`Parties.Contracts/PartiesContracts.cs:58-121`; `FindByDocumentAsync` em `:71`). Esta história **não** usa `FillEmptyContactAsync` no terceiro que já existia (S-8).
- A leitura de dado sensível é registrada pelo `AuditWriter` (`BuildingBlocks/Persistence/Auditing/AuditWriter.cs:61-75`, ação `SensitiveRead`).
- O Vendas ganha na MKT-00i2 a venda **sem movimento de estoque**, que o pedido despachado pelo centro do canal usa (A-6).

## Glossário
- **Pendência:** linha de `channel_order_pendings` que pede ação ou ciência (`Unlinked`, `SoldWithoutStock`, `SoldBelowMinimum`, `BuyerDataMissing`, `CartChanged`).
- **Aguardando vínculo:** pedido do canal que ainda não virou pedido de venda porque uma linha é de anúncio sem vínculo.
- **Produto genérico:** produto escolhido pela empresa para receber a linha de anúncio sem vínculo, quando o parâmetro está ligado.
- **Carrinho:** vários pedidos do mesmo comprador, pagos juntos no canal, tratados como um.
- **Dado do canal no pedido:** nome, documento e endereço fiscal que o canal informou, guardados no espelho do pedido, e não no cadastro.

## Critérios de aceite

### Regressão e pré-condição
1. **Dado** a varredura única "módulo desligado, nada muda" da MKT-00a (A-13), **quando** esta história entra, **então** a varredura ganha o caso "cadastro de terceiros intocado": sem `marketplaces` liberado, criar, editar, importar e auditar terceiros, vender no PDV e criar pedido pelo backoffice dão as mesmas respostas e a mesma trilha de hoje (teste: caso novo na varredura da MKT-00a, sem retrato próprio).
2. **[Segurança]** **Dado** a decisão S-7, **quando** esta história começa, **então** o adendo de ADR sobre a marcação de nome e endereço do terceiro como dado pessoal já está aceito, e as colunas que esta história grava (dado do canal no espelho, nome e endereço do terceiro criado pelo módulo) seguem a marcação decidida: saem mascaradas na auditoria e nas respostas para quem não tem a permissão da MKT-00o (teste: auditoria da gravação sem o nome nem o endereço em claro; a história não é aceita sem o adendo referenciado).

### Comprador (S-8)
3. **Dado** os dados fiscais do comprador lidos do canal com documento válido e **um terceiro que já existe** com aquele documento, **quando** importo, **então** o terceiro é **reaproveitado sem preencher nada**: nenhuma coluna dele muda (nem campo vazio, nem papel, nem endereço), e o pedido de venda passa a apontar para ele (teste: integração comparando o terceiro inteiro, e a auditoria dele, antes e depois).
4. **Dado** o mesmo caso, **quando** o canal traz nome ou endereço diferentes dos do cadastro, **então** **o dado do canal fica no pedido** (colunas `buyer_*` do espelho, `[PersonalData]`), a tela mostra a quem tem a permissão "O canal informou um endereço diferente do cadastro" e é o dado do pedido que segue para a nota do pedido (MKT-00p) (teste: integração).
5. **Dado** documento válido sem terceiro, **quando** importo, **então** o módulo cria o terceiro com o mínimo (nome, documento, endereço fiscal, papel Cliente) e a marca de origem (`origin = marketplace`, canal e id do comprador), ou completa o comprador provisório da MKT-00j1 daquele comprador; sem documento, reaproveita por canal e id do comprador e o pedido ganha `BuyerDataMissing`, com a saída "Completar o cadastro do comprador" (teste: integração nos três casos).
6. **[Segurança]** **Dado** telefone e e-mail do comprador, **quando** o canal os entrega, **então** **nunca são gravados** (D-11), nem no terceiro criado nem no pedido; e documento com dígito inválido é tratado como sem documento, sem ir para o cadastro (teste: integração; varredura das colunas).

### Linha sem vínculo (A-6)
7. **Dado** alguma **linha sem vínculo** confirmado, **quando** importo, **então** o pedido de venda **não nasce** ainda, as linhas já vinculadas **reservam em nome do espelho** (o que houver, com o kit explodido), e o pedido **aparece na lista de pedidos** (`/app/loja/pedidos`, junto dos demais, no topo do filtro do canal) com a situação **"Aguardando vínculo"**, o prazo ("Despachar até 05/12 às 14h") e as saídas **"Vincular agora"** e, quando o parâmetro está ligado, **"Usar produto genérico"** (teste: integração da listagem; Vitest).
8. **Dado** o pedido "Aguardando vínculo", **quando** a pessoa escolhe "Vincular agora" e confirma o vínculo (`marketplaces.edit`, MKT-00e2), **então** a reconsulta roda de novo e, na **mesma transação**, a reserva do espelho é liberada e o pedido de venda nasce com a reserva dele, sem intervalo em que a unidade fique disponível para outra venda (teste: integração com concorrência de outro pedido na última unidade).
9. **Dado** o parâmetro "Usar produto genérico em linha sem vínculo" (por empresa, **desligado por padrão**, com o produto escolhido, `marketplaces.edit`), **quando** a pessoa aciona "Usar produto genérico" num pedido e confirma ("O pedido entra agora com o produto genérico. O estoque do produto real não será baixado."), **então** o pedido de venda nasce com a linha no produto genérico, sem reserva para ela, com a marca "Linha com produto genérico" e o título do anúncio guardado na linha do espelho; a ação é auditada e nunca acontece sozinha (teste: integração com o parâmetro ligado e desligado).
10. **Dado** um pedido "Aguardando vínculo" perto do prazo de despacho, **quando** falta menos que o aviso configurado, **então** o alerta sobe para crítico, com as duas saídas, e entra no aviso fora do sistema da MKT-00d2 (U-13) (teste: integração virando o relógio).

### Pendências com saída (U-10)
11. **Dado** a pendência **"Vendido sem saldo"**, **quando** abro, **então** vejo as faltas por produto, o **prazo de despacho** em destaque e as saídas: **"Ajustar estoque"** (leva ao ajuste do Estoque com produto, local e quantidade preenchidos; exige a permissão do Estoque), "Comprar", "Reservar de outro local" e **"Cancelar no {canal} (abre em outra aba)"** seguida de **"Já fiz"**; entrando saldo, a reserva do pedido é completada sozinha e a pendência fecha (teste: integração do fechamento ao entrar saldo; Vitest das saídas).
12. **Dado** a pendência **"Vendido abaixo do mínimo"**, **quando** abro, **então** vejo a diferença por produto e as saídas **"Marcar como visto"** (grava quem e quando e tira a pendência da fila; `marketplaces.edit`) e "Ver tabela de preço"; nada é bloqueado (D-08) (teste: integração; Vitest).
13. **Dado** qualquer saída "… no {canal} (abre em outra aba)", **quando** a pessoa volta e aciona "Já fiz", **então** fica gravado quem e quando, a pendência passa a "Aguardando o canal confirmar" e a reconsulta seguinte fecha ou reabre conforme o que o canal mostra; o link sai do modelo de endereço do conector, só `https` e no endereço do canal (teste: integração dos dois desfechos).

### Carrinho e centro do canal
14. **Dado** um **carrinho**, **quando** qualquer pedido dele é relido, **então** o carrinho inteiro é lido e vira **um** espelho, com os membros em `channel_order_members` (A-10), e **um** pedido de venda com as linhas de todos e o frete uma vez; aviso de outro membro do mesmo carrinho não cria segundo espelho (teste: integração com três membros e avisos fora de ordem e em paralelo).
15. **Dado** o conjunto de membros que muda depois de o pedido de venda existir, **quando** relido, **então** o pedido **não é editado**: abre a pendência `CartChanged` com alerta (teste: integração).
16. **Dado** pedido despachado pelo centro do canal (A-6, D-15), **quando** importo, **então** ele **vira venda** (e título, pela MKT-00l) pela opção "sem movimento de estoque" do Vendas: **não reserva e não baixa** o estoque do local da conta; a lista e o detalhe dizem "Enviado pelo canal: não baixa o seu estoque" e ele não entra na fila de separação (teste: integração conferindo saldo, reservas e movimentos antes e depois).

### Avisos
17. **Dado** pendências novas, **quando** são gravadas, **então** sai `ChannelOrderNeedsAction(ChannelOrderId, SalesOrderId?, Kind)`, os avisos são **agrupados** ("5 pedidos aguardando vínculo") e só chegam a quem tem a permissão da ação; resolvida a pendência, a linha fica com quem e quando (teste: integração dos eventos; teste do agrupamento).

### Segurança
18. **[Segurança]** **Dado** as rotas de pendências e das saídas ("Vincular agora", "Usar produto genérico", "Marcar como visto", "Já fiz", "Completar o cadastro do comprador"), **quando** recebem o id de pedido, conta, anúncio ou terceiro de **outra conta** ou de **outra empresa**, **então** respondem 404 igual ao de id inexistente; "Completar o cadastro do comprador" só alcança terceiro **criado pelo módulo**, nunca um terceiro que já existia (teste: integração com dois tenants e duas contas; tentativa sobre terceiro alheio).
19. **[Segurança]** **Dado** o dado do comprador, **quando** trafega, **então** **não** aparece em `sync_requests.payload`, `health_events.data`, evento de domínio, webhook de saída, notificação, título de página, mensagem de erro nem log; o dado fiscal lido do canal fica só em memória até ser gravado nas colunas marcadas; a API devolve o comprador **mascarado** (apelido, cidade e UF) para todos até a MKT-00o (teste: canário de nome, documento e endereço no log e no outbox; resposta da API).

### Telas, ajuda e acessibilidade
20. **Dado** Pendências (`/app/canais/pendencias`), a lista de pedidos e o detalhe do pedido, **quando** abro, **então** cada pendência mostra o problema, o efeito, o prazo e **as saídas**, levando direto à tela; resolvida, a linha some com "Pendência resolvida" em `aria-live`; estados de carregando (esqueleto), vazio ("Nenhuma pendência. Tudo certo com os pedidos do canal.", com "Ver pedidos do canal") e erro ("Não foi possível carregar as pendências", com "Tentar de novo"); a 400 px as linhas viram cartões com o prazo no topo e a saída principal como botão de 44 px; `Ajuda/canais-pendencias.md` escrita e `Ajuda/canais-pedido.md` e `Ajuda/loja-pedidos.md` atualizadas no mesmo commit, com `<Dica>` em "Aguardando vínculo", "Vendido sem saldo", "Vendido abaixo do mínimo" e "Produto genérico"; vinculado o anúncio, o próximo passo oferecido é "Ver o pedido" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Nenhum pedido some (A-6).** O pedido com linha sem vínculo está na lista de pedidos, com prazo e saída, e não só numa tela de pendências.
- **Documento do comprador não escreve em cadastro alheio (S-8).** Terceiro existente é só referenciado. O dado do canal fica no pedido.
- **Comprador com o mínimo.** Sem telefone, sem e-mail.
- **Pedido de venda só com todas as linhas ligadas a produto:** pelo vínculo ou, quando a empresa ligou, pelo produto genérico, sempre com confirmação.
- **Reserva em nome do espelho** (`SourceType = "ChannelOrder"`) até o pedido de venda nascer; a troca é na mesma transação.
- **Carrinho é um documento.** A chave do espelho é a do carrinho, quando há.
- **Pedido despachado pelo centro do canal vira venda e título, sem baixa (A-6) [PO].**
- **Toda pendência tem saída (U-10);** a que só informa tem "Marcar como visto".
- **Jobs com `tenantId`**, fila `channels`. **Migration só aditiva.**

## O que muda
- **Colunas (schema `marketplaces`):** em `channel_orders`, `buyer_name`, `buyer_document`, `buyer_address_*` (todas null e `[PersonalData]`), `is_cart`, `fulfillment`; em `channel_order_pendings`, `seen_by`, `seen_at`, `done_by`, `done_at`; em `channel_order_lines`, a marca de produto genérico. Parâmetro por empresa: `marketplaces.generic_product_enabled` e o produto.
- **Contratos:** `Parties.Contracts.IChannelBuyers.EnsureAsync` (cria ou referencia; nunca altera terceiro que não foi criado pelo módulo). Consumidos: `IExternallyPaidOrders` (inclusive "sem movimento de estoque"), `ISalesReservations` (com `ReserveAvailableAsync`), `IParties.FindByDocumentAsync`.
- **Eventos (`Marketplaces.Contracts`):** `ChannelOrderNeedsAction`. Só ids e códigos.
- **Saúde:** `SoldWithoutStock`, `SoldBelowMinimum`, `UnlinkedOrderLine`, `CartChanged`.
- **Endpoints (`/api/v1/marketplaces`):** pendências, as saídas de cada pendência, pedidos "Aguardando vínculo" para a lista de pedidos, parâmetro do produto genérico.
- **Permissões (do módulo):** `marketplaces.view` (ver), `marketplaces.edit` (vincular a partir da pendência, produto genérico, "Marcar como visto", "Já fiz"). O dado completo do comprador é da MKT-00o.
- **Front:** Pendências; linhas "Aguardando vínculo" na lista de pedidos (lidas do módulo de canais e compostas na tela, sem o Vendas ler tabela de outro módulo); bloco Comprador mascarado; contador no cabeçalho do módulo e no sino; OpenAPI e cliente gerado.

## Telas e estados
- **Pedidos** (`/app/loja/pedidos?canal=`): linhas "Aguardando vínculo" com prazo, "Vincular agora" e "Usar produto genérico"; selo "Enviado pelo canal".
- **Pendências** (`/app/canais/pendencias`): pedido, conta, valor, desde quando, prazo, o texto do problema e as saídas (telas §7.3).
- **Pedido** (`/app/loja/pedidos/$id`): Resumo com a linha "Sem vínculo" destacada; Comprador com apelido, cidade e UF, e o texto "Dado protegido" no restante; "Carrinho com N pedidos".
- **Avisos:** sino e Minha pauta, agrupados (telas §13).

## Plano de testes
- **Unidade:** mapa de pendências e das saídas; regra do comprador (existente, novo, sem documento); decisão do produto genérico.
- **Integração (Testcontainers, conector de teste), `ChannelBuyerTests`, `UnlinkedOrderTests`, `ChannelOrderPendingTests` e `ChannelCartTests`:** terceiro existente intocado; dado diferente fica no pedido; terceiro novo; sem documento; telefone e e-mail descartados; aguardando vínculo na lista; vincular com concorrência; produto genérico ligado e desligado; prazo vencendo; sem saldo com entrada de saldo depois; abaixo do mínimo e "Marcar como visto"; "Já fiz" nos dois desfechos; carrinho; membros que mudam; centro do canal sem baixa; IDOR; canário de dado pessoal.
- **Regressão:** caso "cadastro de terceiros intocado" na varredura única da MKT-00a; classes de terceiros e do pedido de venda.
- **Arquitetura:** `Marketplaces` só por `*.Contracts`; nome de canal só na pasta do conector.
- **Vitest:** Pendências, saídas por pendência, lista de pedidos com "Aguardando vínculo", comprador mascarado, estados e 400 px.

## Fora do escopo
- A reconsulta, o espelho e o pedido com tudo vinculado (**MKT-00j1**). O que o Vendas grava (**MKT-00i1**, **MKT-00i2**).
- Ver o dado completo do comprador, corrigir o endereço de entrega, retenção e eliminação (**MKT-00o**).
- Cancelamento (**MKT-00k1**). Título contra o canal (**MKT-00l**). Nota (**MKT-00p**).
- O aviso por e-mail em si (**MKT-00d2**, U-13).
- Cancelar a venda no canal pelo ERP (a saída abre o pedido lá, em outra aba).
- E2E (MKT-01z).

## Pontos em aberto
- **Fechado (A-6) [PO]: linha sem vínculo (02 §10, ponto 6).** O pedido aparece na lista de pedidos como "Aguardando vínculo", com prazo, "Vincular agora" e "Usar produto genérico" (configurável). Aguarda a confirmação do PO em duvidas.md.
- **Fechado (A-6) [PO]: pedido do centro do canal (D-15).** Vira venda e título, sem baixa de estoque.
- **Fechado (S-8): cadastro existente com dado diferente do canal.** Não se escreve no cadastro; o dado do canal fica no pedido.
- **Fechado (S-7): nome e endereço do terceiro sem marca de dado pessoal (02 §10, ponto 13).** Decidido por adendo de ADR **antes** desta história; ela só aplica.
- **Fechado (A-10): pendências e membros do carrinho** em tabela.
- **Fechado (U-10): saídas das pendências.** "Ajustar estoque" e prazo no "Vendido sem saldo"; "Marcar como visto" no "Vendido abaixo do mínimo"; padrão "… no {canal} (abre em outra aba)" e "Já fiz".
- **Fechado (revisão §7): permissão de vincular.** `marketplaces.edit`.
- **Papel Cliente no terceiro existente.** A S-8 manda não preencher nada. Premissa: nem o papel é acrescentado; o pedido pago fora aceita o terceiro ativo como cliente (se o Vendas exigir o papel, a regra é relaxada só para o contrato `IExternallyPaidOrders`).
- **Produto genérico.** A revisão o quer configurável. Premissa: por empresa, desligado por padrão, sem reserva e sem baixa do produto real, sempre com clique e confirmação. A confirmar com o PO se pode ser automático depois de um prazo.
- **Passar a reserva do espelho ao pedido.** O contrato de reserva não tem essa operação. Premissa: liberar e reservar na mesma transação, com as travas por item. Se as duas chamadas não couberem numa transação só, entra um método de transferência no `ISalesReservations`.
- **Chave do carrinho.** Premissa: o id do carrinho é a chave do espelho; o risco de o id de carrinho coincidir com o de um pedido fica com o conector (MKT-01e, prefixo de tipo).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M3), como parte da MKT-00j, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): MKT-00j dividida em 00j1 e 00j2 (esta); entrega passa a M2; nenhum pedido some: "Aguardando vínculo" na lista de pedidos, com prazo, "Vincular agora" e "Usar produto genérico", e pedido do centro do canal como venda sem baixa (A-6); pendências e membros em tabela (A-10); terceiro existente reaproveitado sem preencher nada e o dado do canal no pedido (S-8); marcação de dado pessoal decidida antes (S-7); saídas das pendências (U-10); permissão de vincular `edit` (revisão §7); retrato trocado por um caso na varredura única da MKT-00a (A-13). | Claude |
| 09/12/2026 | 1.0 | Implementada. Comprador com o mínimo (terceiro existente intocado; provisório com nome, documento e endereço sem e-mail nem telefone; dado do canal no pedido, mascarado), "Comprador sem documento" com "Completar comprador"; nome e endereço do terceiro marcados como dado pessoal (ADR 0037, adendo S-7); "Aguardando vínculo" na lista de pedidos da loja e do canal, com prazo, "Vincular agora" e "Usar produto genérico" (parâmetro por empresa, desligado, com confirmação); a reserva do espelho passa ao pedido na mesma transação; "Vendido sem saldo" com faltas, prazo e saídas, fechando sozinho quando o saldo chega; "Vendido abaixo do mínimo" com "Marcar como visto"; carrinho como um pedido só com "Carrinho mudou"; pedido do centro do canal como venda sem movimento de estoque; prazo de despacho como alerta crítico na Saúde; centro de pendências (aba Pendências, cartão na visão geral) com aviso agrupado a quem tem `marketplaces.edit`; ajuda `canais-pendencias.md`. Desvios: (1) o produto genérico precisa ser um item de serviço (sem reserva e sem baixa); (2) o fechamento automático do "Vendido sem saldo" vale para o pedido em aberto (reserva completada); na venda já paga com falta, fecha quando o estoque da venda é lançado; o interesse por disponibilidade fica com a MKT-00g1 e a varredura de 30 min cobre; (3) o prazo de despacho é um alerta `ShippingDeadline` da Saúde, avisado 24 h antes (parâmetro); (4) a frase do comprador aparece sem dado pessoal até a MKT-00o criar `view_buyer_data`; (5) sem coluna de carrinho: o tamanho vem dos membros; (6) "Comprador sem documento" só abre quando o canal manda o id do comprador; (7) o dado fiscal do comprador fica fora do hash do espelho; (8) sem modelo de URL do painel do Mercado Livre ainda: sem ele, a saída "… no {canal}" some; (9) "Ajustar estoque" abre Saldos filtrado (local e item), sem preencher o diálogo; "Reservar de outro local" leva ao pedido de venda; (10) testes de integração em duas classes (`ChannelBuyerTests`, `ChannelOrderPendingTests`) mais o caso na varredura; o CA de prazo não gira o relógio (prazos diferentes); (11) o contador fica no cartão da visão geral e na lista, sem número na aba. | Claude |
| 09/12/2026 | 1.1 | Revisão de segurança do PR #435. A1: pedido do carrinho cancelado ou devolvido sai das linhas, do total, do frete e do desconto; a situação de cada pedido entra no hash; cancelado depois do pedido de venda abre "Cancelado no canal" com alerta crítico, sem editar o pedido de venda. M1: tarifas do carrinho lidas por pedido e somadas (referência com o número do pedido; total do canal = total do espelho; repasse mais tardio). M2: carrinho misto (centro do canal e vendedor) fica no espelho com "Carrinho com envio misto" e a saída "Lançar pedido de venda". M3: só "Vendido abaixo do mínimo" aceita "Marcar como visto"; "Carrinho mudou", "Diferente do pedido de venda" e "Cancelado no canal" ficam à vista com "Ver o pedido" e fecham quando o pedido de venda é cancelado (varredura); pendência auditada; a reabertura guarda quem fez e quando (`reopened_at`). M4: a reserva do espelho sai na mesma transação na recusa do Vendas, na releitura recusada e na falha definitiva; a varredura libera o espelho parado (importação desligada, conta desconectada, sem "Aguardando vínculo"); com o módulo desligado, a reserva vence sozinha (prazo de despacho + 1 dia, ou 3 dias, até 29). M5: "Linha com produto genérico" com "Ajustar estoque"; a confirmação diz que a nota fica bloqueada até a troca (MKT-00p). M6: completar o comprador exige `parties.edit`, responde 409 para terceiro que já tem documento e fecha a pendência em todos os pedidos do mesmo comprador. B1: carrinho com mais de 200 linhas recusado. B2: presença do documento no hash, sem o valor. B3: filtro por canal e "e mais N". B4: o papel Cliente só é dispensado na origem Marketplace. B5: pedido já contido em outro espelho abre "Carrinho mudou" nele, sem outro pedido de venda. Migration aditiva (as colunas novas entraram na `ChannelOrderPendingsMkt00j2`, refeita depois da `ChannelResultMkt00n`). Testes de integração em `ChannelOrderSecurityReviewTests`, `ChannelBuyerTests` e `ChannelOrderPendingTests`. | Claude |
