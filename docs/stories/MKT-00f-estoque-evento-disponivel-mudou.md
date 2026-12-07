# MKT-00f — Estoque: evento "disponível mudou"

| Campo | Valor |
|---|---|
| ID | MKT-00f |
| Título | O Estoque passa a avisar, pelo outbox, que o disponível (físico menos reservado) de um item num local mudou: um aviso por item e local por transação, só com os ids, e só para o **item** que tem quem o use |
| Tamanho | P |
| Entrega | M3 — Estoque e preço |
| Status | Done (implementada em 07/12/2026; aguarda revisão) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.1 e A-2 · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §1.3 (lacuna 7), §2.2 (princípio 3), §5 e §8 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §1, §4, §5.3, §6 e §10 (ponto 5) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §6.2 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §7 · ADR 0023 (motor de estoque) · ADR 0006 (outbox) · stories EST-01a, EST-02, VND-02a, PDV-05 |
| Dependências | MKT-000 (portão do épico). Nenhuma de código: é do módulo `Inventory` e é testada com um interessado de teste |
| Bloqueia | MKT-00g2 |
| Repositórios | ERP |
| Ordem | 1 do M3 (pode andar em paralelo com o M2) |

> **É do módulo `Inventory`.** Nada aqui conhece canal de venda. O evento vale para qualquer consumidor futuro (o PDV, a loja virtual) e existe mesmo com o módulo `marketplaces` desligado; desligado, nenhum item tem interessado e nada é publicado.

## User story
Como **lojista que vende em mais de um lugar**, quero **que o sistema saiba na hora que o disponível de um produto mudou**, para **o estoque publicado nos canais acompanhar a venda do balcão, a entrada da compra e a reserva de um pedido sem esperar uma varredura**.

## Contexto (conferido no código em 03/12/2026)
- O disponível é lido por consulta: `IStockBalances.GetAsync(itemIds, locationId)` devolve `StockAvailability(ItemId, LocationId, OnHand, Reserved, Available)` (`src/Modules/Inventory/BemAqui.Inventory.Contracts/Stock.cs:131-138`). **Não existe evento de disponível.** O caixa consulta por intervalo (`Pos.Application/PosStockSyncService.cs:16`, `Pos.Endpoints/PosEndpoints.cs:124`).
- O **físico** muda em dois pontos, os dois no motor: `StockLedger.cs:126-127` e `:322-323` (`position.ApplyOnHand`). O **reservado** muda em seis pontos, todos no `ReservationAllocator`: `:96`, `:174`, `:293`, `:403`, `:457` e `:470` (`ApplyReserved`). Os dois métodos são de `Inventory.Domain/Stock.cs:28` e `:31`.
- Já existe o precedente de **um evento por item por transação**: `ItemAverageCostChanged(ItemId)` (`Stock.cs:154-158`), publicado pelo `StockLedger.PublishCostChange` com um conjunto por transação (`StockLedger.cs:29-30` e `:452-469`). Só o id: quem consome lê o valor na fonte.
- Já existe o precedente de **um evento que diz "releia tudo"** em vez de um por linha: `PriceListRepriced(PriceListId, Version)` (`Catalog.Contracts/CatalogContracts.cs:135-140`).
- Já existe o precedente de **contrato declarado num módulo e implementado por outro, com "sem implementação, a resposta é não"**: `IKitOpenOrders` (`Catalog.Contracts/KitContracts.cs:68-75`).
- Item de kit não tem posição nem reserva própria (`SalesReservationsContract.cs:22-27`); item do tipo Serviço não tem estoque (`SaleStockConsumer.cs:53-55`).
- A reserva de documento e o motor exigem transação aberta e quem chama é o dono dela (`SalesReservationsContract.cs:55-61`; `Stock.cs:94-99`): o evento entra no mesmo outbox, na mesma transação.

## Glossário
- **Disponível:** físico menos reservado da posição (item e local).
- **Posição:** o par item e local (`inventory.stock_positions`).
- **Interessado:** um módulo que declarou, para a empresa corrente, que quer o evento **de certos itens**.
- **Junção:** várias mudanças da mesma posição na mesma transação viram um aviso só.

## Critérios de aceite

