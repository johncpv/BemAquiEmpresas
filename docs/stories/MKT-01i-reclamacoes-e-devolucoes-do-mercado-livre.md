# MKT-01i — Reclamações e devoluções do Mercado Livre refletidas no pedido

| Campo | Valor |
|---|---|
| ID | MKT-01i |
| Título | O conector do Mercado Livre lê reclamações, devoluções, mediações e estornos de um pedido e os entrega ao núcleo como **Ocorrências**, com situação, valor e prazo, sem o texto do comprador e sem efeito no dinheiro |
| Tamanho | P |
| Marco | M3 — Pedidos |
| Status | Implementada (PR aberto, 14/12/2026) |
| Requisitos | [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípios 1, 5 e 7), §6 e §8.2 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §4 (Reclamações e devoluções, Avisos) e §6 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.4 (`channel_order_incidents`) e §5.1 (`GetIncidentsAsync`) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §9.2 · [telas](../integracoes/marketplaces/04-telas.md) §9 e §13 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §2 e §5 · [duvidas](../integracoes/marketplaces/duvidas.md) D-01 |
| Dependências | MKT-00k, MKT-01e, MKT-01b (avisos) |
| Bloqueia | MKT-01z |
| Repositórios | ERP |
| Ordem | 6 do M3 |

> **Números do canal são configuração.** Recursos de pós-venda, tópico de aviso, situações e prazos do Mercado Livre estão **a confirmar na documentação oficial**, logado, antes de codar; o tópico de reclamações **ficou sem fonte** (benchmark §6). O que varia entra em `Limits`, em `connector_limits` ou no mapa do conector.

## User story
Como **lojista que vende no Mercado Livre**, quero **ver no pedido do sistema quando o comprador abriu uma reclamação ou uma devolução e até quando preciso responder**, para **não perder o prazo, não ser pego de surpresa no repasse e saber que mercadoria está voltando**.

## Contexto (conferido no código em 03/12/2026)
- **Não há código do Mercado Livre no repositório** (a busca por `mercadolivre` e `IMarketplaceConnector` em `src/` não acha nada). O contrato é `GetIncidentsAsync(call, orderId)`, que devolve situação e valor de reclamação, devolução e estorno (02 §5.1).
- A tabela `channel_order_incidents`, as tarefas ("Receber a devolução", "Cancelar ou devolver a nota") e as telas de Ocorrências são da MKT-00k; lá o texto da reclamação não é guardado (02 §2.4).
- **A devolução de venda que existe no sistema é só a do caixa** (`src/Modules/Sales/BemAqui.Sales.Application/SaleReturnService.cs:61`, `:75`, `:107`, filtradas por `SaleChannel.Pos`): devolução de pedido de canal não dá entrada em estoque por conta própria.
- O pedido de venda não tem estado depois de `Paid` (`Sales.Contracts/SalesOrderContracts.cs:10-18`); `Delivered` é da VND-02b.
- O precedente de cliente HTTP externo sem redirecionamento e com lista de hosts está em `BuildingBlocks/Lookups/LookupsServiceCollectionExtensions.cs:22` e `Webhooks/OutboundUrlGuard.cs:47-51`.

## Glossário
- **Ocorrência:** reclamação (`Claim`), devolução (`Return`), mediação (`Mediation`) ou estorno (`Chargeback`) ligado a um pedido.
- **Prazo de resposta:** até quando o vendedor precisa responder no canal.
- **Motivo em código:** a categoria do motivo, de uma lista fixa do conector; nunca o texto do comprador.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** uma empresa sem `marketplace_mercadolivre` liberado, **quando** há aviso de pós-venda ou a varredura dispara, **então** nada é lido nem gravado, e pedido do backoffice, pedido da API de integração, venda e devolução do PDV ficam idênticos aos de hoje (teste: conector sem chamadas; retrato das respostas).

