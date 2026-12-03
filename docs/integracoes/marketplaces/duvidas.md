# Marketplaces: dúvidas para o PO, a contadora e o jurídico

Cada dúvida tem a **premissa adotada** (a opção mais segura) para o plano seguir. Resposta diferente da premissa muda o documento indicado. Quando a decisão sair, ela vira linha em `docs/06-pendencias-riscos.md` ou ADR, no PR final.

| Nº | Dúvida | Para quem | Premissa adotada | O que muda se for diferente | Situação |
|---|---|---|---|---|---|
| D-01 | Quais cadastros nos canais já foram **enviados** e quais foram **aprovados**: aplicativo no Mercado Livre e conta de vendedor de teste; Shopee (aplicativo "ERP System"); Amazon (desenvolvedor público); Magalu (ID Magalu); TikTok Shop? Os arquivos de `docs/integracoes/cadastros/` só trazem as instruções | John | Nenhum enviado. O MKT-01 é desenvolvido contra respostas gravadas da API e só vai à homologação com o aplicativo e a conta de teste | Calendário do MKT-01z e dos épicos MKT-02 e MKT-03 | Aberta (perguntada em 03/12/2026) |
| D-02 | Um módulo base (`marketplaces`, "Canais de venda") mais **um módulo por canal** (`marketplace_mercadolivre` e os demais), todos fora dos perfis e ligados por empresa? | John | Sim. Segue a decisão de 26/11/2026 ("cada marketplace é módulo ativado por empresa") e permite cobrar por canal depois | `ModuleCatalog`, MKT-00a e MKT-01a | Aberta |
| D-03 | **DIFAL** na venda interestadual a consumidor final e a **nota a partir do pedido de venda** (VND-02b) são pré-requisito do marco 4 (nota e envio). Sem o DIFAL liberado, o que o marco 4 atende? | John, contadora | Os marcos 1 a 3 (conectar, estoque, preço e pedidos) não dependem de nenhum dos dois. O marco 4 só entra em produção com a VND-02b pronta; sem o DIFAL, a tela avisa que a nota daquele pedido não pode ser emitida pelo sistema e o lojista emite por fora e informa a chave | Marco 4, MKT-00p e MKT-01f; pendência nova em `docs/06` | Aberta |
| D-04 | A conciliação do repasse **reaproveita o lote de liquidação** planejado na API financeira (BNK-04), em vez de criar um mecanismo próprio? | John | Sim. O MKT-00m depende do BNK-04; até lá, os marcos 1 a 4 funcionam e o título contra o canal é baixado à mão | MKT-00m e MKT-01h | Aberta |
| D-05 | **Publicar e editar anúncio pelo ERP** fica fora desta fase? | John | Sim. O ERP vincula o anúncio que já existe. Publicar pede marca, peso, dimensões, descrição longa, várias fotos e categoria por canal, que o produto não tem | Escopo. O benchmark mostrou que publicar é piso de mercado (Bling e Omie publicam): entra como épico MKT-06, logo depois do MKT-01 | **Decidida em 03/12/2026:** publicar e editar anúncio (MKT-06) é **obrigatório na frente C**, como última entrega (M6), antes de fechar a frente |
| D-06 | A nota do pedido de canal é **sempre emitida por pessoa** (uma a uma ou "Emitir N notas" com um clique), ou pode ser automática assim que o pedido é pago? O padrão do produto é: efeito fiscal exige confirmação | John, contadora | Sempre com um clique. Emissão automática só com decisão registrada e parâmetro por conta, desligado por padrão. O benchmark mostrou que os três concorrentes anunciam emissão automática: é piso de mercado, então a decisão pesa na venda do produto | MKT-00p | Aberta |
| D-07 | Pedido que chega do canal **sem saldo** é importado mesmo assim, com a marca "Vendido sem saldo" e alerta? | John | Sim. O pedido já foi vendido no canal; recusar só esconderia o problema. A prevenção é a reserva de segurança e o envio por evento | MKT-00j | Aberta |
| D-08 | O **preço do pedido** é o do canal, mesmo quando difere da tabela ou fica abaixo do mínimo? | John | Sim, com a diferença registrada e alerta "Vendido abaixo do mínimo". Nada é bloqueado depois da venda | MKT-00i e MKT-00j | Aberta |
| D-09 | **Reserva de segurança**: padrão zero, em unidades ou em %, por conta e com exceção por produto? | John | Sim, padrão zero, e a tela explica o efeito ("o canal enxerga X a menos") | MKT-00g | Aberta |
| D-10 | Cada comprador vira um **cliente** (terceiro) no ERP? | John, jurídico | Sim, com o mínimo que o canal entrega e a marca de origem, porque a nota precisa de destinatário e o pedido exige cliente. O mesmo documento reaproveita o cadastro. Sem documento, o cliente nasce só com o nome e o apelido do canal | MKT-00j e MKT-00o | Aberta |
| D-11 | **Retenção do dado do comprador**: pedido cancelado sem nota tem os dados eliminados em 90 dias; pedido com nota segue a guarda fiscal de 5 anos; telefone e e-mail do comprador não são guardados quando o canal os entrega só para a entrega? | John, jurídico | Sim, com o prazo como parâmetro da empresa (30 a 365 dias, padrão 90). Entra na tabela de retenção da P-28 | MKT-00o | Aberta |
| D-12 | Quem pode **ver documento e endereço do comprador**: ação específica `marketplaces.view_buyer_data`, só no grupo Proprietário por padrão? | John | Sim, como a `sales.view_customer_document` | MKT-00o, seed de permissões | Aberta |
| D-13 | As **tarifas do canal** viram despesa em quais contas? | John, contadora | Mapa de contas por conta do canal, com um padrão sugerido e o selo "A confirmar com a contadora": comissão, tarifa fixa, frete do vendedor, antecipação, impostos retidos e ajustes, cada um na sua conta; centro de custo por conta do canal | MKT-00l e MKT-00m | Aberta |
| D-14 | A **receita** do pedido de canal entra pela data da nota, como hoje (P-17), e o imposto no resultado do canal vem da nota? | Contadora | Sim. Sem nota, o resultado do canal mostra "imposto não apurado" | MKT-00n | Aberta |
| D-15 | **Mercado Envios Full** (estoque no centro do canal): o ERP só lê os pedidos e não envia estoque desses anúncios? | John | Sim. O estoque do Full fica num local próprio do tipo "em poder de terceiro", sem baixa automática nesta fase | MKT-01c, MKT-01e e MKT-01g | Aberta |
| D-16 | **Mais de uma conta por canal** na mesma empresa (duas lojas no Mercado Livre)? | John | Sim, o modelo aceita; cada conta tem o seu local de estoque, tabela e mapa de contas | MKT-00a | Aberta |
| D-17 | **Frete fora do canal** (Melhor Envio) entra como épico separado (FRT-01), depois do MKT-01? | John | Sim. O Mercado Envios cobre a etiqueta do primeiro canal | Plano §9 | Aberta |
| D-18 | **Hub para a cauda** (Magalu e TikTok por Anymarket, Plugg.to ou Ideris) continua em aberto (PP-21)? | John | Continua. O desenho do conector serve aos dois caminhos: um hub seria só mais um conector | MKT-04 e MKT-05 | Aberta |
| D-19 | O **domínio central** `integracoes.bemaquiapp.com.br` atende todas as empresas, inclusive as com instalação dedicada? | John | Sim. O roteador devolve o retorno da autorização ao host da empresa e encaminha os avisos; empresa com instalação dedicada precisa estar registrada no roteador | MKT-00c | Aberta |
| D-20 | A estimativa é de **9 a 11 semanas** para as 26 histórias, sem contar a VND-02b, o DIFAL e a BNK-04. Qual a prioridade em relação às frentes A (API financeira) e B (Configurador)? | John | O desenvolvimento só começa com a decisão registrada; os marcos 1 a 3 podem andar sem as três dependências | Calendário | Aberta |

