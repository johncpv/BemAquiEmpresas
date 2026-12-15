# MKT-00k2 — Devolução de venda fora do caixa

| Campo | Valor |
|---|---|
| ID | MKT-00k2 |
| Título | O módulo Vendas ganha a devolução da venda de um pedido pago fora, pelo backoffice, que hoje só existe para o caixa do PDV: a pessoa confere o que voltou, escolhe o que retorna ao estoque e confirma a entrada; a tarefa "Receber a devolução" do pedido do canal passa a levar a essa tela, e nenhum dinheiro é movimentado |
| Tamanho | M |
| Entrega | M4 — Nota e envio |
| Status | Done (13/12/2026; PR aberto, aguardando merge) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.1 e §2.2 (linha "MKT-00k1 · 00k2": a devolução só existe para o caixa), A-5, A-6 e U-10 · [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípios 4 e 5) e §5 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §9.2 · [telas](../integracoes/marketplaces/04-telas.md) §9 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §8 · PDV-06 (devolução no caixa) · ADR 0023 (motor de estoque) · VND-02b-1 e VND-02b-2 |
| Dependências | MKT-000, MKT-00i1 e MKT-00i2 (pedido pago fora e venda sem movimento de estoque), MKT-00k1 (tarefa "Receber a devolução"), VND-02b-1 (estados depois de `Paid`). A nota de devolução depende da VND-02b-2 e da MKT-00p, da mesma entrega |
| Bloqueia | MKT-01z |
| Repositórios | ERP |
| Ordem | 2 do M4 |

> **Só acréscimo.** A devolução, a troca e o vale-troca do caixa (PDV-06) não mudam em nada. O caminho novo é outro serviço, sem caixa, sem sessão e sem dinheiro. No `Sales` ele se chama devolução de venda de pedido pago fora, sem nome de canal (A-5).

## User story
Como **dono ou auxiliar de uma loja que vende em marketplace**, quero **registrar no sistema a mercadoria que o comprador devolveu e dar entrada dela no estoque com um clique conferido**, para **o saldo voltar a bater com a prateleira, a venda devolvida sair do meu resultado e eu não precisar inventar um ajuste de estoque para isso**.

## Contexto (conferido no código em 03/12/2026)
- **A devolução de venda que existe é só a do caixa do PDV.** O `SaleReturnService` (`src/Modules/Sales/BemAqui.Sales.Application/SaleReturnService.cs:15-20`) é "devolução, troca e vale-troca no caixa (PDV-06). Só com rede e só no caixa do aparelho": a busca da venda filtra `s.Channel == SaleChannel.Pos && s.StoreId == context.StoreId` (`:61`, `:75`), o pedido de devolução também (`:107`), e a conclusão exige o contexto do caixa pelo cookie e só enxerga a devolução do próprio caixa (`:180-191`, `r.RegisterId == context.RegisterId`).
- Pedir (`RequestAsync`, `:99`) valida itens, quantidades, prazo de troca e o tipo de reembolso (`RefundKind`: vale-troca, dinheiro, estorno no cartão; `SaleReturnReportService.cs:24-28`). Concluir (`ApproveAsync`, `:177`) faz tudo numa transação: trava por venda (`:203`), confere o que ainda pode voltar (`:222-232`), supervisor por PIN (`:246-262`), dinheiro da gaveta (`:264-275`), e então a venda muda de situação, o estoque recebe a entrada de devolução ou a perda pelo `IStockMovements`, e nasce o vale-troca.
- O que se aproveita: a entidade `SaleReturn` e as linhas, a regra do que ainda pode voltar (`ReturnRules.Returnable`), a trava por venda, a entrada de devolução no motor de estoque e o tratamento de kit (o serviço recebe `IKits`).
- O que **não** serve ao pedido pago fora: loja, caixa, aparelho, sessão, PIN do supervisor, prazo de troca da loja e os três tipos de reembolso. O comprador do canal é reembolsado pelo canal.
- A MKT-00k1 cria a tarefa "Receber a devolução" e, até esta história, só oferece "Marcar como recebida".
- A venda sem movimento de estoque (pedido despachado pelo centro do canal) é da MKT-00i2.

