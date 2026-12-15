# MKT-00l — Tarifas do pedido e título a receber contra o canal

| Campo | Valor |
|---|---|
| ID | MKT-00l |
| Título | Cada pedido do canal guarda as tarifas que o canal informa (tipo, valor, origem) e, quando vira venda, gera um título a receber contra o canal, com bruto, tarifas esperadas, líquido e data prevista do repasse; a conta do canal ganha o parâmetro "Onde lançar cada tarifa" |
| Tamanho | M |
| Status | Em revisão (implementada em 08/12/2026, PR aberto; premissas de duvidas.md valem como decisão do PO desde 05/12/2026) |
| Requisitos | [Revisão independente](../integracoes/marketplaces/05-revisao.md) §2.1, §4 (A-7, A-9, A-13) e §6 · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §2.3, §5 (Tarifas e título) e §8.1 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.1 (`channel_fee_accounts`), §2.4 (`channel_order_fees`), §4, §5.5, §7 e §10 (pontos 8 e 12) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §12 · [telas](../integracoes/marketplaces/04-telas.md) §3.2 e §8 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §10 · [dúvidas](../integracoes/marketplaces/duvidas.md) D-04, D-13 e D-14 · stories VND-01, PAG-01, CX-03, VND-02a |
| Dependências | MKT-000 (preparação) · **MKT-00l0** (tabela de características por origem) · MKT-00j1 (importar pedido) · MKT-00i1 (pedido pago fora no Vendas: canal de venda, forma "Pago no canal" e o consumidor de recebíveis que a ignora) · MKT-00a (varredura "módulo desligado, nada muda") |
| Bloqueia | MKT-00n, MKT-00m1, MKT-00m2, MKT-01h |
| Repositórios | ERP |
| Ordem / Marco | Entrega M2 — Pedidos e resultado previsto |

> **Texto de tela.** Vale o vocabulário da revisão §6: **Conta do canal**, **Pedido do canal**, **Tarifas do canal** (incluem a comissão; nunca "taxas": taxa é a do cartão), **Repasse**, **"Onde o dinheiro cai"** (a conta de recebimento) e **"Onde lançar cada tarifa"** (o antigo mapa de contas das tarifas). No código: `channel_order_fees`, `channel_fee_accounts`, `MarketplaceOrder`.

## User story
Como **dono de uma empresa que vende em marketplace**, quero **ver em cada pedido quanto o canal vai descontar e ter no contas a receber o que o canal me deve, com a data em que ele repassa**, para **saber o que vou receber de verdade antes de o dinheiro cair**.

## Contexto (conferido no código em 03/12/2026)
- **O título já tem o molde.** `Receivable` guarda `SaleChannel`, `SettlementDate`, `GrossAmount`, `ExpectedFee` e `NetAmount`, e o valor do título é o líquido (`Finance.Domain/Receivable.cs:85-102`).
- **A origem não existe.** `DocumentOrigin` vai de `Manual` a `Subscription`, sem `MarketplaceOrder` (`SharedKernel/DocumentOrigin.cs:10-59`). O nome novo tem 16 caracteres; a coluna é alargada na MKT-00l0.
- **O que cada origem faz no Financeiro passa a morar numa tabela única** (`ReceivableOriginTraits`, MKT-00l0). Antes dela eram mais de dez listas, cada uma diferente (receita pelo título, régua, atraso, aviso de vencidos, cancelamento à mão, filtros, rótulos). Esta história **só acrescenta uma linha**.
- **O recebível de venda nasce por dia, canal e forma, e não por pedido.** O `SaleReceivablesConsumer` recompõe o dia a partir dos pagamentos capturados (`SaleReceivablesConsumer.cs:18` e `:36-56`). A tarifa esperada dele vem da tabela da adquirente (`AcquirerFee`, `PaymentMethod.cs:79-120`), percentual fixo por bandeira e parcela: não serve para tarifa que o canal informa por pedido. A forma "Pago no canal" e o consumidor que a ignora são da **MKT-00i1**.
- **A escrita "grava o valor" já existe**, mas recusa origem diferente de `Sale` e `CardSettlement` (`SaleReceivableWriter.cs:27-30`); o valor zero cancela o título sem baixa (`:64-88`). A conta de receita das vendas é o parâmetro `finance.sales_revenue_account` (`SaleReceivableWriter.cs:20` e `:125-136`).
- **A receita das vendas vem da venda, pela data de negócio** e por canal (`ISalesRevenue`, `Sales.Contracts/SalesContracts.cs:289-296`; `SalesRevenueSource.cs:18-29`). É a regra que vale (A-9).
- **A tarifa do cartão não é lançada como despesa hoje** (`DreService.cs:132-168`): não há molde. A despesa da tarifa do canal tem caminho próprio na MKT-00m2; esta história só registra o **esperado**.
- O módulo `Marketplaces`, a fila de chamadas e o espelho `channel_orders` chegam nas MKT-00a, 00d1 e 00j1.

