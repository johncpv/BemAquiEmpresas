# MKT-01e — Pedidos do Mercado Livre: pedido, carrinho e dados de faturamento do comprador

| Campo | Valor |
|---|---|
| ID | MKT-01e |
| Título | O conector do Mercado Livre lê o pedido, junta os pedidos de um mesmo carrinho num só, lê o envio e os dados de faturamento do comprador e entrega tudo ao núcleo nos tipos neutros, para a importação da base criar o Pedido do canal |
| Tamanho | M |
| Marco | M3 — Pedidos |
| Status | Draft (a revisar) |
| Requisitos | [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípios 1, 7 e 10), §6 e §8.2 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §4 (Avisos, Carrinho, Dados fiscais do comprador, Comissão, Testes) e §6 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §1, §2.4, §5.1, §8 e §9 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §1.2, §4 e §8 · [telas](../integracoes/marketplaces/04-telas.md) §7 e §8 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §2, §5, §8 e §11 · [duvidas](../integracoes/marketplaces/duvidas.md) D-01, D-10, D-11, D-15 |
| Dependências | MKT-00j, MKT-01b (avisos do Mercado Livre e reconsulta), MKT-01c (anúncios) |
| Bloqueia | MKT-01f, MKT-01g, MKT-01h, MKT-01i, MKT-01z |
| Repositórios | ERP |
| Ordem | 5 do M3 |

> **Números do canal são configuração.** Nomes de recurso, de campo (`pack_id`, `sale_fee`), situações e limites do Mercado Livre citados aqui vieram de trecho de busca (benchmark §4) e estão **a confirmar na documentação oficial**, logado, antes de codar. O que varia entra em `Limits`, em `connector_limits` ou no mapa de situações do conector.

## User story
Como **lojista que vende no Mercado Livre**, quero **que cada compra de lá, mesmo a que o comprador fez em carrinho com vários anúncios, chegue ao sistema como um pedido só, com o que eu preciso para faturar**, para **separar uma vez, emitir uma nota e despachar um pacote**.

## Contexto (conferido no código em 03/12/2026)
- **Não há código do Mercado Livre no repositório** (a busca por `mercadolivre` e `IMarketplaceConnector` em `src/` não acha nada). O contrato do conector é o de 02 §5.1: `GetOrderAsync`, `ListOrdersAsync`, `GetBuyerBillingAsync`, `GetShipmentAsync`, com erros neutros.
- O que a base faz com o que o conector devolve é da MKT-00j (espelho, vínculo, comprador, reserva, marcas) e o que o Vendas grava é da MKT-00i. O pedido de venda aceita até 200 linhas (`src/Modules/Sales/BemAqui.Sales.Domain/SalesOrderRules.cs:35`) e o id externo até 80 caracteres (`Sales.Infrastructure/SalesOrderConfigurations.cs:25`).
- O terceiro só marca como dado pessoal documento, e-mail, telefone e notas (`src/Modules/Parties/BemAqui.Parties.Domain/Party.cs:20-22`, `:45-49`, `:59-60`); o modelo proíbe gravar telefone e e-mail do comprador (02 §5.7, D-11).
- O precedente de cliente HTTP externo sem redirecionamento e com lista de hosts está em `BuildingBlocks/Lookups/LookupsServiceCollectionExtensions.cs:22` e `Webhooks/OutboundUrlGuard.cs:47-51` e `:160`.
- Pelo benchmark (§4, a confirmar): o aviso de pedido traz só o recurso e o tópico; o carrinho agrupa pedidos pelo identificador de pacote; os dados fiscais do comprador ficam **fora** do pedido, numa consulta própria de faturamento; a tarifa de venda vem por item; não há ambiente de teste, só usuários de teste em produção.
- O que o canal mascara do comprador, e por quanto tempo o dado pode ser guardado, **ficou sem fonte** (benchmark §6).

## Glossário
- **Carrinho:** vários pedidos do mesmo comprador pagos juntos e enviados num pacote; no núcleo, um pedido só.
- **Membro:** cada pedido do canal que compõe o carrinho.
- **Dados de faturamento:** nome ou razão social, CPF ou CNPJ, inscrição estadual e endereço fiscal que o canal entrega para a nota.
- **Resposta montada:** resposta de API escrita para o teste, com dados fictícios.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** uma empresa sem `marketplace_mercadolivre` liberado, **quando** chega aviso do Mercado Livre ou a varredura dispara, **então** nenhum pedido é lido nem criado, as contas do canal ficam somente leitura, e pedido do backoffice, pedido da API de integração e venda do PDV ficam idênticos aos de hoje (teste: conector sem chamadas; retrato das respostas).

