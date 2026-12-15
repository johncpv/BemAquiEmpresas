# Marketplaces: base de canais (MKT-00) e Mercado Livre (MKT-01)

| Campo | Valor |
|---|---|
| Situação | **Proposta, em planejamento.** Nada codado. Detalha o que a [ADR 0052](../../adr/0052-integracoes-conecta-e-marketplaces.md) decidiu em linhas gerais. **Revisão independente de segurança, UX e arquitetura feita e aplicada em 03/12/2026** ([05-revisao.md](05-revisao.md)): onde este plano e a revisão divergirem, vale a revisão. Aguarda as decisões do PO em [duvidas.md](duvidas.md), em especial as marcadas **[PO]** na revisão, e o cadastro do aplicativo no Mercado Livre (D-01), que bloqueia o início |
| Data | 03/12/2026 |
| Pedido | PO: deixar o MKT-00 (base de canais) e o MKT-01 (Mercado Livre) prontos para codar, no mesmo padrão do plano do Configurador; MKT-02 a MKT-05 no nível de épico. O diferencial do produto é a **margem real por canal**, com as tarifas como despesa do canal e o repasse conferido |
| Documentos deste plano | [01-benchmark](01-benchmark.md) · [02-modelo-de-dados](02-modelo-de-dados.md) · [03-fluxos](03-fluxos.md) · [04-telas](04-telas.md) · [05-revisao](05-revisao.md) · [06-epicos-outros-canais](06-epicos-outros-canais.md) · [duvidas](duvidas.md) · [ADR 0060](../../adr/0060-marketplaces-base-de-canais.md) (Proposta) |
| Fontes lidas | `CLAUDE.md` · [plano de integrações](../00-plano-integracoes.md) §4, §6 a §9 · ADR 0052, 0053, 0031, 0046, 0058 · [cadastros](../cadastros/) (pré-requisitos e um arquivo por canal) · stories VND-02 (índice, 02a, 02b), INT-01 a INT-05, CAT-03a, PRC-04 · `docs/pdv/` (ECM-02, ECM-04, ECM-06, ECM-07, PP-21, PP-26) · `docs/06-pendencias-riscos.md` · código: `Sales` (`SalesOrder`, `SalesOrderService`, `SaleStockConsumer`, `IntegrationOrderEndpoints`), `Inventory` (`StockPosition`, `Reservation`, `ISalesReservations`, `IStockBalances`), `Catalog` (`Product`, `PriceList`, `IPriceResolver`, `KitStock`), `Pricing` (`IMinimumPrices`), `Finance` (`Receivable`, `AcquirerFee`, conciliação de cartões), `Fiscal` (`OutgoingInvoice`, `IFiscalEmitter`), `BuildingBlocks` (webhooks de entrada, `SecretKind`, `TenantJob`, `GlobalRecurringJob`, `ModuleCatalog`, `BusinessProfileCatalog`), testes de arquitetura |

---

## 1. Diagnóstico

### 1.1 O que já está decidido (ADR 0052 e decisões do PO de 26/11/2026)

1. Ordem dos canais: **Mercado Livre** (direto), depois Shopee, Amazon, Magalu e TikTok Shop (sob demanda). Hub só para a cauda.
2. Um conector por canal (`IMarketplaceConnector`); entrada por aviso, **sempre reconsultando o canal**; token do lojista cifrado em um `SecretKind` novo; repasse e tarifas no financeiro.
3. Módulos novos **fora dos perfis**, ligados por empresa no painel de plataforma (exceção manual, ADR 0046).
4. O ERP **não publica anúncio** nesta fase: ele vincula o anúncio que já existe ao SKU.
5. Cada solução funciona sozinha (adendo de 28/11/2026 à ADR 0052).

### 1.2 O que o código já entrega

| Peça | Onde | Serve para |
|---|---|---|
| Pedido de venda com reserva tudo ou nada e idempotência por `(origem, aplicativo, id externo)`. **Essa idempotência não leva a conta de canal**: dois canais, ou duas contas, com o mesmo id colidiriam. Por isso a chave externa do pedido de canal é `<canal>:<conta>:<id>` (A-4). A origem `Marketplace` já está declarada: ela vem só do contrato "pedido pago fora", nunca de aplicativo conectado (o critério que testava o uso por aplicativo sai) | `Sales.Domain/SalesOrder.cs`, `SalesOrderContracts.cs:25-32` | Pedido importado |
| Reserva por documento, com validade | `Inventory.Contracts/Reservations.cs:78-117` | Não vender duas vezes |
| Disponível em lote (físico menos reservado) e disponível de kit pelo menor componente | `IStockBalances`, `KitStock.Available` | Estoque publicado no canal |
| Tabela de preço com canal `Marketplace` (criação bloqueada à espera do MKT-00) e resolvedor promoção > cliente > canal > padrão | `Catalog.Domain/Catalog.cs:137-226`, `PriceListService.cs:599` | Preço por conta de canal |
| Preço mínimo | `Pricing.Contracts` (`IMinimumPrices`) | Nunca publicar abaixo do mínimo |
| Título com bruto, tarifa esperada, líquido e data de liquidação; taxa por adquirente; conciliação de cartões e de vários títulos para um lançamento | `Finance.Domain/Receivable.cs:86`, `PaymentMethod.cs:79-111` | Molde do título contra o canal e da conferência do repasse |
| Webhook de entrada com dedupe, outbox e ignorar quando o módulo não está liberado. **Só valida credencial guardada por tenant e responde de formas diferentes**: não serve aos avisos de canal, que ganham caminho próprio (S-3) | `BuildingBlocks/Webhooks/` | Referência; o processamento dentro do tenant é reaproveitado |
| Segredos cifrados por tipo e por item | `ISecretProtector`, `SecretKind` | Token do lojista |
| Jobs por tenant e recorrentes que conferem o módulo liberado | `TenantJob`, `GlobalRecurringJob` | Sincronização |
| Módulo fora de todos os perfis | `conecta` no `ModuleCatalog.cs:167-172` | Liberação por empresa |
| XML e DANFE da nota por API | `IFiscalEmitter.GetXmlAsync`, `GetDanfePdfAsync` (camada `Fiscal.Application`; o módulo de canais lê o XML por contrato novo) | Nota enviada ao canal |