## Glossário
- **Devolução fora do caixa:** devolução de venda de pedido pago fora, registrada pelo backoffice.
- **Volta ao estoque:** a peça devolvida que entra de novo no disponível.
- **Não volta:** a peça devolvida que não pode ser vendida (avariada, incompleta); fica registrada como perda da devolução.
- **Reembolso de fora:** o dinheiro devolvido ao comprador pela fonte do pagamento (o canal), que o ERP só enxerga no repasse.

## Critérios de aceite

### Regressão: o caixa não muda
1. **Dado** a varredura única "módulo desligado, nada muda" da MKT-00a (A-13), **quando** esta história entra, **então** a varredura ganha o caso "devolução do caixa": pedir e concluir devolução, troca e vale-troca no PDV dão as mesmas respostas, movimentos, valores e relatórios de hoje, com e sem `marketplaces` liberado; a migration só acrescenta colunas anuláveis ou torna anuláveis as colunas de caixa da devolução, sem mudar linha existente (teste: caso novo na varredura da MKT-00a, sem retrato próprio; classes da PDV-06 sem alteração; migration sobre cópia).
2. **Dado** o relatório de devoluções do caixa e o fechamento de sessão, **quando** existe devolução fora do caixa, **então** ela **não** aparece neles nem altera total de sessão, gaveta ou vale-troca (teste: integração com as duas devoluções no mesmo dia).

### Registrar a devolução
3. **Dado** uma venda de pedido pago fora, concluída e não cancelada, **quando** abro "Registrar devolução" no pedido (`sales.approve`), **então** a tela vem preenchida com as linhas da venda, a quantidade que ainda pode voltar em cada uma e, quando a tarefa "Receber a devolução" trouxe a ocorrência do canal, com as linhas e quantidades dela já marcadas (teste: integração; Vitest).
4. **Dado** as linhas escolhidas, **quando** confirmo, **então** a quantidade de cada linha não passa do que foi vendido menos o que já voltou (422 com o nome do item); a devolução pode ser total ou parcial e pode haver mais de uma por venda, até o limite (teste: integração com duas devoluções parciais seguidas e uma terceira acima do limite).
5. **Dado** duas pessoas concluindo devolução da mesma venda ao mesmo tempo, **quando** confirmam, **então** a trava por venda deixa passar uma de cada vez e a soma nunca passa do vendido; confirmar duas vezes a mesma devolução devolve a existente, sem segunda entrada (teste: integração em paralelo; repetição).
6. **Dado** uma venda de pedido que **não** é pago fora (pedido cobrado pelo ERP) ou uma venda do caixa, **quando** tento esta devolução, **então** responde 409 `return_not_available` com "Esta venda é devolvida pelo caixa ou pelo cancelamento do pedido."; venda cancelada responde "A venda foi cancelada: não há o que devolver." (teste: integração por caso).

### Entrada no estoque, com confirmação
7. **Dado** a devolução em registro, **quando** chego ao passo do estoque, **então** escolho, por linha, **"Volta ao estoque"** ou **"Não volta"** (com o motivo), o local de destino vem preenchido com o local do pedido e pode ser trocado por outro local ativo, e o resumo diz o efeito antes do botão ("3 unidades voltam ao estoque do Depósito. 1 não volta: avariada."); só o botão **"Dar entrada"** grava (teste: Vitest; integração conferindo que nada muda antes da confirmação).
8. **Dado** a confirmação "Dar entrada", **quando** grava, **então**, numa transação, a devolução fica concluída, a venda muda para devolvida (total ou parcialmente), o estoque recebe a **entrada de devolução** pelo motor, ao custo da saída original, no local escolhido, e o que "não volta" é registrado como perda da devolução, sem entrar no disponível; a resposta diz "Entrada feita" e oferece o próximo passo (teste: integração conferindo movimentos, custo, saldo e situação da venda).
9. **Dado** uma linha de **kit**, **quando** dou entrada, **então** voltam os componentes, nas quantidades da composição da venda, e posso marcar "não volta" por componente (teste: integração com kit de dois componentes).
10. **Dado** a venda **sem movimento de estoque** (pedido despachado pelo centro do canal, A-6), **quando** registro a devolução, **então** não há passo de estoque: a tela diz "Este pedido foi enviado pelo canal: a mercadoria não volta para o seu estoque por aqui" e a devolução só reduz a venda (teste: integração conferindo o saldo).
11. **Dado** a entrada feita, **quando** o disponível sobe, **então** o evento do Estoque sai como em qualquer entrada e o estoque publicado dos canais acompanha (MKT-00g2), sujeito ao disjuntor de publicação (teste: integração com o consumidor de teste).

