# MKT-00o — Dado do comprador: permissões `marketplaces.view_buyer_data` e `marketplaces.ship`, retenção e eliminação

| Campo | Valor |
|---|---|
| ID | MKT-00o |
| Título | O dado do comprador de um pedido do canal só aparece inteiro para quem tem `marketplaces.view_buyer_data`; quem despacha tem `marketplaces.ship`, que imprime a etiqueta e corrige o endereço de entrega com o documento ainda mascarado; cada leitura é registrada; o dado tem prazo de guarda por empresa e é eliminado sozinho quando o prazo vence, inclusive com o módulo desligado, sem apagar o pedido e sem tocar em terceiro que o módulo não criou |
| Tamanho | P |
| Entrega | M2 — Pedidos e resultado previsto |
| Status | Em revisão (PR aberto em 09/12/2026; premissas D-10, D-11 e D-12 valem como decisão do PO) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.1, S-7, S-8, U-3 e §7 · [Plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípio 7), §4, §5 e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.1, §2.4, §5.2, §5.7, §7, §9 e §10 (pontos 13 e 14) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §14 e §15 · [telas](../integracoes/marketplaces/04-telas.md) §1, §8, §14, §16 e §17 (item 9) · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §1 e §11 · [duvidas](../integracoes/marketplaces/duvidas.md) D-10, D-11, D-12 · ADR 0003, 0008, 0018, 0037 · LGPD-01a e LGPD-01b |
| Dependências | MKT-000, MKT-00a (ações no `ModuleCatalog`), MKT-00i2 (endereço de entrega no pedido e `UpdateDeliveryAsync`), MKT-00j1 e MKT-00j2 (espelho, dado do canal no pedido, terceiro criado pelo módulo), adendo de ADR da marcação de dado pessoal (S-7): **aceito em 08/12/2026** ([ADR 0037](../adr/0037-execucao-lgpd.md), adendo de 08/12/2026) |
| Bloqueia | MKT-00p, MKT-01g (etiqueta), MKT-01z |
| Repositórios | ERP |
| Ordem | 6 do M2 |

> **Texto de tela.** O bloco chama-se **Comprador**. Sem permissão: **"Dado protegido. Peça acesso a quem administra o grupo Proprietário"**, sem botão de revelar. Com `marketplaces.view_buyer_data`: "Cada visualização fica registrada". Com `marketplaces.ship`: o bloco **Entrega**, com o destinatário e o endereço, e o documento como "•••.•••.•••-12".

## User story
Como **dono de uma loja que vende em marketplace**, quero **escolher quem pode ver o CPF e o endereço dos compradores, deixar quem despacha trabalhar sem ver o CPF, e ter esses dados apagados quando não são mais necessários**, para **cumprir a LGPD e as regras dos canais sem travar a expedição e sem depender de alguém lembrar de apagar**.

## Contexto (conferido no código em 03/12/2026)
- A ação específica de dado pessoal tem precedente: `sales.view_customer_document`, que "nasce só com o Proprietário", sem seed patch, com cada leitura na auditoria (`src/BuildingBlocks/BemAqui.BuildingBlocks/Modules/ModuleCatalog.cs:112-117`). A leitura sensível é gravada pelo `AuditWriter` com a ação `SensitiveRead` (`Persistence/Auditing/AuditWriter.cs:61-75`, `AuditEntry.cs:34`).
- No cadastro de terceiros, **só documento, e-mail, telefone e notas são `[PersonalData]`** (`src/Modules/Parties/BemAqui.Parties.Domain/Party.cs:20-22`, `:45-49`, `:59-60`). **Nome (`LegalName`, `:24-28`) e endereço (`PartyAddress`, `:133-157`) não são marcados**; a S-7 manda decidir isso por adendo de ADR antes da importação de pedidos. O terceiro tem a marca de anonimizado (`AnonymizedAt`, `:73-74`).
- A regra de retenção do produto é em **anos**: `PersonalDataRetentionRule(…, int Years, …)` (`BuildingBlocks/Privacy/PersonalDataAnonymization.cs:15-16`), com endereço e identificação de terceiro em 5 anos a partir do fim do exercício (`:44-45`). Não há retenção em dias.
- O pedido do titular usa `IPersonalDataProvider` por módulo (`BuildingBlocks/Privacy/PersonalData.cs:66`) e avisa a anonimização por `SubjectAnonymized` (`PersonalDataAnonymization.cs:275`).
- O detalhe do pedido de venda mostra hoje o nome do cliente a quem tem `sales.view` (`Sales.Application/SalesOrderService.cs:394-395`), e o cadastro de terceiros mostra documento e endereço a quem tem `parties.view`.
- As filas do Hangfire têm `maintenance` (`BuildingBlocks/Jobs/GlobalRecurringJob.cs:48-57`), usada pelos expurgos de hoje.
- A MKT-00i2 deixa o endereço de entrega mascarado para todos e a MKT-00j2 guarda o dado do canal **no pedido** (espelho) e só cria terceiro quando não existe um com aquele documento (S-8): esta história é a que **abre** o dado, por permissão, e a que o elimina.