### 1.3 O que falta (conferido no código em 03/12/2026)

| # | Lacuna | Consequência |
|---|---|---|
| 1 | **A NF-e só nasce de romaneio de projeto.** A ligação nota ↔ pedido de venda é um stub (`OutgoingInvoicesContract.cs:73-74`); quem a traz é a VND-02b, em rascunho e subdimensionada | Sem a VND-02b-2 não há nota de pedido de canal |
| 2 | **DIFAL bloqueado na emissão** (FIS-02b CA 8, ADR 0042) | Venda interestadual a pessoa física, que é o caso comum no marketplace, não emite. É o portão do M4 |
| 3 | O pedido **nasce em rascunho, ignora o preço enviado e exige cliente com documento e endereço** para confirmar (`SalesOrderService.cs:277-306`) | O pedido de canal chega pago, com o preço do canal e, em alguns canais, sem documento |
| 4 | O pedido **não tem endereço de entrega, frete, forma de envio nem tarifa** | Sem etiqueta e sem margem por canal |
| 5 | A venda não tem o canal `Marketplace` (`SaleChannel`), só o Catálogo tem | Receita por canal não se separa |
| 6 | O ERP **nunca foi cliente OAuth**: não guarda nem renova token de terceiro | Conexão com qualquer canal |
| 7 | **Não existe evento de "disponível mudou"** no Estoque; o PDV consulta por intervalo | O canal só saberia do estoque por varredura |
| 8 | Não há estoque por canal nem reserva de segurança | Risco de vender o que não tem |
| 9 | Não há importação de extrato de canal nem contrato para lançar despesa sem ordem de pagamento. A conciliação de vários títulos para um lançamento já existe | Conferência do repasse |
| 10 | O resultado (DRE) é só por conta e mês; o canal aparece só na descrição | Margem por canal |
| 11 | Cada integração externa tem o seu limite de taxa; não há fila comum de chamadas | Limites das APIs dos canais |
| 12 | O domínio central (`integracoes.bemaquiapp.com.br`) estava citado como "entra no MKT-00", sem desenho | Um aplicativo por canal tem uma só URL de retorno e de avisos para todas as empresas |
| 13 | A API de cliente só grava endereço de cobrança | Endereço de entrega do comprador |
| 14 | O produto não tem marca, peso, dimensões, descrição longa nem várias fotos | Só pesa quando o ERP publicar anúncio (fora desta fase) |
| 15 | A devolução de venda só existe para o caixa | Devolução de pedido de canal (MKT-00k2) |
| 16 | As características por origem de título estão em listas espalhadas pelo Financeiro | Origem nova de título (MKT-00l0) |

### 1.4 Divergências de documentação encontradas

- O backlog marca CAT-08, CAT-03a e PRC-04 como pendentes, mas as histórias estão concluídas desde 29/11/2026 e o código confirma. Corrigir no PR final.
- O épico ECM-06 do PDV (marketplaces) foi substituído pelos MKT e não está marcado.
- `docs/integracoes/cadastros/` não registra o que foi enviado nem aprovado em canal algum (dúvida D-01).
- A D-14 dizia "receita pela data da nota"; o código reconhece a receita pela data da venda. Corrigida (A-9).

---

## 2. Conceito

### 2.1 Em uma frase

A empresa conecta a conta que já tem no canal, vincula os anúncios aos produtos e, daí em diante, o ERP traz cada pedido como pedido de venda e mostra **quanto sobrou em cada pedido e em cada canal**, mantém estoque e preço no canal, emite a nota e a entrega ao canal, imprime a etiqueta e confere o repasse.

### 2.2 Princípios

1. **O canal é a verdade do que aconteceu lá.** Aviso só dispara reconsulta. Nada é gravado a partir do corpo de um aviso: da recepção ficam só quatro campos (canal, vendedor, tópico e recurso).
2. **O ERP é a verdade de estoque, custo e nota.** O canal recebe o disponível e o preço que o ERP calcula, e só depois de a pessoa ligar cada envio.
3. **Um estoque só.** Não há quota por canal: todo canal enxerga o mesmo disponível do local escolhido, menos a reserva de segurança da conta. O pedido importado reserva na hora. Por isso **pedidos vêm antes de estoque** nas entregas: sem importar pedidos, a varredura devolveria ao canal a unidade que ele acabou de vender.
4. **Pedido de canal não se recusa, e nenhum pedido some.** Ele já foi vendido. Sem saldo, entra com a marca "Vendido sem saldo"; com linha sem vínculo, aparece na lista de pedidos como "Aguardando vínculo", com prazo e saída (A-6).
5. **Efeito fiscal e financeiro tem confirmação.** A nota é emitida por pessoa (uma a uma ou em lote, com uma confirmação) ou por **consentimento permanente** dado por conta, com 2FA (U-9, [PO]). A baixa do título contra o canal é confirmada por pessoa.
6. **Regra de terceiro é configuração.** Tarifas, prazos de despacho, modos de envio, contas contábeis e textos vêm do canal ou de parâmetro, nunca do código.
7. **Mínimo de dado pessoal.** Do comprador entra só o que o pedido, a nota e a entrega exigem, com prazo de eliminação. Documento do comprador não escreve em cadastro que já existia (S-8).
8. **Módulos fora dos perfis, um por canal.** Empresa que não vende em marketplace não vê nada disso.
9. **Cada peça funciona sozinha.** Um canal não depende de outro nem do Conecta. Sem o módulo fiscal, pedido e estoque funcionam e a nota fica com o lojista; sem o financeiro, não há título nem repasse.
10. **Genérico.** Nada de um canal entra no núcleo: o que é do Mercado Livre mora no conector dele.
11. **Erro do aplicativo não é erro da conta** (S-1). Falha de credencial do aplicativo do ERP no canal pausa o aplicativo e alerta a plataforma; nenhuma conta muda de situação.
12. **Vínculo e publicação não viram arma** (S-4). Mudança grande de preço ou de estoque, ou lote grande, fica retida até alguém com `marketplaces.approve` confirmar.