### Dinheiro e nota
12. **Dado** a devolução de venda de pedido pago fora, **quando** é concluída, **então** **nenhum dinheiro é movimentado**: não há reembolso, vale-troca, estorno no cartão, saída de caixa, baixa nem estorno de título; a receita da venda é reduzida pelo valor devolvido, na data da devolução, e a tela diz "O reembolso é feito pelo canal. O efeito no dinheiro aparece no próximo repasse" (teste: integração conferindo que nenhum lançamento financeiro nasce e o valor da receita).
13. **Dado** a venda com **nota autorizada**, **quando** registro a devolução, **então** a tela mostra o passo "Nota de devolução" com a situação ("Falta emitir", "Emitida") e a ação "Emitir nota de devolução", que leva ao Fiscal e exige `fiscal.approve`; esta história **não emite nem cancela nota**, e a entrada no estoque e a nota são dois atos de pessoa, cada um com a sua confirmação (teste: integração conferindo que nenhuma nota nasce; Vitest do passo).

### Ligação com o pedido do canal
14. **Dado** a tarefa "Receber a devolução" (MKT-00k1), **quando** a abro depois desta história, **então** a ação principal passa a **"Registrar a devolução"**, que leva a esta tela com o pedido e as linhas preenchidos; concluída a devolução, o Vendas publica o evento e o módulo de canais fecha a tarefa sozinho, com quem e quando (teste: integração do consumidor).
15. **Dado** uma ocorrência de devolução no canal, **quando** é relida, **então** **nada desta história acontece sozinho**: a devolução só nasce pelo clique de uma pessoa, mesmo quando o canal já diz que recebeu a mercadoria (teste: integração conferindo saldo e venda depois da reconsulta).

### Segurança
16. **[Segurança]** **Dado** as rotas de registrar, concluir e ler a devolução fora do caixa, **quando** recebem venda, pedido, devolução ou local de **outra empresa**, **então** respondem 404 igual ao de id inexistente; registrar e concluir exigem `sales.approve`, não podem ser feitos por aplicativo conectado, e a conclusão é auditada com quem, quando, as quantidades e o local; a origem "fora do caixa" nunca vem do corpo da requisição, e as rotas do caixa continuam sem enxergar venda de pedido (teste: integração de IDOR; tentativa com credencial de aplicativo; tentativa pelo caixa).
17. **[Segurança]** **Dado** a devolução e os eventos dela, **quando** são gravados, **então** não levam nome, documento nem endereço do comprador, nem o texto da reclamação; o motivo de "não volta" é de lista fixa mais texto curto sem HTML; e o evento publicado tem só ids e quantidades (teste: retrato do contrato do evento; canário de dado pessoal no log e no outbox).