### Regressão: sem interessado, nada muda
1. **Dado** a varredura única "módulo desligado, nada muda" da MKT-00a (A-13), **quando** esta história entra, **então** a varredura ganha o caso "Estoque sem interessado": a bateria de movimentos de hoje (entrada, saída, transferência, ajuste, reserva de OS, reserva e liberação de pedido de venda, baixa de venda do balcão e do pedido, devolução) deixa saldos, reservas, movimentos e **as mesmas mensagens no outbox**, sem nenhum `StockAvailabilityChanged`; não há migration do Estoque, o documento OpenAPI não muda e as classes de teste da EST-01a, EST-02, EST-03, VND-02a e PDV-05 passam sem alteração (teste: caso novo na varredura da MKT-00a, sem retrato próprio desta história; `OpenApiDocumentTests`).

### O evento
2. **Dado** um item com interessado, **quando** um movimento muda o físico de uma posição dele, **então** o `StockAvailabilityChanged(ItemId, LocationId)` entra no outbox **na mesma transação** do movimento; transação desfeita não deixa evento (teste: integração com falha forçada depois do movimento).
3. **Dado** um item com interessado, **quando** o reservado de uma posição muda (reserva criada, aumentada, reduzida, liberada, consumida pela baixa, trocada de local; de OS ou de documento), **então** o mesmo evento é publicado para a posição afetada (teste: integração, um caso por ponto do `ReservationAllocator`).
4. **Dado** uma transação com várias pernas ou linhas do mesmo item no mesmo local, **quando** ela grava, **então** sai **um** evento por item e local, nunca um por linha de movimento; uma transferência publica um por local (teste: nota com o mesmo item em três linhas; transferência).
5. **Dado** uma mudança que **não altera o disponível** (a baixa da venda que consome a própria reserva na mesma quantidade; reserva que só troca a validade), **quando** ela grava, **então** nenhum evento sai (teste: venda de pedido reservado; `SetExpiryAsync`).
6. **Dado** item do tipo Serviço ou item de kit, **quando** é vendido, **então** não há evento do kit nem do serviço; os componentes do kit publicam os deles, quando têm interessado (teste: venda de kit).

### Interesse por item (A-2)
7. **Dado** uma empresa em que o interessado quer o item A e não quer o item B, **quando** uma transação movimenta os dois, **então** só o evento do A é publicado: o interesse é **por item**, não por empresa, e a empresa com 5.000 itens e 40 vinculados a anúncio não enche o outbox com os outros 4.960 (teste: integração com interessado de teste que responde por lista de itens).
8. **Dado** o contrato `IStockAvailabilityInterest.WantsAsync(itemIds)`, **quando** o motor grava, **então** a consulta é feita **uma vez por transação**, com todos os itens tocados num lote só, e a resposta fica em cache por empresa (memória, com validade curta de configuração e invalidação pedida por quem implementa o interesse); a transação seguinte da mesma empresa não repete a consulta dentro da validade, e movimento de empresa sem interessado registrado não lê tabela de outro módulo (teste: contagem de consultas em três transações seguidas; invalidação que faz o item novo passar a publicar).

### Volume e latência
9. **Dado** uma transação que toca mais posições **com interessado** de um mesmo local do que o limite (`Inventory:AvailabilityBulkThreshold`, padrão 200, configuração), **quando** ela grava, **então** em vez de um evento por posição sai **um** `StockAvailabilityBulkChanged(LocationId)` daquele local ("releia o local"); posições de outros locais abaixo do limite seguem com o evento por posição (teste: inventário com 300 itens de interesse num local gera 1 mensagem; teste com 1.000 linhas leva `[Trait(LoadTest.Trait, LoadTest.Value)]`).
10. **Dado** um movimento gravado de item com interessado, **quando** o despacho do outbox roda em condição normal, **então** o evento chega ao consumidor em até `Inventory:AvailabilityDispatchTargetSeconds` (padrão proposto 10 s, no percentil 95), o tempo do movimento à entrega fica medido (métrica por empresa, sem dado de negócio) e a consulta de interesse acrescenta ao movimento, com o cache quente, um tempo dentro do orçamento de configuração (padrão proposto 5 ms); é a metade do Estoque no critério de latência "do movimento à chamada" (a outra metade é da MKT-00g2) (teste: integração medindo o intervalo com relógio de teste; carga com `LoadTest` comparando o tempo do movimento com e sem interessado).

