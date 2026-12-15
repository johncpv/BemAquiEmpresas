# Marketplaces: revisão independente antes de codar

Parte do [plano de marketplaces](00-plano.md). Revisão de 03/12/2026, feita por três revisores independentes (segurança de aplicação, UX e arquitetura), que leram os documentos e as 26 histórias e conferiram no código, sem acesso às conclusões de quem escreveu o plano. Este documento consolida os achados e registra **a decisão tomada para cada um**. Onde ele e um documento anterior divergirem, vale este; os documentos e as histórias foram ajustados em seguida (Change Log de cada história, versão 0.2).

As decisões marcadas **[PO]** mudam escopo, nome de tela ou regra de negócio e foram tomadas pela opção mais segura; estão em [duvidas.md](duvidas.md) para o PO confirmar ou desfazer.

Nenhum dos três revisores leu tudo. Cada relatório disse o que ficou de fora; no conjunto, todo documento e toda história foi lido inteiro por pelo menos um deles, exceto o `06-epicos-outros-canais.md`, que só a arquitetura leu.

## 1. Resumo

| Revisão | Achados altos | Médios | Baixos |
|---|---|---|---|
| Segurança | 4 | 7 | 2 |
| UX | 8 | 6 | 2 |
| Arquitetura | 6 | 8 | 2 |

O desenho de base se sustenta: aviso só dispara reconsulta, troca do código no host da empresa, estoque único com evento, dependência de mão única e nada fiscal ou financeiro sem pessoa. O que muda:

1. **A ordem das entregas estava errada.** Pedidos vêm antes de estoque e preço. O resultado previsto do canal sobe para a entrega de pedidos.
2. **Entra uma preparação antes de tudo:** aplicativo cadastrado, documentação oficial lida e respostas reais gravadas. Sem ela, 36 histórias seriam escritas sobre suposição.
3. **Os avisos ganham caminho próprio**, com caixa de entrada no catálogo e defesa contra aviso forjado.
4. **O repasse deixa de depender da frente da API financeira.**
5. **Nove histórias são divididas e quatro entram.** São 37, todas P ou M. A estimativa passa de 9 a 11 semanas para **14 a 18**, com as três primeiras entregas em 8 a 10.

## 2. Entregas e histórias

### 2.1 Nova ordem **[PO]**

| Entrega | Histórias | O lojista passa a | Depende de fora |
|---|---|---|---|
| **M0 — Preparação** | MKT-000 | (nada visível) | Aplicativo cadastrado no canal (D-01) |
| **M1 — Conectar e vincular** | 00a, 00b1, 00b2, 00c1, 00c2, 00d1, 00d2, 00e1, 00e2 · 01a, 01b, 01c | Conectar a conta e ligar os anúncios aos produtos | — |
| **M2 — Pedidos e resultado previsto** | 00i1, 00i2, 00j1, 00j2, 00k1, 00o, 00l0, 00l, 00n · 01e, 01i | Receber os pedidos com reserva e ver quanto sobra em cada um | VND-02b-1 |
| **M3 — Estoque e preço** | 00f, 00g1, 00g2, 00h · 01d | Parar de vender o que não tem | — |
| **M4 — Nota e envio** | 00p, 00k2 · 01f, 01g | Emitir a nota, entregá-la ao canal e imprimir a etiqueta | VND-02b-2, VND-02b-3, DIFAL |
| **M5 — Repasse** | 00m1, 00m2 · 01h | Conferir e confirmar o repasse; resultado realizado | — |
| **Fechamento** | 01z | Homologação e implantação | — |

Por quê: com estoque antes de pedidos, o canal baixa a própria quantidade a cada venda e a varredura devolveria a unidade vendida, porque o ERP não soube da venda (UX 1, arquitetura 1). E o diferencial do produto, a margem por pedido, só depende do pedido importado e das tarifas: não precisa esperar o repasse (UX 6).

### 2.2 Histórias divididas e novas