## Glossário
- **Tarifas do canal:** tudo o que o canal desconta do pedido, **inclusive a comissão**. Na tela: "− tarifas do canal (comissão, tarifa fixa, frete…)".
- **Tarifa esperada:** o que o canal diz, no pedido e no envio, que vai descontar (`stage = Expected`). Regravada a cada reconsulta.
- **Tarifa final:** a que o repasse traz (`stage = Final`). Entra na MKT-00m1.
- **Título contra o canal:** título a receber de origem `MarketplaceOrder`, um por pedido, cujo devedor é o terceiro do canal (não o comprador).
- **Onde lançar cada tarifa:** por conta do canal, a conta do plano de contas de cada tipo de tarifa.
- **Tipo neutro:** `Commission`, `FixedFee`, `SellerShipping`, `Advance`, `WithheldTax`, `Refund`, `Adjustment`, `Other`. Nenhum nome de canal.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem o módulo `marketplaces` liberado, **quando** a varredura única "módulo desligado, nada muda" da MKT-00a roda, **então** o caso desta história passa: vender pelo PDV e pelo pedido de venda, fechar o caixa, conciliar cartões e abrir o DRE, o atraso e a régua dão o mesmo resultado, e nenhum título de origem `MarketplaceOrder` existe (teste: caso acrescentado à varredura da MKT-00a, nos perfis `retail` e `factory`; A-13).
2. **Dado** todos os tenants, **quando** a migration roda, **então** só entram as tabelas novas do schema `marketplaces`; nenhum título, forma de pagamento ou venda existente muda (teste: migration sobre cópia).

### Tarifas do pedido
3. **Dado** um pedido do canal importado, **quando** a fila executa `FetchFees`, **então** as linhas `Expected` de `channel_order_fees` são gravadas com tipo neutro, valor positivo, sentido (`Charge` ou `Credit`), origem (`OrderResource` ou `ShipmentResource`) e a referência externa; `fees_expected` do espelho recebe cobranças menos créditos, **com a comissão dentro** (teste: integração com o conector de teste).
4. **Dado** o pedido relido com tarifas diferentes, **quando** `FetchFees` roda de novo, **então** as linhas `Expected` são substituídas pelas novas e nenhuma linha `Final` é tocada (teste: integração).
5. **Dado** uma tarifa de tipo que o conector não conhece, **quando** é lida, **então** entra como `Other`, com alerta em `health_events`; nunca é descartada nem somada a outro tipo (teste: integração).
6. **Dado** o canal fora do ar ou sem as tarifas, **quando** `FetchFees` falha, **então** o título nasce com tarifa zero e o pedido mostra o selo **"Tarifas a confirmar"**; a varredura tenta de novo e, ao conseguir, regrava (teste: integração).
7. **[Segurança]** **Dado** valores vindos do canal, **quando** são gravados, **então** são tratados como não confiáveis: moeda diferente de `BRL`, valor negativo, tarifa maior que o bruto ou total do canal diferente do total do pedido de venda são recusados, o título nasce com tarifa zero, o pedido ganha o selo "Tarifas a confirmar" e o motivo vai para a Saúde; **o bruto do título vem do pedido de venda** (lido pelo contrato do Vendas), nunca do número que o canal manda (teste: integração com cada caso).