### 2.3 Nomes na interface

Vocabulário fechado na revisão §6 ([PO]).

| Conceito | Nome na tela | Observação |
|---|---|---|
| Módulo base | **Canais de venda** | Área Loja. Item de menu próprio |
| Conta do lojista num canal | **Conta do canal** | "Mercado Livre — Loja Exemplo". Uma empresa pode ter mais de uma conta por canal |
| Situações da conta | **Conectada**, **Acesso vencido**, **Pausada**, **Desconectada** | "Acesso vencido" é a situação; a ação é "Reautorizar". "Pausada" só quando uma pessoa pausou; canal sem módulo liberado mostra "Canal não liberado" |
| Validade do acesso | "O acesso à conta vence em 3 dias" | Nunca "token" na tela |
| As três chaves da conta | **Importar pedidos**, **Enviar estoque**, **Enviar preço** | Nessa ordem; "Enviar estoque" só liga com a primeira ligada; "Enviar preço" nasce desligada (U-1) |
| Anúncio do canal | **Anúncio** | Vinculado a um produto, ou "Sem vínculo" |
| Vínculo anúncio ↔ SKU | **Vínculo** | Um anúncio (ou variação) aponta para um produto e uma quantidade inteira por unidade vendida |
| Quantidade que o canal enxerga | **Estoque publicado** | Disponível menos a reserva de segurança |
| Folga que nunca é publicada | **Reserva de segurança** | Só em unidades nesta fase, por conta e por produto (U-12) |
| Pedido vindo do canal | **Pedido do canal** | É um pedido de venda, com o canal e o número do canal |
| O que o canal desconta | **Tarifas do canal** | **Inclui a comissão.** A fórmula mostra "− tarifas do canal (comissão, tarifa fixa, frete…)" |
| Conta em que o canal deposita | **Onde o dinheiro cai** | No modelo, a conta de recebimento do canal |
| Contas contábeis das tarifas | **Onde lançar cada tarifa** | No modelo, o mapa de contas das tarifas |
| Dinheiro que o canal libera | **Repasse** | "Liberação" só no detalhe, como termo do canal. Sem conferência: "Repasse ainda não conferido" |
| Receita menos custo, tarifas e imposto | **Resultado do canal** | Por pedido, por produto e por conta. "Previsto" e "realizado"; a parcela realizada aparece como "62% já confirmado pelo repasse" |
| Imposto sem nota | **"Imposto estimado"** ou **"Sem imposto: falta a nota"** | Conforme exista ou não o percentual informado pelo dono (U-5) |

### 2.4 A cadeia

```
Preparação (aplicativo cadastrado, documentação lida, respostas reais gravadas)
   │
Conta do canal (autorização com PKCE, token cifrado) ─► três chaves desligadas
   │
Anúncios importados ─► Vínculo anúncio ↔ SKU
   │
Aviso do canal ─► caixa de entrada (catálogo) ─► empresa ─► reconsulta ─► Pedido do canal
   │                                                        (pedido de venda, reserva na hora)
Tarifas esperadas ─► Título a receber contra o canal ─► Resultado previsto
   │
Estoque: "disponível mudou" ─► fila de chamadas ─► canal      (depois dos pedidos)
Preço:   tabela da conta, nunca abaixo do mínimo ─► fila ─► canal
   │
Separação ─► Nota (EmissorFiscal, ou XML do lojista) ─► canal ─► Etiqueta ─► Envio ─► Entrega
   │
Repasses importados ─► Resultado realizado ─► conferência com o extrato ─► baixa do título e despesas
```

---

## 3. Benchmark (resumo; detalhe e fontes em `01-benchmark.md`)

O piso de mercado entre os ERPs de pequena empresa no Brasil (Bling, Tiny/Olist e Omie) é: vínculo de anúncio ao produto por SKU, estoque e preço enviados ao canal, pedido importado, nota em lote e etiqueta do Mercado Envios em lote. Em conciliação, o teto público encontrado é a conferência de recebíveis do Bling, que é só do Mercado Livre e só de leitura. Em nenhum dos três foi encontrada, com fonte, a tarifa lançada como despesa do canal com baixa do título nem a margem realizada por canal: é onde este plano põe o diferencial.

O plano fica abaixo do piso em um ponto, por decisão: **publicar anúncio** (épico MKT-06), com três paliativos (U-15). A **nota sem clique**, que os três concorrentes anunciam, entra por consentimento permanente por conta, desligado por padrão (U-9, [PO]). Toda a documentação do Mercado Livre foi lida só por trecho de busca: a **MKT-000** lê a documentação oficial com login, confere os números do conector e grava respostas reais, sem dado pessoal, como base dos testes de contrato.

---

## 4. Módulos e liberação

| Módulo (`ModuleCatalog`) | Nome | O que libera | Ações |
|---|---|---|---|
| `marketplaces` | Canais de venda | A base: contas, anúncios e vínculos, pedidos do canal, tarifas, estoque e preço publicados, repasse e resultado | `view`, `create`, `edit`, `approve`, `delete`, `view_buyer_data`, **`ship`** |
| `marketplace_mercadolivre` | Mercado Livre | O conector do Mercado Livre. Depende do `marketplaces` | `view`, `edit` |
| `marketplace_shopee`, `marketplace_amazon`, `marketplace_magalu`, `marketplace_tiktok` | Um por canal | Entram com o épico de cada canal | `view`, `edit` |

Todos fora de todos os perfis de negócio, liberados por exceção manual no painel de plataforma, como o `conecta`.