### Segurança e isolamento
11. **[Segurança]** **Dado** os dois eventos, **quando** são gravados, **então** levam **só ids** (item e local): sem quantidade, custo, documento de origem, cliente ou usuário; não entram no catálogo de eventos dos webhooks de saída (INT-02) nem no retrato de eventos externos; o log e a métrica não registram o valor do saldo (teste: retrato do contrato do evento; teste do catálogo de webhooks de saída sem os tipos novos).
12. **[Segurança]** **Dado** a consulta de interesse e o cache, **quando** são usados, **então** rodam no escopo do tenant da transação (a chave do cache leva o tenant; nunca se lê nem se reaproveita resposta de outro tenant), o interessado de módulo não liberado responde lista vazia, e **uma falha do interessado não derruba o movimento de estoque**: conta como "nenhum item", registra um aviso sem dado de negócio e a varredura de conferência (MKT-00g2) cobre a diferença (teste: interessado que lança exceção; dois tenants, um com e um sem interesse, na mesma bateria).
13. **Dado** entrega repetida ou fora de ordem do evento, **quando** um consumidor de teste o recebe, **então** ele relê o disponível pelo `IStockBalances` e chega ao mesmo resultado; nenhum estado depende da ordem (teste: consumidor de teste com entrega dupla e invertida).

### Arquitetura
14. **Dado** o código do Estoque, **quando** os testes de arquitetura rodam, **então** `ApplyOnHand` e `ApplyReserved` só são chamados pelo motor e pelo alocador, sempre pelo mesmo ponto que registra a posição tocada; `Inventory` não referencia `Marketplaces`; o contrato de interesse fica em `Inventory.Contracts` (teste: varredura de chamadas; regra de referência).

## Regras de negócio e técnicas
- **Um só lugar publica.** Um serviço de escopo (`StockAvailabilityNotifier`), usado pelo `StockLedger` e pelo `ReservationAllocator`, guarda as posições tocadas na transação corrente com o disponível de antes; a publicação compara com o de depois e junta por posição, como o `_costChanged` faz para o custo.
- **Sem valor no evento.** Quem consome lê o disponível na hora. Por isso evento repetido, atrasado ou fora de ordem não causa erro.
- **Interesse por item, com cache (A-2).** `IStockAvailabilityInterest.WantsAsync(IReadOnlyCollection<Guid> itemIds)` em `Inventory.Contracts` devolve o subconjunto que interessa; cada módulo interessado registra uma implementação. Sem implementação, ou todas devolvendo vazio, nada é publicado. O Estoque não conhece o nome de módulo algum. Quem implementa pede a invalidação do cache quando o próprio conjunto muda (`IStockAvailabilityInterestCache.Invalidate()`).
- **Item que passa a ter interesse depois** não recebe o passado: quem liga o envio roda a varredura completa antes (MKT-00g2).
- **Limites e alvos de tempo são configuração**, não constante espalhada; o evento de local inteiro é a saída para inventário, carga inicial e importação.
- **Nenhum job** nesta história. O evento usa o despacho do outbox que já existe.
- **Migration:** nenhuma.

## O que muda
- **Contratos (`Inventory.Contracts`, aditivos):** `StockAvailabilityChanged(Guid ItemId, Guid LocationId)`, `StockAvailabilityBulkChanged(Guid LocationId)` (os dois `IIntegrationEvent`, registrados no outbox), `IStockAvailabilityInterest` (`WantsAsync(itemIds)`), `IStockAvailabilityInterestCache`.
- **Aplicação (`Inventory.Application`):** `StockAvailabilityNotifier`; cache de interesse por tenant; chamadas no `StockLedger` e no `ReservationAllocator`; métrica do tempo do movimento à entrega.
- **Tabelas, permissões, endpoints, front:** nada.

## Telas e estados
Não há tela nem rota nova, logo não há ajuda nova nem estado de vazio, carregando ou erro a desenhar. A ajuda `Ajuda/estoque-saldos.md` não muda (o saldo é o mesmo). O efeito visível chega com a MKT-00g2.

## Plano de testes
- **Unidade:** junção por posição; comparação do disponível antes e depois; limite de volume por local; filtro por item; validade e invalidação do cache.
- **Integração (Testcontainers), `StockAvailabilityEventTests`:** com interessado, um caso por ponto de mudança do físico e do reservado; item com e sem interesse na mesma transação; transferência; venda que consome a reserva (sem evento); kit e serviço; transação desfeita; interessado com falha; dois tenants; consumidor de teste com entrega dupla e invertida; contagem de consultas de interesse; intervalo do movimento à entrega.
- **Carga (`LoadTest`):** inventário de 1.000 itens num local (uma mensagem; tempo do movimento sem regressão relevante com o cache quente).
- **Regressão:** caso "Estoque sem interessado" na varredura única da MKT-00a; classes da EST-01a, EST-02, EST-03, VND-02a e PDV-05; `OpenApiDocumentTests`.
- **Arquitetura:** pontos de chamada e referência entre módulos.