## Glossário
- **Dado do comprador:** nome completo, CPF ou CNPJ, endereço fiscal, endereço de entrega, apelido no canal e a etiqueta.
- **Mascarado:** apelido, cidade e UF visíveis; documento como "•••.•••.•••-12"; CEP parcial; o resto oculto.
- **Prazo de guarda:** dias depois do cancelamento ou da entrega em que o dado ainda fica (30 a 365, padrão 90), **da empresa**.
- **Eliminar:** anular o dado no pedido, no espelho e na trilha de auditoria deles, e anonimizar o terceiro **que o módulo criou** e que não tem outro motivo para existir.

## Critérios de aceite

### Regressão e seed
1. **Dado** a varredura única "módulo desligado, nada muda" da MKT-00a (A-13), **quando** esta história entra, **então** a varredura ganha o caso "terceiro comum sem máscara": sem `marketplaces` liberado, pedido do backoffice, pedido da API de integração, venda do PDV e cadastro de terceiros têm telas, respostas e auditoria iguais às de hoje, e nenhum terceiro que não veio de canal passa a ser mascarado (teste: caso novo na varredura da MKT-00a, sem retrato próprio).
2. **Dado** o `ModuleCatalog`, **quando** o seed roda, **então** existem as ações específicas `marketplaces.view_buyer_data` (**só no grupo Proprietário**, sem seed patch) e `marketplaces.ship` (U-3), e o seed **sugere** o grupo **"Expedição"**, com `marketplaces.view`, `marketplaces.ship` e o que a fila de separação pede, sem `view_buyer_data`; as duas ações estão na lista das que nunca vão a aplicativo conectado e só podem ser concedidas por quem as tem (teste: seed; regra de delegação; escopos de aplicativo).

### Ver o dado
3. **[Segurança]** **Dado** um usuário **sem** as duas ações, **quando** lê o pedido do canal, o espelho, a lista de pedidos, o terceiro de origem `marketplace` em Cadastros, uma exportação ou um PDF, **então** a **API** devolve o dado mascarado (não é só a tela): sem nome completo, documento, logradouro, número, complemento nem CEP inteiro; cidade e UF ficam visíveis; a marcação de nome e endereço segue o adendo de ADR da S-7, também na auditoria (teste: integração por rota, comparando a resposta nos perfis; auditoria sem o dado em claro).
4. **Dado** um usuário com `marketplaces.view_buyer_data`, **quando** abre o bloco Comprador, **então** recebe o dado completo por uma rota própria, e cada leitura grava `SensitiveRead` com o pedido, quem e quando; a lista de pedidos continua mascarada mesmo para ele (teste: integração contando registros de auditoria).
5. **[Segurança]** **Dado** um usuário com `marketplaces.ship` e sem `view_buyer_data` (U-3), **quando** abre o bloco Entrega, **então** vê o destinatário e o endereço de entrega completos, com a leitura registrada, e **o documento continua mascarado**; não vê o endereço fiscal; pode **imprimir a etiqueta** (a busca no canal é da MKT-01g) e **corrigir o endereço de entrega** até o despacho, com o resumo do que muda antes de "Salvar endereço", gravado pelo `UpdateDeliveryAsync` e auditado com os valores mascarados; sem nenhuma das duas ações, etiqueta e correção respondem 403 `forbidden` e a tela mostra "Pedir a quem tem acesso" (teste: integração nos três perfis; conferência de que a resposta do perfil de expedição não traz o documento).