## Decisões tomadas sem o PO (a opção mais segura), para confirmar

1. Aviso de canal nunca é verdade: só dispara a reconsulta com o token da conta dona.
2. Token do lojista cifrado em tipo de segredo próprio, nunca em log, resposta, evento ou webhook de saída.
3. Nada de dado pessoal do comprador em evento de domínio, webhook de saída ou log.
4. O ERP não baixa o título contra o canal sozinho: a conciliação do repasse é confirmada por pessoa.
5. Cancelamento vindo do canal depois da nota não cancela a nota sozinho: vira tarefa.
6. Abaixo do preço mínimo, o anúncio não é atualizado e vira alerta.
7. Módulo desligado: os avisos são ignorados e nenhum job roda, como já acontece com os outros provedores.
8. Nenhum dado de lojista, credencial de aplicativo ou resposta real de canal entra em código, seed ou teste; os testes usam respostas montadas.

## Decisões do PO

| Data | Decisão |
|---|---|
| 26/11/2026 | Ordem dos canais, módulos fora dos perfis ligados por empresa, hub só para a cauda (ADR 0052) |
| 03/12/2026 | Plano de trabalho da frente C aprovado ("pode fazer"): plano, benchmark, modelo de dados, telas, ADR, histórias P e M e revisão independente |
| 03/12/2026 | D-05: publicar e editar anúncio pelo ERP (MKT-06) entra na frente C como entrega obrigatória M6, ao final; a frente C não fecha sem ela. As histórias do MKT-06 são detalhadas (com revisão) antes de a M6 começar |