### Pedido
2. **Dado** um pedido simples, **quando** o núcleo chama `GetOrderAsync`, **então** o conector devolve os dados neutros: id e número no canal, datas, linhas (anúncio, variação, título, quantidade, preço unitário e tarifa de venda do item), mercadoria, frete pago pelo comprador, desconto, total, valor pago, moeda e o id e o apelido do comprador (teste: resposta montada → objeto neutro).
3. **Dado** a situação do pedido e dos pagamentos no canal, **quando** traduzo, **então** vale o mapa do conector para `PendingPayment`, `Paid`, `Cancelled` e as demais; situação **desconhecida** nunca vira "pago": fica como não pago, com registro na Saúde (teste: tabela de situações, com uma inventada).
4. **Dado** pedido com mais de um pagamento, ou pagamento aprovado em parte, **quando** traduzo, **então** só é `Paid` quando o aprovado cobre o total; o valor pago informado é a soma do aprovado (teste: resposta montada).
5. **Dado** desconto de cupom ou de campanha, **quando** traduzo, **então** o que é concedido pelo vendedor entra em desconto do pedido, e o que é subsídio do canal **não** reduz o preço do pedido (o canal repassa a diferença e ela aparece nas tarifas e no repasse) (teste: resposta montada dos dois casos).
6. **Dado** o envio do pedido, **quando** leio (`GetShipmentAsync`), **então** devolvo o endereço de entrega, o modo como o canal o chama, o tipo neutro (etiqueta do canal, transportadora do vendedor, centro do canal, retirada), o prazo de despacho e o custo de frete do vendedor; envio atendido pelo centro do canal vem com `fulfillment = Channel` (D-15) (teste: resposta montada por tipo).
7. **Dado** linha de anúncio com variação ou de anúncio de catálogo, **quando** traduzo, **então** a linha leva o id do anúncio e o da variação exatamente como a MKT-01c os gravou, para o núcleo achar o vínculo (teste: integração com vínculo por variação).

### Carrinho
8. **Dado** um pedido que pertence a um carrinho, **quando** é relido, **então** o conector relê **todos os membros** e devolve **um** pedido neutro marcado como carrinho, com a lista de membros, as linhas de todos, a mercadoria somada e o frete **uma vez só** (o do pacote) (teste: resposta montada com três membros).
9. **Dado** membros em situações diferentes, **quando** traduzo, **então** o carrinho só é `Paid` quando todos os membros ativos estão pagos; membro cancelado sai das linhas e é informado ao núcleo como cancelamento parcial (MKT-00k) (teste: resposta montada).
10. **Dado** o id do carrinho e o id de um pedido, **quando** viram a chave externa, **então** o conector os distingue pelo tipo (`pack:<id>` e `order:<id>`), para um carrinho nunca colidir com um pedido de mesmo número; a chave do pedido de venda fica `mercadolivre:pack:<id>` ou `mercadolivre:order:<id>`, dentro dos 80 caracteres (teste: unidade; integração com números iguais).
11. **Dado** avisos de membros diferentes do mesmo carrinho, **quando** chegam, **então** levam à mesma reconsulta e ao mesmo espelho; nenhum membro vira pedido separado (teste: integração com avisos fora de ordem e em paralelo).
12. **Dado** um carrinho com mais linhas que o teto do pedido de venda, **quando** traduzo, **então** o conector não corta nem divide: devolve o erro neutro `Rejected` com código próprio e o núcleo deixa o pedido no espelho com alerta crítico (teste: resposta montada).

### Dados de faturamento
13. **Dado** um pedido, **quando** o núcleo chama `GetBuyerBillingAsync`, **então** o conector lê o recurso de faturamento e devolve, **só em memória**, nome ou razão social, CPF ou CNPJ, inscrição estadual quando houver e o endereço fiscal com o código do município quando o canal o informa (teste: resposta montada de pessoa física e de empresa).
14. **Dado** faturamento indisponível, incompleto ou mascarado pelo canal, **quando** leio, **então** o conector devolve o que há e marca o que falta; a importação **não é barrada**: o pedido entra com `BuyerDataMissing` e a varredura tenta de novo depois (teste: resposta montada vazia, parcial e com erro).
15. **Dado** telefone e e-mail do comprador (ou e-mail substituto do canal) em qualquer recurso, **quando** traduzo, **então** são **descartados no conector**: não entram no objeto neutro, em log nem em tabela (D-11) (teste: resposta montada com os campos; varredura do objeto e do log).

