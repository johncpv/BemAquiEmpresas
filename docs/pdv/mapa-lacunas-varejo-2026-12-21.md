# Mapa de lacunas do varejo: o que falta para competir (21/12/2026)

Parte do [plano do PDV](README.md). Pedido do PO em 21/12/2026: mapear o que falta para entrar competindo em **supermercado e nos ramos derivados** (mercearia e minimercado, açougue e padaria, loja, lanchonete e restaurante), escrever as stories das lacunas e separar o que já dá para operar, o que é correção e o que é funcionalidade nova.

**Este documento é só planejamento.** Nenhum código foi alterado. As stories estão em [05-backlog.md, "Lacunas para competir"](05-backlog.md#lacunas-para-competir-planejado-em-21122026), todas **planejadas, não iniciadas**.

Ele continua três levantamentos anteriores e não os repete: o [benchmark de novembro](00-benchmark-mercado.md) (38 requisitos mínimos e a matriz de paridade), as [lacunas por ramo de 14/12](../demo/01-lacunas-por-ramo.md) e a [revisão do caixa de 20/12](revisao-pdv-varejo-2026-12-20.md).

## Como ler

- **Padrão do mercado:** "Sim" quando a função aparece nos sistemas de frente de caixa e retaguarda mais usados no ramo; "Parte" quando só os maiores têm; "Não" quando é raro.
- **Marca de confiança**, como no benchmark: **[V-n]** conferido nesta pesquisa, com a fonte numerada no fim; **[C]** prática corrente do ramo que conheço, mas não confirmei em página de fornecedor nesta rodada. **Item [C] precisa ser confirmado com um lojista antes de virar material de venda.**
- **O que temos:** vale o código da `main` em 21/12/2026 (b19cd924), não as marcações do backlog, que estão atrasadas em alguns pontos (a CAT-03a, por exemplo, está no código e aparece como `[ ]` no backlog geral).
- **Impacto:** **Bloqueia a venda** (sem isso o lojista do ramo não compra ou não pode operar dentro da lei), **Perde negócio** (a maioria dos concorrentes tem; perde-se na comparação) ou **Diferencial** (poucos têm).
- **Prioridade das stories:** **P0** é necessário para o primeiro mercado real operar; **P1** é o necessário para competir; **P2** é diferencial.

## 1. Resumo

O que o produto já tem é a parte difícil de copiar: caixa que funciona sem internet, fechamento cego com quebra por forma, supervisor conferido no servidor, entrada pela nota do fornecedor, estoque com lote e inventário, e o financeiro inteiro (contas, fluxo, DRE, conciliação). O que falta é o que o lojista de mercado olha primeiro:

1. **Cupom fiscal (NFC-e) saindo do caixa.** O EmissorFiscal já emite NFC-e em produção desde 13/12/2026. Falta ligar a venda do caixa a ele (NFCE-01, NFCE-02 e as que vêm junto). É a lacuna que segura cinco dos seis ramos.
2. **Balança.** O produto pesável e o PLU existem; o peso é digitado. Falta ler a etiqueta da balança, ler o peso da balança do caixa e mandar a carga de produtos para a balança.
3. **Cartão e Pix integrados.** Hoje a maquininha é externa e o Pix é conferido pelo operador. Dá para operar assim, e é como boa parte do pequeno varejo opera, mas todo concorrente anuncia TEF e Pix com confirmação automática.
4. **Impressão direta e gaveta.** O cupom sai pela impressão do navegador. Mercado precisa de impressão térmica direta, corte e gaveta abrindo sozinha.
5. **Promoção de mercado.** Tabela de promoção com vigência existe; "leve 3 pague 2", preço de atacado por quantidade e clube por CPF não.

Contagem: **17 stories novas** e **15 stories que já existiam** com critério de aceite curto, agora detalhadas; as demais stories de varejo em aberto foram só priorizadas. P0: 16 stories (com as duas correções em andamento, PDV-18 e PDV-19). P1: 36. P2: 22.

## 2. Benchmark: quem define o padrão

Pesquisa na web em 21/12/2026, somada às pesquisas de 15/11 e 14/12. Preço de supermercado quase ninguém publica; a comparação é de função.

| Faixa | Sistemas de referência | O que marca o padrão |
|---|---|---|
| Grandes redes | TOTVS (linha Consinco), Bluesoft, RP Info, Sysmo, Linx | Tudo da lista abaixo, mais WMS, centro de distribuição, pricing por concorrência, self-checkout, etiqueta eletrônica. A TOTVS diz atender 61% das maiores redes do ranking da associação do setor (dado do próprio fornecedor) [V-17] |
| Pequeno e médio | VR Software, SysPDV, GDOOR, Linear, Alterdata Shop, Hiper | Frente de caixa em Windows com TEF, balança de checkout, etiqueta de balança, carga de balança, oferta por quantidade, convênio, inventário com coletor, SPED. Offline por dias [V-1][V-4] |
| Nuvem | Omie PDV, Bling, MarketUP, Hiper | NFC-e, TEF, Pix, balança, carga de balança, estoque e financeiro integrados; menos fundo em promoção e em loja com muitos caixas [V-1][V-2][V-3] |
| Maquininha com sistema | Mercado Pago Point, Stone, PagBank | Venda, estoque simples e balança ligada à maquininha para hortifrúti e mercearia [V-15] |

O que a pesquisa confirmou em fonte:

- **Balança.** A carga de produtos sai em arquivo no formato de cada fabricante (Toledo MGV, Filizola, Urano), e o código do produto na balança é só numérico [V-2][V-4]. A etiqueta impressa pela balança é um EAN-13 que começa com um dígito de controle (o 2 é o reservado pela GS1 para uso interno da loja e peso variável), seguido do código do produto, do preço total **ou** do peso, e do dígito verificador. Exemplo de um fornecedor: `2 000001 00760 0`, em que `000001` é o produto e `00760` é R$ 7,60. O caixa precisa saber qual dos dois a balança imprime (código e preço, com 2 casas, ou código e peso, com 3 casas) e quantos dígitos tem o código [V-4][V-14]. A balança de checkout fala por serial; os cadastros de sistemas de gestão listam os protocolos Prt1 e Prt2 para Toledo e Filizola [V-13].
- **Cartão.** TEF integrado é anunciado como padrão: o caixa manda o valor ao pinpad, não há digitação e a conciliação é automática [V-7][V-8]. Um caminho mais novo é a maquininha integrada pela nuvem (o caixa manda a cobrança para a maquininha e recebe o resultado), sem pinpad nem programa instalado [V-1]. Toda integração de TEF passa por **homologação** com o fornecedor, com roteiro de testes [V-9].
- **Pagamento amarrado à nota.** Cinco estados já têm norma que obriga a vincular o pagamento eletrônico à NFC-e (MT, RS, PB, CE e GO, com cronogramas diferentes); MEI fica fora [V-5]. As datas por porte e atividade precisam ser conferidas na norma de cada estado.
- **Fiscal.** O SAT (SP) e o MFE (CE) acabaram em 01/01/2026; o documento do varejo é a NFC-e [V-6]. Santa Catarina tem regra própria de programa aplicativo fiscal, que um concorrente lista como item à parte [V-1]. Empresa do Simples é, em regra, dispensada da EFD ICMS/IPI (confirmado para SP), com exceções por estado e por sublimite [V-10].
- **Preço.** Preço diferenciado por quantidade (atacarejo) é tratado como função do sistema de gestão [V-11]. Clube de desconto em que o cliente informa o CPF no caixa e leva o preço menor é prática comum de rede e já chega a mercado de bairro [V-12].
- **Offline.** Sete dias vendendo sem internet continua sendo o número a bater [V-1].

O que **não** consegui confirmar em página de fornecedor e fica como [C]: "leve X pague Y" como função nomeada, restrição de venda por idade e por horário no caixa, sugestão de compra por giro, coletor de inventário, etiqueta de gôndola. São rotina conhecida de mercado, mas confirme com um lojista.

## 3. Mapa por área

### 3.1 Balança

| Função | Padrão | O que temos | Lacuna | Impacto |
|---|---|---|---|---|
| Produto vendido por peso, com 3 casas | Sim | Produto "pesável" com PLU; o caixa aceita quantidade fracionada (CAT-01, PDV-02) | — | — |
| Ler a etiqueta da balança no caixa (EAN-13 com preço ou peso embutido) [V-4] | Sim | Nada: o código iniciado em 2 é procurado como código de barras comum e não acha | **IMP-04** | **Bloqueia a venda** em mercado com açougue, frios, padaria ou hortifrúti |
| Balança de checkout ligada ao caixa (serial ou USB) [V-13][V-15] | Sim | Peso digitado pelo operador | **IMP-05** | **Bloqueia a venda** onde se pesa no caixa; digitar peso abre porta para erro e fraude |
| Carga de produtos e preços para a balança etiquetadora (Toledo, Filizola, Urano) [V-2][V-4] | Sim | Nada. Contorno: cadastrar os produtos no programa do fabricante da balança, à mão | **IMP-06** | Perde negócio (o contorno funciona, mas o preço fica em dois lugares) |
| Tara por produto ou por embalagem | Sim [C] | Nada | IMP-05 (CA de tara) | Perde negócio |
| Etiqueta com validade, ingredientes e tabela nutricional na balança | Parte [C] | Nada | IMP-06 (campos opcionais da carga) | Diferencial no pequeno; exigido em padaria e rotisseria |
| Açougue: peça inteira vira cortes, com rendimento e quebra | Parte [C] | Ajuste de estoque manual | **CPD-08** (nova) | Diferencial |

### 3.2 Pagamento

| Função | Padrão | O que temos | Lacuna | Impacto |
|---|---|---|---|---|
| Dinheiro com troco, várias formas na mesma venda | Sim | Sim (PDV-03) | — | — |
| Cartão de crédito e débito com maquininha externa | Sim (é o piso do pequeno) | Sim: valor digitado na maquininha, bandeira e NSU opcionais no caixa, recebível por adquirente com taxa e prazo (PDV-03, PAG-01, CX-03) | — | **Dá para operar já** |
| Vale-alimentação e vale-refeição | Sim | Cadastrável como forma de pagamento com adquirente próprio; sem integração | Entra pelo TEF (PAG-03) ou pela maquininha integrada (PAG-08) | Perde negócio |
| Cartão integrado: o caixa manda o valor, a máquina devolve o resultado [V-7][V-8] | Sim | A porta existe (`PaymentTerminal`, estados `Pending`/`Unknown`, tipo de integração gravado na venda); nenhum adaptador | **PAG-08** (nova, maquininha pela nuvem) e **PAG-03** (TEF com pinpad) | **Perde negócio**; **bloqueia** em UF que exige pagamento vinculado à nota [V-5] |
| Pix com QR dinâmico e confirmação automática | Sim | Pix conferido pelo operador e batido no fechamento; cobrança Pix do banco já integrada só no pedido de venda (VND-02a) | **PAG-02** | Perde negócio (fila e risco de comprovante falso) |
| Conciliação de cartão: taxa prevista × cobrada | Sim nos médios | Título por adquirente, bandeira e vencimento; um depósito baixa vários títulos (CX-03) | **PAG-05** | Perde negócio |
| Fiado com limite e bloqueio | Sim | Forma "Fiado" gera título contra o cliente; sem limite nem bloqueio | **PDV-08** | Perde negócio (mercearia e mercado de bairro) |
| Convênio (empresa conveniada, fatura mensal) | Sim [C] | Nada | **PAG-09** (nova) | Perde negócio |
| Crediário próprio com parcelas e carnê | Sim em loja [C] | Nada | **PAG-09** (nova) | Perde negócio em loja; raro em mercado |
| Pagamento amarrado à NFC-e (credenciadora, bandeira, autorização) [V-5] | Sim onde a UF exige | Campo `tPag` e CNPJ do adquirente no cadastro da forma | **NFCE-10** (nova) | Bloqueia em MT, RS, PB, CE e GO conforme o cronograma de cada um |
| Link de pagamento | Parte | Nada | PAG-06 | Diferencial no mercado |

### 3.3 Fiscal

| Função | Padrão | O que temos | Lacuna | Impacto |
|---|---|---|---|---|
| NFC-e emitida no caixa | Sim | EmissorFiscal emite NFC-e (em produção desde 13/12/2026). No ERP: modo fiscal por loja (`Nfce` ou só cupom não fiscal), cupom não fiscal com aceite do Proprietário e relatório de vendas sem documento fiscal. **A venda do caixa ainda não chama o Emissor** | **NFCE-01, NFCE-02** | **Bloqueia a venda** |
| Primeira emissão: certificado, credenciamento e CSC por estado | Sim (passo a passo; ninguém faz pelo cliente) | Envio do A1 pela tela | **NFCE-09** (nova) | Bloqueia a implantação |
| Contingência com a SEFAZ fora do ar | Sim | No Emissor (lacuna 41 de lá); o caixa não trata | **NFCE-08** | Bloqueia a venda (caixa parado em dia de SEFAZ instável) |
| NFC-e com a loja sem internet [V-1] | Sim | O caixa vende sem internet; não emite nota sem internet | **NFCE-04** (épico, servidor de assinatura na loja) | Perde negócio. Até lá: internet de reserva na loja (seção 6) |
| Cancelamento e devolução fiscal | Sim | Cancelamento e devolução da venda (PDV-04, PDV-06), sem o lado fiscal | **NFCE-03** | Bloqueia a venda |
| Tributos aproximados no cupom (Lei 12.741) | Sim | Nada | **NFCE-06** | Bloqueia (obrigação legal) |
| Tributação de varejo: NCM, CEST, substituição tributária, monofásico | Sim | NCM e CEST no item; regras por operação para a NF-e, "a confirmar" | **NFCE-01** | Bloqueia a venda |
| IBS e CBS na NFC-e (Simples: janeiro de 2027) | Sim | Nada no caminho da NFC-e | **NFCE-05** | Bloqueia se a data se confirmar (QC-04) |
| NF-e de entrada por XML | Sim | Sim (FIS-04a, FIS-04b), com estoque e contas a pagar | — | — |
| NF-e modelo 55 no balcão para cliente com CNPJ | Sim | NF-e pelo pedido de venda; não pelo caixa | PDV-14 | Perde negócio |
| Pacote do mês para a contabilidade (XMLs e resumo) [V-3] | Sim | XML nota a nota; sem pacote nem envio | **NFCE-11** (nova) | **Bloqueia a operação** (a contadora pede todo mês) |
| SPED (EFD ICMS/IPI e Contribuições) | Sim nos médios e grandes | Nada | **NFCE-12** (nova, épico) | Perde negócio em cliente fora do Simples; no Simples é dispensado em regra [V-10] |
| SAT e MFE | Não se aplica mais [V-6] | — | **Não fazer.** Registrado aqui para não voltar à pauta | — |
| Filial com CNPJ próprio | Sim | Lojas num só CNPJ | NFCE-07 | Perde negócio em rede |

### 3.4 Preço e promoção

| Função | Padrão | O que temos | Lacuna | Impacto |
|---|---|---|---|---|
| Tabela de preço por loja e canal, promoção com vigência | Sim | Sim (CAT-03a): tabela de promoção com data de início e fim, resolvedor de preço | — | **Dá para operar já** (oferta da semana) |
| Preço por quantidade (atacarejo: "a partir de 6, R$ 4,49") [V-11] | Sim | A tabela já guarda quantidade mínima por linha, mas tudo usa só a faixa 1 | **CAT-03b** | Perde negócio |
| "Leve 3 pague 2", "2 por R$ 10", desconto na segunda unidade [C] | Sim | Nada | **CAT-03b** | Perde negócio |
| Clube de desconto por CPF [V-12] | Parte (rede sim; bairro começando) | CPF na venda, cifrado | **FID-03** (nova) | Perde negócio |
| Precificar na entrada da nota | Sim | Sugestão de preço pela formação de preço (PRC, CAT-08), fora do fluxo da nota | **CPD-01** | Perde negócio |
| Remarcação em lote | Sim | Nada | CAT-03b | Perde negócio |
| Cupom de desconto, pontos e cashback | Parte | Nada | FID-01, FID-02 | Diferencial |

### 3.5 Estoque e compras

| Função | Padrão | O que temos | Lacuna | Impacto |
|---|---|---|---|---|
| Entrada por XML com de-para e custo | Sim | Sim | — | — |
| Pedido de compra, cotação, recebimento | Sim | Sim (CMP-01 a 04); cotação é ponto acima do mercado | — | — |
| Sugestão de compra | Sim | Solicitação automática pelo estoque mínimo (rotina diária) | Por giro, cobertura e curva ABC: **CPD-03** | Perde negócio |
| Inventário e balanço | Sim | Inventário cego por local, com folha de contagem (EST-05) | — | **Dá para operar já** |
| Inventário com coletor ou celular lendo o código [C] | Sim | Digitação na tela | **CPD-07** (nova) | Perde negócio (contar 8 mil itens digitando não é viável) |
| Inventário rotativo, sem fechar a loja | Sim | Nada | CPD-04 | Diferencial no pequeno |
| Perdas e quebras com motivo e relatório | Sim | Ajuste de estoque com motivo e aprovação (EST-01b); sem relatório de perdas | **CPD-02** | Perde negócio |
| Validade e lote; alerta de vencimento | Sim | Lote com validade e rastreabilidade (EST-04); consulta, sem alerta | **CPD-02** | Perde negócio |
| Venda sem saldo sem travar o caixa | Sim | Sim (PDV-05), com tela de divergências | — | Ponto forte |
| Transferência entre lojas e depósito central | Sim em rede | Transferência entre locais | CPD-06 | Perde negócio em rede |

### 3.6 Rotina da loja

| Função | Padrão | O que temos | Lacuna | Impacto |
|---|---|---|---|---|
| Abertura, sangria, suprimento, fechamento cego | Sim | Sim (CX-01 a CX-04) | — | Ponto forte |
| Turno: fechar o caixa de quem foi embora | Sim | Em correção | **PDV-18** (outra frente, em andamento) | **Correção prioritária** |
| Cancelar o cupom inteiro com senha do fiscal | Sim | Descarta sem pedir supervisor | **PDV-19** (outra frente, em andamento) | **Correção prioritária** |
| Registrar o aparelho: quem não pode recebe uma mensagem que não ajuda | — | Achado das demos de 17/12 | **PDV-20** (nova) | **Correção prioritária** |
| Impressão térmica direta, corte e gaveta | Sim | Impressão pelo navegador; sem gaveta | **IMP-02** | **Bloqueia a operação** de mercado |
| Consulta de preço no caixa e terminal de consulta [V-4] | Sim | Nada | **PDV-21** (nova) | Perde negócio |
| Etiqueta de gôndola [C] | Sim | Base de etiqueta do Patrimônio; nada de preço | **CAT-04** | Perde negócio (afixar preço é obrigação; hoje seria feito fora) |
| Troca e devolução com vale | Sim | Sim (PDV-06) | — | — |
| Sangria feita pelo supervisor; recontar no caixa; teto conferido no servidor | Sim | Aviso ao operador; recontagem só pela retaguarda; teto só no aparelho | **CX-05, CX-06** (novas) | Perde negócio |
| Lista única de sangrias, suprimentos e descontos | Sim | Só dentro de cada turno e de cada venda | **CX-07** (nova) | Perde negócio |
| Pré-venda (orçamento no balcão) [V-1] | Sim em loja | Venda em espera no aparelho | PDV-15 | Perde negócio em loja; raro em mercado |
| Segunda tela para o cliente | Parte | Nada | PDV-22 (nova) | Diferencial |
| Modo treinamento | Parte | Nada | PDV-11 | Diferencial |

### 3.7 Relatórios e controle

| Função | Padrão | O que temos | Lacuna | Impacto |
|---|---|---|---|---|
| DRE, fluxo de caixa, conciliação bancária | Parte (plano de cima nos concorrentes) | Sim, completo | — | **Ponto forte: abrir e fechar a demonstração por aqui** |
| Vendas por período, loja, operador e forma | Sim | Lista de vendas com filtros e exportação; cards do Início (PDV-07) | **PDV-09** | Perde negócio |
| Margem por produto e por venda | Sim | Vendas abaixo do custo; custo gravado na linha da venda | **PDV-10** | Perde negócio |
| Curva ABC | Sim | Nada | CPD-03 | Perde negócio |
| Multiloja: visão por loja | Sim | Lojas e caixas; quem vê vendas vê todas as lojas (PP-42 decidida assim) | CPD-05, CPD-06 | Perde negócio em rede |
| Restrição de venda: idade (bebida, cigarro) e horário [V-16][C] | Sim [C] | Nada | **PDV-23** (nova) | Perde negócio; reduz risco legal do lojista |
| Auditoria de caixa (cancelamentos, descontos, quebras por operador) | Sim | Sim (aprovações, pendências, alerta de 3% de cancelamentos) | — | Ponto forte |

### 3.8 Operação e outros canais

| Função | Padrão | O que temos | Lacuna | Impacto |
|---|---|---|---|---|
| Vender sem internet e sincronizar [V-1] | Sim (7 dias) | Sim (OFF-01 a 03), com PIN e supervisor sem rede | — | Ponto forte |
| Self-checkout | Parte (raro no pequeno) | Nada | PDV-24 (nova) | Diferencial |
| Adicionais, combos, meio a meio (lanchonete) | Sim | Kit com preço fechado; observação no item | **CAT-05** | Bloqueia a venda para lanchonete |
| Pedido impresso na cozinha e tela da cozinha | Sim | Nada | **KDS-01**, KDS-02 | Bloqueia a venda para lanchonete e restaurante |
| Mesas, comandas, garçom, divisão da conta | Sim | Nada | **MESA-01 a 04** | Bloqueia a venda para restaurante |
| Delivery próprio e retirada | Sim | Nada | DLV-01, DLV-02 | Perde negócio |
| iFood e outros aplicativos | Sim | Nada (há base de canais do marketplace que serve de modelo) | **DLV-04** | Bloqueia a venda para lanchonete e restaurante |
| Ficha técnica e CMV | Parte | Nada | CAT-06 | Perde negócio |
| Padaria: encomenda e produção por receita | Parte | Nada | CAT-07 | Diferencial |
| Loja: marketplaces | Sim | Mercado Livre completo | MKT-02, MKT-03 | Fora deste mapa (frente própria) |

## 4. Classificação

### 4.1 Operar já (ajuste fino ou configuração, sem função nova)

Um mercado pequeno consegue trabalhar **hoje** com o que existe, nas condições abaixo. Serve para piloto acompanhado, não para anunciar.

| Rotina | Como opera hoje | Ajuste recomendado |
|---|---|---|
| Vender no caixa com leitor, quantidade (`3*código`), código interno, PLU, espera, desconto e cancelamento com supervisor | Como está | — |
| Receber em cartão | Maquininha externa; o operador escolhe a forma e a bandeira; o recebível nasce por adquirente | Conferir as taxas das formas (chip "A confirmar") na implantação |
| Receber em Pix | Pix da conta da loja, conferido pelo operador e batido no fechamento | — |
| Produto pesado | Operador digita o peso lido no visor da balança | Só até a IMP-04 e a IMP-05 |
| Oferta da semana | Tabela de promoção com vigência | — |
| Fiado | Forma "Fiado" com cliente identificado, título no contas a receber | Limite controlado fora do sistema até a PDV-08 |
| Entrada de mercadoria | XML da nota → estoque e contas a pagar | Preço novo ajustado à mão na tabela até a CPD-01 |
| Perdas | Ajuste de estoque com motivo e aprovação | Padronizar os motivos (vencido, avaria, furto, consumo) na implantação |
| Validade | Lote com validade na entrada; consulta de lotes | Rotina semanal de consulta até a CPD-02 |
| Inventário | Inventário cego com folha de contagem | Viável por seção, não na loja inteira, até a CPD-07 |
| Reposição | Solicitação de compra automática pelo estoque mínimo | Cadastrar o mínimo dos itens de giro |
| Caixa | Abertura, sangria, suprimento, fechamento cego, quebra, reabertura | — |
| Gestão | Vendas, caixas abertos, aprovações, pendências, DRE, fluxo, conciliação | — |
| Comprovante | Cupom não fiscal pelo navegador, com aceite do Proprietário | **Só para quem decide não emitir nota**, por conta própria (PP-05). Mercado de verdade precisa da NFC-e |

### 4.2 Correção prioritária

Bugs e travas. Vêm antes de qualquer função nova.

| # | Correção | Story | Situação |
|---|---|---|---|
| 1 | Caixa preso: o operador foi embora sem fechar e ninguém consegue fechar | PDV-18 | Outra frente, em andamento |
| 2 | Descartar a venda inteira sem pedir supervisor | PDV-19 | Outra frente, em andamento |
| 3 | Registrar o aparelho sem a permissão devolve "Você não tem acesso" em vez de dizer a quem pedir | PDV-20 | Planejada (P0) |
| 4 | Teto de dinheiro em caixa e horário da abertura sem rede só conferidos no aparelho | CX-05 | Planejada (P1) |
| 5 | Operador sem permissão de sangria fica com o aviso na tela e depende de outra pessoa entrar no caixa | CX-06 | Planejada (P1) |

### 4.3 Funcionalidade nova (só planejamento)

Tudo o que está na seção "Lacunas para competir" do backlog e não está em 4.2. A ordem de construção está na seção 5.

## 5. Caminho mínimo para o primeiro supermercado real

Premissas: loja em SP, um CNPJ, Simples Nacional, 2 a 6 caixas em computador com Windows e Chrome, com açougue ou hortifrúti (vende por peso), internet fixa com reserva em 4G.

| Etapa | O que | Stories, nesta ordem | Tamanho somado | Espera externa |
|---|---|---|---|---|
| **0. Destravar** | Caixa preso, descarte, mensagem do registro | PDV-18, PDV-19, PDV-20 | P + P + P | Nenhuma |
| **1. Papelada fiscal** (começa no dia 1, corre ao lado) | Certificado A1 do lojista, credenciamento de NFC-e, CSC de homologação e de produção, respostas da contadora | NFCE-09 | M | **Dias a semanas** (SEFAZ e contadora) |
| **2. Cupom fiscal** | Regras de varejo, emissão pela venda, tributos no cupom, IBS/CBS, SEFAZ fora do ar, cancelamento, pacote da contadora | NFCE-01 → NFCE-02 → NFCE-06 → NFCE-05 → NFCE-08 → NFCE-03 → NFCE-11 | M + G + P + M + M + M + M | Homologação na UF |
| **3. Hardware da loja** | Kit, impressão direta e gaveta, etiqueta de balança, balança no caixa | SPK-01 → IMP-02 → IMP-04 → IMP-05 | M + M + P + M | **Compra do kit** (impressora, gaveta, leitor, balança de checkout e etiquetadora) |
| **4. Piloto** | Backup mais frequente, loja assistida por 2 semanas, roteiro de implantação | INFRA-02; E2E do fluxo fiscal; rodada completa do CI | P | Loja parceira |

Ordem real de trabalho: a etapa 0 já; as etapas 1, 2 e 3 **em paralelo** (a 2 e a 3 não dependem uma da outra; a 3 depende do kit chegar). São **16 stories P0**: cerca de **28 a 39 sessões de trabalho** de construção, mais a espera externa. Com duas frentes, a estimativa é de **4 a 6 semanas** até o piloto; a faixa é dominada pelo kit de hardware e pela homologação da NFC-e, não pelo código.

O que o primeiro mercado **não** terá no dia da virada, e como fica:

| Falta | Como opera até chegar | Story |
|---|---|---|
| Cartão integrado | Maquininha externa (como hoje) | PAG-08, PAG-03 |
| Pix automático | Pix conferido pelo operador | PAG-02 |
| NFC-e sem internet | Internet de reserva em 4G no roteador da loja; se as duas caírem, o caixa segue vendendo e a nota sai quando a rede volta, **se a contadora aceitar** (QC-01) | NFCE-04 |
| Carga de balança | Produtos cadastrados no programa da balança, com o mesmo código do PLU | IMP-06 |
| Etiqueta de gôndola | Planilha exportada dos produtos e impressão fora | CAT-04 |
| "Leve 3 pague 2" | Tabela de promoção com preço unitário menor | CAT-03b |

Depois do piloto, a ordem para **competir** (P1): PAG-02 → PAG-08 → IMP-06 → CAT-04 → CAT-03b → CPD-01 → CPD-02 → PDV-21 → PDV-08 → CPD-07 → PDV-09 e PDV-10 → PAG-03 e NFCE-10 (quando a homologação fechar) → NFCE-04 → o resto. Para lanchonete e restaurante, a fila é outra e começa por CAT-05 → KDS-01 → DLV-04 → MESA-01 a 04.

## 6. Riscos e dependências

| # | Risco ou dependência | O que trava | O que fazer | Quem |
|---|---|---|---|---|
| 1 | **Homologação de TEF** com o fornecedor (roteiro de testes, ambiente de teste, contrato) [V-9]. Prazo não controlável; costuma ser de semanas a meses | PAG-03, NFCE-10, PDV-24 | Abrir o contato comercial **agora** (PP-18, em aberto desde novembro). Fazer primeiro a **maquininha integrada pela nuvem** (PAG-08), que não precisa de pinpad nem de programa instalado, e o Pix dinâmico (PAG-02), que usa o banco já integrado | PO |
| 2 | TEF com pinpad precisa de programa instalado no computador do caixa (a "Ponte", IMP-03) | PAG-03, NFCE-04 | Decidir a PP-08 depois do SPK-01. A Ponte é G e tem assinatura de código e atualização própria | PO e arquitetura |
| 3 | **Balança: protocolo e certificação.** A balança é instrumento aprovado pelo órgão de metrologia; o sistema **lê** o peso e não pode alterá-lo. Cada fabricante tem protocolo e formato de carga próprios, e a máscara da etiqueta é configurada na balança [V-4][V-13] | IMP-04, IMP-05, IMP-06 | Comprar o kit (PP-19) com uma balança de checkout e uma etiquetadora dos dois fabricantes mais comuns; validar no SPK-01; publicar a lista de modelos testados. Confirmar com o fabricante e com a contadora se há exigência de registro do sistema que conversa com a balança | PO |
| 4 | Leitura serial pelo navegador só existe em Chrome e Edge no computador (não em iPad nem em Firefox) | IMP-05, IMP-02 | Declarar "caixa de mercado = Windows com Chrome" na lista de requisitos; a Ponte cobre o resto | Produto |
| 5 | **NFC-e por UF.** O Emissor emite; cada UF tem credenciamento, CSC, prazo de cancelamento e regra de contingência próprios. Nenhuma regra fiscal deste plano foi confirmada com a contadora | NFCE-01 a 08 | Começar por SP. Levar as perguntas QC-01, QC-04, QC-10, QC-12 e QC-17 à contadora antes da NFCE-02. Uma UF nova por vez, com piloto | PO e contadora |
| 6 | **Pagamento vinculado à nota** já exigido em MT, RS, PB, CE e GO, com cronograma por porte [V-5] | Vender nessas UFs sem TEF ou maquininha integrada | Não prospectar nessas UFs antes da PAG-08 ou da PAG-03 com a NFCE-10 | Comercial |
| 7 | **Santa Catarina** tem exigência própria de programa aplicativo fiscal [V-1] | Vender em SC | Fora do alcance até decisão do PO; registrar como pendência nova | PO |
| 8 | **IBS e CBS no Simples em janeiro de 2027.** As fontes divergem na data, e há notícia de adiamento não confirmada | NFCE-05, que por isso é P0 | Confirmar no ato oficial (QC-04) antes de ligar a primeira loja | Contadora |
| 9 | Loja fiscal sem internet não emite nota até a NFCE-04 | Promessa de "funciona offline" em loja fiscal | Vender com a ressalva escrita; exigir internet de reserva na implantação | Comercial |
| 10 | Impressão direta e gaveta dependem de hardware real, parado desde 25/11 por falta de loja parceira | IMP-02, SPK-01 | O kit destrava as duas; não esperar a loja para comprar | PO |
| 11 | Volume: mercado com 6 caixas e 8 mil itens é carga maior que as demos | Desempenho do caixa e da sincronização | O SPK-03 mediu 20 caixas e 50 mil itens em máquina simulada; repetir em máquina real no SPK-01. Rodar a PDV-12 antes de loja com mais de 10 caixas | Arquitetura |
| 12 | Hospedagem fora do país: latência na NFC-e e no Pix; órgão público que recusa IP estrangeiro | NFCE-02, PAG-02 | Medir no SPK-02; gatilhos da PP-07 continuam valendo | PO |
| 13 | LGPD: clube por CPF, fiado e convênio são finalidades novas para o dado do consumidor | FID-03, PDV-08, PAG-09 | Base legal e consentimento por finalidade (PP-26), antes de abrir cada story | PO e jurídico |
| 14 | Aplicativos de entrega exigem credenciamento como integrador | DLV-04 | Só com cliente de alimentação pedindo (PP-36) | PO |

## 7. O que ficou de fora, de propósito

- **SAT e MFE:** descontinuados; não fazer.
- **Oficina, e-commerce e marketplaces:** têm frente própria (OFI, ECM, MKT) e não mudam com este mapa.
- **WMS, centro de distribuição, pricing por pesquisa de concorrência, etiqueta eletrônica de gôndola:** são de rede grande; fora do público-alvo agora.
- **Recarga de celular e correspondente bancário no caixa:** existem em mercado de bairro por terceiros; sem demanda registrada.

## Fontes

Lidas em 21/12/2026, salvo indicação. As marcadas com "(resumo da busca)" foram lidas pelo trecho devolvido pela busca, não pela página inteira.

1. Hiper, página do produto: https://www.hiper.com.br (offline por até 7 dias; NFC-e, CF-e e programa fiscal de SC; TEF integrado; maquininha integrada; inventário; multiloja; orçamento para pré-venda)
2. Omie, ajuda: "Gerando o arquivo de carga da balança": https://ajuda.omie.com.br/pt-BR/articles/18569584-omie-pdv-varejo-gerando-o-arquivo-de-carga-da-balanca
3. Omie, PDV de varejo e critérios de escolha: https://www.omie.com.br/pdv-varejo/ e https://www.omie.com.br/blog/quais-os-criterios-para-escolher-um-sistema-pdv-para-supermercado/ (balança, leitor e TEF; envio automático de notas para a contabilidade)
4. Alterdata, ajuda (resumo da busca): etiqueta da balança https://ajuda.alterdata.com.br/shopbase/etiqueta-da-balanca-88443216.html ; exportação de produtos para balança https://ajuda.alterdata.com.br/shop/produtos-e-servicos/precos/exportacao-de-produtos-para-balanca ; arquivo para terminal de consulta https://ajuda.alterdata.com.br/servidorofflineedicao/outros-recursos/geracao-de-arquivo-para-balanca-e-terminal-de-consulta/filizola-tsc
5. TecnoSpeed, "Integração TEF com a NFC-e": https://blog.tecnospeed.com.br/integracao-tef-com-a-nfc-e/ (normas de MT, RS, PB, CE e GO; fonte secundária)
6. Fim do SAT e do MFE (resumo da busca): https://blog.tecnospeed.com.br/sat-nfce/ e https://www.contabeis.com.br/noticias/73536/ceara-encerra-mfe-e-cf-e-migracao-para-nfc-e-comeca-em-2026/
7. Cielo, "TEF: pagamento em supermercado" (resumo da busca): https://blog.cielo.com.br/pagamentos/tef-pagamento-supermercado/
8. Omie, "Sistema PDV com TEF integrado" (resumo da busca): https://www.omie.com.br/blog/sistema-pdv-tef-integrado/
9. Projeto ACBr, fórum, sobre homologação de TEF (resumo da busca): https://www.projetoacbr.com.br/forum/topic/74752-d%C3%BAvida-em-homologar-ou-integrar-aplicativo-no-tef/
10. SEFAZ-SP, resposta à consulta sobre EFD no Simples (resumo da busca): https://legislacao.fazenda.sp.gov.br/Paginas/RC31561_2025.aspx
11. Senior, sobre atacarejo e preço por quantidade (resumo da busca): https://www.senior.com.br/?p=43306
12. SuperVarejo, sobre CPF e clube de benefícios (resumo da busca): https://supervarejo.com.br/tecnologia/do-cpf-na-nota-ao-vinculo-continuo-como-supermercados-transformam-dados-em-relacionamento-e-recorrencia
13. Senior, cadastro de dispositivos seriais com os protocolos de balança (resumo da busca): https://documentacao.senior.com.br/gestaodearmazenagemwms/8.12/manuais-wms/gestao-armazenagem-wms/cadastro/dispositivos-serial.htm
14. GS1, sobre o prefixo 2 para peso variável (documento da GS1 Itália; a estrutura dos dígitos é definida em cada país; resumo da busca): https://gs1it.org/content/public/d4/3b/d43b93d2-f0e7-404c-8e7d-b634bed49e25/lineaguida_gs1databar_datamatrix-pv.pdf
15. Mercado Pago, maquininha com balança para hortifrúti e mercearia (resumo da busca): https://www.mercadopago.com.br/blog/point-smart-2-hortifrutis-mercearias-balanca
16. Procon-SP, cartilha orientativa para supermercados (proibição de venda de bebida a menor de 18; resumo da busca): https://www.procon.sp.gov.br/wp-content/uploads/2026/06/Cartilha-Orientativa-Supermercados.pdf
17. TOTVS, folheto de supermercados (dado do próprio fornecedor; resumo da busca): https://www.totvs.com/wp-content/uploads/2022/05/AF_Fol_SUPERMERCADO_DGT_MAIO_22.pdf

**Limites desta pesquisa:** a página de funcionalidades de vários fornecedores de supermercado não abre para leitura automática ou não detalha função por função; nenhum preço de sistema de supermercado foi encontrado; os prazos de homologação de TEF vieram de relato de fórum, não de fornecedor; as datas de obrigatoriedade por UF vieram de fonte secundária e precisam ser conferidas na norma.