### Prazo de guarda (por empresa)
6. **Dado** Configurações → Integrações → Canais de venda, **quando** edito o prazo de eliminação (`marketplaces.edit`), **então** ele é **um por empresa** (revisão §7), aceita de 30 a 365 dias (padrão 90), recusa fora da faixa com mensagem em português, é auditado e mostra o efeito ("Pedidos cancelados sem nota perdem os dados do comprador 90 dias depois"); não existe prazo por conta (teste: integração; Vitest).
7. **Dado** um pedido do canal, **quando** é cancelado sem nota, ou entregue, **então** o espelho ganha `buyer_data_purge_after` = data do fato + prazo da empresa; pedido com nota autorizada pelo sistema marca para sair só o endereço de entrega e a etiqueta, porque nome, documento e endereço fiscal seguem a guarda fiscal; pedido com ocorrência aberta (reclamação, mediação, estorno) ou com tarefa de nota pendente **espera** a ocorrência fechar e conta o prazo a partir daí (teste: unidade com os casos de fluxos §14; integração com ocorrência aberta).

### Eliminação
8. **Dado** espelhos vencidos, **quando** o job diário roda (um por tenant, com `tenantId`, fila de manutenção), **então**, por pedido: anula `ship_to_*` no pedido de venda (`IExternallyPaidOrders.PurgeDeliveryDataAsync`), anula o apelido e o dado do canal (`buyer_*`) no espelho, apaga a etiqueta, grava `buyer_data_purged_at` e uma linha de auditoria "dado do comprador eliminado", **sem o dado**; o pedido continua existindo com número, valores, tarifas e resultado, e a tela diz "Dados do comprador eliminados em {data}" (teste: integração conferindo cada coluna).
9. **[Segurança]** **Dado** o terceiro do pedido (S-8), **quando** a eliminação roda, **então** ela **só alcança terceiro criado pelo módulo** (`origin = marketplace`) e, mesmo esse, só é anonimizado (`IChannelBuyers.MinimizeAsync`) sem nota e **sem outro documento no ERP** (outro pedido com nota, título, orçamento); o terceiro que já existia e foi reaproveitado **nunca** é alterado nem anonimizado por este job (teste: integração com terceiro criado, terceiro criado e compartilhado, e terceiro preexistente, comparando-o inteiro antes e depois).
10. **[Segurança]** **Dado** a trilha de auditoria (S-8), **quando** o dado do comprador é gravado, lido ou eliminado, **então** a trilha está coberta: os valores de antes e depois dessas colunas nunca ficam em claro na auditoria (marcação `[PersonalData]` desde a gravação), e depois da eliminação uma busca pelo nome, documento ou endereço do comprador em qualquer linha de auditoria do pedido, do espelho e do terceiro criado pelo módulo não acha nada (teste: canário gravado, alterado e eliminado, procurado em toda a trilha).
11. **Dado** o job, **quando** falha no meio ou roda duas vezes, **então** é reexecutável e idempotente (o que já foi eliminado sai da lista, o que falhou fica para o dia seguinte e conta na Saúde); e ele roda **mesmo com o módulo `marketplaces` desligado, a conta desconectada ou o canal não liberado**: é a **única exceção** à regra "módulo desligado, nenhum job roda" (revisão §7, registrada na ADR 0060 §1), porque só apaga, nunca chama o canal, e o prazo continua correndo (teste: falha injetada; módulo desligado com pedidos vencidos; teste de arquitetura listando este job como a única exceção).
12. **Dado** o pedido do titular (LGPD-01), **quando** exporta ou anonimiza, **então** o módulo responde pelo `IPersonalDataProvider` com o que tem do titular (pedidos do canal, dado do canal no pedido e endereço de entrega) e, ao consumir `SubjectAnonymized`, aplica a mesma eliminação, respeitando a guarda fiscal (teste: integração com o fluxo da LGPD-01b).

### Segurança e isolamento
13. **[Segurança]** **Dado** as rotas do dado do comprador, da entrega, da etiqueta e do prazo, **quando** recebem pedido, conta ou terceiro de **outra conta** ou de **outra empresa**, **então** respondem 404 igual ao de id inexistente; o job de um tenant nunca lê nem apaga dado de outro; nome, documento, endereço e apelido **não** aparecem em log, evento, webhook de saída, notificação, mensagem de erro, fila de chamadas nem saúde; o que veio do canal é tratado como não confiável (texto cortado no tamanho e sem HTML antes de ir à tela, e o endereço corrigido por pessoa passa pela mesma validação de formato); e eliminar **não** cancela nota, não mexe em título nem em estoque (teste: integração com dois tenants e duas contas; canário no log e no outbox; conferência do que não foi tocado).