### Varredura e erros
16. **Dado** a varredura, **quando** chama `ListOrdersAsync(desde, cursor)`, **então** o conector pagina pelo tamanho de `Limits`, devolve só ids e datas de alteração, e retoma do cursor depois de uma falha (teste: resposta montada com três páginas e falha na segunda).
17. **Dado** as respostas do canal, **quando** traduzo erros, **então** "muitas chamadas" vira `RateLimited` com tempo e escopo, 401 vira `Unauthorized`, 404 vira `NotFound`, 5xx e tempo esgotado viram `Transient`; nenhum erro leva dado do comprador na mensagem (teste: tabela de respostas).

### Segurança
18. **[Segurança]** **Dado** um pedido relido, **quando** o vendedor do recurso **não é o da conta** que fez a chamada, **então** o conector devolve `NotFound` e nada é gravado; o conector só usa o token da conta dona, entregue pela fila, e o pedido de uma conta ou de uma empresa nunca aparece em outra (teste: dois tenants e duas contas, com o vendedor trocado no aviso).
19. **[Segurança]** **Dado** o que o canal devolve, **quando** é lido, **então** é não confiável: corpo acima do tamanho máximo, JSON inválido, moeda diferente de BRL, quantidade ou valor negativo ou com casas demais, total que não fecha com as linhas, documento com dígito inválido, UF ou CEP fora do formato e texto com HTML são recusados ou saneados com registro, sem derrubar a fila e sem gravar pela metade (teste: respostas montadas malformadas).
20. **[Segurança]** **Dado** o link "Abrir no Mercado Livre", **quando** é montado, **então** sai de um **modelo de endereço do conector** mais o id numérico validado, e **nunca** de um endereço devolvido pelo canal; o cliente HTTP do conector só fala com os hosts fixos do canal, sem seguir redirecionamento (teste: resposta montada com endereço malicioso; host fora da lista).
21. **[Segurança]** **Dado** os tipos de faturamento e de endereço, **quando** existem no código, **então** são marcados `[PersonalData]`, não têm texto de depuração que mostre o conteúdo, não são serializados em evento, fila, saúde, webhook de saída nem log, e só o comprador mínimo chega ao núcleo; código, seed e testes **não têm dado real** de lojista ou de comprador nem resposta real do canal, só respostas montadas com dados fictícios (teste: canário de nome, documento e endereço no log e no outbox; varredura do repositório).
22. **[Segurança]** **Dado** a leitura de pedido, **quando** roda, **então** o conector só **lê**: não confirma, não cancela nem altera nada no canal, e não cria efeito fiscal nem financeiro no ERP; quem decide o que nasce é o núcleo (teste: conector só com chamadas de leitura neste caminho).

