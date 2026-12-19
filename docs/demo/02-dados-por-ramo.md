# Dados de demonstração por ramo — especificação dos roteiros de dados

Especificação do que as stories DEMO-05 a DEMO-10 implementam. O motor é da DEMO-03 ([ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §5).

## Regras que valem para todos os ramos

1. **Pelos casos de uso, nunca por SQL.** O roteiro chama os mesmos serviços que a tela chama. O que não tem caso de uso não entra no dado.
2. **Determinístico.** Cada ramo tem uma semente fixa; o mesmo dia gera sempre as mesmas vendas. Os números-alvo abaixo são verificados por teste, com tolerância de ±5%.
3. **Datas relativas a hoje.** "D-90" é 90 dias antes de hoje. O modelo avança um dia por madrugada, então a história acompanha o calendário e o mês corrente sempre tem movimento.
4. **Nomes claramente fictícios.** Empresa com "(DEMO)"; pessoas com sobrenome "Exemplo", "Amostra" ou "Modelo"; fornecedores "Distribuidora Fictícia de …"; e-mails em `.example`; telefones na faixa (11) 5550-01xx. CPF e CNPJ só da lista de documentos de teste (a mesma do ambiente de teste, INT-12a). Nenhum nome de parceiro, cliente ou fornecedor real. Marcas de produto: genéricas ("Refrigerante cola 350 ml"), nunca marca registrada.
5. **Só o que o sistema faz hoje.** O dado não finge funcionalidade que não existe. Onde há contorno, ele está dito.
6. **Uma história por ramo**, com um problema financeiro escondido que o roteiro de apresentação revela (o "momento uau").
7. **Imperfeito de propósito.** Todo ramo tem um boleto vencido, uma conta atrasada, uma quebra de caixa, uma compra mais cara. Dado perfeito não convence.
8. **Grupos.** Os que vêm do pacote do perfil são usados como vêm. Os demais (por exemplo "Financeiro") são criados pelo roteiro, pelo caso de uso de grupos, só com as ações que o papel precisa.
9. **Os nomes de tela** abaixo são os de hoje; cada story confere no código antes de escrever o roteiro.

Sazonalidade padrão do varejo, aplicada sobre a média diária:

```
seg 0,80 · ter 0,85 · qua 0,90 · qui 1,00 · sex 1,25 · sáb 1,45 · dom 0,75 (ou fechado)
dias 5 a 10 do mês (pagamento): +15%      feriado: como domingo
uma "semana de campanha" em D-25 a D-19: +30%
```

---

## 1. Lanchonete — Lanches Faz de Conta (DEMO)

**A empresa.** Lanchonete de bairro com balcão e seis mesas, aberta de terça a domingo, das 11h às 23h. Simples Nacional. Dono: Zeca Exemplo. Cinco funcionários.

**Cadastro**

| O quê | Quanto | Exemplos |
|---|---|---|
| Produtos de venda | 42, em 6 categorias | X-salada, X-bacon, misto quente, porção de fritas, suco de laranja 400 ml, refrigerante cola 350 ml, açaí 300 ml |
| Combos (kit) | 5 | Combo X-salada + fritas + refrigerante |
| Insumos | 35 | Pão de hambúrguer, hambúrguer 120 g, queijo prato, bacon, óleo, batata congelada |
| Fornecedores | 6 | Distribuidora Fictícia de Frios, Padaria Amostra, Bebidas Modelo |
| Clientes | 25 identificados (o resto é "consumidor") | 4 com fiado |
| Formas de pagamento | Dinheiro, Pix, débito, crédito, fiado | Taxas da maquininha: débito 1,4%, crédito 3,2% |
| Funcionários | 5 | Folha mensal lançada |

**Movimento de 90 dias**

- Vendas no PDV: média de 76 por dia aberto, cerca de 5.900 no período. Almoço (11h30 às 14h) com 35% e noite (19h às 22h) com 45%.
- Um caixa por dia, com abertura, uma sangria à noite e fechamento cego. Três fechamentos com quebra: R$ −38,00, R$ −12,50 e R$ +5,00.
- 12 trocas ou cancelamentos de item.
- Compras: duas por semana de cada fornecedor principal, com entrada de estoque; duas notas de entrada importadas por XML. O bacon sobe 18% em D-40.
- Contas a pagar: aluguel, energia, gás, contador, folha, DAS. Uma conta de energia paga com 6 dias de atraso.
- Recebíveis de cartão caindo em D+1 (débito) e D+30 (crédito).
- Inventário de insumos em D-30, com ajuste de perda de batata e de queijo.

**Números-alvo (mês fechado anterior)**

| Indicador | Alvo |
|---|---|
| Faturamento | R$ 62.000 |
| Ticket médio | R$ 27,00 |
| Custo da mercadoria (compras ÷ vendas) | 36%, subindo de 33% para 38% depois do aumento do bacon |
| Taxas de cartão | R$ 1.490 (2,4% do faturamento) |
| Resultado do mês | R$ 6.200 (10%) |
| Caixa projetado | Fica negativo por 3 dias na semana da folha + aluguel |

**Usuários**

| Usuário | Grupo | Para quê |
|---|---|---|
| dono@lanchesfazdeconta.example | Proprietário | Painel, DRE, tudo |
| caixa@… | Operador de caixa | PDV e fechamento |
| atendente@… | Operador de caixa | PDV, sem sangria nem desconto |
| financeiro@… | Financeiro (criado pelo roteiro) | Contas, conciliação, fluxo de caixa |

**O que mostrar em cada tela**

| Tela | O que aparece |
|---|---|
| Painel do proprietário | Vendas de hoje contra a mesma quinta da semana passada; cards de vendas |
| PDV | Venda de um combo com observação "sem cebola"; Pix e cartão |
| Fechamento de caixa | O fechamento cego de ontem, com a quebra de R$ 38,00 |
| Estoque | Bacon abaixo do mínimo; última compra 18% mais cara |
| Contas a pagar | Semana da folha e do aluguel |
| Fluxo de caixa | Os 3 dias negativos projetados |
| DRE | Custo da mercadoria subindo; linha das taxas de cartão |

---

## 2. Restaurante — Restaurante Sabor Inventado (DEMO)

**A empresa.** Restaurante de almoço executivo e jantar à la carte, 22 mesas, de segunda a sábado. Simples Nacional. Dona: Marta Amostra. Catorze funcionários, com folha calculada pelo sistema.

**Cadastro**

| O quê | Quanto | Exemplos |
|---|---|---|
| Pratos e bebidas | 68, em 8 categorias | Executivo de frango, parmegiana, risoto de legumes, petit gâteau, água, suco, vinho da casa (taça) |
| Insumos | 90, com lote e validade nos perecíveis | Filé de frango, arroz, muçarela, creme de leite, hortifrúti |
| Fornecedores | 11 | Hortifrúti Fictício, Frigorífico Exemplo, Distribuidora Modelo de Bebidas |
| Clientes | 40, sendo 6 empresas com conta mensal | "Escritório Exemplo Contabilidade" almoça no fiado e paga por boleto |
| Funcionários | 14 | Cozinha, salão, caixa; folha, férias e 13º |

**Movimento de 90 dias**

- Vendas no PDV: 95 por dia (60 no almoço, 35 no jantar), cerca de 7.300 no período. A mesa vai na observação da venda ("Mesa 7"), que é o contorno de hoje.
- Taxa de serviço lançada como item "Serviço (10%)" nas vendas do jantar.
- Seis empresas com conta mensal: fechamento no dia 30, boleto do Inter (sandbox) para o dia 10. Uma empresa com dois boletos vencidos (R$ 3.840), com a régua de cobrança rodando.
- Compras diárias de hortifrúti, semanais do resto. Cotação com três fornecedores para carnes, uma vez por mês.
- Perdas: ajustes semanais de estoque com motivo "vencido" ou "quebra", cerca de 3,5% das compras de perecíveis.
- Folha calculada nos três meses; 13º (primeira parcela) quando o período cruzar novembro; uma rescisão.
- Conciliação bancária com OFX nos dois primeiros meses; o terceiro fica com 14 lançamentos por conciliar.

**Números-alvo (mês fechado anterior)**

| Indicador | Alvo |
|---|---|
| Faturamento | R$ 148.000 |
| Ticket médio por venda | R$ 58,00 |
| Custo da mercadoria | 32% |
| Folha e encargos | 29% |
| Perdas de perecíveis | R$ 1.650 |
| Resultado | R$ 11.800 (8%) |
| A receber vencido | R$ 3.840 de um cliente só |

**Usuários:** dono, gerente (Gerente de loja), caixa (Operador de caixa), garçom (Operador de caixa, até existir o app do garçom), financeiro.

**O que mostrar em cada tela**

| Tela | O que aparece |
|---|---|
| Painel | Almoço × jantar; resultado do mês |
| Compras | Cotação de carnes com três preços e a escolha |
| Estoque | Lotes por validade; ajustes de perda com motivo |
| Contas a receber | Contas mensais das empresas, boleto do Inter, régua de cobrança |
| RH | Folha do mês calculada, com o custo indo para o DRE |
| Conciliação | Os 14 lançamentos do mês corrente, com sugestão |
| DRE | Mercadoria 32%, folha 29%, o que sobra |

**Não entra no dado:** mesas, comandas, cozinha, ficha técnica, iFood (não existem).

---

## 3. Supermercado — Mercado Bairro Modelo (DEMO)

**A empresa.** Mercado de bairro com três caixas, açougue e hortifrúti, aberto todos os dias. Lucro presumido. Dono: Seu Nilo Modelo. Dezoito funcionários.

**Cadastro**

| O quê | Quanto | Exemplos |
|---|---|---|
| Produtos | 1.200, com código de barras, NCM e categoria; 60 vendidos por peso com PLU | Arroz tipo 1 5 kg, leite integral 1 L, sabão em pó 1 kg, patinho (kg), banana (kg) |
| Categorias | 14 | Mercearia, bebidas, limpeza, higiene, frios, açougue, hortifrúti, padaria |
| Fornecedores | 28 | Atacado Fictício Central, Laticínios Amostra, Frigorífico Exemplo |
| Tabelas de preço | Balcão e Promoção (vigência semanal) | 20 itens em promoção por semana |
| Lojas e caixas | 1 loja, 3 caixas (PDV) | Caixa 01, 02, 03 |
| Clientes | 120, 30 com fiado | |

**Movimento de 90 dias**

- Vendas: 300 cupons por dia, média de 9 itens, cerca de 27.000 vendas e 240.000 itens no período. **É o roteiro de maior volume**: o motor precisa gerar isso em tempo aceitável (critério na DEMO-07).
- Três caixas por dia, com sangrias a cada R$ 800 em dinheiro e fechamento cego. Cinco quebras no período; um operador concentra três delas.
- Uma manhã com o caixa 02 vendendo **offline** por 40 minutos e sincronizando depois.
- Compras: pedido semanal por fornecedor, com 40 notas de entrada importadas por XML. Duas com divergência de preço em relação ao pedido (no segundo mês): o preço é corrigido linha a linha e, acima da tolerância do recebimento, o pedido volta para aprovação e o dono reaprova antes de o estoque receber (versão 2 do roteiro, 17/12/2026).
- Promoção semanal pela tabela "Promoção".
- Lote e validade em frios e laticínios; ajustes de perda semanais em hortifrúti e açougue (2,1% das vendas dessas seções).
- Inventário cego de mercearia em D-20, com a folha de contagem e o resultado em PDF.
- Fiado: 30 clientes, R$ 6.900 em aberto, R$ 1.250 com mais de 30 dias.
- Contas a pagar pesadas e concentradas: fornecedores com prazo de 14, 21 e 28 dias.

**Números-alvo (mês fechado anterior)**

| Indicador | Alvo |
|---|---|
| Faturamento | R$ 410.000 |
| Ticket médio | R$ 46,00 |
| Margem bruta | 23% (mercearia 18%, açougue 31%, hortifrúti 34%, limpeza 27%) |
| Perdas | R$ 3.100 |
| Resultado | R$ 14.300 (3,5%) |
| Caixa | Folga de 9 dias de contas a pagar; aperto na segunda semana |

**Usuários:** dono, gerente, caixa1 e caixa2 (Operador de caixa), estoquista (Estoquista), comprador (Compras, criado pelo roteiro), financeiro.

**O que mostrar em cada tela**

| Tela | O que aparece |
|---|---|
| PDV | Passar 8 itens pelo leitor em segundos; item por peso com o peso digitado; fiado |
| PDV offline | Desligar a rede e continuar vendendo |
| Fechamento | Os três caixas de ontem; a quebra do caixa 02 |
| Notas de entrada | XML importado, divergência de preço contra o pedido |
| Estoque | Lotes vencendo em 7 dias; inventário com resultado |
| Contas a pagar | O paredão de fornecedores da segunda semana |
| Fluxo de caixa | Recebimento diário × pagamento concentrado |
| DRE | Margem por categoria, se a tela abrir por categoria; senão, o resultado de 3,5% |

**Não entra no dado:** balança, etiqueta, NFC-e, TEF.

---

## 4. Oficina mecânica — Oficina Roda Fictícia (DEMO)

**A empresa.** Oficina de mecânica geral com três elevadores, de segunda a sábado de manhã. Simples Nacional, com serviço (ISS) e venda de peças (ICMS). Dono: Beto Exemplo. Seis funcionários.

**Cadastro**

| O quê | Quanto | Exemplos |
|---|---|---|
| Serviços | 30 | Troca de óleo e filtro, alinhamento e balanceamento, pastilhas dianteiras, embreagem, diagnóstico eletrônico |
| Peças | 220, com garantia padrão | Filtro de óleo, pastilha de freio, correia dentada, amortecedor, bateria 60 Ah |
| Clientes | 180 pessoas e 4 frotas | "Transportes Amostra" (frota de 9 veículos, faturamento mensal) |
| Veículos | 210 (contorno, não são cadastro) | Placa e modelo vão no título do orçamento e do projeto: "ZZB1A07 — Sedã 1.6 2018 · Revisão preventiva (10 mil km)". Placas Mercosul na faixa "ZZ" (fictícias, nunca de veículo real), 6 classes de modelo genérico, sem marca. 24 são das frotas |
| Fornecedores | 9 (mais 5 contas fixas: aluguel, energia, contabilidade, folha e impostos) | Autopeças Fictícia Distribuidora, Baterias Modelo |
| Modelos de etapas | 3 | Revisão (recepção e checklist → diagnóstico → execução → teste → entrega), Reparo, Troca rápida |
| Balcão de peças | 1 loja, 1 caixa, 48 produtos | A loja e o caixa 01 vêm do perfil Comércio (a oficina nasce com Serviços + Comércio), renomeada "Balcão de peças" e ligada ao mesmo estoque da oficina (Almoxarifado principal); 8 famílias de balcão nas 6 classes: óleo 5W30 (litro), filtros de óleo, ar e cabine, fluido de freio, aditivo de radiador (litro), palheta e lâmpada, com código de barras interno (prefixo 2). Cupom só não fiscal |

**Movimento de 90 dias**

- 420 orçamentos (140 por mês): 78% aprovados, 14% recusados, 8% em aberto.
- Cada orçamento aprovado vira um **projeto de serviço** com o modelo de etapas e o checklist; 310 concluídos, 12 em andamento hoje (3 parados em "aguardando peça").
- Peças por pedido de compra sob demanda para 35% dos serviços (as famílias de embreagem, correia dentada, amortecedor, alternador, motor de partida e radiador nunca ficam no estoque, e 27% dos demais também esperam peça). O resto sai do estoque, que é reposto toda segunda-feira por um pedido de estoque geral (o projeto de serviço não baixa estoque: lacuna). A embreagem sobe 22% do dia 40 em diante.
- Faturamento: NFS-e do serviço e NF-e das peças, em homologação; 20 no período pelo emissor, o resto registrado como recebimento sem nota (para não lotar a homologação). Ver a pergunta D4. **Nesta versão do roteiro nenhuma nota sai** (o emitente de teste ainda não está ligado nos tenants de demonstração, como na indústria); o recebimento fica sem nota.
- Recebimento: no ato do cliente pessoa (o título nasce na entrega do carro e é baixado no dia; o produto não distingue Pix de cartão na baixa); as 4 frotas recebem uma fatura mensal de manutenção preventiva (R$ 7.200, 6.000, 4.500 e 3.600; títulos, **sem boleto do Inter** nesta versão), e a da Transportes Amostra do último ciclo fica com R$ 7.200 vencidos há 20 dias. Os serviços das frotas pagam 30 dias depois da entrega.
- Dois retornos em garantia (serviço refeito sem cobrança, com custo de peça): lançados como despesa de R$ 590 cada, com a placa na descrição (não há OS de garantia no produto).
- Despesas fixas do mês: uma despesa mensal de "folha dos 6 funcionários, encargos e comissão dos mecânicos" (contorno; a folha não é fechada), aluguel, energia, contabilidade e o DAS.
- **Balcão (DEMO-08b, decisão do PO de 16/12/2026: "não existe oficina sem PDV").** De segunda a sexta das 8h às 18h e no sábado das 8h às 12h, pelo caixa do PDV (a mesma subida de eventos do aparelho real): abertura com R$ 150 de fundo de troco, de 8 a 16 vendas avulsas por dia útil (5 a 8 no sábado), com uma a três peças (óleo e aditivo de 1 a 4 litros), pagas em Pix (35%), débito (20%), crédito (20%) e dinheiro (25%), e o fechamento com contagem às cegas, que bate. Em 1 de cada 3 trocas de óleo aprovadas de cliente pessoa, o cliente compra os 4 litros de óleo no balcão (venda com o cliente): o orçamento leva só a mão de obra e o filtro. A venda baixa a peça do estoque pelo PDV; toda segunda-feira o comprador repõe as peças do balcão abaixo do ponto de pedido (6 unidades ou 16 litros), recebidas no dia seguinte, antes de o caixa abrir. Pix e cartão viram recebíveis da venda (taxa da maquininha: débito 1,39% D+1, crédito 2,49% D+30) e são baixados no vencimento; o dinheiro fica no caixa do PDV.

**Números-alvo (mês fechado anterior)**

| Indicador | Alvo |
|---|---|
| Faturamento | R$ 96.000 (peças 55%, mão de obra 45%) |
| Ticket médio por serviço | R$ 685 |
| Margem das peças | 32% |
| Taxa de aprovação de orçamento | 78% |
| Resultado | R$ 13.400 (14%) |
| Custo de retorno em garantia | R$ 1.180 |
| A receber vencido | R$ 7.200 (uma frota) |
| Vendas no balcão (30 dias) | Cerca de 290 (≈ 12 por dia útil e 6 no sábado), margem das peças de 32%; caixa fechado todo dia de balcão. Fica fora do faturamento da oficina acima (é o número do balcão) |

**Usuários:** os da tabela do README (`dono@`, `financeiro@`, `vendas@`, `compras@`, `estoque@`, `mecanico@` e, desde a DEMO-08b, `caixa@`, no grupo Operador de caixa do perfil Comércio, com PIN no caixa do balcão). O mecânico fica nos grupos Operadores e Mecânica (criado pelo roteiro, com projetos: ver e editar), porque o grupo Operadores só tem o app do operador, que a oficina não usa. "Mês fechado" nos números-alvo é a janela dos últimos 30 dias da história.

**O que mostrar em cada tela**

| Tela | O que aparece |
|---|---|
| Orçamentos | Orçamento com peças e serviços, PDF, envio por e-mail (cai na Caixa de demonstração) |
| Funil comercial | Aprovados × recusados; orçamentos em aberto há mais de 5 dias |
| Projeto de serviço | Etapas e checklist da "Revisão"; os 3 parados por peça |
| Compras | Pedido de peça nascido do serviço |
| Fiscal | NFS-e do serviço e NF-e das peças do mesmo atendimento |
| Contas a receber | A frota vencida, com régua de cobrança |
| Projeto (custo) | Serviço de embreagem com custo real acima do orçado |
| DRE | Peças × mão de obra; garantia como custo |
| Loja → Caixas e Vendas | O caixa do balcão aberto e fechado todo dia, as vendas de peça avulsa e a de óleo com o cliente da troca de óleo |
| Estoque | A baixa da peça vendida no balcão e a reposição de segunda-feira |

**Não entra no dado:** cadastro de veículo, histórico por placa, checklist com fotos, agenda e orçamento montado no balcão (pré-venda, PDV-15) (não existem).

---

## 5. Loja — Casa Exemplo Utilidades (DEMO)

**A empresa.** Loja de utilidades domésticas e ferragens leves, com balcão, pedidos por WhatsApp e Mercado Livre. Simples Nacional. Dona: Lia Amostra. Sete funcionários.

**Cadastro**

| O quê | Quanto | Exemplos |
|---|---|---|
| Produtos | 380, 60 com variações (cor, tamanho) e 15 kits | Jogo de panelas 5 peças, organizador plástico (3 tamanhos), jogo de chaves 40 peças, kit churrasco |
| Tabelas de preço | Balcão, Mercado Livre (com preço mínimo) e Atacado | |
| Locais de estoque | Loja e Depósito | Reserva de segurança por canal |
| Canal | 1 conta do Mercado Livre: **conector de teste na vitrine**, **usuário de teste real no laboratório** | 140 anúncios vinculados, 6 fichas a publicar |
| Clientes | 300 | 20 lojistas compram no atacado por pedido |
| Fornecedores | 16 | Importadora Fictícia do Lar, Plásticos Modelo |

**Movimento de 90 dias**

- Balcão (PDV): 45 vendas por dia, ticket de R$ 92.
- Pedidos de venda diretos: 4 por dia, ticket de R$ 310, com separação, envio, entrega e NF-e (homologação). Pix e boleto do Inter (sandbox).
- Mercado Livre: 20 pedidos por dia, ticket de R$ 138, com nota, etiqueta, tarifa e frete por pedido; repasses conciliados por quinzena; 9 reclamações e 14 devoluções.
- Na semana de campanha, o Mercado Livre dobra e 12 produtos ficam sem estoque; o disjuntor de estoque segura um lote.
- Seis produtos vendem bem no Mercado Livre **com sobra negativa** depois de tarifa, frete e imposto.
- Compras mensais dos fornecedores principais; uma importação com custo 9% maior.
- Trocas no balcão: 3% das vendas.

**Números-alvo (mês fechado anterior)**

| Indicador | Alvo |
|---|---|
| Faturamento | R$ 185.000 (balcão 40%, Mercado Livre 45%, pedidos diretos 15%) |
| Margem bruta no balcão | 38% |
| Sobra no Mercado Livre depois de tarifa e frete | 19% na média; 6 produtos abaixo de zero |
| Tarifas e frete do canal | R$ 19.900 |
| Resultado | R$ 14.800 (8%) |
| Repasses a receber do canal | R$ 21.300 |

**Usuários:** dono, vendedor (Operador de caixa e Vendas), expedição (Expedição), canais (Canais de venda, criado pelo roteiro), financeiro.

**O que mostrar em cada tela**

| Tela | O que aparece |
|---|---|
| Canais de venda → Pedidos | Pedido do canal até nota, etiqueta e envio |
| Canais → Resultado | Sobra por pedido; os 6 produtos no vermelho |
| Canais → Publicar | Prévia com "quanto sobra" por tipo de anúncio |
| Canais → Repasses | Repasse conciliado com o banco |
| Pedido de venda | Separação, envio, NF-e, boleto |
| PDV | Venda com variação; troca |
| Estoque | Loja × Depósito; reserva de segurança |
| DRE | Resultado por canal, até onde a tela abrir |

**Não entra no dado:** Shopee, Amazon, loja virtual, NFC-e.

---

## 6. Indústria sob encomenda — Amostra Plataformas e Estruturas (DEMO)

**A empresa.** Fábrica de plataformas elevatórias de carga e mezaninos metálicos sob encomenda. Projeta, fabrica e entrega instalado, com instalação terceirizada. Lucro presumido. Dono: Sr. Ivo Modelo. Vinte e dois funcionários.

A história é parecida com a da [operação demo](../apresentacao/operacao-demo.md) antiga, sem usar nome nem produto de cliente real. O roteiro em código é o da DEMO-10 (`src/Demo/BemAqui.DemoScripts/Industria`).

**Cadastro**

| O quê | Quanto | Exemplos |
|---|---|---|
| Produtos configuráveis | 2 | Plataforma de carga PC (capacidade, curso, número de paradas, acabamento) e Mezanino MZ (área, carga, altura, escada) |
| Itens | 160 | Perfil U, chapa xadrez, motor redutor, quadro de comando, cabo de aço, tinta epóxi |
| Estruturas e roteiros | 3 estruturas padrão; roteiro de 7 etapas | Corte, solda, usinagem, pintura, montagem elétrica, teste, expedição |
| Postos e pessoas | 6 postos, 12 operadores com PIN | |
| Clientes | 24 | "Logística Exemplo Ltda", "Supermercado Fictício do Vale" |
| Fornecedores e terceiros | 20 fornecedores, 3 instaladores | "Montagens Amostra" |

**Movimento de 90 dias**

- 14 orçamentos pelo configurador: 5 viraram contrato, 3 recusados, 6 em negociação.
- 5 projetos: 2 entregues e instalados, 2 em fabricação (um atrasado), 1 em engenharia.
- 38 OS no Kanban, com apontamentos diários no app do operador; qualidade com uma reprovação e retrabalho na pintura.
- Compras vinculadas aos projetos, com cotação; o aço sobe 12% em D-50, depois de dois contratos fechados com preço antigo.
- Instalação terceirizada com OS de instalação, termo de entrega e NFS-e (homologação).
- Financeiro: entrada de 40% no contrato, 40% na fabricação concluída e 20% no aceite técnico (no MZ-2, 30% no contrato, 50% numa data combinada e 20% no aceite). O boleto não sai na demonstração enquanto o sandbox do Inter (D5) não estiver ligado. A parcela da fabricação do PC-2, de R$ 66.788, vencida há 10 dias.
- Despesas fixas (aluguel, energia, contabilidade) e o investimento do trimestre (uma dobradeira usada de R$ 150 mil em duas parcelas), pagos por ordem de pagamento.
- **A folha não é rodada pelo roteiro** (lacuna da DEMO-10: o fechamento exige as tabelas e o cálculo do mês); por isso o fluxo de caixa não tem a folha.

**Números-alvo**

| Indicador | Alvo |
|---|---|
| Contratos no período | 5, somando cerca de R$ 840.000 (ticket de R$ 168.000; resultado do roteiro: o preço sai do custo da estrutura e das horas) |
| Margem orçada | 28% |
| Margem projetada do projeto "PC-2 Logística Exemplo" | 17% a 18% (aço 12% mais caro, retrabalho da pintura e solda dos conjuntos acima do padrão); o roteiro chega a 17,95% |
| Ocupação da fábrica | A solda como o posto mais carregado (o plano é finito: nenhum posto passa de 100%); não conferido pelo teste |
| Caixa projetado | Vale de R$ −38.000 na sétima semana à frente (o roteiro chega a R$ −37.775 em qualquer data), entre as compras de aço e a parcela combinada do MZ-2 |
| A receber vencido | R$ 66.788 (parcela da fabricação do PC-2) |

**Usuários:** dono, comercial, engenharia, PCP, operador (PIN no app do operador), compras, financeiro.

**O que mostrar em cada tela**

| Tela | O que aparece |
|---|---|
| Configurador e orçamento | Plataforma com 3 paradas: preço, custo e margem na hora |
| Projeto | Indicador de etapa; orçado × real, com o estouro do aço e do retrabalho |
| Kanban e Painel da TV | OS atrasada com faixa vermelha |
| App do operador | Apontar uma etapa pelo celular |
| Capacidade | Solda acima de 100% |
| Compras | Cotação de aço, com o aumento |
| Fluxo de caixa | O vale da sétima semana |
| Painel do proprietário | Margem por projeto |

**Não entra no dado:** MRP, Bloco K, portal do cliente, assinatura digital.

---

## Volume e tamanho (para a DEMO-03 dimensionar)

| Ramo | Vendas ou documentos em 90 dias | Banco estimado |
|---|---|---|
| Supermercado | 27.000 vendas, 240.000 itens | 600 MB a 1 GB |
| Restaurante | 7.300 vendas | 200 MB |
| Lanchonete | 5.900 vendas | 150 MB |
| Loja | 4.000 vendas no balcão, 1.800 pedidos do canal, 360 pedidos diretos | 250 MB |
| Oficina | 420 orçamentos, 330 projetos | 100 MB |
| Indústria | 14 orçamentos, 5 projetos, 38 OS | 100 MB |

Com modelo, vitrine e laboratório, são 18 bancos e de 4 a 6 GB no total, numa VPS com 193 GB. O supermercado decide o tempo de geração; se o volume não couber na janela da madrugada, a DEMO-07 reduz para 150 cupons por dia (pergunta D9).