Ações do módulo base:

| Ação | Cobre |
|---|---|
| `view` | Ver contas, anúncios, vínculos, pedidos do canal, tarifas, repasses e saúde |
| `create` | Conectar e reautorizar conta (com 2FA no ato) |
| `edit` | Vincular (inclusive em lote e por planilha), parâmetros da conta, as três chaves, pausar e retomar, importar anúncios e repasses |
| `approve` | Confirmar repasses (com 2FA no ato) e liberar publicação retida pelo disjuntor |
| `delete` | Desconectar conta (com 2FA no ato) |
| `view_buyer_data` | Ver documento, nome completo e endereço do comprador (LGPD) |
| **`ship`** (nova, U-3, [PO]) | Imprimir etiqueta e corrigir o endereço de entrega, com o documento ainda mascarado. Grupo **"Expedição"** sugerido no seed |

**Módulo de canal tem `view` e `edit`** (A-11): o dono de um provedor de avisos exige as duas, e a camada 2 de acesso habilita módulo no grupo por ação. Elas não abrem tela própria: o que se faz numa conta é governado pelas ações do módulo base, e o módulo de canal vale para liberar o conector e ser dono do provedor de avisos daquele canal.

Código: um projeto `src/Modules/Marketplaces/` com as cinco camadas e schema `marketplaces`; cada conector é uma pasta de infraestrutura que implementa o contrato do conector. As tabelas de catálogo ficam dentro do módulo de plataforma (A-10). O módulo conversa com Vendas, Estoque, Catálogo, Precificação, Financeiro, Fiscal, Terceiros e Plataforma só por `*.Contracts`. No CI, os testes do módulo têm bloco próprio, e uma varredura única "módulo desligado, nada muda" substitui um retrato por história (A-13).

---

## 5. O que a base entrega (MKT-00)