### Telas e ajuda
23. **Dado** as telas de pedido da base, **então** esta história só acrescenta o selo "ML" com o número do pedido no canal, o link "Abrir no Mercado Livre", o rótulo "Carrinho com N pedidos" no Resumo e os nomes dos modos de envio do Mercado Livre em português; os estados de carregando, vazio e erro são os daquelas telas, e a 400 px o selo e o rótulo cabem no cartão; `Ajuda/canais-pedido.md` atualizada no mesmo commit; no pedido importado, o próximo passo oferecido é o da base ("Vincular o anúncio", "Ver saldo" ou "Separar") (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O conector traduz e não decide.** Não lê token, não grava em tabela, não cria pedido. Devolve tipos neutros e erros neutros.
- **Carrinho é um pedido.** A chave é a do carrinho; o frete entra uma vez.
- **Faturamento é leitura à parte e só em memória.** O que fica guardado é o que a MKT-00j e a MKT-00o definem.
- **Telefone e e-mail não passam do conector.**
- **Nunca "pago" por omissão.** Situação que o conector não conhece é não pago.
- **Só leitura** neste caminho. Chamadas pela fila (MKT-00d), em jobs com `tenantId`.
- **Tudo o que é do Mercado Livre mora na pasta do conector.** Sem migration fora do schema `marketplaces`.

## O que muda
- **Conector:** `GetOrderAsync`, `ListOrdersAsync`, `GetBuyerBillingAsync` e a parte de `GetShipmentAsync` que a importação usa; mapa de situações; `Capabilities` com carrinho e centro do canal.
- **Modelo, contratos, eventos, permissões, jobs:** nada novo.
- **Front:** selo, link, rótulo de carrinho e nomes dos modos de envio; OpenAPI e cliente gerado.

## Telas e estados
- **Pedidos** (`/app/loja/pedidos?canal=`) e **Pedido** (`/app/loja/pedidos/$id`): selo "ML 2000012345678", "Abrir no Mercado Livre", "Carrinho com 3 pedidos".
- **Pendências** (`/app/canais/pendencias`): as da base, sem tela nova.

## Plano de testes
- **Contrato do conector, `MercadoLivreOrderConnectorTests`:** respostas montadas de pedido simples, com variação, com cupom do vendedor e do canal, com dois pagamentos, cancelado, do centro do canal, carrinho (membros iguais e em situações diferentes), faturamento de pessoa física e de empresa, faturamento vazio, lista paginada, erros e corpos malformados.
- **Integração (Testcontainers) com a MKT-00j:** pedido simples e carrinho até o pedido de venda; avisos de membros fora de ordem; vendedor trocado; dois tenants; canário de dado pessoal.
- **Varredura:** nenhum dado real; nome do canal só no conector.
- **Vitest:** selo, link e rótulo de carrinho.
- **Homologação com usuários de teste:** MKT-01z.

## Fora do escopo
- Receber e rotear os avisos e a lista de avisos perdidos (**MKT-01b**).
- O que nasce do pedido (**MKT-00i**, **MKT-00j**); ver o dado completo e eliminar (**MKT-00o**).
- Tarifas por pedido e liberações (**MKT-01h**); nota (**MKT-01f**); etiqueta, modos de envio e situação do envio (**MKT-01g**); reclamações e devoluções (**MKT-01i**).
- Perguntas e mensagens do comprador.
- E2E e homologação (MKT-01z).

## Pontos em aberto
- **Documentação oficial não lida (D-01; benchmark §6).** Premissa: desenvolvimento contra respostas montadas; recursos, campos e situações conferidos na documentação logada antes de codar.
- **O que o canal mascara do comprador e por quanto tempo pode ser guardado** (sem fonte). Premissa: o conector aceita faturamento ausente ou parcial sem barrar o pedido; os prazos são os da MKT-00o.
- **Comprador vira cliente (D-10) e telefone e e-mail (D-11).** Premissa: mínimo, sem telefone nem e-mail, descartados já no conector.
- **Chave do carrinho.** Não está no modelo: 02 §2.4 usa o id do carrinho ou o do pedido na mesma coluna. Premissa (a mais segura): prefixo de tipo na chave (`pack:` e `order:`).
- **Cupom pago pelo canal.** O pedido do canal não diz quem financia o cupom. Decisão da revisão do PR #466 (M2): enquanto a MKT-000b não confirmar, o cupom reduz a receita como desconto do pedido, com aviso na saúde; se for do canal, a conciliação do repasse corrige. Afeta a receita e o imposto da nota; precisa da contadora.
- **A confirmar na MKT-000b (revisão do PR #466, B3 e B5):** o recurso novo de faturamento (`billing_info` no formato atual), a inscrição estadual e o código IBGE do município, e o rateio do frete entre os pedidos do pacote (hoje vale o maior frete entre os membros).
- **Carrinho maior que o teto de linhas do pedido de venda.** Premissa: não divide; fica no espelho com alerta.
- **Centro do canal (D-15).** Premissa: só leitura, sem reserva.
- **Colisão de id entre canais (02 §10, ponto 4).** Premissa: o canal entra na chave.
- **Tamanho.** Se a revisão achar grande, separar o faturamento do comprador (CA 13 a 15) em história P própria.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M3) e do benchmark. | Claude |
| 14/12/2026 | 1.0 | Implementada (PR #466). Revisão: frete pelo maior pagamento aprovado, cupom sem financiador como desconto com aviso, devolução parcial e estorno como ocorrências, leitura leve do membro do carrinho, varredura sem perder pedidos além do teto, faturamento ausente com alerta e releitura limitada, 403 só no pedido como "não existe". | Claude |