| ID | História | Tam. | Origem |
|---|---|---|---|
| **MKT-000** | Preparação: aplicativo cadastrado, documentação oficial lida com login, números do conector conferidos e respostas reais, sem dado pessoal, gravadas como base dos testes de contrato | P | Segurança 10, arquitetura 9 |
| MKT-00b1 · 00b2 | Autorizar a conta e guardar o token · Renovar, reautorizar, desconectar e trocar o segredo do aplicativo | M · M | Arquitetura 14 |
| MKT-00c1 · 00c2 | Volta da autorização pelo domínio central · Avisos: caixa de entrada, roteamento e defesa | P · M | Arquitetura 2 |
| MKT-00d1 · 00d2 | Fila de chamadas: ordem, limite e orçamento do aplicativo · Saúde da integração | M · P | Arquitetura 3 |
| MKT-00e1 · 00e2 | Importar anúncios · Vincular: sugestões, lote e planilha | M · M | UX 4 |
| MKT-00g1 · 00g2 | Estoque publicado: cálculo, chaves e prévia · Envio por evento, varredura e disjuntor | M · M | UX 5, segurança 3 |
| MKT-00i1 · 00i2 | Pedido pago fora, no Vendas: origem, canal, preço e pagamento · Entrega, frete e reserva do disponível | M · M | Arquitetura 14 |
| MKT-00j1 · 00j2 | Importar pedido · Comprador, linha sem vínculo, vendido sem saldo e carrinho | M · M | Arquitetura 6 |
| MKT-00k1 · 00k2 | Cancelamento vindo do canal · Devolução de venda fora do caixa | M · M | A devolução só existe para o caixa |
| **MKT-00l0** | Características por origem de título: uma tabela no lugar das listas espalhadas | P | Arquitetura 11 |
| MKT-00m1 · 00m2 | Importar as liberações e conferir · Confirmar: baixa do título, despesas do canal e resultado | M · M | UX 7 |

Fora deste épico, mas pré-requisito, a **VND-02b** está subdimensionada (M, 11 critérios) e precisa virar três: **02b-1** separação, envio e entrega, sem fiscal (antes do M2); **02b-2** nota da venda, inclusive o arquivo da nota e a nota informada por fora; **02b-3** frete na venda e na nota (arquitetura 5).

## 3. Decisões de segurança

| # | Decisão | Origem | História |
|---|---|---|---|
| S-1 | **Erro do aplicativo não é erro da conta.** Falha de credencial do aplicativo pausa o aplicativo e alerta a plataforma; nenhuma conta muda de situação. Disjuntor: várias falhas definitivas em contas diferentes numa janela param as renovações. Troca do segredo com o novo e o antigo valendo juntos | Segurança 1 | 00b2, 00d1, 01a |
| S-2 | **Aviso forjado.** Limite por vendedor no roteador, além do limite por origem; lista de endereços de origem do canal como configuração; grava só os quatro campos lidos, nunca o corpo; formato do id conferido por tópico; recurso negado fica em memória curta para não reconsultar; fatia máxima do orçamento para reconsulta de aviso; teto de pendentes vira uma varredura, nunca descarte | Segurança 2, arquitetura 2 | 00c2, 00d1, 01b |
| S-3 | **Caixa de entrada no catálogo desde o início.** A rota de avisos não abre banco de empresa antes de responder: grava no catálogo e um job leva à empresa. Resposta sempre igual e no mesmo tempo. É um caminho de recepção novo, com adendo à ADR 0031, porque o receptor atual só valida credencial guardada e responde de formas diferentes | Segurança 9, arquitetura 2 | 00c2 |
| S-4 | **Vínculo não pode virar arma.** Quantidade por unidade vendida é inteira e maior ou igual a 1. Disjuntor de publicação: preço que cai ou estoque que sobe acima do limite, ou lote acima de N anúncios, fica retido até alguém com `marketplaces.approve` confirmar. Produto sem preço mínimo não tem preço publicado **[PO]** | Segurança 3 | 00e2, 00g2, 00h |
| S-5 | **Autorização à prova de consentimento induzido.** PKCE obrigatório; a volta só redireciona para endereço sob o domínio da plataforma; cookie de início conferido na volta (mesmo navegador); e-mail aos Proprietários a cada conta conectada; procedimento da plataforma para liberar um vendedor preso no índice | Segurança 4 | 00b1, 00c1 |
| S-6 | **Renovação.** Trava com dono, tempo de chamada menor que a trava, releitura antes de marcar "Acesso vencido". Conta guarda o ambiente em que nasceu: cópia do banco em outro ambiente nasce pausada. Item no roteiro de restauração | Segurança 5 | 00b2 |
| S-7 | **Dado do comprador.** Decidir a marcação de nome e endereço do terceiro como dado pessoal **antes** da importação de pedidos (adendo de ADR). Anexo bruto do repasse com prazo contado da importação. Retenção de backup escrita na política | Segurança 6 | 00j2, 00o, 00m1 |
| S-8 | **Documento do comprador não escreve em cadastro alheio.** Terceiro existente é reaproveitado sem preencher nada; o dado do canal fica no pedido. A eliminação só alcança terceiro criado pelo módulo | Segurança 7 | 00j2, 00o |
| S-9 | **Uma empresa não ocupa a fila.** Lote e tempo máximos por execução, com rodízio entre contas. Os avisos só vão a produção com a fila própria | Segurança 8 | 00d1 |
| S-10 | **Arquivo de repasse enviado por pessoa** sempre exige conciliação com o extrato e segregação, sem autoconfirmação, e leva o selo "arquivo enviado por {pessoa}" | Segurança 11 | 00m1, 00m2 |
| S-11 | Link "Ver no canal" só `https` e no endereço do canal. Etiqueta em PDF por padrão; ZPL com lista de comandos permitidos | Segurança 12 | 00e1, 01g |
| S-12 | **Saída da empresa.** Empresa suspensa ou módulo desligado: prazo para revogar o acesso no canal, apagar o token e liberar o vendedor no índice. O segredo do aplicativo só é lido pelo serviço de tokens, com teste de arquitetura | Segurança 13 | 00b2 |