### Título contra o canal
8. **Dado** um pedido do canal que virou venda (`Paid`), **quando** as tarifas são gravadas, **então** nasce **um** título de origem `MarketplaceOrder` (`origin_id` = o pedido de venda), contra o terceiro do canal da conta, na conta de receita das vendas, com bruto, tarifa esperada e líquido; o valor do título é o líquido; canal de venda `Marketplace`; centro de custo da conta do canal; o espelho guarda `receivable_id` (teste: integração).
9. **Dado** o título, **quando** nasce, **então** o vencimento e a data de liquidação são a data prevista do repasse que o canal informa; sem ela, a data da entrega prevista mais o prazo do parâmetro da conta do canal ("Dias para o repasse depois da entrega"); sem nenhum dos dois, a data do pagamento, com o selo **"Data do repasse a confirmar"**. Nenhum prazo é constante do código (teste: unidade das três situações).
10. **Dado** um pedido `Open` (aguardando pagamento no canal), **quando** as tarifas chegam, **então** elas são guardadas e **nenhum título nasce**; o título nasce quando o pedido vira `Paid` (teste: integração).
11. **Dado** o mesmo pedido processado duas vezes (aviso repetido, varredura, nova tentativa da fila), **quando** `IChannelReceivables.PostAsync` roda, **então** grava o valor, sem somar e sem criar segundo título; o índice único por origem e pedido garante (teste: integração com duas execuções em paralelo).
12. **Dado** um título **sem baixa**, **quando** as tarifas esperadas mudam, **então** bruto, tarifa e líquido são regravados; **com baixa** (feita à mão ou pela confirmação do repasse), o título não muda e a diferença fica visível no pedido ("Tarifa esperada mudou depois da baixa") (teste: integração nos dois casos).
13. **Dado** um pedido cancelado, **quando** o cancelamento é aplicado (MKT-00k1), **então** `CancelAsync` cancela o título se não há baixa; com baixa, devolve "já liquidado", o título fica como está e o pedido ganha a pendência que o repasse resolve com a linha de estorno (MKT-00m1) (teste: integração).
14. **Dado** a venda paga com a forma "Pago no canal" (entregue pela MKT-00i1), **quando** o dia é recomposto, **então** o **único** título do pedido é o `MarketplaceOrder`: não há recebível `Sale` do dia para aquele pagamento (teste: integração contando títulos do dia).

### A linha da origem na tabela de características (MKT-00l0)
15. **Dado** `ReceivableOriginTraits`, **quando** a origem `MarketplaceOrder` entra, **então** a linha dela diz: fora da régua de cobrança; **não conta como atraso** nem entra no aviso de vencidos (o canal não é cliente inadimplente); **não reconhece receita pelo título**; entra no DRE só pela venda; cancelamento e edição à mão recusados com `receivable_from_channel`; aparece no filtro "Origem: Vendas" e fica fora da visão padrão de clientes; rótulo "Pedido do canal"; o teste exaustivo da MKT-00l0 passa, e **nenhuma outra linha muda** (teste: unidade da linha; equivalência das 15 origens anteriores).
16. **Dado** o título contra o canal, **quando** o DRE é montado, **então** a receita do pedido entra **uma vez só**, pela venda, **na data de negócio em que o pedido virou venda** (A-9), e o título fica fora da receita pelo título (teste: integração: DRE do mês com um pedido de canal igual à venda, sem dobrar).
17. **Dado** o título contra o canal com a data do repasse vencida, **quando** a régua, o atraso, a inadimplência e o aviso de vencidos rodam, **então** ele não entra em nenhum; aparece na aba **Repasses** como "Repasse atrasado" (teste: integração do atraso e do aviso).
18. **[Segurança]** **Dado** o título contra o canal, **quando** alguém tenta cancelá-lo ou editar valor, vencimento ou terceiro pela tela ou pela API do Financeiro, **então** responde 409 `receivable_from_channel` ("Este título vem de um pedido do canal: ele muda pelo pedido."); a baixa manual continua permitida, com as permissões e a auditoria de hoje (teste: integração).