### Telas, ajuda e acessibilidade
18. **Dado** a tela "Registrar devolução" e a aba Devoluções do pedido, **quando** abro, **então** vejo os passos em ordem (o que voltou, estoque, nota quando houver), o resumo do efeito antes de cada confirmação e a situação com texto e ícone; estados de carregando (esqueleto), vazio ("Nenhuma devolução registrada neste pedido.", com "Registrar devolução") e erro ("Não foi possível carregar a devolução", com "Tentar de novo"); a 400 px cada linha vira cartão com a escolha "Volta ao estoque" ou "Não volta" como botões de 44 px; `Ajuda/loja-pedido-devolucao.md` escrita e `Ajuda/loja-pedido.md` e `Ajuda/canais-ocorrencias.md` atualizadas no mesmo commit, com `<Dica>` em "Não volta" e em "Reembolso pelo canal"; feita a entrada, o próximo passo oferecido é "Emitir nota de devolução" (quando a venda tem nota) ou "Ver repasses" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **A devolução do caixa não muda.** O serviço novo (`OrderSaleReturnService`) reaproveita a entidade, a regra do que pode voltar, a trava por venda e a entrada no motor, e não tem caixa, sessão, supervisor por PIN, prazo de troca nem reembolso.
- **Entrada no estoque só com confirmação**, com o resumo do efeito antes do botão. O sistema sugere (linhas da ocorrência, local do pedido), mas não decide.
- **Sem dinheiro.** O reembolso é de fora; o acerto chega pelo repasse (MKT-00m1 e 00m2). A devolução só reduz a venda.
- **Nota é do Fiscal.** A devolução aponta e não emite.
- **Só venda de pedido pago fora** nesta fase. A devolução de pedido cobrado pelo ERP (com reembolso ao cliente) fica fora.
- **Sem nome de canal no `Sales` (A-5).**
- **Migration só aditiva.**

## O que muda
- **Colunas (aditivas) na devolução de venda:** a marca de origem da devolução (caixa ou fora do caixa), o pedido de venda, o local de destino, e, por linha, "volta ao estoque" e o motivo de "não volta"; as colunas de loja, caixa, aparelho e sessão passam a anuláveis se hoje forem obrigatórias; o tipo de reembolso ganha o valor "de fora" (texto), usado só aqui.
- **Aplicação (`Sales.Application`):** `OrderSaleReturnService` (registrar, concluir, ler); o relatório de devoluções do caixa filtra a origem.
- **Contratos:** evento `SaleReturnCompleted` (ou o que já existir para a devolução do caixa, com a origem), só com ids e quantidades; consumido pelo módulo de canais para fechar a tarefa.
- **Endpoints (`/api/v1/sales`):** devoluções do pedido (lista, registrar, concluir).
- **Permissões:** `sales.approve` (registrar e concluir), `sales.view` (ver); `fiscal.approve` para a nota, no Fiscal. Nenhuma nova.
- **Jobs:** nenhum.
- **Front:** "Registrar devolução" e a aba Devoluções no pedido; a ação nova na tarefa "Receber a devolução"; OpenAPI e cliente gerado.

## Telas e estados
- **Pedido** (`/app/loja/pedidos/$id`), aba **Devoluções** e a tela **Registrar devolução** (`/app/loja/pedidos/$id/devolucao`): passos "O que voltou", "Estoque" e "Nota de devolução".
- **Ocorrências** (`/app/canais/ocorrencias`) e **Minha pauta:** a tarefa "Receber a devolução" com "Registrar a devolução".

## Plano de testes
- **Unidade:** o que ainda pode voltar; efeito por linha (volta ou não volta); kit; decisão do passo de estoque para venda sem movimento.
- **Integração (Testcontainers), `OrderSaleReturnTests`:** total, parcial e repetida; acima do limite; paralelo; venda que não é de pedido pago fora; venda cancelada; entrada com custo e local; não volta; kit; centro do canal; evento do Estoque depois da entrada; nenhum lançamento financeiro; venda com nota (nenhuma nota nasce); tarefa fechada pelo evento; ocorrência que não devolve sozinha; IDOR; aplicativo recusado; canário de dado pessoal.
- **Regressão:** caso "devolução do caixa" na varredura única da MKT-00a; classes da PDV-06; relatório de devoluções e fechamento de sessão.
- **Arquitetura:** nenhum nome de canal no `Sales`; o serviço novo não referencia `Pos.Contracts`.
- **Vitest:** os passos, o resumo do efeito, as confirmações, estados e 400 px.

## Fora do escopo
- A tarefa "Receber a devolução" e as ocorrências (**MKT-00k1**); ler devoluções do Mercado Livre (**MKT-01i**).
- Emitir a nota de devolução e cancelar nota (Fiscal, FIS-03b; **MKT-00p**).
- Linha de estorno e conferência no repasse (**MKT-00m1**, **MKT-00m2**).
- Devolução de pedido cobrado pelo ERP, com reembolso ao cliente; troca de produto; vale-troca fora do caixa.
- Devolução feita no canal sem a mercadoria voltar (o canal reembolsa e o comprador fica com a peça): é só ocorrência e linha de repasse.
- E2E (MKT-01z).