## 4. Decisões de arquitetura

| # | Decisão | Origem | História |
|---|---|---|---|
| A-1 | **Fila serializada por (conta, tipo, chave):** um pedido pendente não sai enquanto o anterior da mesma chave está rodando. Orçamento do aplicativo por cotas reservadas no catálogo, não fração fixa por conta. Premissa registrada: um processo de jobs, dois trabalhadores para todas as filas | Arquitetura 3 | 00d1 |
| A-2 | **Evento de disponível com interesse por item**, não por empresa, e critério de latência do movimento à chamada | Arquitetura 7 | 00f, 00g2 |
| A-3 | **Conector sem forma de um canal só.** A chamada leva um autenticador que aplica a credencial, e não o token cru (a Shopee assina cada chamada; a Amazon pede token restrito). O contrato cresce por história. Antes de fixar os tipos de pedido e de repasse, uma rodada em papel da Shopee contra eles | Arquitetura 8 | 00a |
| A-4 | **Chave externa do pedido com a conta:** `<canal>:<conta>:<id>`. A origem `Marketplace` não é usada por aplicativo conectado: o critério que testava isso sai | Arquitetura, divergências | 00i1, 00j1, 01e |
| A-5 | **Contrato neutro no Vendas** para "pedido pago fora" (serve ao marketplace e, depois, à loja virtual), em vez de um contrato com nome de canal | Arquitetura 16 | 00i1 |
| A-6 | **Nenhum pedido some.** Pedido com linha sem vínculo aparece na lista de pedidos com "Aguardando vínculo", com prazo e as saídas "Vincular agora" e "Usar produto genérico" (configurável). Pedido do Full vira venda e título, **sem baixa de estoque** **[PO]** (D-15). O job que expira reservas ignora pedido de canal | Arquitetura 6 | 00j2, 01e |
| A-7 | **Repasse sem depender da frente da API financeira [PO].** A conta do lojista no canal é uma conta de recebimento; as liberações são conferidas com a conciliação de vários títulos para um lançamento, que já existe; falta só um contrato para lançar despesa sem ordem de pagamento. O lote de liquidação da ADR 0058 foi desenhado para aplicativo parceiro e não é reaproveitado (D-04 mudou) | Arquitetura 4 | 00m1, 00m2 |
| A-8 | **Margem tem um dono.** O Vendas expõe a margem por venda; o módulo de canais só acrescenta tarifas e imposto. Sem terceira fórmula | Arquitetura 12 | 00n |
| A-9 | **Receita pela data da venda**, como o código faz hoje. A D-14 estava errada e foi corrigida | Arquitetura, contradições | 00l, 00n |
| A-10 | **Dados.** Pendências e membros do carrinho em tabela, não em jsonb; cursor de varredura em tabela própria, fora da linha auditada; tipo de linha como texto conferido no domínio, sem `CHECK` fechado; tabelas de catálogo dentro do módulo de plataforma | Arquitetura 13 | 00a, 00j1 |
| A-11 | **Módulo de canal tem `view` e `edit`** (o dono de um provedor de avisos exige as duas). Decidido já na 00a | Arquitetura 10 | 00a, 01a |
| A-12 | **Adendos de ADR aceitos junto com a 0060:** 0031 (recepção de avisos), 0009 (rotas anônimas), 0008 (2FA no ato), 0007 (tipos de segredo) | Arquitetura 13 | ADR 0060 |
| A-13 | **CI.** Bloco próprio para os testes do módulo; uma varredura única "módulo desligado, nada muda" no lugar de um retrato por história | Arquitetura 15 | 00a |