| Tema | Regra | Decisão |
|---|---|---|
| **Preparação** | Antes de qualquer código: aplicativo cadastrado no canal, documentação oficial lida com login, números do conector conferidos e respostas reais, sem dado pessoal, gravadas como base dos testes de contrato | MKT-000 |
| **Conta do canal** | Canal, identificação do vendedor no canal, apelido, situação (Conectada, Acesso vencido, Pausada, Desconectada), loja e local de estoque, tabela de preço (uma fonte só, na conta), reserva de segurança em unidades, "Onde o dinheiro cai", "Onde lançar cada tarifa", ambiente em que nasceu. Pausar interrompe tudo, sem desconectar | S-6, U-12 |
| **Três chaves por conta** | "Importar pedidos", "Enviar estoque" (só liga com a primeira ligada) e "Enviar preço" (desligada). Conta nova nasce com as três desligadas. Prévia completa e agrupada antes de ligar ("37 vão a zero · 12 caem mais da metade · 45 sobem"), com confirmação própria para os que zeram. Ao conectar: "Outro sistema atualiza o estoque desta conta? Desligue lá antes de ligar aqui." | U-1 |
| **Autorização** | OAuth por conta, iniciado no ERP por quem tem `marketplaces.create`, com 2FA no ato. **PKCE obrigatório**; cookie de início conferido na volta (mesmo navegador); a volta só redireciona para endereço sob o domínio da plataforma e cai numa **rota de tela**, que conclui; e-mail aos Proprietários a cada conta conectada. Token cifrado (`SecretKind.MarketplaceToken`), nunca em log nem em resposta | S-5 |
| **Renovação** | Atômica: trava **com dono**, tempo de chamada menor que a trava, releitura antes de marcar "Acesso vencido". Cópia do banco em outro ambiente nasce pausada. Erro de credencial do **aplicativo** pausa o aplicativo e alerta a plataforma, sem mexer nas contas; várias falhas definitivas em contas diferentes numa janela param as renovações (disjuntor). Troca do segredo do aplicativo com o novo e o antigo valendo juntos | S-1, S-6 |
| **Volta da autorização** | Uma única URL de retorno por canal, em `integracoes.bemaquiapp.com.br`, que só confere o `state` e redireciona | MKT-00c1 |
| **Avisos** | Caminho de recepção novo: a rota **não abre banco de empresa antes de responder**. Grava numa **caixa de entrada no catálogo** só quatro campos (canal, vendedor, tópico, recurso), responde sempre igual e no mesmo tempo, e um job leva à empresa. Defesa contra aviso forjado: limite por origem e por vendedor, lista de endereços de origem do canal, formato do id conferido por tópico, memória curta de recurso negado, fatia máxima do orçamento para reconsulta de aviso; teto de pendentes vira varredura, nunca descarte | S-2, S-3 |
| **Fila de chamadas** | Toda chamada ao canal passa por uma fila **serializada por (conta, tipo, chave)**: um pedido pendente não sai enquanto o anterior da mesma chave roda. Orçamento do aplicativo por **cotas reservadas no catálogo**. Lote e tempo máximos por execução, com rodízio entre contas: uma empresa não ocupa a fila. Fila própria de jobs; premissa de um processo e dois trabalhadores | A-1, S-9 |
| **Anúncios** | Importa os anúncios da conta (sem foto: a política de conteúdo do site bloqueia imagem de fora). Link "Ver no canal" só `https` e no endereço do canal. Anúncio novo detectado vira o aviso "1 anúncio novo para vincular" | S-11, U-15 |
| **Vínculos** | Sugestão por SKU, por código de barras e por SKU sem diferença de maiúsculas e espaços ("Quase igual: confira"); confirmação em lote; exportar e importar por planilha; "Sem vínculo" ordenado pelas vendas dos últimos 30 dias, com o peso ("21 anúncios sem vínculo respondem por 34% das suas vendas"). Variação, kit e **quantidade por unidade vendida inteira, maior ou igual a 1**. Exige `marketplaces.edit` | U-2, S-4 |
| **Pedido do canal** | Aviso → reconsulta → pedido de venda pelo **contrato neutro "pedido pago fora"** do Vendas, com canal `Marketplace`, número do canal, **preço do canal** (a diferença para a tabela e para o mínimo fica registrada), frete, endereço de entrega e comprador com o mínimo. Reserva na hora. **Chave externa com a conta:** `<canal>:<conta>:<id>`. Carrinho vira um pedido só | A-4, A-5 |
| **Nenhum pedido some** | Linha sem vínculo: o pedido aparece na lista com **"Aguardando vínculo"**, prazo e as saídas "Vincular agora" e "Usar produto genérico" (configurável). **Pedido do Full vira venda e título, sem baixa de estoque** ([PO], D-15). O job que expira reservas ignora pedido de canal | A-6 |
| **Pendências com saída** | "Vendido sem saldo" ganha "Ajustar estoque" e o prazo de despacho; "Vendido abaixo do mínimo" ganha "Marcar como visto"; "Cancelar ou devolver a nota" mostra até quando dá para cancelar. O que se resolve no painel do canal: "… no Mercado Livre (abre em outra aba)" e depois "Já fiz". "Vendido sem saldo" e prazo de despacho vencendo também por e-mail | U-10, U-13 |
| **Dado do comprador** | Guardado o mínimo, marcado como dado pessoal (a marcação de nome e endereço do terceiro é decidida **antes** da importação, com adendo de ADR), visto só com `view_buyer_data`. Terceiro existente é reaproveitado **sem preencher nada**; o dado do canal fica no pedido. A eliminação só alcança terceiro criado pelo módulo, tem prazo por empresa e **roda mesmo com o módulo desligado** | S-7, S-8 |
| **Cancelamento** | Cancelamento vindo do canal cancela o pedido e libera a reserva; depois da nota, vira tarefa "Cancelar ou devolver a nota" para quem tem `fiscal.approve`, sem estorno automático | MKT-00k1 |
| **Devolução** | A devolução de venda hoje só existe para o caixa: entra a devolução de venda fora do caixa | MKT-00k2 |
| **Tarifas e título** | Cada pedido guarda as tarifas que o canal informa (tipo, valor, origem). Nasce um título a receber **contra o canal**, com bruto, tarifas esperadas, líquido e data prevista. As características por origem de título saem das listas espalhadas para uma tabela | MKT-00l0, 00l |
| **Resultado do canal** | **Previsto desde os pedidos**: receita, custo, tarifas do canal e imposto, por pedido, produto e conta. **A margem tem um dono**: o Vendas expõe a margem por venda e o módulo só acrescenta tarifas e imposto. Receita pela data da venda. **Realizado quando os repasses são importados.** Sem nota do sistema, o imposto usa o percentual informado pelo dono, com o chip **"Imposto estimado"**; sem o parâmetro, "Sem imposto: falta a nota". Exige `sales.view_cost` | A-8, A-9, U-4, U-5 |
| **Estoque publicado** | Disponível do local da conta menos a reserva de segurança (unidades), nunca negativo; kit pelo menor componente. Enviado quando o disponível muda (evento novo do Estoque, **com interesse por item**, e critério de latência do movimento à chamada) e conferido por varredura | A-2, U-12 |
| **Preço publicado** | Preço da tabela da conta; nunca abaixo do mínimo. **Produto sem preço mínimo não tem preço publicado** ([PO]) | S-4 |
| **Disjuntor de publicação** | Preço que cai ou estoque que sobe acima do limite, ou lote acima de N anúncios, fica **retido** até alguém com `marketplaces.approve` confirmar | S-4 |
| **Nota** | A partir do pedido (VND-02b-2), de pago ou de separado conforme o parâmetro (padrão: pago no canal). Emissão por pessoa, "Emitir todas (12)" com uma confirmação, ou sozinha por **consentimento permanente** da conta ("Autorizo emitir sozinho as notas dos pedidos pagos deste canal", 2FA e `fiscal.approve`, desligado por padrão). Autorizada, vai ao canal sozinha. **Enquanto não há DIFAL, o lojista envia o XML emitido por fora**: o ERP lê a chave e os impostos, confere e encaminha ao canal | U-7, U-8, U-9 |
| **Envio** | Uma fila só para o auxiliar, a da lista de pedidos. Etiqueta em PDF 10 × 15 por padrão, sem confirmação; a escolha do formato é do usuário; ZPL com lista de comandos permitidos. Imprimir exige `marketplaces.ship` | U-3, U-7, U-11, S-11 |
| **Repasse** | **Próprio, sem o lote da API financeira.** A conta do lojista no canal é uma conta de recebimento; as liberações importadas são conferidas com a conciliação de vários títulos para um lançamento, que já existe; entra só um contrato para lançar despesa sem ordem de pagamento. Importar já torna o resultado "realizado"; a confirmação governa a baixa do título e o resultado contábil. "Confirmar N repasses sem diferença" com um 2FA; tolerância por pedido configurável. Arquivo enviado por pessoa exige conciliação com o extrato, não aceita autoconfirmação e leva o selo "arquivo enviado por {pessoa}" | A-7, U-6, S-10 |
| **Saída da empresa** | Empresa suspensa ou módulo desligado: prazo para revogar o acesso no canal, apagar o token e liberar o vendedor no índice. O segredo do aplicativo só é lido pelo serviço de tokens, com teste de arquitetura | S-12 |
| **Saúde** | Por conta: fila, últimas falhas, anúncios sem vínculo, pedidos com pendência, divergências de estoque corrigidas, acesso a vencer. Mora na Visão geral | U-14 |

## 6. O que o Mercado Livre acrescenta (MKT-01)

