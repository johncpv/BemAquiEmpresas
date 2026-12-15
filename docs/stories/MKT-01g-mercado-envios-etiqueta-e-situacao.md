# MKT-01g — Mercado Envios: etiqueta, modos de envio, prazo de despacho e situação

| Campo | Valor |
|---|---|
| ID | MKT-01g |
| Título | O conector do Mercado Livre lê o envio de cada pedido (modo, prazo de despacho, situação, rastreio); quem tem `marketplaces.ship` imprime as etiquetas direto da lista de pedidos, uma ou várias, sem confirmação, em PDF 10 × 15 por padrão; o pedido anda sozinho para enviado e entregue; os pedidos do Full são só lidos |
| Tamanho | M |
| Status | Ready (revisada em 03/12/2026; aguarda as decisões [PO] de duvidas.md) |
| Requisitos | [Revisão independente](../integracoes/marketplaces/05-revisao.md) §2.1, §3 (S-11), §4 (A-13), §5 (U-3, U-7, U-11), §6 e §7 · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §5 (Envio), §6 e §8.2 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.4 (`channel_shipments`), §5.1 (`GetShipmentAsync`, `GetLabelsAsync`), §7 e §9 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §1.2, §11 e §14 · [telas](../integracoes/marketplaces/04-telas.md) §7.2, §8, §13 e §15 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §4 (linha "Etiqueta") e §6 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §8 e §11 · [dúvidas](../integracoes/marketplaces/duvidas.md) D-11, D-12, D-15 e D-17 |
| Dependências | MKT-000 (documentação oficial lida e respostas gravadas) · MKT-01e (pedido e envio no espelho) · MKT-00p e MKT-01f (nota aceita pelo canal) · **VND-02b-1** (separação, envio e entrega) · MKT-00i2 (entrega e "Despachar até" no pedido) · MKT-00o (dado do comprador, ação `marketplaces.ship` e grupo "Expedição") · MKT-00a (varredura "módulo desligado, nada muda") |
| Bloqueia | MKT-01z |
| Repositórios | ERP |
| Ordem / Marco | Entrega M4 — Nota e envio |

> **Texto de tela.** "**Imprimir etiqueta**"; no conjunto, "**Imprimir 8 etiquetas**" → "8 etiquetas prontas". **Sem diálogo de confirmação** (U-7). "**Despachar até**" e "**Despachar hoje**" (nunca "SLA"). O nome "Mercado Envios" só aparece em texto que o conector declara. Não existem "Marcar como despachado" nem o aviso "cada etiqueta só pode ser gerada uma vez" (revisão §7).

## User story
Como **auxiliar da expedição**, quero **imprimir, na mesma lista em que emito as notas, as etiquetas dos pedidos prontos e ver o que precisa sair hoje**, para **despachar dentro do prazo do canal sem abrir o painel do Mercado Livre pedido a pedido**.

## Contexto (conferido no código em 03/12/2026)
- **O pedido de venda não tem envio hoje.** `SalesOrderStatus` para em `Paid` (`Sales.Contracts/SalesOrderContracts.cs:11-18`); forma de envio, rastreio e os estados de enviado e entregue chegam com a **VND-02b-1**, e o endereço de entrega e o "Despachar até" (`ship_to_*`, `ship_by`), com a MKT-00i2.
- **Não há conector no código** (`src/Modules/` não tem `Marketplaces`). `channel_shipments`, a fila e `IChannelOrders.MarkShippedAsync` e `MarkDeliveredAsync` são da base (MKT-00d1, 00j1).
- **Anexo já tem verificação e leitura auditada:** o anexo tem situação de verificação (`BuildingBlocks/Attachments/Attachment.cs:5`), o Fiscal só serve arquivo `Clean` (`OutgoingInvoiceService.Issue.cs:366-380`), e o download de anexo de dono com dado pessoal grava `SensitiveRead` (`BuildingBlocks/Persistence/Auditing/AuditWriter.cs:20`). A etiqueta traz nome e endereço: entra nessas regras.
- **O que se sabia do canal veio de trecho de busca** (benchmark §4): etiqueta em PDF ou ZPL, até 50 envios por chamada, erro para envio do Full. Os modos de envio, o prazo de despacho e o que vem mascarado do comprador ficaram sem fonte (benchmark §6); **a MKT-000 confere tudo isso na documentação oficial e grava as respostas**.
- **A permissão mudou (U-3).** A versão 0.1 exigia `marketplaces.view_buyer_data` (só no Proprietário, por padrão) para imprimir: o auxiliar que despacha não conseguiria trabalhar. A ação nova `marketplaces.ship` e o grupo "Expedição" vêm da MKT-00o.