## 5. Decisões de uso (UX)

| # | Decisão | Origem | História |
|---|---|---|---|
| U-1 | **Três chaves por conta, em ordem:** "Importar pedidos", "Enviar estoque" (só liga com a primeira ligada) e "Enviar preço" (desligada). Prévia completa e agrupada antes de ligar: "37 vão a zero · 12 caem mais da metade · 45 sobem", com confirmação própria para os que zeram. Pergunta ao conectar: "Outro sistema atualiza o estoque desta conta? Desligue lá antes de ligar aqui." | UX 5 | 00g1, 00h |
| U-2 | **Vincular quem tem centenas de anúncios.** Sugestão também por código de barras e por SKU sem diferença de maiúsculas e espaços ("Quase igual: confira"); exportar e importar vínculos por planilha; "Sem vínculo" ordenado pelas vendas dos últimos 30 dias; o passo mostra o peso: "21 anúncios sem vínculo respondem por 34% das suas vendas" | UX 4 | 00e2 |
| U-3 | **Permissão do auxiliar [PO].** Ação nova `marketplaces.ship`: imprimir etiqueta e corrigir o endereço de entrega, com o documento ainda mascarado. Grupo "Expedição" sugerido no seed | UX 2 | 00o, 01g |
| U-4 | **A visão geral abre com o diferencial:** "Este mês no Mercado Livre: vendeu R$ X, sobrou R$ Y (Z%)". O resultado previsto existe desde a entrega de pedidos | UX 6 | 00n |
| U-5 | **Imposto estimado [PO].** Sem nota do sistema, o resultado usa um percentual informado pelo dono, com o chip "Imposto estimado". Sem o parâmetro, "Sem imposto: falta a nota" | UX 6 | 00n |
| U-6 | **Repasse sem virar trabalho de contador.** O resultado passa a "realizado" quando as liberações do canal são importadas; a confirmação só governa a baixa do título e o resultado contábil. "Confirmar N repasses sem diferença" com um 2FA; tolerância por pedido configurável; visão por semana. Quem importa pode confirmar conforme o parâmetro de autoconfirmação da conciliação que já existe (FIN-10b), exceto arquivo enviado por pessoa (S-10) | UX 7 | 00m1, 00m2 |
| U-7 | **Uma fila só para o auxiliar**, a da lista de pedidos: "Marcar N como separados", "Emitir todas (12)" com uma confirmação, estado "Aguardando o canal aceitar a nota (3)", etiqueta sem confirmação (não tem efeito fiscal, financeiro nem de estoque) | UX 8 | 00p, 01g, VND-02b-1 |
| U-8 | **Sem DIFAL, a saída é o XML do lojista.** Enquanto o sistema não emite a nota interestadual a pessoa física, o lojista envia o XML emitido por fora; o ERP lê a chave e os impostos, confere e encaminha ao canal. O DIFAL é o portão de entrada do M4 | UX 3, arquitetura 5 | 00p |
| U-9 | **Nota sem clique por consentimento permanente [PO].** "Autorizo emitir sozinho as notas dos pedidos pagos deste canal", por conta, com 2FA e `fiscal.approve`, desligado por padrão. Preserva a regra de confirmação e fecha a distância para o concorrente | UX 14 | 00p |
| U-10 | **Pendências com saída.** "Vendido sem saldo" ganha "Ajustar estoque" e o prazo de despacho; "Vendido abaixo do mínimo" ganha "Marcar como visto"; "Cancelar ou devolver a nota" mostra até quando dá para cancelar. O que se resolve no painel do canal segue um padrão: "… no Mercado Livre (abre em outra aba)" e depois "Já fiz" | UX 9 | 00j2, 00k1 |
| U-11 | **Etiqueta.** PDF 10 × 15 por padrão; a escolha é do usuário, não da conta, e troca no diálogo | UX 10 | 01g |
| U-12 | **Reserva de segurança só em unidades** nesta fase. Em percentual, a última unidade nunca venderia | UX 16 | 00g1 |
| U-13 | **Avisos fora do sistema.** "Vendido sem saldo" e prazo de despacho vencendo também por e-mail. O selo da contadora fica só nos parâmetros e no repasse | UX 12 | 00d2 |
| U-14 | **Onde mora.** Configurações → Integrações tem só um cartão com link para Canais de venda. Pendências, ocorrências e saúde têm lugar na visão geral, que passa a ser especificada | UX 13 | 04-telas |
| U-15 | **Publicar anúncio continua fora**, com três paliativos: anúncio novo detectado vira o aviso "1 anúncio novo para vincular"; "Copiar o código para o SKU do anúncio" no produto; link para criar o anúncio no canal | UX 14 | 00e1, 00e2 |