Conector com: autorização da conta com PKCE; tópicos de aviso, formato do id por tópico e reconsulta; anúncios com variações e anúncios de catálogo; envio de estoque e preço, com "recusado pelo canal" como estado e não como falha; pedidos, inclusive carrinho, com a chave `mercadolivre:<conta>:<id>`; dados de faturamento do comprador; nota enviada ao canal (a emitida pelo sistema ou o XML do lojista); Mercado Envios (etiqueta em PDF ou ZPL, modos de envio, prazo de despacho, situação do envio); **pedidos do Full viram venda e título, sem baixa de estoque**; tarifas por pedido e liberações do Mercado Pago (a MKT-000 responde se o acesso do Mercado Livre alcança o relatório de repasses ou se é preciso uma segunda autorização); reclamações e devoluções refletidas no pedido; homologação com usuários de teste.

## 7. Dependências e pré-requisitos

| # | Dependência | Bloqueia | Situação |
|---|---|---|---|
| 1 | **Aplicativo do ERP cadastrado no Mercado Livre e conta de vendedor de teste (D-01)** | **O início.** Sem o aplicativo não há MKT-000, e sem ela as outras 36 histórias seriam escritas sobre suposição | A confirmar com o PO |
| 2 | **VND-02b em duas partes** (era uma história M com 11 critérios; revisada em 07/12/2026): **02b-1** separação, envio e entrega, sem fiscal; **02b-2** nota da venda, inclusive o arquivo da nota, a nota informada por fora e o frete (a antiga **02b-3**, absorvida: "VND-02b-2 (frete absorvido)") | 02b-1: **M2**. 02b-2: M4 | 02b-1 Ready; 02b-2 Draft revisada |
| 3 | **DIFAL** na emissão para consumidor final de outro estado | **Portão de entrada do M4.** Enquanto não existe, a saída é o XML do lojista (U-8) | Bloqueado no fiscal; abrir já a frente com a contadora e o EmissorFiscal (D-03) |
| 4 | Decisão sobre a marcação de nome e endereço do terceiro como dado pessoal (adendo de ADR, S-7) | MKT-00j2 (importação com comprador) | A decidir antes do M2 |
| 5 | Política de privacidade e termos revisados (INT-00) | Cadastro em Amazon e Magalu | Minuta no ar; falta a revisão jurídica |
| 6 | CAT-03a e PRC-04 | Preço por conta e mínimo | Concluídas |

**Deixou de ser dependência:** a frente da API financeira (BNK-04, INT-14a, INT-14b). O repasse é próprio (A-7); o lote de liquidação da ADR 0058 foi desenhado para aplicativo parceiro e não é reaproveitado.

## 8. Entregas

Cada entrega vai para produção sozinha e já serve a quem vende. A ordem foi corrigida pela revisão ([PO]): pedidos vêm antes de estoque e preço, e o resultado previsto sobe para a entrega de pedidos.

| Entrega | Histórias | O lojista passa a | Depende de fora |
|---|---|---|---|
| **M0 — Preparação** | MKT-000 | (nada visível) | Aplicativo cadastrado no canal (D-01) |
| **M1 — Conectar e vincular** | MKT-00a, 00b1, 00b2, 00c1, 00c2, 00d1, 00d2, 00e1, 00e2 · MKT-01a, 01b, 01c | Conectar a conta e ligar os anúncios aos produtos | — |
| **M2 — Pedidos e resultado previsto** | MKT-00i1, 00i2, 00j1, 00j2, 00k1, 00o, 00l0, 00l, 00n · MKT-01e, 01i | Receber os pedidos com reserva e ver quanto sobra em cada um | VND-02b-1 |
| **M3 — Estoque e preço** | MKT-00f, 00g1, 00g2, 00h · MKT-01d | Parar de vender o que não tem | — |
| **M4 — Nota e envio** | MKT-00p, 00k2 · MKT-01f, 01g | Emitir a nota, entregá-la ao canal e imprimir a etiqueta | VND-02b-2 (frete absorvido), DIFAL |
| **M5 — Repasse** | MKT-00m1, 00m2 · MKT-01h | Conferir e confirmar o repasse; resultado realizado | — |
| **M6 — Publicar anúncio (obrigatória, D-05)** | CAT-10a, CAT-10b · MKT-06a a 06g · 06h1, 06h2 · 06z ([plano do M6](09-publicar-anuncio.md), detalhado e revisado em 12/12/2026) | Criar, editar, pausar e encerrar anúncio pelo ERP, um a um e em lote | MKT-01 em produção; histórias detalhadas e revisadas antes de começar |
| **Fechamento** | MKT-01z | Homologação e implantação | — |

Por que essa ordem: com estoque antes de pedidos, o canal baixa a própria quantidade a cada venda e a varredura devolveria a unidade vendida, porque o ERP não soube da venda. E o diferencial do produto, a margem por pedido, só depende do pedido importado e das tarifas: não precisa esperar o repasse.

### 8.1 Histórias da base (MKT-00)

Tamanhos: P (até 2 dias) e M (3 a 5). Nenhuma história é G. São 27 da base.

