# DEMO-00 — O que já temos × o piso do mercado, por ramo

Levantamento de 14/12/2026. Serve para escolher o que cada ambiente de demonstração mostra, o que contorna e o que esconde, e para o PO priorizar as lacunas.

**Como ler**

- **Já demonstra:** está no código da `main` e dá para mostrar sem explicação.
- **Demonstra com contorno:** dá para mostrar o resultado por outro caminho; o contorno está descrito.
- **Lacuna:** não existe. Prioridade **A** (o mercado inteiro tem; sem isso não se vende para o ramo), **B** (a maioria tem; perde-se venda) ou **C** (diferencial de plano superior).
- A coluna "Story" aponta a story que já existe no backlog ([geral](../05-backlog.md) ou [PDV](../pdv/05-backlog.md)). "Nova" é candidata sem story.

**Fontes e limites**

- O que o sistema tem: leitura do código e do backlog em 14/12/2026 (`ModuleCatalog.cs`, `BusinessProfileCatalog.cs`, `BusinessProfileSeeds.cs`, `docs/pdv/`, ADR 0046). O backlog tem marcações `[ ]` atrasadas em relação ao código; valeu o código.
- O mercado: pesquisa na web em 14/12/2026. Boa parte dos preços veio de comparativos de terceiros, não da página oficial; estão marcados com "(comparativo)". **Confirme no site do fornecedor antes de usar qualquer preço em material externo.** Para supermercado, quase nenhum fornecedor publica plano ou preço; o piso desse ramo é em parte conhecimento de domínio, marcado como "a confirmar".
- O segmento da ADR 0046 hoje **não muda módulo nem vocabulário**: só escolhe pacotes de dados iniciais, e `supermarket`, `counter` e `workshop` não têm pacote. Lanchonete, restaurante e supermercado veem exatamente o mesmo sistema.

## Resumo

| Ramo | Pronto para vitrine hoje? | O que segura |
|---|---|---|
| Indústria sob encomenda | **Sim** | MRP e Bloco K (piso dos ERPs industriais), portal do cliente |
| Loja com marketplaces | **Quase** | NFC-e no balcão; só o Mercado Livre entre os canais; sem loja virtual |
| Supermercado | **Parcial** | NFC-e, TEF, balança e etiqueta: sem os quatro não é frente de caixa de mercado |
| Lanchonete | **Parcial** | NFC-e, adicionais e combos, impressão na cozinha, iFood |
| Oficina mecânica | **Fraco** | Não existe OS de oficina, veículo nem placa; só orçamento e projeto de serviço |
| Restaurante | **Fraco** | Não existe mesa, comanda, garçom, cozinha, ficha técnica nem delivery |

O que já é forte em **todos** os ramos é justamente o objetivo do produto: contas a receber e a pagar, fluxo de caixa com projeção, DRE, conciliação bancária com OFX, boleto e Pix do Inter, régua de cobrança, compras, estoque com inventário, RH com folha. Vários concorrentes de entrada só entregam DRE e conciliação em plano superior. **É por aí que a demonstração começa e termina, em qualquer ramo.**

A lacuna que mais pesa é uma só e vale para cinco dos seis ramos: **NFC-e** (épico NFCE-00 a NFCE-08, que depende do EmissorFiscal).

---

## 1. Lanchonete (`retail` / `snack_bar`)

**Concorrentes:** Consumer, Saipos, Goomer, iFood Gestor de Pedidos.