## 6. Vocabulário **[PO]**

| Antes | Agora |
|---|---|
| Situação "Reautorizar" | Situação **"Acesso vencido"**; a ação é "Reautorizar" |
| "Token vence em 3 dias" | "O acesso à conta vence em 3 dias" |
| Conta de recebimento · mapa de contas das tarifas | **"Onde o dinheiro cai"** · **"Onde lançar cada tarifa"** |
| Tarifas do canal, com a comissão à parte | **Tarifas do canal** inclui a comissão; a fórmula mostra "− tarifas do canal (comissão, tarifa fixa, frete…)" |
| Liberações (aba) | **Repasses**; "liberação" só no detalhe, como termo do canal |
| Cobertura | "62% já confirmado pelo repasse" |
| Repasse não conciliado | **"Repasse ainda não conferido"** |
| Imposto não apurado | **"Sem imposto: falta a nota"** |
| "Pausada" para duas coisas | **"Pausada"** só por pessoa; canal não liberado é "Canal não liberado" |

## 7. Contradições corrigidas

Volta da autorização (rota de tela, e não da API); permissão de vincular (`edit`); foto do anúncio (sem foto: a política de conteúdo do site bloqueia imagem de fora); emitir nota a partir de pago ou de separado (parâmetro, padrão pago no canal); "marcar como despachado" e "etiqueta só uma vez" (saem); permissão da tarefa da nota (`fiscal.approve`); permissão do resultado (`sales.view_cost`, sem custo não há margem); tabela de preço da conta (uma fonte só, na conta); retenção (por empresa); colunas citadas nas histórias e ausentes do modelo; módulo desligado e o job de eliminação (a eliminação de dado pessoal roda mesmo com o módulo desligado, e é a única exceção).

## 8. O que continua em aberto

1. **Cadastro no Mercado Livre (D-01).** Passou a bloquear o início: sem o aplicativo não há MKT-000.
2. **DIFAL (D-03).** Abrir já a frente com a contadora e o EmissorFiscal; é o portão do M4.
3. **VND-02b em três partes.** A primeira é pré-requisito do M2.
4. **Se o acesso do Mercado Livre alcança o relatório de repasses do Mercado Pago.** Sem isso, o M5 pede uma segunda autorização do lojista. A MKT-000 responde.
5. **Como homologar "nota enviada ao canal".** O usuário de teste do canal roda em produção, e nota de homologação não sai do ambiente fiscal de teste. A MKT-01z fica com a conferência por resposta gravada e uma primeira nota real acompanhada na implantação.
6. **Segundo processo de jobs.** Se a fila própria não bastar com dois trabalhadores, entra uma história de infraestrutura.
7. As decisões **[PO]** das seções 2, 3, 4, 5 e 6.