### Leitura
2. **Dado** um pedido com reclamação aberta, **quando** o núcleo chama `GetIncidentsAsync`, **então** o conector devolve a ocorrência neutra: tipo, id no canal, situação (`Open` ou `Closed`), resultado quando fechada, valor em disputa, data de abertura, prazo de resposta e o motivo em código (teste: resposta montada → objeto neutro).
3. **Dado** devolução, mediação e estorno, **quando** leio, **então** cada um vira o seu tipo neutro; a devolução informa se a mercadoria está a caminho ou foi recebida pelo canal, para o núcleo criar a tarefa "Receber a devolução" (MKT-00k) (teste: resposta montada por tipo).
4. **Dado** um carrinho, **quando** leio as ocorrências, **então** o conector consulta todos os membros e devolve as ocorrências ligadas ao mesmo pedido do núcleo (teste: resposta montada com ocorrência num dos membros).
5. **Dado** uma ocorrência que muda (prazo novo, fechada, valor alterado), **quando** é relida, **então** o conector devolve o estado atual, e o núcleo atualiza a mesma linha pelo id no canal, sem duplicar (teste: integração com duas leituras).
6. **Dado** situação ou tipo que o conector não conhece, **quando** traduzo, **então** a ocorrência entra como aberta, do tipo mais próximo, com o código "outro" e registro na Saúde: nunca é descartada em silêncio nem dada como resolvida (teste: resposta montada com valor inventado).

### Gatilho
7. **Dado** um aviso de pós-venda (quando o canal o envia) **ou** a varredura de conferência, **quando** disparam, **então** os dois levam à mesma reconsulta coalescida por pedido; sem o tópico de aviso disponível, a varredura sozinha traz as ocorrências dos pedidos pagos nos últimos N dias (N do conector) (teste: integração pelos dois caminhos).

### Segurança
8. **[Segurança]** **Dado** a reclamação, **quando** o conector a lê, **então** o **texto escrito pelo comprador, as mensagens da conversa e os anexos são descartados no conector**: não entram no objeto neutro, em tabela, em log nem em notificação; só situação, valor, datas e o motivo em código (teste: resposta montada com texto e anexo; varredura do objeto e do log).
9. **[Segurança]** **Dado** uma ocorrência relida, **quando** o pedido dela **não é da conta** que fez a chamada, **então** o conector devolve `NotFound` e nada é gravado; só o token da conta dona é usado, e ocorrência de uma conta ou empresa nunca aparece em outra (teste: dois tenants e duas contas, com o pedido trocado no aviso).
10. **[Segurança]** **Dado** o que o canal devolve, **quando** é lido, **então** é não confiável: corpo acima do tamanho máximo, JSON inválido, valor negativo, data impossível, id fora do tamanho e texto com HTML são recusados ou saneados com registro; o link "Responder no Mercado Livre" sai de um modelo de endereço do conector mais o id validado, nunca de endereço devolvido pelo canal (teste: respostas montadas malformadas e com endereço malicioso).
11. **[Segurança]** **Dado** qualquer ocorrência, **quando** é gravada, **então** **nenhum efeito fiscal, financeiro ou de estoque nasce**: não há reembolso lançado, título estornado, nota cancelada nem entrada de mercadoria; o conector só **lê** e não responde, não aceita nem recusa nada no canal; o valor fica para o repasse (teste: integração conferindo o que não foi tocado; conector só com chamadas de leitura).
12. **[Segurança]** **Dado** o código, os testes e o seed, **quando** a varredura roda, **então** não há reclamação, nome de comprador nem resposta real do Mercado Livre: só respostas montadas com dados fictícios; o nome do canal só aparece na pasta do conector e no `ModuleCatalog` (teste: varredura do repositório; teste de arquitetura).