## Glossário
- **Tipo de logística** (`logistic_kind`, neutro): `ChannelLabel` (etiqueta do canal), `SellerCarrier` (transportadora do vendedor), `ChannelFulfillment` (centro do canal, o Full), `Pickup` (retirada).
- **Modo de envio:** como o canal chama a modalidade. Guardado como texto; a tradução para o tipo neutro é uma tabela do conector.
- **Despachar até:** o prazo de despacho que o canal informa para o envio.
- **Etiqueta:** o arquivo que o canal gera. É dado pessoal.
- **`marketplaces.ship`:** ação de quem despacha: imprimir etiqueta e corrigir o endereço de entrega, com o documento do comprador ainda mascarado.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplace_mercadolivre`, **quando** a varredura única "módulo desligado, nada muda" da MKT-00a roda, **então** o caso desta história passa: pedidos de venda, separação, "Informar envio" e "Confirmar entrega" da VND-02b-1 dão o mesmo resultado, e nenhuma chamada de envio ou de etiqueta sai (teste: caso acrescentado à varredura da MKT-00a, contando chamadas; A-13).
2. **Dado** todos os tenants, **quando** a migration roda, **então** só entram colunas anuláveis em `marketplaces.channel_shipments` e a preferência de formato de etiqueta por usuário; nenhum dado muda (teste: migration sobre cópia).

### Ler o envio
3. **Dado** um aviso de envio ou a varredura, **quando** `FetchShipment` roda (com `tenantId`, conferindo módulos e conta), **então** o conector relê o envio com o acesso da conta dona e a base grava modo, tipo de logística, situação, subsituação, transportadora, rastreio, "Despachar até" e o custo de frete do vendedor (teste: integração com a resposta gravada na MKT-000).
4. **Dado** o modo de envio do canal, **quando** é lido, **então** é traduzido para o tipo neutro por uma tabela de configuração do conector; **modo desconhecido** vira `SellerCarrier` sem oferta de etiqueta, com alerta "Modo de envio não reconhecido" na Saúde (teste: unidade da tabela; integração).
5. **Dado** o prazo de despacho, **quando** o canal o informa, **então** "Despachar até" é gravado no espelho e no pedido de venda (`UpdateDeliveryAsync`); quando o canal não informa, fica vazio e a tela diz "Prazo não informado pelo canal": **nenhum prazo é calculado por constante** (teste: integração nos dois casos).
6. **Dado** a situação do envio no canal, **quando** muda, **então** é traduzida para `Pending`, `InvoicePending`, `ReadyToShip`, `Shipped`, `Delivered`, `NotDelivered` ou `Cancelled`; situação desconhecida mantém a anterior e registra alerta; envio cancelado ou não entregue marca a etiqueta guardada para eliminação e **não cancela o pedido de venda** (o cancelamento é da MKT-00k1) (teste: unidade da tradução; integração).
7. **Dado** o canal dizendo "enviado", **quando** o pedido já tem a nota (ou segue sem nota, ou com a nota enviada pelo lojista, pelas regras da VND-02b-2 e da MKT-00p), **então** vai a enviado com data e rastreio; **antes disso o pedido não muda** e ganha a pendência `ShippedAheadOfErp`, com "Separar" ou "Emitir nota"; "entregue" segue a mesma regra; repetir o aviso não repete a transição; **não existe "Marcar como despachado"** para envio do canal: quem diz "enviado" é o canal (teste: integração de cada caminho; Vitest: o botão não existe).

### Etiqueta
8. **Dado** pedidos com envio do tipo `ChannelLabel`, nota aceita pelo canal e envio pronto, **quando** abro a lista de pedidos na etapa **"Imprimir etiqueta (N)"** (a mesma lista da MKT-00p, U-7), **então** vejo esses pedidos ordenados por "Despachar até", marco um ou vários e o botão mostra o número (**"Imprimir 8 etiquetas"**); nada vem marcado ao abrir (teste: integração da lista; Vitest).
9. **[Segurança]** **Dado** "Imprimir etiqueta", de uma ou de várias, **quando** aciono, **então** exige **`marketplaces.ship`** (U-3); sem a ação, o botão não aparece, a rota responde 403 e o anexo guardado também não baixa; `marketplaces.ship` **não** abre o documento do comprador, que continua mascarado na tela e fora de qualquer resposta desta história; cada geração e cada download gravam `SensitiveRead` com quem, quando e quais pedidos; a ação nunca é concedida a aplicativo conectado (teste: integração com `ship` e sem `view_buyer_data`, e sem `ship`).
10. **Dado** o clique em "Imprimir N etiquetas" (U-7), **quando** aciono, **então** **não há diálogo de confirmação** (a etiqueta não tem efeito fiscal, financeiro nem de estoque): a fila chama o canal em blocos do tamanho que o conector declara, um bloco por conta do canal (cada um com o acesso da conta dona), o progresso aparece na própria lista e a pessoa recebe **um arquivo único**, com a relação dos pedidos impressos (teste: integração com conjunto maior que o bloco e com duas contas; Vitest: nenhum diálogo).
11. **Dado** o formato da etiqueta (U-11), **quando** imprimo pela primeira vez, **então** o arquivo vem em **PDF 10 × 15**, o padrão; a escolha é **do usuário**, não da conta do canal: o seletor ao lado do botão ("PDF 10 × 15", "PDF A4", "ZPL") troca na hora e fica guardado no perfil de quem escolheu; outro usuário da mesma empresa continua com a sua escolha (teste: integração com dois usuários e os formatos).
12. **Dado** um conjunto em que alguns envios não têm etiqueta disponível (nota ainda não aceita, envio não pronto, cancelado), **quando** roda, **então** as disponíveis saem e as outras ficam listadas com o motivo e o passo que falta ("Emitir nota", "Reenviar nota", "Aguardar o canal"); o resultado é anunciado em `aria-live`: "6 etiquetas prontas. 2 não saíram: ver" (teste: integração; Vitest).
13. **Dado** uma etiqueta já gerada e guardada, **quando** peço de novo, **então** o sistema entrega o **arquivo guardado**, sem chamar o canal, e registra a reimpressão na auditoria; reimprimir é livre, sem aviso de "só uma vez" (teste: integração contando chamadas; Vitest: nenhum aviso).
14. **[Segurança]** **Dado** o arquivo que o canal devolve, **quando** é recebido, **então** é tratado como não confiável: tamanho máximo configurado, conteúdo conferido com o formato pedido (assinatura de PDF; texto ZPL sem bytes de controle), verificação do anexo antes de liberar o download, nome de arquivo gerado pelo ERP; arquivo fora disso é descartado com a falha "O canal devolveu uma etiqueta inválida" (teste: integração com arquivo trocado, gigante e malformado).
15. **[Segurança]** **Dado** uma etiqueta em **ZPL** (S-11), **quando** é recebida, **então** cada comando é conferido contra uma **lista de comandos permitidos**, em configuração do conector (só os de desenho e de texto da etiqueta); comando fora da lista (gravar ou apagar arquivo na impressora, mudar configuração, rede, atualizar firmware) **descarta a etiqueta inteira**, com alerta na Saúde, e a tela oferece "Imprimir em PDF"; o ZPL nunca é interpretado no servidor e é servido como download, com tipo de conteúdo neutro (teste: unidade da lista; integração com um ZPL para cada classe de comando proibido).
16. **[Segurança]** **Dado** a etiqueta guardada (anexo marcado como dado pessoal), **quando** passam os dias de retenção da empresa depois da entrega, ou o pedido é cancelado, **então** o job diário por tenant apaga o anexo e a tela passa a dizer "Etiqueta eliminada"; a eliminação roda mesmo com o módulo desligado; o conteúdo da etiqueta nunca entra em log, `payload` da fila, `health_events` nem notificação; o arquivo único do conjunto não é guardado: é montado na hora (teste: integração do job; varredura).

### Endereço, tipos de logística e Full
17. **Dado** um envio `SellerCarrier` (transportadora do vendedor), **quando** abro o pedido com `marketplaces.ship`, **então** não há "Imprimir etiqueta": a pessoa usa "Informar envio" da VND-02b-1 e pode **"Corrigir o endereço de entrega"**, com motivo e auditoria de antes e depois, vendo o endereço e **não** o documento; em envio `ChannelLabel` o endereço é o do canal e não é editável aqui; o ERP **não informa o rastreio ao canal** nesta fase e a tela diz "Informe o rastreio também no Mercado Livre (abre em outra aba)" (teste: integração; Vitest).
18. **Dado** um pedido atendido pelo centro do canal (`ChannelFulfillment`, o Full), **quando** é lido, **então** vira venda e título **sem baixa de estoque** (A-6), não aparece nas etapas "A separar", "Imprimir etiqueta" nem em "Despachar hoje", a aba Envio mostra "Enviado pelo canal. Estoque no centro do canal; nada a separar aqui", e pedir etiqueta pela API responde 409 `channel_fulfillment` **sem chamar o canal** (D-15) (teste: integração contando chamadas e reservas).

### Despachar hoje
19. **Dado** pedidos com etiqueta e "Despachar até" de hoje ou vencido, **quando** escolho o filtro **Despachar hoje** da lista de pedidos, **então** vejo a contagem regressiva em texto, a faixa vermelha com "Atrasado" ou âmbar com "Vence hoje", e o aviso "6 pedidos vencem hoje; 2 ainda sem etiqueta" com "Ver os 2"; o prazo de despacho vencendo também sai por e-mail e na Minha pauta, nos horários do parâmetro da empresa, agrupado e sem dado do comprador (U-13) (teste: integração do aviso; Vitest).

### Segurança, configuração e testes
20. **[Segurança]** **Dado** as rotas de envio e de etiqueta, **quando** recebem pedido ou envio que não existe no tenant, de outra conta do canal, ou um conjunto com id repetido, **então** respondem 404 ou 422 sem dizer se o recurso existe; o id do envio usado na chamada ao canal é sempre o do espelho, nunca o da requisição nem o do corpo de um aviso; valores lidos do envio (custo de frete, datas) são conferidos: custo negativo ou data absurda é descartado com alerta; o link "Ver no canal" só abre `https` no endereço do canal (S-11) (teste: integração de IDOR, de valores inválidos e do link).
21. **Dado** os números e nomes do Mercado Livre usados aqui (envios por chamada, formatos, nomes de modo e de situação, campo do prazo, comandos ZPL permitidos), **quando** o conector é configurado, **então** vêm de `Limits` e de `connector_limits`, com o valor conferido na MKT-000; os testes de contrato usam as respostas gravadas lá, sem dado pessoal, e etiquetas **montadas**, com comprador fictício; cliente HTTP com lista fixa de hosts, sem redirecionamento, sem credencial em log (teste: varredura; integração).

### Telas, estados e ajuda
22. **Dado** as etapas **Imprimir etiqueta** e **Despachar hoje** da lista de pedidos e a aba **Envio** do pedido, **então** há carregando, vazio ("Nada para imprimir agora") e erro ("Não foi possível buscar as etiquetas. Tentar de novo"); a 400 px a lista vira cartões com o prazo no topo, a etiqueta de **um** pedido funciona e o conjunto mostra "Disponível no computador"; `Ajuda/canais-pedido.md` e a ajuda da lista de pedidos no mesmo commit, com `<Dica>` em "Despachar hoje" e no seletor de formato; terminada a etiqueta, o próximo passo é "Ver o que despachar hoje" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O canal é a verdade do envio.** "Enviado" e "entregue" vêm da reconsulta; não têm efeito fiscal nem financeiro, por isso não pedem confirmação. Mas não pulam etapa do ERP (CA 7).
- **Etiqueta não pede confirmação** (U-7) e pode ser reimpressa.
- **Quem despacha tem `marketplaces.ship`** (U-3): etiqueta e endereço, sem documento.
- **PDF 10 × 15 é o padrão; o formato é do usuário** (U-11). **ZPL só com comandos da lista permitida** (S-11).
- **Prazo, modos, formatos e tamanho do conjunto são configuração** do conector.
- **A etiqueta é dado pessoal:** permissão própria, leitura registrada, eliminação no prazo, nada em log.
- **Full só é lido** (D-15); vira venda e título, sem baixa de estoque (A-6).
- **Jobs com `tenantId`:** `FetchShipment`, `FetchLabel` e a eliminação.
- **Mão única:** o módulo fala com o Vendas por `IChannelOrders`.

## O que muda
- **Conector do Mercado Livre:** `GetShipmentAsync`, `GetLabelsAsync`, capacidades `ChannelLabel` e `ChannelFulfillment`, tabelas de tradução de modo e de situação, lista de comandos ZPL permitidos, limites.
- **Colunas** (aditivas) em `channel_shipments`: as de etiqueta do modelo §2.4 que ainda não existirem (`label_format`, `label_attachment_id`, `label_fetched_at`, `label_printed_at`, `label_printed_by`).
- **Preferência do usuário:** formato da etiqueta (no perfil, como o tema).
- **Endpoints** (`/api/v1/marketplaces`): gerar etiquetas (uma ou várias), baixar etiqueta, corrigir endereço de entrega.
- **Front:** etapas da lista de pedidos, seletor de formato, aba Envio; OpenAPI e cliente gerado.

## Telas e estados
- **Lista de pedidos do canal**: etapa **Imprimir etiqueta (N)** e filtro **Despachar hoje**, conforme [telas](../integracoes/marketplaces/04-telas.md) §7.2 (a fila de trabalho passa a ser esta lista).
- **Pedido do canal**, aba **Envio**: forma de envio, "Despachar até" em destaque, situação, rastreio, "Imprimir etiqueta", "Corrigir o endereço de entrega" (telas §8).
- **Conta do canal → Parâmetros:** "Envio" (só mostra o que vem do canal).

## Plano de testes
- **Unidade:** tradução de modo e de situação; divisão do conjunto em blocos; validação do arquivo; lista de comandos ZPL.
- **Integração:** `MercadoLivreShippingTests` com cliente HTTP falso e as respostas gravadas na MKT-000: leitura do envio, modo desconhecido, sem prazo, cada transição e `ShippedAheadOfErp`, conjunto com mais de um bloco e duas contas, formato por usuário, conjunto parcial, reimpressão sem chamada, arquivo inválido, ZPL com comando proibido, retenção, transportadora do vendedor e endereço, Full, `ship` sem `view_buyer_data`, IDOR.
- **Regressão:** o caso na varredura da MKT-00a; testes da VND-02b-1.
- **Vitest:** etapas, prazo em texto e faixa, nenhum diálogo de confirmação, seletor de formato, resultado, versão do celular.

## Fora do escopo
- Cotação, compra de etiqueta e rastreio fora do canal (Melhor Envio): **FRT-01**.
- Informar rastreio de transportadora própria ao canal: FRT-01.
- Estoque do Full (local "em poder de terceiro" e baixa): D-15, fora desta fase.
- Impressão direta na impressora (sem baixar o arquivo) e DANFE junto da etiqueta.
- Cancelamento e devolução: **MKT-00k1**, **MKT-00k2** e **MKT-01i**.
- E2E: **MKT-01z**.

## Pontos em aberto
- **Quem baixa a etiqueta (D-12; telas §17 item 9).** **Decidido pela U-3 [PO]:** `marketplaces.ship`, com o grupo "Expedição" sugerido no seed (MKT-00o).
- **"Cada etiqueta só pode ser gerada uma vez" e "Marcar como despachado" (telas §7.2).** **Decididos pela revisão §7:** saem.
- **Formato da etiqueta por conta.** **Decidido pela U-11:** PDF 10 × 15 padrão; a escolha é do usuário.
- **Confirmação antes de imprimir.** **Decidido pela U-7:** não há.
- **Full só leitura (D-15).** **Decidido pela A-6 [PO]:** venda e título, sem baixa de estoque.
- **Retenção da etiqueta (D-11).** **Decidido pela revisão §7:** o prazo é por empresa, contado da entrega.
- **Modos de envio sem fonte** (coleta, agência, entrega no mesmo dia). **Decidido pela revisão §2.2:** a MKT-000 confere; modo desconhecido não oferece etiqueta.
- **Etiqueta guardada × mínimo de dado pessoal.** Premissa mantida: guardar com retenção curta. Alternativa mais restrita: não guardar e buscar sempre.
- **Mais de um envio por pedido.** Premissa mantida: a etiqueta é por envio; a etapa lista envios.
- **(novo) Quais comandos ZPL são permitidos.** Premissa: a lista nasce das etiquetas reais gravadas na MKT-000 (só o que elas usam) e fica em configuração do conector.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M4). | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): U-3 (`marketplaces.ship` para imprimir e corrigir endereço, com o documento mascarado); U-7 (etiqueta na lista de pedidos, sem confirmação); U-11 (PDF 10 × 15 padrão, escolha por usuário); S-11 (ZPL com lista de comandos permitidos; link "Ver no canal" só `https`); saem "marcar como despachado" e "etiqueta só uma vez"; dependência da VND-02b-1 e ids novos; caso na varredura da MKT-00a (A-13). | Claude |