## Pontos em aberto
- **Fechado (revisão §2.2): "Receber a devolução" sem fluxo.** A devolução de venda só existia para o caixa (`SaleReturnService`); esta história cria a de fora do caixa, M, na entrega M4.
- **Fechado (A-6): pedido do centro do canal.** A devolução não dá entrada no estoque da empresa.
- **Até o M4.** Entre o M2 e esta história, a mercadoria devolvida entra por ajuste de estoque feito por pessoa (aviso na tarefa da MKT-00k1). A confirmar com o PO se a homologação do M2 aceita esse intervalo.
- **Permissão.** Premissa: `sales.approve` para registrar e concluir, porque desfaz receita e mexe em estoque. Alternativa: `sales.edit` para registrar e `sales.approve` só para concluir (segregação).
- **Ordem entre a entrada no estoque e a nota de devolução.** Premissa: dois atos independentes, os dois por pessoa, com a tela mostrando o que falta. Precisa da contadora: se a mercadoria só pode entrar depois da nota de devolução (ou da nota de entrada, para comprador pessoa física). Não está em duvidas.md.
- **Data da redução da receita.** Premissa: a data da devolução, e não a da venda (coerente com a A-9: a receita da venda fica na data da venda). A confirmar com a contadora.
- **Destino do que "não volta".** Premissa: registro de perda da devolução, como o caixa faz hoje. Alternativa: local de avaria, se a empresa tiver um.
- **Colunas de caixa da devolução.** O código não foi lido até a configuração da tabela; se loja, caixa e sessão forem obrigatórias, passam a anuláveis (aditivo, sem perda).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): história nova, nascida da divisão da MKT-00k; cria a devolução de venda fora do caixa, que só existia para o PDV, com entrada no estoque por confirmação; entrega M4; sem dinheiro (o reembolso é do canal); pedido do centro do canal sem entrada (A-6); sem nome de canal no Vendas (A-5); um caso a mais na varredura única da MKT-00a (A-13). | Claude |
| 13/12/2026 | 1.0 | Implementada. Premissas: `sales.approve` para registrar, dar entrada e descartar (sem ação nova); entrada no estoque e nota como dois atos independentes; redução da receita na data da devolução; "não volta" como perda da devolução (entra e sai na mesma hora, como no caixa); uma devolução em registro por venda de cada vez (índice único parcial), com "Descartar"; vinda da tarefa, a tela marca o que ainda pode voltar (a ocorrência do canal não traz as linhas); a tarefa "Receber a devolução" fecha para todas as ocorrências de devolução abertas do pedido; "Marcar como recebida" segue como ação secundária. | Claude |
| 13/12/2026 | 1.1 | Revisão de segurança do PR #459: A1, a devolução vale só para pedido enviado ou entregue; o pedido pago e não enviado responde 409 `return_not_available` e orienta a cancelar. O enviado pelo centro do canal, que fica em Pago, é a exceção. M1, no kit, a linha "volta" se algum componente voltar; o resumo é por componente, igual no servidor e na tela, e a margem desconta só o custo dos componentes que voltaram (`restocked_cost` na linha). M2, lote, série e serviço não contam como entrada (resumo, quantidade do evento e margem), e a tela avisa antes de confirmar o que fica para o estoquista. M3, o passo "Nota de devolução" só aparece depois de uma entrada e leva ao Fiscal ("Emita ou confira no Fiscal"); esta história não lê a nota de devolução emitida, e a MKT-00p garante uma nota por devolução. B1, a tarefa "Receber a devolução" não fecha no pedido com "Confirmar cancelamento", porque ali a mercadoria volta pelo estorno. B2, a devolução com item de estoque aceita total zero (brinde). B3, o `Down` da migration preenche os nulos antes do NOT NULL, e o índice único fica com o nome da configuração. B4, `SaleReturnLine` passa a ser auditada. | Claude |