### Telas e ajuda
13. **Dado** as telas de Ocorrências da MKT-00k, **então** esta história só acrescenta os nomes dos motivos e das situações do Mercado Livre em português, o link "Responder no Mercado Livre" e o prazo vindo do canal; os estados de carregando, vazio e erro são os daquelas telas, e a 400 px o prazo e a situação ficam no topo do cartão; `Ajuda/canais-ocorrencias.md` atualizada no mesmo commit; na reclamação aberta, o próximo passo oferecido é "Responder no Mercado Livre" e, na devolução recebida pelo canal, "Receber a devolução" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O conector traduz e não decide.** As tarefas e os alertas são do núcleo (MKT-00k).
- **Sem texto do comprador.** Só o mínimo para a pessoa saber que precisa agir e até quando.
- **Só leitura.** A resposta à reclamação é feita no canal.
- **Dinheiro no repasse.** O valor da ocorrência é informativo até a linha de estorno chegar (MKT-00m e MKT-01h).
- **Duas entradas, uma reconsulta:** aviso (se houver) e varredura, coalescidos por pedido, na fila (MKT-00d), em jobs com `tenantId`.
- **Tudo o que é do Mercado Livre mora na pasta do conector.** Sem migration.

## O que muda
- **Conector:** `GetIncidentsAsync` do Mercado Livre, mapa de tipos, situações e motivos, tradução de erros; o tópico de pós-venda no leitor de avisos, se o canal o oferecer.
- **Modelo, contratos, eventos, permissões, jobs:** nada novo.
- **Front:** textos dos motivos e das situações e o link; OpenAPI e cliente gerado.

## Telas e estados
- **Ocorrências** (`/app/canais/ocorrencias`) e **aba Ocorrências** do pedido (`/app/loja/pedidos/$id`): as da MKT-00k, com os textos do Mercado Livre e "Responder no Mercado Livre".

## Plano de testes
- **Contrato do conector, `MercadoLivreIncidentConnectorTests`:** respostas montadas de reclamação aberta e fechada, devolução a caminho e recebida, mediação, estorno, carrinho, tipo e situação desconhecidos, corpo com texto e anexo, corpos malformados, erros do canal.
- **Integração (Testcontainers) com a MKT-00k:** ocorrência criada e atualizada sem duplicar; tarefa de devolução; aviso e varredura levando à mesma reconsulta; pedido trocado; dois tenants; nenhum efeito fiscal, financeiro ou de estoque.
- **Varredura:** nenhum dado real; nome do canal só no conector.
- **Vitest:** textos, link e prazo.
- **Homologação com usuários de teste:** MKT-01z.

## Fora do escopo
- As tarefas, os alertas e as telas de Ocorrências (**MKT-00k**).
- Linha de estorno e conciliação (**MKT-00m**, **MKT-01h**).
- Responder, aceitar ou recusar reclamação e devolução pelo ERP; mensagens e perguntas do comprador.
- Entrada no estoque da mercadoria devolvida (ver MKT-00k, Pontos em aberto).
- Reputação da conta no canal.
- E2E e homologação (MKT-01z).

## Pontos em aberto
- **Tópico de aviso de reclamações sem fonte (benchmark §6; D-01).** Premissa: a varredura é o caminho garantido; o aviso entra se a documentação oficial o confirmar, sem mudar o desenho.
- **Janela da varredura de ocorrências.** Premissa: pedidos pagos nos últimos N dias, com N configurável no conector (a definir pela regra do canal para abrir reclamação). Não está em duvidas.md.
- **Prazo e motivo.** As telas (§9) mostram os dois e o modelo (02 §2.4) não tem as colunas. Premissa: `respond_by` e `reason_code`, criados na MKT-00k; aqui só são preenchidos.
- **Situação desconhecida.** Premissa: entra como aberta, nunca como resolvida.
- **Texto da reclamação.** Premissa: não é guardado nem mostrado; a pessoa lê no canal.

## Implementação (14/12/2026)
Pela documentação pública, sem chamada real ao canal; HTTP simulado nos testes (`MercadoLivreIncidentConnectorTests`, `MercadoLivreIncidentTests`).