| Concorrente | Planos (R$/mês) | Observação |
|---|---|---|
| Consumer (comparativo) | Grátis até 200 pedidos; Essencial 59,90 anual ou 99,90 mensal; Profissional 179,90 ou 249,90; Alta Performance 269,90 ou 359,90 | Emissor fiscal e cardápio digital desde o Essencial; comanda no celular no Profissional; totem, TEF e WhatsApp no topo |
| Saipos | "A partir de 240,79" ([site](https://saipos.com/planos-e-precos)) | NFC-e, mais de 50 integrações, app do garçom, KDS, estoque, DRE |
| Goomer (comparativo) | Grátis até 30 pedidos; Básico 99,90 | É cardápio digital e autoatendimento, não ERP |
| iFood Gestor | Gratuito; o custo é a comissão do plano iFood | Recebe e despacha pedidos; não é PDV nem fiscal |

Comparativos: [PDV para restaurante](https://hackceleration.com/pt/labs/melhor/pdv-para-restaurante), [cardápio digital](https://hackceleration.com/pt/labs/melhor/cardapio-digital-restaurante).

**Piso do mercado:** caixa com NFC-e, cardápio digital ou QR, integração com iFood, comanda de balcão, pedido impresso na cozinha, estoque básico, relatório de vendas, plano de entrada de R$ 60 a 100.

| Item | Situação | Prioridade | Story | Como demonstrar hoje |
|---|---|---|---|---|
| Venda rápida no caixa (toque, teclado, leitor) | Já demonstra | | PDV-02 | |
| Abertura, fechamento cego, sangria, suprimento | Já demonstra | | CX-01 a 03 | |
| Caixa funcionando sem internet | Já demonstra | | OFF-01 a 03 | Ponto forte: a Saipos não cobre queda da internet do restaurante |
| Troca e devolução | Já demonstra | | PDV-06 | |
| Financeiro, DRE, fluxo de caixa, conciliação | Já demonstra | | FIN, BNK | |
| Estoque e compras de insumos | Já demonstra | | EST, CMP | |
| Observação no item ("sem cebola") | Já demonstra | | PDV-02 | |
| Combo | Contorno | | CAT-09 | Kit do catálogo com preço fechado; não troca item do combo |
| Pix no caixa | Contorno | B | PAG-02 | Pix manual, conferido no fechamento; QR dinâmico é a PAG-02 |
| Cartão | Contorno | B | PAG-03 | Maquininha fora do sistema, valor digitado; TEF é a PAG-03 |
| Margem por produto | Contorno | B | PDV-10, CAT-06 | Custo digitado no produto e cards de vendas; margem por venda é a PDV-10 |
| **NFC-e** | **Lacuna** | **A** | NFCE-00 a 08 | Só cupom não fiscal |
| **Adicionais pagos, meio a meio, preço por horário** | **Lacuna** | **A** | CAT-05 | |
| **Pedido impresso na cozinha** | **Lacuna** | **A** | KDS-01 | |
| **Integração com iFood** | **Lacuna** | **A** | DLV (frente) | |
| Cardápio digital / QR | Lacuna | A | MESA-05 | |
| Retirada e delivery próprio com taxa | Lacuna | B | DLV-01 | |
| Ficha técnica e CMV | Lacuna | B | CAT-06 | |
| Cupom de desconto e fidelidade | Lacuna | C | FID-01, FID-02 | |
| Robô de pedidos no WhatsApp | Lacuna | C | DLV-05 | |

## 2. Restaurante (`retail` / `restaurant`)

**Concorrentes:** os mesmos, mais Sischef, Colibri, TOTVS Food e Yooga (preço sob consulta).

**Piso do mercado:** tudo da lanchonete, mais mesas e comandas, garçom no celular, tela ou impressão por setor da cozinha, TEF, estoque com mínimo, DRE. Faixa de R$ 180 a 360. Ficha técnica e CMV, WhatsApp, multiloja e totem ficam nos planos de cima.

| Item | Situação | Prioridade | Story | Como demonstrar hoje |
|---|---|---|---|---|
| Caixa, fechamento, offline, financeiro, DRE, estoque, compras, RH e folha | Já demonstra | | | Igual à lanchonete. Folha calculada é ponto forte: concorrente de food não tem |
| Taxa de serviço de 10% | Contorno | A | MESA-03 | O campo existe na venda, sem tela; mostrar como item "Serviço" |
| Venda para a mesa | Contorno | A | MESA-01, 02 | "Mesa 7" na observação ou no cliente da venda; não segura conta aberta |
| **Mesas, mapa do salão e comandas** | **Lacuna** | **A** | MESA-01 a 04 | |
| **Garçom no celular** | **Lacuna** | **A** | MESA (app) | |
| **Cozinha: estações, impressão por setor, KDS** | **Lacuna** | **A** | KDS-01 a 03 | |
| **Divisão de conta** | **Lacuna** | **A** | MESA-04 | |
| **NFC-e** | **Lacuna** | **A** | NFCE-00 a 08 | |
| **iFood e delivery** | **Lacuna** | **A** | DLV-01 a 05 | |
| Adicionais, combos, meio a meio | Lacuna | A | CAT-05 | |
| Ficha técnica, baixa de insumo, CMV teórico × real | Lacuna | B | CAT-06 | É o "momento uau" que o ramo espera; hoje o CMV sai só pelo DRE (compras ÷ vendas) |
| Cardápio digital com QR na mesa | Lacuna | B | MESA-05 | |
| Painel "pedidos prontos" | Lacuna | C | KDS-03 | |

**Leitura:** o restaurante é o ramo mais distante do piso. O ambiente dele serve, nesta fase, para **validação interna e para desenhar a frente de food service**, não para apresentação comercial. O roteiro do ramo mostra a retaguarda (compras, estoque, caixa, DRE, folha) e deixa o salão de fora.

## 3. Supermercado (`retail` / `supermarket`)

**Concorrentes:** Hiper (Stone), Omie PDV, MarketUP, GDOOR, SysPDV, Linx, VR, Bluesoft. Só o Hiper e o Omie tiveram funcionalidade confirmada em página própria ([Hiper](https://www.hiper.com.br): offline por até 7 dias, NF-e, NFC-e, TEF, multiloja; [Omie PDV](https://www.omie.com.br/pdv-varejo/): balança, leitor, TEF, offline). Preços: não publicados.

**Piso do mercado** (confirmado: leitor, balança integrada, NFC-e, TEF, sangria e suprimento, offline, entrada por XML, NCM/CEST/ST; **a confirmar com um lojista**: carga de balança, etiqueta de gôndola, "leve X pague Y", validade, perdas, inventário com coletor, fiado).

| Item | Situação | Prioridade | Story | Como demonstrar hoje |
|---|---|---|---|---|
| Caixa rápido com leitor, vários caixas | Já demonstra | | PDV-01, PDV-02 | |
| Offline | Já demonstra | | OFF-01 a 03 | |
| Fechamento cego, sangria, suprimento, quebra de caixa | Já demonstra | | CX-01 a 03 | |
| Entrada de mercadoria pelo XML da nota | Já demonstra | | FIS-04a, 04b | |
| Inventário cego com folha de contagem | Já demonstra | | EST | |
| Lote e validade no estoque | Já demonstra | | EST (rastreabilidade) | |
| Tabela de preço de promoção com vigência | Já demonstra | | CAT-03a | |
| Compras: solicitação, cotação, pedido, recebimento | Já demonstra | | CMP-01 a 04 | |
| Financeiro, DRE, conciliação | Já demonstra | | | |
| Fiado | Contorno | B | PDV-08 | Forma "Fiado" existe; sem limite nem bloqueio |
| Perdas e quebras | Contorno | B | CPD-02 | Ajuste de estoque com motivo; sem relatório de perdas |
| Alerta de vencimento | Contorno | B | CPD-02 | Consulta de lotes por validade |
| Produto pesado | Contorno | A | IMP-04, 05 | Produto "vendido por peso" e PLU existem; o peso é digitado |
| **NFC-e** | **Lacuna** | **A** | NFCE-00 a 08 | |
| **TEF** | **Lacuna** | **A** | PAG-03 | |
| **Etiqueta de balança (EAN-13 de peso ou preço)** | **Lacuna** | **A** | IMP-04 | |
| **Balança no caixa** | **Lacuna** | **A** | IMP-05 | |
| **Etiqueta de gôndola** | **Lacuna** | **A** | CAT-04 | |
| Carga de balança (Toledo, Filizola, Urano) | Lacuna | A | IMP-06 | |
| Tributação de varejo na NFC-e (NCM, CEST, ST, monofásico) | Lacuna | A | NFCE-01 | Regras existem para NF-e, "a confirmar" |
| Precificar na entrada da nota | Lacuna | B | CPD-01 | |
| Atacarejo e "leve X pague Y" | Lacuna | B | CAT-03b (planejada na CAT-03) | |
| Sugestão de compra por giro e curva ABC | Lacuna | B | CPD-03 | |
| Inventário rotativo | Lacuna | C | CPD-04 | |
| Multiloja com depósito central | Lacuna | C | CPD-06 | |
| Self-checkout | Lacuna | C | Nova | |

## 4. Oficina mecânica (`services` / `workshop` + `retail` / `counter`)

**Concorrentes** ([comparativo](https://hackceleration.com/pt/labs/melhor/programa-para-oficina-mecanica), preços publicados pelos fornecedores):

| Concorrente | Planos (R$/mês) | Fiscal |
|---|---|---|
| Wüst | 79,90 / 149,90 / 299,90 | NFS-e e NF-e em todos |
| WorkMotor | A partir de 97 | NF-e ou NFC-e na entrada; NFS-e no plano Web |
| Oficina Integrada | 129 / 185 / 339 / 379 | NF-e no plano 2; as três notas no plano 1 |
| Mecânica Fácil | 129,90 / 189,99 / 269,90 / 389,90 | NFS-e e NF-e a partir do Essencial |
| Ultracar | 324 / 494 | NF-e, NFS-e e NFC-e desde o Plus |
| Onmotor | 2.009 a 5.069 por ano | Notas só no plano de cima |

**Piso do mercado:** OS com orçamento e checklist de entrada; histórico do veículo e consulta por placa; envio da OS ou do orçamento por WhatsApp ou link; estoque de peças com entrada por XML; NFS-e e NF-e de peças; agenda e pátio; comissão do mecânico; financeiro com Pix ou link; app ou portal do cliente. Catálogo de peças (Fraga, PartsLink24) é diferencial de topo.

| Item | Situação | Prioridade | Story | Como demonstrar hoje |
|---|---|---|---|---|
| Orçamento com peças e serviços, PDF por e-mail | Já demonstra | | COM-01 a 03 | |
| Estoque de peças, entrada por XML, compras | Já demonstra | | | |
| NFS-e do serviço e NF-e das peças | Já demonstra, com ressalva | | FIS-03, FIS-06 | NFS-e só no provedor de Caçapava hoje; ver §7 |
| Financeiro, boleto e Pix do Inter, régua de cobrança | Já demonstra | | | Ponto forte |
| Execução por etapas com checklist | Contorno | A | EXE-01a a 03c | Projeto de serviço com modelo "Revisão": etapas e checklist. Não é OS de oficina |
| Veículo e placa | Contorno | A | OFI-01 | Placa e modelo no título do orçamento e do projeto; sem cadastro nem histórico |
| Envio por WhatsApp | Contorno | A | ATD-03a, 06a | Pelo Conecta; aprovação por link é a POR-02 |
| Garantia | Contorno | B | CAD-02a | Garantia padrão do item |
| Comissão | Contorno | B | PDV-08 | Só o percentual na formação de preço |
| Caixa do balcão (PDV) para a peça avulsa, com abertura e fechamento de caixa | Já demonstra | | PDV-01 a 07, CX-01 a 03 | Perfil Comércio junto do Serviços (DEMO-08b): loja "Balcão de peças" com o caixa 01, no mesmo estoque da oficina; a venda baixa a peça |
| Cupom não fiscal (comprovante da venda sem NFC-e) | Já demonstra | | IMP-01 | Recibo com "NÃO É DOCUMENTO FISCAL" em bobina de 58 ou 80 mm, pela impressão do navegador; modo não fiscal da loja com aceite do Proprietário e relatório de vendas sem documento fiscal. Impressão direta USB/rede (IMP-02) e envio por e-mail ou WhatsApp ainda não |
| **Orçamento no balcão (montar no caixa, imprimir ou enviar e depois receber)** | **Lacuna** | **A** | PDV-15 (pré-venda) | O caixa só tem a venda em espera (segura a venda no aparelho, sem papel nem número para o cliente); orçamento com documento é o do módulo Orçamentos, que vira serviço, não venda de balcão |
| Venda do balcão ligada ao serviço do veículo | Lacuna | B | OFI-01 | O óleo comprado no balcão para a troca de óleo sai com o cliente na venda, sem vínculo com o projeto de serviço |
| **OS de oficina: veículo, status, checklist de entrada com fotos** | **Lacuna** | **A** | OFI-01 | |
| **Cadastro de veículo e histórico por placa** | **Lacuna** | **A** | OFI-01, OFI-05 | |
| **Aprovação do orçamento por link** | **Lacuna** | **A** | POR-02 | |
| **Agenda e pátio** | **Lacuna** | **A** | OFI (frente) | |
| Horas do mecânico na OS | Lacuna | B | EXE-04a, 04b | |
| Lembrete de revisão | Lacuna | B | OFI-05 | |
| Consulta de dados do veículo pela placa | Lacuna | B | Nova | |
| NFS-e nos municípios dos clientes (padrão nacional) | Lacuna | A | Nova (ver §7) | |
| Catálogo de peças | Lacuna | C | Nova | |

### Resumo para o PO: o que a oficina tem hoje e o que falta (DEMO-08, 15/12/2026; balcão na DEMO-08b, 16/12/2026)

O mercado vende para oficina um plano com tudo, inclusive NFC-e. O que o roteiro de dados mostra, e o que não consegue mostrar:

| Necessidade da oficina | O produto cobre hoje? | Como aparece na demonstração |
|---|---|---|
| Orçamento com serviço e peça, PDF e envio por e-mail | Sim | Um orçamento por veículo, com peças e mão de obra em linhas separadas |
| **Orçamento com peça de estoque e serviço virando projeto de serviço** | **Não** (tipo da linha sai do tipo do item: mercadoria + serviço = projeto de fabricação) | Contorno: a peça entra como linha de serviço sem vínculo ao estoque; o custo da composição aponta para a peça |
| Execução por etapas com checklist | Sim, como projeto de serviço | Modelos Revisão, Reparo e Troca rápida; o mecânico marca o checklist e avança |
| **OS de oficina: veículo, placa, histórico por placa, checklist de entrada com fotos** | **Não** (frente OFI) | Placa e modelo no título do orçamento e do projeto ("ZZB1A07 — Sedã 1.6 2018 · Revisão preventiva"), placas fictícias; a busca acha |
| Baixa de peça do estoque na OS | **Não** | A peça comprada sob demanda entra no projeto; o resto do giro entra pela reposição semanal |
| Compra de peça por serviço, recebimento, custo real × orçado | Sim | Pedido nascido do serviço parado; embreagem com custo real acima do orçado |
| Financeiro, Pix, cartão, boleto do Inter e régua de cobrança | Sim, com ressalva na demonstração | Recebimento no ato; fatura mensal da frota vencida; boleto e régua não rodam no modelo |
| **NFS-e do serviço e NF-e das peças na mesma OS** | Emite as duas, mas **sem OS que as junte num passo**, e a NFS-e só atende o provedor de Caçapava | Não sai nota na demonstração desta versão (D4: o emitente de teste ainda não está ligado) |
| **NFC-e (cupom da peça no balcão)** | **Não** (frente NFCE) | Fora |
| Caixa do balcão: peça avulsa (óleo, filtro, palheta, lâmpada, aditivo, fluido de freio) com Pix, cartão e dinheiro, abertura e fechamento de caixa | Sim (DEMO-08b, perfil Comércio junto) | De 8 a 16 vendas avulsas por dia útil (5 a 8 no sábado), mais o óleo de 1 em 3 trocas de óleo de cliente pessoa, comprado no balcão; a venda baixa o estoque e o caixa fecha com contagem |
| Cupom não fiscal do balcão | Sim (IMP-01) | Loja em modo não fiscal; o recibo sai pela impressão do navegador com "NÃO É DOCUMENTO FISCAL" |
| **Orçamento montado no balcão** | **Não** (PDV-15, pré-venda) | Fora; o orçamento da demonstração é o do serviço |
| Aprovação do orçamento por link, agenda e pátio, lembrete de revisão | **Não** | Fora |
| Comissão do mecânico, horas do mecânico na OS | **Não** (contorno: despesa mensal) | Despesa mensal "folha e comissão" |

**Leitura:** a oficina se demonstra hoje como "prestador de serviço com peças e balcão": orçamento, execução por etapas, caixa do balcão com cupom não fiscal, nota de serviço e de peças, financeiro. O que identifica o ramo (veículo, placa, checklist de entrada) depende da frente OFI; o orçamento no balcão, da pré-venda (PDV-15).

## 5. Loja com e-commerce e marketplaces (`retail` / `counter` + `ecommerce`)

**Concorrentes:**

| Concorrente | Planos (R$/mês) | Fonte |
|---|---|---|
| Bling | Cobalto 60; Titânio 120; Diamante 650; Elite a partir de 1.250. Limite por pedidos de marketplace; NF-e e NFC-e ilimitadas; conciliação e DRE a partir do Titânio | [bling.com.br/planos-e-precos](https://www.bling.com.br/planos-e-precos) |
| Olist/Tiny (comparativo) | Avance 59; Construa 159; Impulsione 349; Domine 849 | [comparativo](https://gosmarter.com.br/tiny-erp-para-e-commerce/) |
| Omie | ERP a partir de 339; Multivarejo a partir de 468, por faixa de faturamento | [omie.com.br/precos](https://www.omie.com.br/precos/index.md) |
| Conta Azul | 159,90 a 799,90 | [contaazul.com/planos](https://contaazul.com/planos/) |

Há divergência entre a página do Bling e um comparativo de maio/2026 (nomes e preços de planos); valeu a página oficial.

**Piso do mercado:** entrada de R$ 55 a 60 com nota incluída; produto com variações e kits; pedidos de Mercado Livre, Shopee e Amazon importados, com estoque sincronizado e tarifas; NF-e e NFC-e; PDV; conciliação e DRE acima do básico; separação, conferência e etiqueta de envio.

| Item | Situação | Prioridade | Story | Como demonstrar hoje |
|---|---|---|---|---|
| Produto com variações e kits | Já demonstra | | CAT-01, CAT-09 | |
| Balcão (PDV), troca e devolução | Já demonstra | | | |
| Pedido de venda, separação, envio, entrega, NF-e | Já demonstra | | VND-02a, 02b | |
| Pix e boleto do Inter no pedido | Já demonstra | | VND-02a, BNK | |
| Mercado Livre: conectar, importar e vincular anúncios, pedidos, estoque e preço, nota enviada, etiqueta, tarifas e repasses, reclamações e devoluções | Já demonstra | | MKT-01a a 01i | Mais fundo que o piso: repasse conciliado e reclamação dentro do ERP |
| Publicar anúncio com prévia de "quanto sobra" | Já demonstra | | MKT-06a a 06d | Diferencial: margem antes de publicar |
| Preço por canal com preço mínimo | Já demonstra | | CAT-03a, PRC-04 | |
| Financeiro, DRE, conciliação bancária | Já demonstra | | | No Bling, só a partir do segundo plano |
| Funil comercial | Contorno | C | COM-08 | Não é CRM completo |
| Publicar com variações, editar, lote | Contorno | B | MKT-06e a 06i | Em andamento |
| **NFC-e no balcão** | **Lacuna** | **A** | NFCE-00 a 08 | |
| **Shopee e Amazon** | **Lacuna** | **A** | MKT-02, MKT-03 | |
| Magalu | Lacuna | B | MKT-04 | |
| Etiqueta de frete fora do Mercado Livre (Correios, Melhor Envio) | Lacuna | B | Nova | |
| Loja virtual própria | Lacuna | B | ECM-01 a 06 | |
| Nuvemshop, Tray, Loja Integrada | Lacuna | B | ECM-07 | |
| TEF e Pix dinâmico no balcão | Lacuna | B | PAG-02, PAG-03 | |
| Cupom e fidelidade | Lacuna | C | FID-01, 02 | |

**Leitura:** com o Mercado Livre completo, a loja é o ramo de varejo mais pronto. O título "com e-commerce" ainda não se sustenta: não há loja virtual nem integração com plataforma. O roteiro diz "balcão e Mercado Livre".

## 6. Indústria sob encomenda (`factory`)

**Concorrentes** ([comparativo](https://hackceleration.com/pt/labs/melhor/erp-para-pequenas-industrias)): Nomus (Start Industrial a partir de R$ 590; ERP Industrial a partir de R$ 1.290; preços de terceiros), Omie com PCP ([página](https://www.omie.com.br/segmentos/sistema-erp-industria/index.md)), Bling (ordem de produção a partir do Titânio, R$ 120), Sankhya e TOTVS (sob consulta).

**Piso do mercado:** estrutura de produto; ordem de produção a partir do pedido, com apontamento; compras sugeridas pelo consumo ou MRP; estoque com lote; custo com mão de obra e gastos gerais; Bloco K e NF-e; financeiro integrado; industrialização por encomenda. Não apareceram em nenhum ERP de pequena indústria pesquisado: configurador, custo real × orçado por projeto, capacidade com Gantt e cronograma.

| Item | Situação | Prioridade | Story | Como demonstrar hoje |
|---|---|---|---|---|
| Orçamento técnico e configurador de produto | Já demonstra | | COM-01 a 07, CFG | **Acima do piso** |
| Estrutura de produto e roteiro | Já demonstra | | ENG-01 a 03, CFG-05b, CFG-06 | |
| OS, Kanban, apontamento no app do operador, Painel da TV | Já demonstra | | PRD-01 a 03b | |
| Capacidade, Gantt e ocupação | Já demonstra | | PLN-01 a 04 | **Acima do piso** |
| Custo real × orçado por OS e por projeto | Já demonstra | | PRD-04, DSH-02, EXE-07 | **Acima do piso; é o momento uau** |
| Compras, qualidade, expedição com romaneio | Já demonstra | | CMP, PRD-05, PRD-06b | |
| Instalação terceirizada com NFS-e | Já demonstra | | COM-06, FIS-06 | |
| NF-e, financeiro, RH e folha | Já demonstra | | | |
| Falta de material | Contorno | A | EST-02 | Reserva, disponível e aviso de falta; não sugere a compra |
| Contrato assinado | Contorno | B | SIG | Data digitada e PDF anexado |
| **MRP ou compra sugerida pela estrutura** | **Lacuna** | **A** | Nova | Todo ERP industrial tem |
| **Bloco K** | **Lacuna (a confirmar)** | **A** | Nova | Não encontrado no código nem no backlog; confirmar com a contadora quem do público-alvo é obrigado |
| Portal do cliente | Lacuna | B | POR-01a a 02 | |
| Assinatura digital | Lacuna | B | SIG-00 a 25 | |
| Industrialização por encomenda (remessa e retorno) | Lacuna (a confirmar) | B | Nova | |

## 7. Fiscal: "dá para ter um certificado só nosso para todos os clientes?"

**Não.** E nenhum concorrente faz isso.

### Por quê

- A NF-e e a NFC-e são **assinadas** com certificado ICP-Brasil (A1 ou A3) que contenha o CNPJ de um estabelecimento **da própria empresa emitente**. A regra é pelo CNPJ-base (os 8 primeiros dígitos): o certificado da matriz assina pela filial, mas não por outra empresa ([Manual de Orientação do Contribuinte, visão geral](https://moc.sped.fazenda.pr.gov.br/NFe_NFCe/VisaoGeral.html)).
- Assinar com certificado de outra raiz devolve a **rejeição 213**, "CNPJ-base do emitente difere do CNPJ-base do certificado digital" ([Omie](https://ajuda.omie.com.br/pt-BR/articles/6601419-213-rejeicao-cnpj-base-do-autor-difere-do-cnpj-base-do-certificado-digital), [Senior](https://suporte.senior.com.br/hc/pt-br/articles/35891759771924-ERP-MEGA-Rejei%C3%A7%C3%A3o-NF-e-CNPJ-Base-do-Emitente-difere-do-CNPJ-Base-do-Certificado-Digital)).
- O manual separa o certificado de **assinatura** (do emitente) do certificado de **transmissão** (de quem envia). É o de transmissão que pode ser de uma software house. A assinatura, nunca. Na prática, as APIs fiscais para várias empresas pedem o A1 de cada uma ([Focus NFe](https://focusnfe.com.br/guides/configurando-empresa/), [NFE.io](https://nfe.io/docs/documentacao/gerenciamento-empresas/api-certificados/)).
- Para a **NFC-e** ainda há, por empresa e por estado: o **credenciamento** como emissor na SEFAZ e o **CSC** (Código de Segurança do Contribuinte), que a empresa gera no portal da SEFAZ do estado e que entra no QR Code do cupom. Há um par para homologação e outro para produção; trocar um pelo outro dá a rejeição 464 ([NFE.io](https://nfe.io/blog/nota-fiscal/csc-sefaz-o-que-e-o-codigo-de-seguranca-do-contribuinte/), [Focus NFe](https://focusnfe.com.br/blog/o-que-e-token-csc/), [TOTVS](https://tdn.totvs.com/display/TVSPLC/Configurar+NFC-e)). O caminho na tela muda de estado para estado, e não há API pública para gerar o CSC.

### Como o mercado vende "plano com tudo, inclusive cupom fiscal"

O que vem "incluso" é a **emissão**, não o certificado.

| Concorrente | O que faz |
|---|---|
| Bling | NF-e e NFC-e ilimitadas no plano. Certificado A1 vendido dentro do sistema, em parceria com a **Certisign** (promoção de R$ 149 em fev/2026) ([blog](https://blog.bling.com.br/certificado-digital-por-r-149-no-bling/)) |
| Omie | "Certificado Digital Automático": contrata pelo sistema, cobrança na fatura, renovação preparada 40 dias antes ([página](https://www.omie.com.br/certificado-digital/)) |
| NFE.io | Desconto no certificado em parceria com a **Valid** ([blog](https://nfe.io/blog/nota-fiscal/certificado-digital-desconto/)) |
| Bsoft | Plano de 100 notas por R$ 129 **com certificado incluso**; plano menor sem ([página](https://bsoft.com.br/adquirir-nfe-pratico)) |
| Conta Azul | Diretório de parceiros que emitem certificado ([página](https://contaazul.com/encontre-contador/servicos/certificado-digital/)) |
| Consumer, Saipos | Emissão no plano; o certificado é do cliente (a Saipos só explica A1 e A3) |

Não achamos nenhum concorrente que **gere o CSC pelo cliente**; o que existe é passo a passo por estado.

### O que isso significa para o BemAqui

Para vender "plano com tudo", o produto precisa de quatro coisas (candidatas, sem story ainda):

1. **Assistente fiscal de primeira emissão:** envio do A1 da empresa (já existe na tela do certificado), credenciamento e CSC com passo a passo **por estado**, e uma nota de teste em homologação antes de ligar a produção.
2. **Parceria com uma autoridade certificadora:** A1 com desconto ou incluso no plano anual, pedido de dentro do sistema, aviso de vencimento. Decisão comercial do PO.
3. **Emissão no preço do plano**, ilimitada ou por franquia (o EmissorFiscal já é nosso; o custo é de infraestrutura).
4. **NFC-e** (NFCE-00 a 08), sem a qual não há cupom fiscal.

### O caso da oficina: duas notas na mesma OS

- A **mão de obra** sai em **NFS-e** (ISS, municipal). As **peças aplicadas** saem em **NF-e ou NFC-e** (ICMS, estadual). Se o cliente traz a peça, basta a NFS-e ([consultoria fiscal, não oficial](https://actana.com.br/emissao-de-nota-fiscal-para-oficina-mecanica)).
- O sistema já emite as duas (NF-e e NFS-e pelo EmissorFiscal). Falta a OS de oficina que separe peças e serviços e ofereça as duas notas num passo só (frente OFI).
- **NFS-e nacional:** a adesão dos municípios ao padrão nacional é obrigatória desde 01/01/2026 (LC 214/2025) ([Fenacon](https://fenacon.org.br/reforma-tributaria/nota-fiscal-de-servico-eletronica-nfs-e-sera-obrigatoria-a-partir-de-janeiro-de-2026/)). Algumas capitais mantêm sistema próprio; São Paulo é um caso ([EY](https://www.ey.com/content/dam/ey-unified-site/ey-com/pt-br/campaigns/reforma-tributaria/documents/ey-serie-reforma-tributaria-layouts-da-nfs-e-2026.pdf)). Hoje a nossa NFS-e atende o provedor de Caçapava; vender para oficinas de outras cidades pede o **padrão nacional** no EmissorFiscal. É lacuna de prioridade A para o perfil Serviços inteiro.
- Na maioria das prefeituras a NFS-e também exige o e-CNPJ da empresa ([Focus NFe](https://focusnfe.com.br/guides/configurando-empresa/)).

### O que mais mexe em 2026 (para a frente NFC-e)

- **São Paulo:** o SAT acabou. Emissão de CF-e-SAT vedada desde 01/01/2026; só NFC-e ([SEFAZ-SP](https://legislacao.fazenda.sp.gov.br/Paginas/RC32314_2025.aspx), [TecnoSpeed](https://blog.tecnospeed.com.br/sat-nfce/)).
- **Pagamento eletrônico amarrado à NFC-e:** há regras estaduais (GO, RS, MT, CE, PB) e uma nota técnica nacional para 2026 ([TecnoSpeed](https://blog.tecnospeed.com.br/integracao-tef-com-a-nfc-e/)). As fontes divergem sobre prazos; confirmar com a contadora antes da PAG-03.
- **Reforma tributária:** campos de IBS e CBS na NF-e e na NFC-e; para o Simples e o MEI, a partir de 04/01/2027 ([Contábeis](https://www.contabeis.com.br/noticias/73958/reforma-tributaria-nota-tecnica-traz-prazos-e-novidades-na-nf-e-e-nfc-e/)). Há notícia de suspensão em 2026 que não confirmamos.

### E nos ambientes de demonstração?

A homologação da SEFAZ também exige **CNPJ real e certificado válido**. Empresa fictícia com CNPJ inventado não emite nem em homologação. Por isso os 12 tenants emitem em homologação pelo **emitente de teste** já cadastrado no EmissorFiscal, e a nota sai com a razão social dele e o aviso "sem valor fiscal", não com o nome da empresa fictícia. Está na ADR 0063 §3 e é a pergunta D4.

## 8. Candidatas a story (para o PO priorizar; nenhuma vira story agora)

| # | Candidata | Ramos | Prioridade | Já existe no backlog? |
|---|---|---|---|---|
| 1 | NFC-e ponta a ponta | Lanchonete, restaurante, supermercado, loja, oficina | A | NFCE-00 a 08 |
| 2 | Assistente fiscal de primeira emissão (A1, credenciamento e CSC por estado) e parceria com autoridade certificadora | Todos | A | Nova |
| 3 | NFS-e no padrão nacional | Oficina e todo o perfil Serviços | A | Nova (EmissorFiscal) |
| 4 | TEF e Pix dinâmico no caixa | Varejo inteiro | A | PAG-02, PAG-03 |
| 5 | Balança: etiqueta EAN-13, balança no caixa e carga | Supermercado | A | IMP-04, 05, 06 |
| 6 | Etiqueta de gôndola | Supermercado, loja | A | CAT-04 |
| 7 | Adicionais, combos e meio a meio | Lanchonete, restaurante | A | CAT-05 |
| 8 | Cozinha: impressão por setor e KDS | Lanchonete, restaurante | A | KDS-01 a 03 |
| 9 | Mesas, comandas, garçom e divisão de conta | Restaurante | A | MESA-01 a 05 |
| 10 | iFood e delivery próprio | Lanchonete, restaurante | A | DLV-01 a 05 |
| 11 | OS de oficina com veículo, placa, checklist com fotos e histórico | Oficina | A | OFI-01 a 05 |
| 12 | Aprovação de orçamento por link | Oficina, indústria | A | POR-02 |
| 12a | Orçamento no balcão: pré-venda montada no caixa, com número para o cliente, recebida depois (DEMO-08b) | Oficina, loja | A | PDV-15 |
| 13 | Shopee e Amazon | Loja | A | MKT-02, MKT-03 |
| 14 | MRP (compra sugerida pela estrutura) | Indústria | A | Nova |
| 15 | Bloco K | Indústria | A (a confirmar) | Nova |
| 16 | Ficha técnica e CMV | Lanchonete, restaurante | B | CAT-06 |
| 17 | Margem real por venda e relatórios de venda | Varejo inteiro | B | PDV-09, PDV-10 |
| 18 | Perdas, validade e sugestão de compra | Supermercado | B | CPD-01, 02, 03 |
| 19 | Fiado com limite e comissão | Supermercado, oficina, loja | B | PDV-08 |
| 20 | Loja virtual e integração com plataformas | Loja | B | ECM-01 a 07 |
| 21 | Etiqueta de frete (Correios, Melhor Envio) | Loja | B | Nova |
| 22 | Agenda e pátio; consulta de veículo pela placa | Oficina | B | Nova (parte na OFI) |
| 23 | Pacotes de dados iniciais para `supermarket`, `counter` e `workshop`, e termos por perfil | Todos os não fábrica | B | PERF-10 a 19 |
| 24 | Cupom, fidelidade, robô de WhatsApp, self-checkout, catálogo de peças | Vários | C | FID-01, 02, DLV-05; resto nova |

## 9. Achados no uso das demos (17/12/2026)

Anotados quando o PO abriu as vitrines. Entram no levantamento por ramo, que só começa depois que o PO validar cada demo (decisão de 16/12/2026).

| Ramo | Achado | Prioridade sugerida |
|---|---|---|
| Todos com PDV | O `caixa@` abre `/pdv`, toca em "Registrar este aparelho" e vê "Não foi possível carregar as lojas. Você não tem acesso". Registrar exige `pos.manage_devices` (dono ou gerente). A tela deveria dizer "Peça ao dono ou ao gerente para registrar este aparelho". | A |
| Todos com PDV (vitrine) | O registro mostra "O caixa 01 já tem um aparelho (Caixa 01 (DEMO)). Trocar?" sem avisar que é o aparelho simulado pelo roteiro. Trocar é seguro (o histórico fica e a vitrine volta às 3h), mas assusta quem apresenta. A vitrine perde o registro às 3h: antes de cada apresentação o dono registra de novo. | B |
| Oficina | Orçamento montado no PDV (pré-venda) não existe. | A |
| Oficina | Cupom não fiscal existe (IMP-01); impressão direta (IMP-02) e envio do cupom por e-mail ou WhatsApp não existem. | B |
| Oficina | Placa e cadastro de veículo não existem (ver seção 4). | A |