## Fora do escopo
- Consumir o evento, implementar o interesse e publicar no canal: **MKT-00g2**.
- Modo de reserva "o que houver" (`ReserveAvailableAsync`): **MKT-00i2**.
- Trocar a consulta por intervalo do caixa pelo evento (melhoria futura do PDV).
- Evento para a loja virtual e para a API de integração.
- E2E (fechamento do MKT-01, MKT-01z).

## Pontos em aberto
- **Fechado (A-2): interesse por item ou por empresa.** Por item, com `WantsAsync(itemIds)` e cache; a alternativa "publicar sempre" foi descartada.
- **Fechado (revisão §2.2): onde entra o modo de reserva "o que houver".** Na MKT-00i2, que é quem o chama.
- **Fechado (U-12): reserva de segurança** não toca esta história.
- **Alvos de latência.** A revisão (A-2) exige o critério, mas não fixa os números. Premissa: 10 s do movimento à entrega do evento (percentil 95) e 5 ms de acréscimo ao movimento, os dois de configuração, a calibrar com a medição da MKT-01z.
- **Validade do cache de interesse.** Premissa: curta (60 s, configuração) mais invalidação por quem implementa; item que ganha interesse dentro da janela é coberto pela varredura que roda ao ligar o envio.
- **Evento de local inteiro acima do limite.** Não está no modelo (02 §6 cita só o evento por posição). Premissa: `StockAvailabilityBulkChanged`, com limite de 200 posições com interessado por local e por transação, configurável.
- **Não publicar quando o disponível não mudou** (CA 5). Premissa: comparar antes e depois na transação. Se a comparação se mostrar frágil no código do motor, cai para "publica sempre que tocar a posição" e a fila da MKT-00g2 descarta por alvo igual.

## Decisões (revisão da PR #407)
- **O gancho de antes do commit grava só o outbox.** Com ação registrada, o contexto precisa chegar ao commit sem mudança pendente: se houver, o commit lança `InvalidOperationException` ("há mudanças não salvas antes do commit") em vez de gravar em silêncio o que o chamador não salvou. Depois das ações, só mensagens de outbox novas podem estar pendentes; outra entidade mudada pela ação também lança.
- **Só com transação.** O `StockAvailabilityNotifier.Touch` e o `IBeforeCommit.Register` exigem transação aberta (mesma regra do `StockLedger`); o caminho "sem transação, no próximo `SaveChanges`" saiu.
- **Cache de interesse.** `IStockAvailabilityInterestCache.Invalidate()` é chamado **depois do commit** (`IAfterCommit`) da transação que mudou o vínculo. O cache é por processo: com mais de um processo, o atraso máximo é a validade (60 s) e a varredura do interessado (MKT-00g2) cobre a diferença.
- **Métrica.** `outbox_delivery_seconds` mede **do commit à entrega** (o `OccurredAt` do aviso é gravado logo antes do commit); o tempo da transação do movimento não entra. `AvailabilityDispatchTargetSeconds` é só alvo de comparação: não gera alerta.
- **Aceitos como observação para a MKT-00g2:** (B2) a consulta de interesse do Marketplaces precisa ser indexada pelo item; (B4) o interessado responde vazio, sem consultar tabela, quando o módulo não está liberado na empresa; (B5) a importação por linha (uma transação por linha) não gera o evento de volume (`StockAvailabilityBulkChanged`), só o aviso por posição.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M2), com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): entrega passa a M3 (pedidos vêm antes de estoque e preço); interesse por item com `WantsAsync(itemIds)` e cache, e critério de latência (A-2); retrato "antes e depois" trocado por um caso na varredura única da MKT-00a (A-13); dependência da MKT-000 e bloqueio da MKT-00g2. | Claude |
| 07/12/2026 | 1.0 | Implementada: `StockAvailabilityChanged` e `StockAvailabilityBulkChanged` no `Inventory.Contracts`, `IStockAvailabilityInterest` e `IStockAvailabilityInterestCache`; `StockAvailabilityNotifier` chamado pelo ponto único do físico (`StockLedger`) e do reservado (`ReservationAllocator`); publicação juntada logo antes do commit, dentro da transação, por um gancho novo dos BuildingBlocks (`IBeforeCommit`); cache de interesse por empresa (60 s, configuração) com consulta sob savepoint; métrica `outbox_delivery_seconds{type,tenant}` para os tipos marcados. Sem migration, sem endpoint, sem tela. Decisões na PR, pendentes de confirmação do PO. | Claude |
