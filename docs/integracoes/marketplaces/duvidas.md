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
| D-21 | O Mercado Livre **desativa os tópicos** de aviso de um aplicativo que não responde 200 em 500 ms, e os avisos do período **não são guardados** (nem em avisos perdidos): é preciso se inscrever de novo no painel do aplicativo. Quem acompanha e reinscreve? (achado da leitura pública, [07](07-achados-mercado-livre.md) §2) | John | A caixa de entrada responde 200 na hora e processa em fila; a saúde da integração alerta quando para de chegar aviso de um tópico marcado e a varredura de conferência cobre o buraco; reinscrever é ação do PO no painel, anotada no roteiro | MKT-00c2, MKT-00d2 e MKT-01b | Aberta |
| D-22 | O acesso concedido ao aplicativo no Mercado Livre alcança o **relatório de liberações do Mercado Pago**, ou o lojista precisa de **segunda autorização** no Mercado Pago? A documentação pública do Mercado Pago usa token do Mercado Pago e não diz que o do Mercado Livre serve ([07](07-achados-mercado-livre.md) §6) | John | Tratar como **segunda autorização necessária** até a MKT-000b responder (CA 6): o M5 prevê a ligação do Mercado Pago como passo à parte, com o mesmo cuidado de segredo | MKT-00m1, MKT-01h e M5; possível história nova de autorização do Mercado Pago | Aberta |
| D-23 | O aplicativo do Mercado Livre é cadastrado **com PKCE ativado**? É opcional por aplicativo e, ativado, passa a ser obrigatório em toda autorização ([07](07-achados-mercado-livre.md) §1) | John | Sim, com `S256`: é mais seguro e o canal aceita; o conector envia `code_challenge` e `code_verifier` sempre | Cadastro (D-01) e MKT-00b1 | Aberta |
| D-24 | O aviso do Mercado Livre **não traz assinatura**, e o canal publica 92 endereços de origem ([07](07-achados-mercado-livre.md) §2). Filtrar por esses endereços no roteador, além da reconsulta com o token da conta? | John | Reconsulta é a defesa obrigatória (S-2). O filtro por endereço entra como **parâmetro**, desligado por padrão, porque a lista pode mudar sem aviso e derrubar avisos legítimos; a lista fica como configuração do conector | MKT-00c2, MKT-01b e MKT-00c3 | Fechada em 07/12/2026: tela de origens confiáveis por canal na plataforma ([MKT-00c3](../../stories/MKT-00c3-origens-confiaveis-por-canal.md)); a recepção do canal em produção só liga com a lista |

## M6 — Publicar anúncio (12/12/2026)

Perguntas das histórias do M6 ([plano do M6](09-publicar-anuncio.md) §6). Numeração própria (P6-nn) para não colidir com a série D. A recomendação é a premissa adotada nas histórias até a resposta: a opção mais conservadora que não fica abaixo do piso de mercado.

| Nº | Dúvida | Para quem | Premissa adotada (recomendação) | O que muda se for diferente | Situação |
|---|---|---|---|---|---|
| P6-01 | Publicar ganha ação própria (`marketplaces.publish`) ou cabe em `marketplaces.edit`? | John | Ação própria, só com o Proprietário por padrão (sem seed patch); encerrar com 2FA no ato | MKT-06a, 06d, 06f, 06g; `ModuleCatalog` | Aberta |
| P6-02 | Publicar exige "Importar pedidos" e "Enviar estoque" ligadas na conta? | John | Sim, as duas; "Enviar preço" desligada só avisa | MKT-06d | Aberta |
| P6-03 | Anúncio de catálogo do canal entra no M6? | John | Fora; categoria só de catálogo mostra a pendência que aponta o canal. Se a leitura da MKT-06a mostrar que é piso, entra antes de fechar a frente C | MKT-06b, 06d; história nova | Aberta |
| P6-04 | Dois anúncios do mesmo produto na mesma conta (Clássico e Premium)? | John | Sim, um por tipo de anúncio, com pergunta explícita | MKT-06a, 06d | Aberta |
| P6-05 | Adotar anúncio importado para editar o conteúdo pelo ERP? | John | Fora do M6; pausar, reativar e encerrar valem para qualquer anúncio. Se for piso, vira a MKT-06i | MKT-06f; história nova | Aberta |
| P6-06 | A prévia mostra quanto sobra por tipo de anúncio (tarifa estimada pelo canal, custo e imposto estimado)? | John | Sim; custo só com `sales.view_cost`; estimativa nunca vira lançamento | MKT-06d, 06h2 | Aberta |
| P6-07 | Tetos do lote: por envio e por dia? | John | 50 por envio e 200 por dia por conta, parâmetros; acima do limite de lote, retido para `marketplaces.approve`; resumo diário aos Proprietários | MKT-06g | Aberta |
| P6-08 | Produto sem estoque ou sob encomenda pode ser publicado? | John | Não no M6 (estoque publicado ≥ 1); "vender sob encomenda" fica como pendência | MKT-06d; pendência em `docs/06` | Aberta |
| P6-09 | Marca em tabela ou texto livre? | John | Tabela simples por empresa, com criação no campo e "Sem marca" explícito | CAT-10a | Aberta |
| P6-10 | Peso e medidas obrigatórios no cadastro? | John | Não; obrigatórios só para publicar | CAT-10a, MKT-06b | Aberta |
| P6-11 | Descrição de venda só em texto simples? | John | Sim, até 5.000 caracteres nesta fase | CAT-10a, MKT-06c | Aberta |
| P6-12 | Encerrar anúncio pede 2FA no ato? | John | Sim (definitivo no canal) | MKT-06f | Aberta |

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
| 08/12/2026 | S-7: nome e endereço do terceiro são dado pessoal (ADR 0037, adendo de 08/12/2026); prazos de LGPD do endereço de entrega (90 e 180 dias) confirmados |
| 03/12/2026 | Plano de trabalho da frente C aprovado ("pode fazer"): plano, benchmark, modelo de dados, telas, ADR, histórias P e M e revisão independente |
| 03/12/2026 | D-05: publicar e editar anúncio pelo ERP (MKT-06) entra na frente C como entrega obrigatória M6, ao final; a frente C não fecha sem ela. As histórias do MKT-06 são detalhadas (com revisão) antes de a M6 começar |
| 04/12/2026 | D-20: a frente C começa agora, depois do M1 da frente A e da Entrega 1 do configurador ("pode seguir… e na sequência iniciar o C") |
| 05/12/2026 | Todas as premissas registradas nas dúvidas ainda abertas (D-02 a D-24, exceto D-01, que é ação do PO) passam a valer como decisão ("OK para as dúvidas que adotou uma premissa") |
| 07/12/2026 | D-24 revista: a lista de IPs de origem dos avisos sai da configuração do servidor e vai para uma tela de **origens confiáveis por canal** no painel da plataforma, com "Sincronizar" (lê a lista oficial, pode falhar) e colagem à mão; a recepção do canal em produção só liga com a lista preenchida (MKT-00c3) |