- **Contrato:** `GetIncidentsAsync(call, orderId, meter)` devolve `ChannelIncidentPage` (ocorrências neutras + observações); `GetIncidentsCalls` (custo mínimo, 1); `IncidentReasonName` e `IncidentOutcomeName` (nomes em português para a tela). Janela e intervalo da varredura em `ConnectorLimits.IncidentWindow` e `IncidentSweepInterval` (zero = canal sem ocorrências: sem varredura). Sem migration, sem permissão nova.
- **Fila:** tipo `orders.incidents` (chave = a do espelho; no carrinho, lê cada pedido, até 20). Custo declarado = 1; as leituras de devolução e os outros pedidos do carrinho são cobrados depois por `CallsExtra`, pelo medidor; o que não foi usado volta por `CallsUnused`.
- **Gatilho:** a varredura de 30 minutos pede a releitura dos pedidos importados e pagos nos últimos 60 dias e dos que têm ocorrência aberta, em voltas (100 por conta a cada passada; nova volta só depois de 4 horas), com a posição em `sync_cursors` (`orders.incidents`). O aviso de pós-venda **não** foi ligado (tópico sem fonte).
- **Mercado Livre:** busca `/post-purchase/v1/claims/search?resource=order&resource_id={pedido}` e, para reclamação com devolução, `/post-purchase/v2/claims/{id}/returns` (até 5 por pedido). 403 na busca (recurso principal) = `NotFound`; 403 na devolução (sub-recurso) = a devolução entra sem andamento. Só são lidos ids, códigos e datas: descrição, mensagens e anexos nunca são lidos. Nenhum valor é lido: a ocorrência entra sem valor.
- **Tradução:** tipos conhecidos → reclamação; `return(s)` ou `related_entities` com `return` → devolução; etapa `dispute` → mediação; `opened`/`closed` → aberta/fechada. Tipo ou situação desconhecidos → reclamação **aberta** com motivo `other` e aviso `incident_unknown` na Saúde. Andamento da devolução no resultado em código (`return_shipped`, `return_delivered`, `return_received_by_channel` quando entregue em depósito do canal...); etiqueta gerada, a caminho e entregue pedem "Receber a devolução" (MKT-00k). Prazo de resposta = menor `due_date` das ações obrigatórias do vendedor.
- **Link:** "Responder no Mercado Livre" usa o modelo do painel do pedido do conector (MKT-01e) com o número validado; nenhum endereço devolvido pelo canal é usado.

### Revisão do PR #469
- **M1:** reclamação que muda de tipo no canal (vira mediação ou devolução, mesmo id) fecha a linha do tipo anterior com o resultado `superseded` ("Mudou de tipo no canal"): sai das abertas, do aviso de prazo e da varredura.
- **B1:** a volta da varredura pede primeiro os pedidos com ocorrência aberta e depois os da janela; a posição é por chave (id; na janela, data do pagamento e id), não por deslocamento.
- **B2:** teto de 12 chamadas por reconsulta; no carrinho, o início gira a cada volta para os pedidos que sobraram serem lidos na próxima.
- **B3:** no carrinho, pedido negado ou recusado pelo canal fica de fora com registro na Saúde; os outros seguem.
- **B5:** só entra reclamação com `resource_id` igual ao pedido; sem ele, fica de fora.
- **Pendências registradas (B4 e B6 da revisão):** ficam para depois do merge, conforme a revisão do PR #469.

### A confirmar na MKT-000b
- Caminhos, parâmetros e campos da busca de reclamações e da devolução; os valores de `type`, `stage`, `status` e do andamento da devolução; o destino `warehouse`.
- Prefixos do motivo (`PNR`, `PDD`, `CS`) e os códigos de `resolution.reason`.
- Se há valor em disputa em algum recurso de pós-venda (hoje a ocorrência entra sem valor).
- Tópico de aviso de reclamações (D-01): se existir, entra no leitor de avisos levando à mesma reconsulta `orders.incidents`.
- Janela de 60 dias e intervalo de 4 horas (regra do ERP sobre o prazo do canal para abrir reclamação).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M3) e do benchmark. | Claude |
| 14/12/2026 | 1.0 | Implementada: leitura de reclamações, devoluções e mediações, varredura por pedido e nomes em português na tela. | Claude |