| ID | História | Tam. | Entrega | Depende de |
|---|---|---|---|---|
| **MKT-000** | Preparação: aplicativo cadastrado, documentação oficial lida com login, números do conector conferidos e respostas reais, sem dado pessoal, gravadas como base dos testes de contrato | P | M0 | D-01 |
| MKT-00a | Módulo `marketplaces`, módulos de canal com `view` e `edit`, contas de canal e contrato do conector com autenticador (com um conector de teste); bloco de CI e varredura "módulo desligado" | M | M1 | 000 |
| MKT-00b1 | Autorizar a conta e guardar o token (PKCE, cookie de início, e-mail aos Proprietários) | M | M1 | 00a |
| MKT-00b2 | Renovar, reautorizar, desconectar e trocar o segredo do aplicativo (erro do aplicativo, disjuntor, ambiente de origem, saída da empresa) | M | M1 | 00b1 |
| MKT-00c1 | Volta da autorização pelo domínio central | P | M1 | 00b1 |
| MKT-00c2 | Avisos: caixa de entrada, roteamento e defesa | M | M1 | 00a, 00d1 |
| MKT-00d1 | Fila de chamadas: ordem, limite e orçamento do aplicativo | M | M1 | 00a |
| MKT-00d2 | Saúde da integração | P | M1 | 00d1 |
| MKT-00e1 | Importar anúncios | M | M1 | 00b1, 00d1 |
| MKT-00e2 | Vincular: sugestões, lote e planilha | M | M1 | 00e1 |
| MKT-00i1 | Pedido pago fora, no Vendas: origem, canal, preço e pagamento | M | M2 | — |
| MKT-00i2 | Pedido pago fora, no Vendas: entrega, frete e reserva do disponível | M | M2 | 00i1, VND-02b-1 |
| MKT-00j1 | Importar pedido | M | M2 | 00c2, 00e2, 00i2 |
| MKT-00j2 | Importar pedido: comprador, linha sem vínculo, vendido sem saldo e carrinho | M | M2 | 00j1, dependência 4 (S-7) |
| MKT-00k1 | Cancelamento vindo do canal | M | M2 | 00j1 |
| MKT-00o | Dado do comprador: permissões (`view_buyer_data`, `ship`), retenção e eliminação | P | M2 | 00j2 |
| **MKT-00l0** | Características por origem de título: uma tabela no lugar das listas espalhadas | P | M2 | — |
| MKT-00l | Tarifas do pedido e título a receber contra o canal | M | M2 | 00j1, 00l0 |
| MKT-00n | Resultado do canal: previsto por pedido, produto e conta; imposto estimado | M | M2 | 00l |
| MKT-00f | Estoque: evento "disponível mudou", com interesse por item | P | M3 | — |
| MKT-00g1 | Estoque publicado: cálculo, chaves e prévia | M | M3 | 00e2, 00j1 |
| MKT-00g2 | Estoque publicado: envio por evento, varredura e disjuntor | M | M3 | 00f, 00g1, 00d1 |
| MKT-00h | Preço publicado: tabela da conta, mínimo, chave e disjuntor | M | M3 | 00e2, 00g1, 00g2 |
| MKT-00h2 | Preço publicado: memória do disjuntor e lote no caminho do evento | P | M3 | 00h |
| MKT-00p | Nota do pedido do canal: emissão em lote, consentimento permanente, XML do lojista e entrega ao canal | M | M4 | 00j2, VND-02b-2 |
| MKT-00k2 | Devolução de venda fora do caixa | M | M4 | 00k1, VND-02b-2 |
| MKT-00m1 | Repasse: importar as liberações e conferir | M | M5 | 00l |
| MKT-00m2 | Repasse: confirmar (baixa do título, despesas do canal e resultado) | M | M5 | 00m1, 00l0 |

### 8.2 Histórias do Mercado Livre (MKT-01)

| ID | História | Tam. | Entrega | Depende de |
|---|---|---|---|---|
| MKT-01a | Conectar a conta do Mercado Livre | P | M1 | 00b1, 00b2, 00c1 |
| MKT-01b | Avisos do Mercado Livre e reconsulta | P | M1 | 00c2, 00d1 |
| MKT-01c | Anúncios do Mercado Livre: variações e anúncios de catálogo | M | M1 | 00e1, 00e2, 01a |
| MKT-01e | Pedidos do Mercado Livre: pedido, carrinho e dados de faturamento | M | M2 | 00j1, 00j2, 01b |
| MKT-01i | Reclamações e devoluções refletidas no pedido | P | M2 | 00k1, 01e |
| MKT-01d | Estoque e preço no Mercado Livre | P | M3 | 00g2, 00h, 01c |
| MKT-01f | Nota fiscal enviada ao Mercado Livre | P | M4 | 00p, 01e |
| MKT-01g | Mercado Envios: etiqueta, modos de envio, prazo de despacho e situação | M | M4 | 01e, 00o, VND-02b-1, VND-02b-2 (frete absorvido) |
| MKT-01h | Tarifas por pedido e liberações do Mercado Pago | M | M5 | 00l, 00m1, 00m2, 01e |
| MKT-01z | Homologação com usuários de teste e roteiro de implantação | P | Fechamento | todas |

### 8.3 Estimativa

**37 histórias** (27 da base e 10 do Mercado Livre), todas P ou M: 12 P e 25 M. Nove histórias do plano anterior foram divididas em duas (00b, 00c, 00d, 00e, 00g, 00i, 00j, 00k e 00m) e entraram a MKT-000 e a MKT-00l0; as metades 00k2 (devolução fora do caixa) e 00m2 (despesa sem ordem de pagamento) trazem escopo que o plano anterior não tinha.

**14 a 18 semanas** com agentes em paralelo, com **M0 a M3 em 8 a 10 semanas**. A estimativa anterior, de 9 a 11 semanas para 26 histórias, estava otimista. Não inclui a VND-02b (três histórias) nem o DIFAL.

Trilhas que andam juntas: conexão e anúncios (M1); pedido pago fora no Vendas (00i1, 00i2) e a tabela de origens de título (00l0), que não dependem do M1; o evento de disponível (00f).

## 9. Os outros canais (épicos)

O que muda por canal, sobre a mesma base. Detalhe em [06-epicos-outros-canais.md](06-epicos-outros-canais.md) e fontes no benchmark.

