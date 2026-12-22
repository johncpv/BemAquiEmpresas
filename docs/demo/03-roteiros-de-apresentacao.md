# Roteiros de apresentação por ramo

Um roteiro de 10 a 15 minutos por ramo, na **vitrine** (`demo-<ramo>.bemaquiapp.com.br`). Serve também de treinamento: quem entra no time faz os seis.

Os dados e os números citados são os de [02-dados-por-ramo.md](02-dados-por-ramo.md). As lacunas são as de [01-lacunas-por-ramo.md](01-lacunas-por-ramo.md). Os caminhos de tela são os de hoje e são conferidos na DEMO-0z, com cronômetro.

## Regras de toda apresentação

1. **Comece pela dor, termine no dinheiro.** A abertura é a história do dono; o fim é o número que ele não sabia.
2. **Troque de usuário de verdade.** Sair do "dono" e entrar no "caixa" mostra que cada um vê só o seu. Deixe duas abas ou dois navegadores já abertos.
3. **A faixa "Ambiente de demonstração" fica na tela.** Diga logo: "aqui nada sai de verdade, nem nota, nem boleto, nem mensagem".
4. **Não prometa o que não existe.** Para lacuna, a resposta padrão é: "Hoje não faz. Está no plano, e eu anoto que é importante para você." E anote, no registro do ramo.
5. **Pode mexer.** A vitrine volta ao estado inicial de madrugada. Se algo sair do roteiro, siga: o dado de amanhã está igual.
6. **Antes de começar:** abra a vitrine dez minutos antes, confira se o dia de hoje tem caixa aberto e se o painel carrega.
7. **PINs do caixa (varejo: lanchonete, supermercado e o balcão da oficina).** O operador entra com **739204**. Quando o caixa pede o supervisor (desconto acima do limite, cancelar ou descartar a venda, encerrar o turno de outro operador), escolha o gerente, `vendas@` (na oficina, a atendente Fabiana), e digite **615283**. Sem internet, o código de aprovação dele é **274961**. O dono (`dono@`) não aparece na lista: o Proprietário não usa PIN do caixa e resolve pela retaguarda. Detalhes no [runbook](../operacao/ambientes-de-demonstracao.md#5a-pin-do-caixa-nas-demonstrações-de-varejo).

Formato de cada passo: **quem** (usuário) · **onde** (tela) · **o que faz** · **o que fala**.

---

## 1. Lanchonete — Lanches Faz de Conta (12 minutos)

**A história.** O Zeca tem uma lanchonete cheia toda sexta. Vende bem, trabalha de terça a domingo e no fim do mês não sobra. Ele acha que é "o movimento que caiu".

| # | Quem | Onde | O que faz | O que fala |
|---|---|---|---|---|
| 1 | Dono | Painel | Abre o painel | "O Zeca abre o celular às 11h e vê: hoje, até agora, contra a quinta passada." |
| 2 | Caixa | PDV | Vende um combo com "sem cebola", recebe em Pix | "Três toques. O combo já baixa o pão, o hambúrguer e a bebida do estoque de produto." |
| 3 | Caixa | PDV | Desliga o Wi-Fi e vende de novo | "Caiu a internet na sexta à noite. O caixa não para." |
| 4 | Caixa | Fechamento | Mostra o fechamento cego com a quebra de R$ 38 (o último dia da história gerada; depois que o modelo avança, ele fica alguns dias atrás na lista) | "Quem fecha não vê o esperado. Nesse dia faltaram R$ 38. O Zeca fica sabendo sem estar lá." |
| 6 | Dono | Estoque | Abre o bacon | "Bacon abaixo do mínimo. E olha o preço da última compra." |
| 7 | Financeiro | Contas a pagar | Abre a semana que vem | "Folha e aluguel na mesma semana." |
| 8 | Dono | Fluxo de caixa | Mostra a projeção | **Momento uau (parte 1)** |
| 9 | Dono | DRE | Abre o mês passado e o anterior | **Momento uau (parte 2)** |

**Momento uau.** "O movimento não caiu: o faturamento é o mesmo. O que mudou foi a tabela de frios, puxada pelo bacon, que subiu 18% há 40 dias. O custo da mercadoria foi de 34% para 37%: são quase R$ 1.900 por mês, um quarto do lucro. E daqui a duas semanas o caixa fica negativo por três dias. O Zeca descobriria isso no dia, pelo saldo do banco. Aqui ele sabe hoje, com tempo de subir o preço do X-bacon ou trocar de fornecedor." Mostre também a linha de taxas de cartão: R$ 1.490 no mês.

**Perguntas comuns**

| Pergunta | Resposta |
|---|---|
| Emite cupom fiscal? | "A NFC-e está em desenvolvimento. Hoje o caixa imprime o cupom não fiscal e a NF-e sai pela retaguarda." Não demonstre. |
| Integra com iFood? | "Ainda não. Está no plano de food service." |
| Tem adicional pago (bacon extra)? | "Hoje vai como item separado ou observação. Adicional com preço está no plano." |
| A maquininha é integrada? | "Hoje você digita o valor na maquininha. O sistema controla quando o dinheiro do cartão cai e quanto foi de taxa, que é o que quase ninguém acompanha." |
| Funciona em tablet e celular? | Sim. Mostre o PDV no celular. |

**O que evitar:** NFC-e, iFood, adicionais, impressão na cozinha, cardápio digital, ficha técnica. Não abra módulos de fábrica (a área aparece como "Retaguarda").

---

## 2. Restaurante — Restaurante Sabor Inventado (10 minutos, retaguarda)

**Aviso a quem apresenta.** Este ramo ainda não tem salão: não há mesa, comanda, garçom nem cozinha. **Até a frente de food service sair, este roteiro é interno** (treinamento e validação) e só vai a cliente que procura **gestão e financeiro**, sabendo que o salão continua no sistema que ele já usa. Decisão do PO na pergunta D8.

**A história.** A Marta tem um restaurante de 22 mesas que fatura R$ 148 mil por mês. O salão ela resolve com o sistema de comandas. O que ela não tem é a resposta para "quanto sobrou e para onde foi".

| # | Quem | Onde | O que faz | O que fala |
|---|---|---|---|---|
| 1 | Dono | Painel | Abre | "Almoço e jantar, e o resultado do mês até hoje." |
| 2 | Gerente | Compras | Abre a cotação de carnes | "Três fornecedores, o mesmo corte, três preços. A escolha fica registrada." |
| 3 | Gerente | Estoque | Lotes por validade e os ajustes de perda | "R$ 1.650 de perda no mês, com motivo. Antes ia para o lixo sem nome." |
| 5 | Financeiro | Contas a receber | Conta mensal de uma empresa; boleto; régua | "A empresa almoça o mês todo e paga no dia 10. O boleto e a cobrança saem sozinhos." |
| 6 | Financeiro | Conciliação | Importa o extrato e concilia | "Catorze lançamentos, o sistema sugere, você confirma." |
| 7 | Dono | RH | Folha do mês | "A folha é calculada aqui e já entra no resultado." |
| 8 | Dono | DRE | Mês passado | **Momento uau** |

**Momento uau.** "De cada R$ 100 que entram, R$ 32 são comida, R$ 29 são gente e sobram R$ 8. E R$ 3.840 do lucro deste mês estão parados em dois boletos de um cliente só. A Marta não precisa esperar o contador: ela vê isso no dia 1º."

**Perguntas comuns**

| Pergunta | Resposta |
|---|---|
| Tem mesa e comanda? | "Ainda não. Hoje o BemAqui cuida da retaguarda e do financeiro." |
| Tem ficha técnica e CMV por prato? | "O custo da mercadoria sai pelo resultado, do mês inteiro. Por prato, está no plano." |
| Divide a conta, cobra 10%? | "Faz parte da frente de mesas." |
| A folha é completa? | Sim: férias, 13º e rescisão. É diferencial; mostre. |

**O que evitar:** o PDV como se fosse o caixa do salão; qualquer promessa de data para mesas, cozinha e iFood.

---

## 3. Supermercado — Mercado Bairro Modelo (13 minutos)

**A história.** O Seu Nilo tem um mercado de três caixas que fatura R$ 410 mil por mês e vive apertado. "Vendo muito e o dinheiro some."

| # | Quem | Onde | O que faz | O que fala |
|---|---|---|---|---|
| 1 | Caixa 1 | PDV | No aparelho da apresentação, registra o caixa 01 e abre o turno com o fundo de troco (a vitrine deixa o caixa 01 fechado; os caixas 02 e 03 já estão abertos, ao vivo, pelos aparelhos do roteiro). Passa 8 itens pelo leitor, um por peso, recebe em dinheiro | "É teclado e leitor. A fila anda." |
| 2 | Caixa 1 | PDV | Vende no fiado para um cliente | "O fiado fica no nome do cliente, não no caderno." |
| 3 | Caixa 1 | PDV | Desliga a rede, vende, religa (no mesmo caixa 01: os caixas 02 e 03 estão com o turno aberto em outro aparelho e não abrem no da apresentação) | "Quarenta minutos sem internet, e nenhuma venda perdida." |
| 3a | Gerente (`vendas@`, PIN de supervisor 615283) | PDV | No caixa 01, começa uma venda, toca em **Descartar** (F9), escolhe o motivo e **Chamar supervisor**; o gerente escolhe o nome dele e digita o PIN | "Cancelar a venda inteira pede o gerente, com o motivo. Fica no histórico." |
| 4 | Gerente | Fechamento | Os três caixas de ontem | "Fechamento cego. Das cinco quebras do trimestre, três são do mesmo operador." |
| 5 | Estoquista | Notas de entrada | Importa um XML | "A nota do fornecedor entra pronta. E avisa: este item veio mais caro que o pedido." |
| 6 | Estoquista | Estoque | Lotes vencendo; resultado do inventário | "Sete dias para vencer: dá tempo de fazer promoção." |
| 7 | Comprador | Tabela de preço | Promoção da semana | "Preço de promoção com data para começar e acabar." |
| 9 | Financeiro | Contas a pagar | Segunda semana do mês | "Olha o paredão." |
| 9 | Dono | Fluxo de caixa e DRE | Projeção e resultado | **Momento uau** |

**Momento uau.** "O mercado vende R$ 410 mil e sobram R$ 14 mil: 3,5%. Margem de 23% é normal no ramo. O aperto não é de lucro, é de prazo: o Seu Nilo recebe todo dia e paga os fornecedores todos juntos na segunda semana. O fluxo mostra o dia exato em que falta. Com isso na mão, ele negocia 28 dias com dois fornecedores e o aperto acaba. E R$ 3.100 por mês vão embora em perda de hortifrúti e açougue, que agora têm nome e motivo."

**Perguntas comuns**

| Pergunta | Resposta |
|---|---|
| Emite NFC-e? | "Em desenvolvimento. É a primeira prioridade do varejo." Não demonstre. |
| Liga na balança? Imprime etiqueta? | "Ainda não. O produto por peso existe e o peso é digitado; a balança e a etiqueta estão no plano." |
| Tem TEF? | "Hoje a maquininha é separada; o sistema controla o recebível e a taxa." |
| Leve 3 pague 2? Atacarejo? | "Hoje, preço de promoção por período. Por quantidade, no plano." |
| Aguenta o meu volume? | "Este mercado de exemplo tem 27 mil vendas em 90 dias." Mostre uma consulta. |

**O que evitar:** balança, etiqueta, NFC-e, TEF, sugestão de compra. Para um mercado que precisa trocar a frente de caixa inteira hoje, seja direto: ainda não é a hora. Registre a lacuna.

---

## 4. Oficina mecânica — Oficina Roda Fictícia (14 minutos)

**A história.** O Beto tem três elevadores e uma fila de carros. Faz 140 serviços por mês e sente que "peça dá dinheiro, garantia come tudo, e frota paga quando quer".

| # | Quem | Onde | O que faz | O que fala |
|---|---|---|---|---|
| 1 | Atendente (`vendas@`) | Orçamentos | Abre o rascunho que a vitrine deixa pronto ("ZZH2K09 — Hatch 1.0 2019 · Revisão preventiva") e inclui 2 serviços e 3 peças. A peça entra como linha de serviço (o produto não mistura mercadoria e serviço no mesmo orçamento de serviço) | "Peça e mão de obra separadas, com a margem de cada uma." |
| 2 | Atendente | Orçamento | Gera o PDF e envia | "O cliente recebe na hora." Abra a Caixa de demonstração e mostre a mensagem. |
| 3 | Atendente | Orçamento | Aprova; nasce o serviço | "Aprovou, virou serviço com as etapas da revisão." |
| 4 | Caixa (`caixa@`, PIN no caixa) | PDV do "Balcão de peças" (`/pdv`) | Antes da apresentação, o dono abre `/pdv` no aparelho da apresentação e toca em **Registrar este aparelho** (caixa 01); se ele pedir, abre o turno com o fundo de troco. A caixa entra pelo PIN e vende 4 litros de óleo e um filtro para o cliente da troca de óleo (lê o código de barras ou busca "Óleo"), cobra no Pix e imprime o cupom. Mostre o recibo com "NÃO É DOCUMENTO FISCAL". Depois, em Loja → Caixas, o turno de ontem fechado com contagem e, no Estoque, a baixa do óleo | "Oficina também é comércio: a troca de óleo vende o óleo no balcão. O caixa abre, vende e fecha, e a peça sai do estoque sozinha." Não prometa NFC-e (frente NFCE) nem orçamento montado no caixa (pré-venda, no plano). |
| 5 | Mecânico | Projeto de serviço | Marca o checklist e avança a etapa, no celular | "O mecânico vê só os serviços dele." |
| 6 | Mecânico | Projeto | Mostra um dos 3 serviços parados por peça (a vitrine deixa o pedido aprovado e não recebido) | "Três carros parados esperando peça. O pedido de compra saiu do próprio serviço." Em Compras (`compras@`), o pedido aparece com o projeto. |
| 7 | Financeiro | Fiscal | **Nesta versão não há nota na vitrine** (o emitente de teste ainda não está ligado nos tenants de demonstração). Mostre a tela de Fiscal vazia e a configuração | "O sistema emite as duas, serviço para a prefeitura e peça para o estado. Na demonstração, a emissão fica desligada." Não prometa a NFS-e na cidade do cliente. |
| 8 | Financeiro | Contas a receber | A fatura mensal da Transportes Amostra vencida (R$ 7.200, 20 dias) | "R$ 7.200 de uma frota, 20 dias." A régua de cobrança e o boleto do Inter não rodam na demonstração: diga "a cobrança sai por e-mail e boleto" só mostrando a tela de configuração. |
| 9 | Dono | Projeto (custo) e DRE | Um projeto "Troca de embreagem" entregue depois do dia 40: custo da peça acima do orçado (o fornecedor reajustou 22%); resultado do mês | **Momento uau** |

**Momento uau.** "O Beto achava que ganhava na peça. A peça dá 32% de margem; a mão de obra dá o dobro. E os dois retornos em garantia do mês custaram R$ 1.180, que saíram do lucro sem ninguém ver. Aqui está por serviço: orçou tanto, gastou tanto. E de cada 100 orçamentos, 22 não fecham: oito estão sem resposta há mais de cinco dias, esperando uma ligação."

**Perguntas comuns**

| Pergunta | Resposta |
|---|---|
| Tem cadastro do veículo e histórico pela placa? | "Hoje a placa vai no orçamento e no serviço, e a busca acha. O cadastro de veículo com histórico está no plano." |
| Checklist de entrada com foto? | "O checklist existe por etapa. Com foto na entrada, no plano." |
| O cliente aprova pelo WhatsApp? | "Envia por e-mail e, com o Conecta, por WhatsApp. O botão de aprovar no link está no plano." |
| Tem agenda? | "Ainda não." |
| Emite nota de serviço na minha cidade? | "Depende do município. Estamos indo para o padrão nacional." Não prometa. |
| Comissão do mecânico? | "Hoje, por fora. No plano." |
| Faço orçamento no balcão e o cliente volta depois? | "Hoje o balcão vende na hora e segura a venda em espera; o orçamento de balcão com número para o cliente está no plano." |
| Sai cupom fiscal no balcão? | "Hoje sai o comprovante não fiscal. A NFC-e está em desenvolvimento." |

**O que evitar:** chamar o projeto de "OS" se o cliente conhece sistema de oficina (ele vai procurar a placa); agenda; pátio; orçamento montado no caixa do balcão (não existe: pré-venda, PDV-15); NFC-e (o cupom é só não fiscal).

---

## 5. Loja — Casa Exemplo Utilidades (15 minutos)

**A história.** A Lia vendia só no balcão. Entrou no Mercado Livre, o faturamento quase dobrou e o lucro não. "Vendo o dobro e trabalho o triplo."

| # | Quem | Onde | O que faz | O que fala |
|---|---|---|---|---|
| 1 | Dono | Painel | Abre | "Balcão, pedidos e Mercado Livre no mesmo lugar." |
| 2 | Canais | Canais → Pedidos | Abre um pedido novo do canal | "O pedido entrou sozinho e já reservou o estoque." |
| 3 | Canais | Pedido | Emite a nota e pega a etiqueta | "Nota enviada ao canal e etiqueta pronta, sem abrir o site do Mercado Livre." |
| 4 | Expedição | Separação | Separa e despacha | "A expedição vê a fila dela." |
| 5 | Vendedor | PDV | Vende um organizador tamanho M no balcão | "O balcão baixou o estoque, e o anúncio já foi atualizado. Não vende o que não tem." |
| 6 | Canais | Canais → Publicar | Abre a prévia de uma ficha | "Antes de publicar: neste tipo de anúncio sobram R$ 21,40; no outro, R$ 12,10." |
| 8 | Financeiro | Canais → Repasses | Repasse da quinzena conciliado | "O que o canal disse que pagou contra o que caiu no banco." |
| 9 | Dono | Canais → Resultado | Ordena por sobra | **Momento uau** |

**Momento uau.** "O Mercado Livre é 45% do faturamento da Lia. Depois de tarifa, frete e imposto, sobram 19%, contra 38% no balcão. E estes seis produtos, que estão entre os que mais vendem, dão prejuízo em cada venda: quanto mais vende, mais perde. Ela pagou R$ 19.900 de tarifa e frete no mês e não sabia. O sistema mostra a sobra por pedido, trava o preço mínimo e mostra quanto sobra antes de publicar."

**Perguntas comuns**

| Pergunta | Resposta |
|---|---|
| Integra com Shopee, Amazon, Magalu? | "Hoje, Mercado Livre completo. Shopee e Amazon são os próximos." |
| Tem loja virtual? Integra com Nuvemshop? | "Ainda não. No plano." |
| Emite NFC-e no balcão? | "Em desenvolvimento. NF-e, sim." |
| Etiqueta dos Correios? | "Hoje, a etiqueta do Mercado Livre. As outras, no plano." |
| Reclamação e devolução do canal? | Sim. Mostre: é ponto forte. |
| É um Mercado Livre de verdade aqui? | "Na demonstração, é um canal simulado. No laboratório, usamos um usuário de teste do próprio Mercado Livre." |

**O que evitar:** dizer "e-commerce" sem qualificar; prometer outros canais com data.

---

## 6. Indústria sob encomenda — Amostra Plataformas e Estruturas (15 minutos)

**A história.** O Sr. Ivo fabrica plataformas de carga sob encomenda. Cada venda é um projeto de R$ 145 a 200 mil. Ele orça com 28% de margem e, quando entrega, não sabe quanto ganhou.

| # | Quem | Onde | O que faz | O que fala |
|---|---|---|---|---|
| 1 | Comercial (vendas@) | Orçamentos → orçamento em rascunho de hoje → aba Itens → **Configurar novo item** | Configura uma plataforma de 3 paradas | "Capacidade, curso, paradas, acabamento: preço, custo e margem na hora, com a estrutura e o roteiro prontos." |
| 2 | Comercial | O mesmo orçamento → **Marcar como enviado** (o e-mail não sai na demonstração) | Gera a proposta | "A proposta sai com o que foi configurado. Aprovada, vira contrato e projeto." |
| 3 | PCP (producao@) | Projetos → PC-2 (indicador de etapa) e Produção → Kanban | Indicador de etapa; OS atrasada | "Cada projeto mostra em que andar está." Mostre a faixa vermelha. |
| 4 | Operador | App do operador (`/fab`, aparelho já registrado) | Aponta uma etapa com o PIN | "O operador aponta no celular. É daí que vem o custo real." |
| 5 | PCP | Produção → Planejamento → aba **Ocupação** | Solda no topo da ocupação | "Antes de prometer prazo, o sistema mostra onde não cabe." |
| 6 | Compras (compras@) | Compras → Cotações → cotação do aço do PC-2 | Cotação de aço | "A compra é do projeto. O aço subiu 12%." |
| 7 | Dono (dono@) | Projetos → PC-2 → aba **Custos** (e Projetos → Margens) | Projeto PC-2 | **Momento uau (parte 1)** |
| 9 | Dono | Financeiro → Fluxo de caixa ("Menor saldo previsto") | Sétima semana | **Momento uau (parte 2)** |

**Conferência das telas (DEMO-10, 15/12/2026).** Os caminhos acima são os do front de hoje. O que mudou em relação à primeira versão deste roteiro:
- Não há tela "Configurador" para o comercial: o configurador abre dentro do orçamento (**Configurar novo item**). `Configurador → Modelos` é a tela de quem mantém as regras.
- "Capacidade" é a aba **Ocupação** do Planejamento da produção. A tela `Estoque → Capacidade de produzir` é outra coisa (quantas unidades o estoque permite).
- O planejamento é de capacidade finita: a fila empurra as etapas para frente e nenhum centro passa de 100%. A solda aparece como o centro mais carregado e com a fila mais longa, não "acima de 100%". Fale "a solda está lotada pelas próximas semanas".
- O PIN só funciona em aparelho registrado: sem registro, `/fab` diz "Este aparelho não está registrado.". Antes de cada apresentação, entre uma vez no `/fab` do celular com o login completo do supervisor (producao@), que registra o aparelho; a vitrine refeita de madrugada não guarda o registro.
- Boleto, NF-e e NFS-e não saem na demonstração enquanto os ambientes de teste dos provedores (D4 e D5) não estiverem ligados: as parcelas existem em Contas a receber, sem boleto.
- A folha não é rodada pelo roteiro (o fechamento exige as tabelas e o cálculo do mês). O fluxo de caixa mostra só o que está lançado: material, contas fixas e parcelas; o vale real seria mais fundo.
- O produto acabado fica no estoque: a expedição com romaneio não é simulada. Mostre a expedição só se houver tempo, criando uma na hora.

**Momento uau.** "Este projeto foi vendido com 28% e está fechando com 18%. São quase R$ 17 mil a menos, e dá para ver de onde: o aço, comprado 12% mais caro depois do contrato, o retrabalho da pintura (a reprovação no teste e a repintura) e a solda dos conjuntos acima do padrão. O Sr. Ivo vê isso **durante** a obra, não seis meses depois. E o cliente deste projeto está com a parcela da fabricação, R$ 66,8 mil, vencida há 10 dias. Daqui a sete semanas o caixa fica R$ 37 mil negativo, entre as compras de aço de dois projetos e a dobradeira que ele comprou, até a parcela combinada do mezanino. Ele tem sete semanas para cobrar, antecipar uma parcela ou segurar uma compra."

**Números do roteiro em código (DEMO-10, conferidos pelo teste de 90 dias):** PC-2 com receita de R$ 166.969, custo orçado de R$ 120.218 (28%) e projetado de R$ 136.994 (17,95%, estouro de R$ 16.776); parcela vencida de R$ 66.788; vale de R$ −37.775 na sétima semana à frente (a sétima ou a oitava, conforme o dia da semana). Desde a calibragem de 19/12/2026 o vale não muda com o dia em que a vitrine é refeita (as contas fixas vencem pelo dia da apresentação); o teste aceita ±2,5 pontos na margem e ±R$ 12 mil no vale.

**Perguntas comuns**

| Pergunta | Resposta |
|---|---|
| Tem MRP? | "Tem reserva por projeto, disponível e aviso de falta. A sugestão automática de compra pela estrutura está no plano." |
| Gera o Bloco K? | "Hoje não. Vamos confirmar com a sua contabilidade se você é obrigado." Registre. |
| O cliente acompanha a obra? | "O portal do cliente está no plano." |
| Assinatura do contrato? | "Hoje, o PDF assinado é anexado. A assinatura digital está planejada." |
| Serve para produção em série? | "O foco é sob encomenda." |
| A instalação é terceirizada? | Sim: OS de instalação, termo de entrega e nota de serviço. Mostre se houver tempo. |

**O que evitar:** MRP, Bloco K, portal. Não use nomes nem produtos de clientes reais.

---

## Depois da apresentação

1. Anote as perguntas que não tiveram resposta no registro do ramo (`docs/demo/registro/<ramo>.md`).
2. Lacuna que apareceu em três apresentações do mesmo ramo sobe de prioridade na revisão semanal com o PO.
3. Não precisa limpar nada: a vitrine se refaz de madrugada.