### Telas, ajuda e acessibilidade
14. **Dado** os blocos **Comprador** e **Entrega** do pedido e a tela de Integrações, **quando** abro, **então** o mascarado mostra o texto "Dado protegido. Peça acesso a quem administra o grupo Proprietário", sem botão de revelar, e é lido como "dado protegido" pelo leitor de tela (não como sequência de bolinhas); com a permissão, o completo traz "Cada visualização fica registrada"; estados de carregando, vazio ("O canal não informou o endereço" com "Completar o cadastro do comprador") e erro ("Não foi possível carregar o comprador", com "Tentar de novo"), sem dado pessoal na mensagem; a 400 px cada bloco é um cartão, com "Imprimir etiqueta" como botão de 44 px; `Ajuda/canais-pedido.md`, `Ajuda/integracoes-canais.md` e `Ajuda/configuracoes-privacidade-retencao.md` atualizadas no mesmo commit, com `<Dica>` em "Dado protegido"; depois de salvar o prazo, o próximo passo oferecido é "Ver quem tem acesso ao dado do comprador" e, na primeira vez, "Criar o grupo Expedição" (leva a Usuários e acessos com o grupo sugerido) (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Fechado por padrão.** Sem permissão, o dado não sai da API. A lista nunca traz o dado completo.
- **Duas ações, dois recortes (U-3).** `view_buyer_data` abre tudo; `ship` abre só o que a expedição precisa (destinatário e endereço de entrega), com o documento mascarado.
- **Leitura registrada.** Uma entrada de auditoria por abertura do bloco, não por campo.
- **Prazo em dias, por empresa (revisão §7)**, com job próprio do módulo. A tabela de retenção do produto (em anos) só documenta o caso; a retenção de backup está escrita na política (S-7).
- **Guarda fiscal vence o prazo curto:** pedido com nota mantém nome, documento e endereço fiscal pelo prazo fiscal; saem antes só o endereço de entrega e a etiqueta.
- **Eliminar não é apagar o pedido.** O documento com movimento fica; some quem comprou.
- **A eliminação só alcança o que o módulo criou (S-8).** Terceiro preexistente não é tocado; a trilha de auditoria do que o módulo gravou é coberta.
- **O job de eliminação é a única exceção à regra "módulo desligado, nenhum job roda":** ele só apaga, nunca chama o canal.
- **Jobs com `tenantId`.** **Migration só aditiva.**

## O que muda
- **Permissões:** `marketplaces.view_buyer_data` e `marketplaces.ship` no `ModuleCatalog` (se a MKT-00a já as registrou, esta história só as aplica) e na lista de ações reservadas; grupo "Expedição" sugerido no seed.
- **Parâmetro da empresa:** `marketplaces.buyer_data_retention_days` (30 a 365, padrão 90). `channel_accounts.buyer_data_retention_days` não é criada.
- **Colunas:** `channel_orders.buyer_data_purge_after` (date null) e `buyer_data_purged_at` (timestamptz null), se a MKT-00j1 não as tiver criado.
- **Contratos:** `Sales.Contracts.IExternallyPaidOrders.PurgeDeliveryDataAsync(orderIds)`; `Parties.Contracts.IChannelBuyers.MinimizeAsync(partyIds)` (só terceiro de origem `marketplace`); provedor de dado pessoal do módulo.
- **Vendas e Terceiros:** mascaramento do comprador de canal nas respostas de pedido e de terceiro de origem `marketplace`, para quem não tem a permissão.
- **Jobs:** eliminação diária do dado do comprador (roda com o módulo desligado).
- **Eventos consumidos:** `SubjectAnonymized`. Nenhum publicado.
- **Endpoints (`/api/v1/marketplaces`):** dado completo do comprador de um pedido; entrega do pedido (ler e corrigir); prazo de eliminação da empresa.
- **Front:** blocos Comprador e Entrega, campo do prazo em Integrações; OpenAPI e cliente gerado.

## Telas e estados
- **Pedido** (`/app/loja/pedidos/$id`), blocos **Comprador** e **Entrega**: mascarado, entrega ou completo, conforme a permissão (telas §8); "Corrigir endereço" e "Imprimir etiqueta" para `marketplaces.ship`.
- **Configurações → Integrações → Canais de venda** (`/app/configuracoes/integracoes/canais`): prazo de eliminação da empresa, com o efeito explicado.
- **Cadastros → Terceiros:** o comprador criado pelo módulo aparece mascarado para quem não tem a permissão, com o selo da origem.

## Plano de testes
- **Unidade:** cálculo de `buyer_data_purge_after` por caso; máscara de documento, CEP e endereço; recorte por ação.
- **Integração (Testcontainers), `BuyerDataTests`:** resposta sem permissão, com `ship` e com `view_buyer_data` em cada rota (pedido, espelho, lista, terceiro, exportação); `SensitiveRead`; etiqueta e correção de endereço por perfil; faixa do prazo; eliminação por caso (cancelado sem nota, entregue com nota, entregue sem nota); terceiro criado, compartilhado e preexistente; trilha de auditoria sem o canário; ocorrência aberta; job com falha e repetido; módulo desligado; pedido do titular; IDOR com dois tenants; canário de dado pessoal.
- **Regressão:** caso "terceiro comum sem máscara" na varredura única da MKT-00a; classes da LGPD-01a e 01b.
- **Arquitetura:** o job de eliminação como única exceção à regra do módulo desligado.
- **Vitest:** blocos nos três perfis, leitura por leitor de tela, estados e 400 px.

## Fora do escopo
- Buscar a etiqueta no canal e o formato dela (**MKT-01g**, U-11); o arquivo bruto de repasses e a guarda dele (**MKT-00m1**, S-7).
- Cifragem em repouso do dado do comprador, backup externo e plano de incidente (pré-condição do MKT-03, Amazon).
- Token restrito de dado pessoal de outros canais (MKT-03).
- Revisão jurídica dos prazos (INT-00).
- E2E (MKT-01z).

## Pontos em aberto
- **Fechado (U-3) [PO]: o auxiliar sem a permissão consegue trabalhar?** Sim: ação nova `marketplaces.ship` (etiqueta e correção do endereço de entrega, com o documento mascarado) e grupo "Expedição" sugerido. Aguarda a confirmação do PO em duvidas.md.
- **Fechado (revisão §7): prazo por conta ou por empresa.** Por empresa.
- **Fechado (revisão §7): job de eliminação com o módulo desligado.** Roda, e é a única exceção; consta na ADR 0060 §1.
- **Fechado (S-7): nome e endereço de terceiro sem marca de dado pessoal (02 §10, ponto 13).** Decidido por adendo de ADR antes da importação de pedidos; esta história aplica a marcação.
- **Fechado (S-8): o que a eliminação alcança.** Só terceiro criado pelo módulo; a trilha de auditoria do que o módulo gravou é coberta.
- **Quem vê tudo (D-12).** Premissa: `view_buyer_data` só no Proprietário por padrão.
- **Prazo (D-11).** Premissa: 30 a 365 dias, padrão 90; telefone e e-mail nunca guardados.
- **Retenção em dias contra a tabela em anos (02 §10, ponto 14).** Premissa: job próprio do módulo; a tabela da P-28 só documenta.
- **Ocorrência aberta suspende a eliminação.** Premissa: sim, para a empresa ter o dado enquanto se defende de uma reclamação. Não está em duvidas.md.
- **Tamanho.** A história ficou no teto de P (14 critérios) depois de ganhar a ação `marketplaces.ship` e a cobertura da trilha. Se o refinamento achar grande, a correção do endereço e a etiqueta (CA 5) saem para a MKT-01g.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M3), com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): entrega passa a M2; marcação de dado pessoal decidida antes, por adendo de ADR (S-7); eliminação só de terceiro criado pelo módulo, com a trilha de auditoria coberta (S-8); ação `marketplaces.ship` para imprimir etiqueta e corrigir o endereço de entrega com o documento mascarado, e grupo "Expedição" sugerido (U-3); retenção por empresa e eliminação que roda mesmo com o módulo desligado, como única exceção (revisão §7); retrato trocado por um caso na varredura única da MKT-00a (A-13); dependências com os ids novos. | Claude |
| 09/12/2026 | 1.0 | Implementada. API: `GET /marketplaces/orders/{id}/buyer` (`view_buyer_data`), `GET`/`PUT /{id}/delivery` e `POST /{id}/label` (`ship` ou `view_buyer_data`), com `SensitiveRead` por leitura; `GET`/`PUT /marketplaces/buyer-data-retention` (30 a 365 dias, padrão 90, um por empresa). Máscara na API (`BuyerDataMask`, fonte única no BuildingBlocks) só para terceiro de origem `marketplace` e para quem não tem a ação: Cadastros (detalhe, lista, busca, exportação CSV/PDF, conferência de documento e duplicidade; edição do cadastro, endereço e contato recusada com 403 `buyer_data_protected`), Vendas (detalhe, lista e opções de cliente) e API de integração de clientes (nome mascarado). Grupo **Expedição** sugerido em `ModuleCatalog.SuggestedGroups`, aberto pela tela de grupos com `?sugerido=expedicao`. Eliminação: `BuyerDataPurger` marca `buyer_data_purge_after` (dia do fato no fuso da empresa + prazo; ocorrência aberta suspende) e elimina os vencidos (entrega no pedido de venda por `PurgeDeliveryDataAsync`, dado do canal no espelho, auditoria `BuyerDataPurged` sem o dado, terceiro criado e livre por `IChannelBuyers.MinimizeAsync`); job diário `marketplaces-buyer-data-purge` na fila de manutenção, única exceção à regra do módulo desligado, com teste de arquitetura; falha por pedido vai à Saúde (`buyer_data_purge_failed`) e tenta de novo no dia seguinte. LGPD: consumidor de `SubjectAnonymized` elimina sem esperar o prazo, respeitando a guarda fiscal; o provedor da LGPD passou a respeitar a guarda fiscal nos pedidos com nota. MKT-00j1: a anonimização do `OriginExternalId` do comprador provisório fica no `MinimizeAsync` (`ReleaseOrigin`). Migration aditiva `BuyerDataMkt00o`. Desvios: a etiqueta responde 409 `label_not_available` até a MKT-01g (não há etiqueta guardada para apagar); o importador ainda não traz o endereço de entrega do canal, então a Entrega mostra o do pedido de venda e o vazio "O canal não informou o endereço". | Claude |
| 09/12/2026 | 1.1 | Revisão do coordenador (PR #440). **A1/A2:** a máscara foi para o contrato de Terceiros (`IParties.FindAsync`, `FindManyAsync`, `SearchAsync`, busca por documento e telefone), por quem chama (`IBuyerDataAccess`); job e evento recebem inteiro; `FindUnmaskedAsync`/`FindManyUnmaskedAsync` para boleto, conciliação, pagamento ao banco e dado fiscal do destinatário. Os termos do pedido de venda (prévia, GET e o texto congelado) e o seletor do favorecido da folha passam a mascarar. **M1:** orçamentos, títulos, tabela de preços e patrimônio herdam a máscara do contrato; PDV com os 2 últimos dígitos; livro e exportação fiscal ficam inteiros (custódia fiscal, ADR 0037 adendo de 09/12). **M2:** sem a ação, o comprador não é achado pelo nome nem pelo documento (Cadastros, busca da topbar, exportação, opções de cliente do pedido, API de clientes do aplicativo); conferência de documento, duplicidade e consulta de CNPJ respondem "já cadastrado" sem id nem nome; na ordem por nome, protegidos no fim. **M3:** a guarda fiscal é decidida na eliminação pelo Fiscal (`IOutgoingInvoices.AuthorizedIssuedOnAsync`: nota autorizada e não cancelada do pedido de venda ou da venda); provedor de uso do Fiscal segura o terceiro com nota na guarda. **M4:** fim da guarda gravado (`buyer_data_fiscal_kept_until`, 5 anos do fim do exercício) e segunda passada no job que tira o dado fiscal e reavalia o terceiro. **M5:** enviado sem entrega encerra em 90 dias; parado, em 180 dias do último movimento. **M6:** candidatos à minimização por consulta (`buyer_party_checked_at`), passo com Saúde (`terceiros`) e nova tentativa. **M7:** o consumidor do `SubjectAnonymized` respeita a retenção do provedor; pedido em andamento guarda a entrega e sai no dia em que termina (`buyer_data_purge_requested_at`). **B1:** Proprietário com o módulo desligado vê e corrige o cadastro, com `SensitiveRead`. **B2:** o `PUT /delivery` registra a leitura. **B3:** o `PUT /delivery` é só de `marketplaces.ship`. **B4:** `view_buyer_data` já está em `ReservedActions`, então quem a tem não usa PIN; `ship` continua permitido no PIN e a leitura da entrega fica registrada com o usuário do PIN (o `ICurrentUser` da sessão de PIN). **B5:** a auditoria da eliminação grava na mesma transação do espelho; a Saúde do pedido sai pelo estado dele (também quando outro caminho já eliminou). **B6:** o job roda com a empresa suspensa, única exceção (prazo legal), com teste de arquitetura. **B7:** marca `parties.channel_buyer`, que não sai com o vínculo do canal. Migration aditiva `BuyerDataReviewMkt00o`. | Claude |