| Épico | O que muda em relação ao Mercado Livre | Pré-condição |
|---|---|---|
| **MKT-02 Shopee** | Chamadas assinadas por HMAC com o segredo do parceiro (é o que o autenticador do conector resolve, A-3); autorização por link assinado que devolve o id da loja; validade de token própria; logística e repasse (escrow) com modelo próprio | Aplicativo aprovado como "ERP System". Rodada em papel contra os tipos de pedido e de repasse antes de fixá-los |
| **MKT-03 Amazon** | Avisos por fila (SQS ou EventBridge), não por HTTP: pede um consumidor de fila novo, com ADR; dado pessoal do comprador só com token restrito de vida curta; papéis restritos para envio e nota; reautorização periódica | Revisão de segurança da Amazon e as lacunas de `cadastros/00-pre-requisitos.md` fechadas (backup externo, eliminação no prazo, plano de incidente) |
| **MKT-04 Magalu** | ID Magalu com escopos que passam de pendente a disponível; aviso traz só o endereço do recurso; confirmar se ERP fora do programa de parceiros pode usar a API | Confirmação do Magalu |
| **MKT-05 TikTok Shop** | Assinatura do aviso no cabeçalho de autorização; aviso de situação da nota próprio do Brasil | Cliente do segmento |
| **MKT-06 Publicar anúncio** | Criar e editar anúncio pelo ERP: pede marca, peso, dimensões, descrição longa, várias fotos e categoria e atributos por canal, que o produto não tem hoje. Entrou pelo benchmark: Bling e Omie publicam, então é piso de mercado | Depois do MKT-01; decisão do PO (D-05) |
| **FRT-01 Frete fora do canal** | Melhor Envio: cotação, compra de etiqueta e rastreio para pedidos sem envio do canal e para a loja própria | Conta do lojista no Melhor Envio |

A decisão de fazer cada um direto ou por hub (Magalu e TikTok) segue com o PO (PP-21).

## 10. Riscos

| Risco | Impacto | Mitigação |
|---|---|---|
| Codar sobre suposição (documentação lida só por trecho de busca) | Alto | MKT-000 antes de tudo: documentação oficial, números conferidos, respostas reais gravadas |
| Cadastro do aplicativo no canal atrasar (D-01) | Alto (bloqueia o início) | Pedir já; é a primeira decisão cobrada do PO |
| Vender o que não tem | Alto (cancelamento derruba a reputação da conta no canal) | Pedidos antes de estoque; reserva na importação; envio por evento; reserva de segurança; varredura; alerta "Vendido sem saldo" também por e-mail |
| Ligar o envio de estoque com outro sistema atualizando a mesma conta, ou zerar anúncios sem querer | Alto | Três chaves desligadas por padrão; prévia agrupada; confirmação própria para os que zeram; pergunta ao conectar |
| Vínculo ou publicação usados para derrubar preço ou inflar estoque | Alto | Quantidade inteira ≥ 1; disjuntor de publicação com `marketplaces.approve`; produto sem mínimo não publica preço |
| Token de renovação de uso único perdido numa corrida, ou clonado numa cópia do banco | Alto (a conta perde o acesso) | Trava com dono, chamada mais curta que a trava, releitura antes de marcar "Acesso vencido"; ambiente de origem na conta |
| Credencial do aplicativo inválida derrubando todas as contas | Alto | Erro do aplicativo não é erro da conta; disjuntor de renovações; troca do segredo com dois valendo |
| Aviso forjado, enxurrada de avisos ou aviso trocado entre empresas | Alto | Aviso nunca é verdade; caixa de entrada com quatro campos; limites por origem e por vendedor; lista de endereços de origem; fatia máxima do orçamento; resposta uniforme |
| Consentimento induzido na autorização | Alto | PKCE; cookie de início; volta só para o domínio da plataforma; e-mail aos Proprietários |
| Uma empresa ocupar a fila de todas | Médio | Lote e tempo máximos por execução, rodízio entre contas, cotas do aplicativo no catálogo |
| Dois trabalhadores não darem conta da fila | Médio | Premissa registrada; se não bastar, história de infraestrutura para um segundo processo de jobs (D-28) |
| Dado pessoal do comprador guardado além do necessário, ou escrito em cadastro alheio | Alto | Mínimo, permissão própria, eliminação no prazo (mesmo com o módulo desligado), terceiro existente nunca preenchido |
| Nota não emitida por causa do DIFAL | Alto | Portão do M4; XML do lojista como saída; frente aberta já com a contadora e o EmissorFiscal |
| Não conseguir homologar "nota enviada ao canal" (usuário de teste roda em produção; nota de homologação não sai do ambiente fiscal de teste) | Médio | MKT-01z confere por resposta gravada e acompanha a primeira nota real na implantação (D-27) |
| O acesso do Mercado Livre não alcançar o relatório de repasses do Mercado Pago | Médio | A MKT-000 responde; se não alcançar, o M5 pede uma segunda autorização do lojista ou o arquivo |
| Repasse que não fecha | Médio | Diferença sempre visível, tolerância por pedido configurável, nada baixado sem confirmação, arquivo de pessoa sem autoconfirmação |
| Canal muda a API | Médio | Conector isolado por canal; teste de contrato com respostas gravadas |
| VND-02b subdimensionada | Alto | Dividida em três; só a primeira bloqueia o M2 |

## 11. Decisões pedidas ao PO

Em [duvidas.md](duvidas.md), cada uma com a premissa adotada. As que mudam o desenho:

| Dúvida | Decisão pedida |
|---|---|
| D-01 | Cadastrar o aplicativo no Mercado Livre: **bloqueia o início** (MKT-000) |
| D-03 | DIFAL como portão do M4; XML do lojista enquanto não há |
| D-04 | Repasse próprio, sem o lote da API financeira (mudou) |
| D-06 | Nota sem clique por consentimento permanente |
| D-09 | Reserva de segurança só em unidades |
| D-15 | Pedido do Full vira venda e título, sem baixa de estoque |
| D-20 | 14 a 18 semanas, 37 histórias, e a prioridade entre as frentes |
| D-21 | Nova ordem das entregas (pedidos antes de estoque; resultado previsto no M2) |
| D-22 | Ação `marketplaces.ship` e grupo "Expedição" |
| D-23 | Imposto estimado no resultado |
| D-24 | Produto sem mínimo não publica preço; disjuntor de publicação |
| D-25 | Vocabulário da revisão §6 |
| D-26 | VND-02b em três partes |
| D-27 e D-28 | Homologação da nota enviada ao canal; segundo processo de jobs |

Seguem abertas, sem mudança: D-02 (módulo base mais um por canal), D-05 (publicar anúncio fora), D-07 (pedido sem saldo nunca recusado) e as demais.