### Onde lançar cada tarifa
19. **Dado** a Conta do canal → Parâmetros, **quando** abro, **então** vejo **"Onde lançar cada tarifa"**: uma linha por tipo, a conta sugerida e o selo **"A confirmar com a contadora"**; "Marcar como confirmado" grava quem e quando; linha sem conta fica em âmbar com "Escolha a conta para lançar a comissão" (teste: Vitest; integração).
20. **[Segurança]** **Dado** a edição desse parâmetro, **quando** salvo, **então** exige `marketplaces.edit` **e** `finance.edit`; a conta precisa existir no tenant, estar ativa, aceitar lançamento e não ser de receita bruta nem do grupo Fora da DRE (conferido na fonte, pelo contrato do Financeiro); a sugestão **não é gravada sozinha**; a mudança é auditada com antes e depois (teste: integração com cada recusa).

### Segurança, isolamento e tela
21. **[Segurança]** **Dado** as rotas de tarifas do pedido e de "Onde lançar cada tarifa", **quando** recebem id de pedido, de conta do canal ou de conta do plano que não existe no tenant, **então** respondem 404 igual ao de id inexistente; nenhuma rota aceita `receivable_id`, valor de tarifa ou terceiro no corpo ("Atualizar tarifas" só enfileira); com `marketplaces.view` e sem `finance.view`, o pedido mostra as Tarifas do canal e o líquido esperado, sem link nem número do título; sem o módulo `finance`, nenhum título nasce e as tarifas continuam guardadas; os jobs recebem `tenantId`, conferem módulos e situação da conta, e o `payload` leva só ids (teste: integração de IDOR e dos dois perfis; varredura de payload).
22. **Dado** o detalhe do Pedido do canal, **então** o bloco **Tarifas do canal** mostra a tabela por tipo (a comissão é uma das linhas) com valor e origem ("informada pelo canal"), o total, o líquido esperado, a data prevista do repasse e a faixa **"Previsto"**; o bloco **Financeiro** mostra o título; cada bloco tem carregando, vazio ("O canal ainda não informou as tarifas deste pedido") e erro isolado ("Não foi possível carregar as tarifas. Tentar de novo"); a 400 px a tabela vira cartões; `Ajuda/canais-pedido.md` e `Ajuda/canais-contas.md` atualizadas no mesmo commit, com `<Dica>` em "Tarifas do canal", "Previsto" e "A confirmar com a contadora"; o próximo passo oferecido é "Ver quanto sobra neste pedido" (MKT-00n) (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Conta:** bruto = total do pedido de venda (mercadoria + frete pago pelo comprador − descontos); tarifas esperadas = cobranças − créditos, comissão incluída; líquido = bruto − tarifas, nunca negativo (líquido negativo vira selo "Tarifas a confirmar").
- **Um título por pedido**, e não por dia: é o que permite conferir o repasse pedido a pedido.
- **Nada aqui lança despesa.** As tarifas só viram despesa na confirmação do repasse (MKT-00m2). Até lá, o título pode ser baixado à mão, pelo líquido.
- **Receita pela data da venda** (A-9), como o código faz hoje.
- **Tarifas, contas e prazos são configuração** (D-13).
- **A origem nova é uma linha da tabela da MKT-00l0.** Nenhuma lista por origem é editada nesta história.
- **Mão única:** `Marketplaces.Application → Finance.Contracts`. O Financeiro não conhece o módulo.

## O que muda
- **Enum** (texto): `DocumentOrigin.MarketplaceOrder`, com a sua linha em `ReceivableOriginTraits`.
- **Tabelas** (schema `marketplaces`): `channel_order_fees`, `channel_fee_accounts`. **Coluna** em `channel_accounts`: `payout_days_after_delivery` (int null).
- **Contrato** (`Finance.Contracts`): `IChannelReceivables` (`PostAsync`, `CancelAsync`).
- **Endpoints** (`/api/v1/marketplaces`): tarifas do pedido, "Atualizar tarifas", "Onde lançar cada tarifa".
- **Front:** blocos Tarifas do canal e Financeiro no pedido; o parâmetro na Conta do canal; OpenAPI e cliente gerado.
- **Saiu daqui:** `PaymentMethodType.Marketplace`, a forma "Pago no canal" e a mudança no `SaleReceivablesConsumer` (MKT-00i1); as listas por origem (MKT-00l0).

## Telas e estados
- **Pedido do canal** (`/app/loja/pedidos/$id`): blocos **Tarifas do canal** e **Financeiro**, conforme [telas](../integracoes/marketplaces/04-telas.md) §8.
- **Conta do canal → Parâmetros** (`/app/canais/contas/$id`): **"Onde lançar cada tarifa"** e "Dias para o repasse depois da entrega", conforme telas §3.2. No celular, somente leitura.

## Plano de testes
- **Unidade:** cálculo de bruto, tarifas e líquido; escolha da data do repasse; validação dos valores do canal; a linha da origem.
- **Integração (Testcontainers):** `ChannelReceivableTests` com o conector de teste: título único, idempotência em paralelo, regravação sem baixa, recusa com baixa, cancelamento, pedido `Open` sem título, um título só por pedido, DRE sem receita em dobro e na data da venda, fora do atraso e do aviso, recusa de edição à mão, "Onde lançar cada tarifa" (permissões e contas inválidas), IDOR, sem `finance`.
- **Regressão:** o caso na varredura da MKT-00a; equivalência da MKT-00l0; `SaleReceivablesTests`, `CardSettlementTests`, `DreTests`, `AgingTests`, `OpenApiDocumentTests`.
- **Vitest:** blocos do pedido, selos, o parâmetro com o selo da contadora.

## Fora do escopo
- Forma "Pago no canal" e o consumidor de recebíveis: **MKT-00i1**.
- Importar e conferir os repasses, tarifa final: **MKT-00m1**. Baixa pelo repasse e despesa: **MKT-00m2**.
- Quanto sobra no pedido: **MKT-00n**.
- Leitura real das tarifas no Mercado Livre: **MKT-01h**.
- Cancelamento e devolução: **MKT-00k1** e **MKT-00k2**.
- E2E: **MKT-01z**.

## Pontos em aberto
- **Contas das tarifas (D-13, [PO, contadora]).** Premissa mantida: parâmetro por conta do canal, com sugestão e selo "A confirmar com a contadora"; nada é lançado nesta história.
- **Reaproveitar o lote de liquidação (D-04).** **Decidido pela A-7:** não; o repasse usa a conciliação de vários títulos para um lançamento, que já existe (MKT-00m1 e 00m2).
- **Data da receita (D-14 × código).** **Decidido pela A-9:** data de negócio da venda; a D-14 foi corrigida.
- **Forma "Pago no canal" e o consumidor de recebíveis.** **Decidido pela revisão §2.2:** saiu para a MKT-00i1.
- **Ponto único por origem.** **Decidido (arquitetura 11):** MKT-00l0.
- **Atraso e aviso de vencidos das outras origens.** **Decidido:** a MKT-00l0 preserva o comportamento; esta história só define a linha nova.
- **Frete pago pelo comprador entra no bruto?** Em envio do canal, o frete pode ficar com o canal. Premissa: o conector só informa como frete do comprador o que o canal repassa ao vendedor. A MKT-000 confere na documentação oficial.
- **Terceiro do canal.** ~~Premissa: criado pela MKT-00a ao conectar.~~ **Decidido na implementação:** a MKT-00a não cria o terceiro; ele nasce na primeira gravação do título, pelo contrato do Parties (`IChannelBuyers.EnsureChannelAsync`), um por canal, PJ, sem dado pessoal. Se não puder ser gravado, o título não nasce e a Saúde avisa.
- **Numeração na corrida (revisão B5).** Na gravação simultânea do mesmo título, a execução que perde a corrida já consumiu um número da sequência de títulos a receber: fica um buraco na numeração (aceito; a numeração não é fiscal).
- **Reabertura do título cancelado (revisão B6).** Se o canal voltar a informar o pedido como pago depois de um cancelamento, a gravação seguinte reabre o mesmo título (mesmo número), com os valores novos. Aceito: o título é um só por pedido; o Histórico mostra o cancelamento e a reabertura.
- **Migration sobre cópia (CA 2, revisão M4).** Dispensado: o repositório não tem padrão de teste de migration sobre cópia de dados (os testes de migration aplicam do zero). A `ChannelFeesMkt00l` é só aditiva: duas tabelas novas, colunas anuláveis ou com default constante (`fees_state` = `NotInformed`) e um índice único parcial em `finance.receivables` filtrado por `origin = 'MarketplaceOrder'`, que não tem linhas antes desta história.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M5), com o Contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): sobe para a entrega M2; passa a depender da MKT-00l0 (a origem vira uma linha da tabela) e da MKT-000; A-9 (receita pela data da venda); a forma "Pago no canal" e o consumidor saem para a MKT-00i1; A-7 fecha a D-04; vocabulário §6 (tarifas do canal incluem a comissão, "Onde lançar cada tarifa", "Repasses"); o retrato "antes e depois" vira um caso da varredura da MKT-00a (A-13); ids novos das dependências. | Claude |
| 08/12/2026 | 1.0 | Implementada. Desvios: (1) terceiro do canal criado na primeira gravação do título (a MKT-00a não o cria); (2) centro de custo do título entra como parâmetro da conta do canal, ao lado de "Dias para o repasse depois da entrega"; (3) a aba Repasses ainda não existe: "Repasse atrasado" aparece no bloco Financeiro do pedido; (4) a ajuda está em `Ajuda/loja-pedido-canal.md` e `Ajuda/canais-conta.md` (as telas reais); a ajuda do Financeiro não cita o canal (módulo oculto para quem não o tem); (5) tarifa igual ao bruto também é recusada; (6) o cancelamento do título acontece quando o canal informa Cancelado ou Devolvido (a MKT-00k1 reaproveita `CancelReceivableAsync`); (7) o conector do Mercado Livre ainda não lê tarifas (MKT-01h): os pedidos dele ficam "Tarifas a confirmar" com tarifa zero; (8) "Ver quanto sobra neste pedido" aparece como próximo passo desabilitado até a MKT-00n. | Claude |
| 09/12/2026 | 1.1 | Revisão de segurança: M1 cancelamento não depende da marca no espelho (o id volta do Financeiro); M2 Agenda, "maior vencido" e inadimplência do terceiro filtram pelas origens que contam atraso (mais as baixadas por depósito, que seguem como antes) — teste do CA 17; M3 título do canal baixa só o principal (409 com desconto, juros, multa ou "Quitar o saldo com desconto"; botão e campos escondidos), registrado na MKT-00m2; M4 dispensa do teste sobre cópia registrada; B1 conta, centro de custo e projeto também 409; B2 a varredura repete pedido pago sem título (com o Financeiro liberado); B3 a linha do canal sai do DRE (`InDre` falso: a receita entra só pela venda — feito pela linha, e não pelo filtro de receita pelo título, para não mudar as outras origens); B7 auditoria registrada; B8 nomes de conta e sugestões só com `finance.view`; B9 a referência da tarifa desconhecida leva o código do tipo; B5 e B6 registrados em Pontos em aberto; a varredura só repete pedidos dos últimos 30 dias. | Claude |
