# MKT-00p — Nota do pedido do canal: "Emitir todas (N)" na lista de pedidos e nota entregue ao canal

| Campo | Valor |
|---|---|
| ID | MKT-00p |
| Título | Na lista de pedidos, a única fila do auxiliar, a pessoa emite as notas uma a uma ou todas de uma vez ("Emitir todas (12)", com uma confirmação); a nota autorizada é entregue ao canal sozinha, com o estado "Aguardando o canal aceitar a nota"; enquanto o sistema não emite com DIFAL, o lojista envia o XML emitido por fora e o ERP confere e encaminha; a conta pode ganhar, por consentimento permanente, a emissão sem clique |
| Tamanho | M |
| Status | 00p1 na main (#447); 00p2 na main (#452); 00p3 em revisão (PR, 13/12/2026) |
| Requisitos | [Revisão independente](../integracoes/marketplaces/05-revisao.md) §2.1, §2.2 (VND-02b em três), §4 (A-12, A-13), §5 (U-7, U-8, U-9), §7 e §8 (itens 2 e 5) · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §2.2 (princípio 5), §5 (Nota), §7 e §8.1 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.4, §5.6, §6 e §10 (pontos 11 e 18) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §1.2 e §10 · [telas](../integracoes/marketplaces/04-telas.md) §7.2, §8 e §17 (itens 6 e 7) · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §9 · ADR 0008 (adendo do 2FA no ato) · [dúvidas](../integracoes/marketplaces/duvidas.md) D-03 e D-06 · FIS-03a, FIS-03b, FIS-02b CA 8 · ADR 0042 · P-27 |
| Dependências | MKT-000 (preparação) · MKT-00j1 (pedido importado) · MKT-00i2 (entrega e frete do pedido) · **VND-02b-2** (nota da venda, arquivo da nota e nota informada por fora) · **VND-02b-3** (frete na venda e na nota) · MKT-00a (varredura "módulo desligado, nada muda"). **Portão de entrada da entrega: DIFAL** (D-03); sem ele, vale o XML do lojista (U-8) |
| Bloqueia | MKT-01f, MKT-01g |
| Repositórios | ERP |
| Ordem / Marco | Entrega M4 — Nota e envio (1ª da entrega) |

> **Texto de tela.** "**Emitir nota**" → "Nota emitida"; no conjunto, "**Emitir todas (12)**" → "12 notas emitidas". "**Aguardando o canal aceitar a nota (3)**" → "Nota aceita pelo canal". "**Enviar o XML da nota**" (emitida por fora). O número do botão vem sempre da lista filtrada ou da seleção; nada vem pré-marcado.

## User story
Como **auxiliar que despacha os pedidos do canal**, quero **emitir de uma vez as notas dos pedidos da minha lista e não ter de subir o XML no canal**, para **liberar a etiqueta e despachar dentro do prazo, sem trocar de tela e sem digitar nada duas vezes**.

## Contexto (conferido no código em 03/12/2026)
- **A NF-e só nasce de romaneio de projeto.** `OutgoingInvoiceService.CreateAsync` exige um romaneio expedido (`Fiscal.Application/Invoices/OutgoingInvoiceService.cs:38-58`); a nota guarda `ShipmentId` e `ProjectId` e não tem venda nem pedido (`Fiscal.Domain/OutgoingInvoice.cs:73-83`).
- **A ligação nota ↔ pedido é um stub:** `IOutgoingInvoices.ForSalesOrderAsync` devolve sempre `null` (`OutgoingInvoicesContract.cs:73-74`; contrato em `Fiscal.Contracts/OutgoingInvoiceContracts.cs:90-94`). Os eventos `InvoiceAuthorized` e `InvoiceCancelled` não têm `SaleId` (`OutgoingInvoiceContracts.cs:23-35`).
- **`IFiscalEmitter` mora em `Fiscal.Application/Emitter`**, não em `Contracts` (`IFiscalEmitter.cs:12`): outro módulo não pode chamá-lo. O XML autorizado fica guardado como anexo da nota, com hash (`OutgoingInvoice.cs:228-230`).
- **A rota do arquivo da nota só serve nota de romaneio ou NFS-e** (`OutgoingInvoiceService.Issue.cs:366-371`), e **a venda não tem frete** (`SaleView`, `SalesContracts.cs:229-253`). A VND-02b, que era uma história M, foi dividida pela revisão: a **VND-02b-2** traz a nota da venda, o `SaleId` nos eventos, o arquivo da nota e a nota informada por fora; a **VND-02b-3**, o frete na venda e na nota. As duas são pré-requisito daqui.
- **O DIFAL bloqueia a emissão** como pré-condição da própria nota: `InvoicePreconditions` inclui `difal` (`Fiscal.Domain/OutgoingInvoiceRules.cs:154-171`), com a mensagem "A nota com DIFAL ainda não é suportada pelo Emissor Fiscal. Fale com a contadora para emitir esta venda." (`TaxCalculator.cs:73`). Pessoa física é não contribuinte (`OutgoingInvoiceRules.cs:20-28`): é o comprador típico do marketplace. **Sem DIFAL, a venda interestadual a pessoa física não tem nota do sistema.**
- **Emitir é do Fiscal e é de pessoa:** `IssueOutgoingInvoice` exige `fiscal.create` e a conferência prévia é `CheckOutgoingInvoiceIssue` (`FiscalEndpoints.OutgoingInvoices.cs:61` e `:76`). Cancelar exige `fiscal.approve` e 2FA no ato (`:107`). Não há emissão em lote nem automática.
- **O pedido de venda para em `Paid`:** `SalesOrderStatus` não tem `Picked`, `Invoiced`, `Shipped` nem `Delivered` (`Sales.Contracts/SalesOrderContracts.cs:11-18`); chegam com a VND-02b-1.

## Glossário
- **Lista de pedidos:** a lista dos pedidos do canal, com os filtros de etapa. É a única fila do auxiliar (U-7); não há tela de fila separada.
- **Emitir todas:** as notas dos pedidos do filtro "Emitir nota". É só um laço: cada nota tem o seu resultado.
- **Nota emitida por fora:** nota que o lojista emitiu em outro sistema e cujo XML ele envia no pedido.
- **Aguardando o canal aceitar a nota:** o XML foi entregue ao canal e ele ainda não respondeu que aceitou.
- **Consentimento permanente:** a autorização, por conta do canal, para o sistema emitir sem clique as notas dos pedidos pagos.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplaces`, **quando** a varredura única "módulo desligado, nada muda" da MKT-00a roda, **então** o caso desta história passa: emitir nota de romaneio e de pedido de venda, cancelar e baixar XML e DANFE dão o mesmo resultado; nenhuma nota é enviada a lugar algum e nenhum job de emissão existe (teste: caso acrescentado à varredura da MKT-00a; A-13).
2. **Dado** todos os tenants, **quando** a migration roda, **então** só entram colunas anuláveis ou com padrão em `marketplaces.channel_orders` (`invoice_*`, `external_invoice_*`) e em `channel_accounts` (`invoice_from`, `auto_invoice_*`); nenhuma nota existente muda e `auto_invoice` nasce `false` em toda conta (teste: migration sobre cópia).

### Uma fila só: a lista de pedidos (U-7)
3. **Dado** a lista de pedidos do canal, **quando** abro, **então** o filtro de etapa mostra **"Emitir nota (N)"** entre as outras etapas ("A separar", "Aguardando o canal aceitar a nota", "Imprimir etiqueta"), os pedidos vêm ordenados por "Despachar até", com o prazo em texto e a faixa "Atrasado" ou "Vence hoje"; não existe tela de fila separada; a nota de cada pedido é lida do Fiscal por `ForSalesOrdersAsync` (teste: integração; Vitest).
4. **Dado** o parâmetro da conta do canal **"Emitir a nota a partir de"**, **quando** vale **"pago no canal"** (o padrão), **então** o pedido entra em "Emitir nota" assim que é pago; com **"separado"**, só depois de separado; mudar o parâmetro exige `marketplaces.edit`, é auditado e vale para os pedidos que ainda não têm nota (teste: integração nos dois valores).
5. **Dado** o filtro "Emitir nota", **quando** aciono **"Emitir todas (12)"** (ou marco linhas e o botão passa a mostrar o número marcado), **então** o Fiscal devolve a **prévia** sem emitir nada: quantas vão sair, o valor total e, **separadas**, as que não vão, cada uma com o motivo e a ação ("Pedido 2000012 sem endereço: Completar o cadastro do comprador"; "Nota interestadual a pessoa física: envie o XML emitido por fora"; "Sem regra fiscal para o item"); o conjunto tem teto configurável e, acima dele, a tela pede para dividir (teste: integração da prévia com um caso de cada e do teto).
6. **Dado** a prévia, **quando** confirmo, **então** há **uma** confirmação para o conjunto, que diz o efeito ("Serão emitidas 12 notas fiscais de saída, no valor total de R$ X. Isso não pode ser desfeito; só pode ser cancelado dentro do prazo da SEFAZ."), com o foco inicial em "Cancelar" e o botão final repetindo **"Emitir 12 notas"** (teste: Vitest).
7. **Dado** a confirmação, **quando** o conjunto roda, **então** cada nota é emitida pelo fluxo da FIS-03a, com a chave de idempotência da venda e a versão do rascunho que a tela abriu; **cada nota tem o seu resultado**; a falha de uma não impede as outras; repetir não emite de novo a que já saiu; com o emissor ou a SEFAZ fora do ar, o conjunto **para**, as não tentadas continuam na lista, as "sem resposta" seguem a regra da FIS-03a (nunca viram chave nova) e a tela anuncia "A emissão parou: a SEFAZ não respondeu" (teste: integração com emissor falso: autorizada, rejeitada, sem resposta e queda no meio).
8. **Dado** o fim do conjunto, **quando** termina, **então** o resultado fica na tela e é anunciado em `aria-live`: "10 notas emitidas. 2 com problema: ver", cada falha com o que fazer; o próximo passo oferecido é "Imprimir 10 etiquetas" quando o canal já aceitou as notas, ou "Aguardando o canal aceitar a nota (10)" (teste: Vitest).
9. **[Segurança]** **Dado** a emissão, uma a uma ou em conjunto, **quando** é pedida, **então** exige `fiscal.create` (a lista exige também `marketplaces.view`); sem a permissão o botão não aparece e a rota responde 403; **quem emite é o Fiscal**: o módulo `Marketplaces` não referencia o emissor nem cria nota; a tarefa de nota rejeitada ou recusada pelo canal vai para quem tem `fiscal.approve` (revisão §7) (teste de arquitetura; integração).

### Emitir sem clique, por consentimento permanente (U-9) **[PO]**
10. **[Segurança]** **Dado** uma conta do canal **sem** o consentimento (o padrão), **quando** um pedido é pago e ninguém aciona "Emitir nota", **então** **nenhuma nota é emitida**: nenhum job, consumidor ou aviso do canal emite (teste: integração deixando o tempo passar e contando notas em processamento).
11. **[Segurança]** **Dado** a Conta do canal → Parâmetros, **quando** ligo **"Autorizo emitir sozinho as notas dos pedidos pagos deste canal"**, **então** exige `fiscal.approve` **e** `marketplaces.edit`, com **2FA no ato**; a tela mostra antes o que muda ("As notas dos pedidos pagos desta conta serão emitidas sem ninguém clicar. Você pode desligar quando quiser."); grava quem, quando e o texto aceito; os Proprietários são avisados; o consentimento vale só para aquela conta, cai sozinho quando a conta é desconectada ou vai a "Acesso vencido", e desligar não pede 2FA (teste: integração de cada exigência e de cada queda).
12. **Dado** o consentimento ligado, **quando** um pedido entra em "Emitir nota", **então** o job (com `tenantId`, conferindo módulos, situação da conta e o consentimento **na hora de emitir**) emite pela mesma prévia e pelo mesmo fluxo do CA 7, com o ator "Integração {canal}, autorizada por {pessoa} em {data}"; pedido que a prévia recusa (DIFAL, sem endereço, sem regra fiscal) **não é emitido** e fica na lista com o motivo; depois de N falhas seguidas (configuração) a emissão automática da conta pausa e quem consentiu é avisado; há teto diário configurável por conta (teste: integração: emite, recusa, pausa e teto).

### Nota entregue ao canal
13. **Dado** a nota autorizada (`OrderInvoiced`), **quando** o módulo consome o evento, **então** grava `invoice_id` e a chave no espelho, marca `invoice_send_status = Pending` e enfileira `SendInvoice` com `coalesce_key = invoice:<pedido>`; o job recebe `tenantId` e confere módulos e situação da conta; a fila lê o XML por `IOutgoingInvoices.AuthorizedXmlAsync` e o entrega pelo conector (teste: integração com o conector de teste).
14. **Dado** o XML entregue, **quando** o canal ainda não respondeu que aceitou, **então** o pedido aparece em **"Aguardando o canal aceitar a nota (N)"**, com há quanto tempo espera; ao aceitar, vira "Nota aceita pelo canal" e passa a "Imprimir etiqueta"; resposta "nota já enviada" conta como aceita; com o canal recusando ou fora do ar até esgotar as tentativas, o pedido ganha a pendência `InvoiceNotSent`, quem emitiu é avisado e a tela oferece **"Reenviar nota"** (`marketplaces.edit`) com a mensagem segura do conector; canal que não precisa mais da nota, que não declara a capacidade de recebê-la, ou pedido atendido pelo centro do canal: `NotRequired`, sem enfileirar (teste: integração de cada desfecho).
15. **[Segurança]** **Dado** o envio, **quando** é montado, **então** só vai nota **autorizada**, de **produção**, que o Fiscal diz ser **daquele pedido** (lida na fonte por `ForSalesOrderAsync`; o id da nota nunca vem de requisição nem do aviso do canal), e o hash do XML lido confere com o gravado; o XML existe só em memória: não entra no `payload` da fila, em log, em `health_events` nem em mensagem de erro; nota de homologação **nunca** é enviada (teste: integração; varredura de payload e de log com um canário no XML).
16. **Dado** a nota cancelada depois de enviada (`InvoiceCancelled`), **quando** o evento chega, **então** o espelho registra o cancelamento, o pedido volta à etapa anterior pela VND-02b-2 e abre o alerta "A nota foi cancelada: confira o pedido no {canal} (abre em outra aba)", com "Já fiz"; o ERP não retira nada do canal sozinho (teste: integração).

### Sem DIFAL: o XML do lojista (U-8)
17. **Dado** um pedido cuja nota tem o bloqueio do DIFAL, ou um tenant sem o módulo `fiscal`, **quando** aparece na lista, **então** leva a pendência `InvoiceBlocked` com o texto que o Fiscal devolve, fica fora de "Emitir todas" e da emissão automática, e oferece **"Enviar o XML da nota"**; o módulo **não calcula, não estima e não fixa nada do DIFAL**: só lê a pré-condição do Fiscal e, quando ele deixar de bloquear, o pedido volta a "Emitir nota" sem mudança neste módulo (D-03) (teste: integração ligando e desligando a pré-condição no emissor falso; tenant sem `fiscal`).
18. **[Segurança]** **Dado** o XML enviado pelo lojista, **quando** é recebido, **então** é tratado como **entrada não confiável**: tamanho máximo configurado; leitura com DTD e entidade externa desligados e profundidade limitada; só o leiaute de NF-e autorizada (modelo 55, com o protocolo de autorização); chave de 44 dígitos com dígito verificador e igual à do protocolo; assinatura do documento conferida; CNPJ do emitente igual ao da empresa; ambiente de produção; chave não usada em outro pedido; anexo verificado antes de qualquer uso; o arquivo nunca é exibido nem interpretado como página; qualquer falha recusa com o motivo, **sem repetir o conteúdo**, e nada é gravado (teste: integração com um arquivo para cada recusa, mais XML com entidade externa e arquivo gigante).
19. **Dado** um XML aceito, **quando** é conferido com o pedido, **então** o ERP lê a **chave** e os **impostos** da nota e compara destinatário e valor total com o pedido: diferença de valor acima da tolerância configurada ou destinatário diferente **não encaminha** e pede confirmação com motivo a quem tem `fiscal.create`; sem diferença, grava `invoice_send_status = External`, a chave, os impostos lidos (que o Resultado do canal usa com a origem "nota enviada pelo lojista"), quem enviou e quando, e **encaminha o XML ao canal** pelo mesmo `SendInvoice` dos CAs 13 e 14; exige `marketplaces.edit` (e `fiscal.create`, quando o módulo fiscal está liberado) (teste: integração com valor igual, diferente e destinatário diferente).
20. **Dado** um pedido com a nota emitida por fora, **quando** o canal aceita a nota e depois diz que o pedido foi enviado, **então** o pedido segue para enviado e entregue pela VND-02b-2, sem nota do sistema; trocar o XML antes de o canal aceitar exige motivo e fica na auditoria com antes e depois; depois de aceito, não muda (teste: integração).

### Segurança, isolamento e tela
21. **[Segurança]** **Dado** as rotas da lista, de "Emitir todas", de "Reenviar nota", de "Enviar o XML da nota" e do consentimento, **quando** recebem pedido ou conta do canal que não existe no tenant, pedido que não é de canal, ou nota que não é do pedido, **então** respondem 404 ou 422 sem dizer se o recurso existe; o conjunto recusa id repetido e nota que não esteja em rascunho; **nenhum dado do comprador** aparece na prévia, no resultado, em notificação ou em título de página (só número do pedido, valor e motivo); o XML enviado é anexo marcado como dado pessoal, com a retenção da MKT-00o (teste: integração de IDOR; varredura dos campos).
22. **Dado** a lista de pedidos do canal (a rota de [telas](../integracoes/marketplaces/04-telas.md) §7) e a aba Nota do pedido, **então** há carregando (esqueleto), vazio ("Nada para emitir agora") e erro ("Não foi possível carregar os pedidos. Tentar de novo"); a 400 px a lista vira cartões, a emissão uma a uma funciona com confirmação em tela inteira e "Emitir todas" e "Enviar o XML da nota" mostram "Disponível no computador"; a barra de ações é alcançável por teclado e não tampa a última linha; a ajuda da lista de pedidos, `Ajuda/canais-pedido.md` e `Ajuda/canais-contas.md` no mesmo commit, com `<Dica>` em "Aguardando o canal aceitar a nota", "Enviar o XML da nota" e no consentimento (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Efeito fiscal sempre confirmado** (D-06): por um clique de quem tem `fiscal.create`, depois da prévia, **ou** pelo consentimento permanente da conta, dado com `fiscal.approve` e 2FA (U-9). O consentimento é a confirmação, dada uma vez, registrada e revogável; sem ele, nada é emitido sozinho.
- **Uma fila só** (U-7): a lista de pedidos. Uma confirmação por conjunto.
- **O conjunto é do Fiscal e é genérico:** prévia e execução de rascunhos de nota de venda, sem nada de canal.
- **Sem DIFAL, o caminho é o XML do lojista** (U-8): o ERP confere e encaminha; não emite, não corrige e não completa a nota de fora.
- **Nada do DIFAL é regra deste módulo** (D-03): ele lê o que o Fiscal responde.
- **Linha com produto genérico bloqueia a nota** (revisão de segurança da MKT-00j2, M5): pedido com a pendência `GenericLine` aberta fica fora de "Emitir todas" e da emissão automática, e a emissão uma a uma recusa com "Troque o produto genérico pelo real antes de emitir a nota"; a nota sai só depois da troca (a nota com o produto genérico descreveria um serviço no lugar da mercadoria).
- **Nota de homologação não sai do ERP.**
- **Limites são configuração:** teto do conjunto, teto diário da emissão automática, falhas seguidas, tolerância de valor do XML, tentativas e espera do envio ao canal.
- **Mão única:** `Marketplaces.Application → Fiscal.Contracts` e `Sales.Contracts`.

## O que muda
- **Colunas** (aditivas) em `marketplaces.channel_orders`: `invoice_id`, `invoice_access_key`, `invoice_sent_at`, `invoice_accepted_at`, `invoice_send_status`, `external_invoice_by`, `external_invoice_at`, `external_invoice_attachment_id`, `external_invoice_taxes`. Em `channel_accounts`: `invoice_from` (`Paid` ou `Picked`), `auto_invoice`, `auto_invoice_by`, `auto_invoice_at`.
- **Contrato** (`Fiscal.Contracts`): `IOutgoingInvoices.ForSalesOrdersAsync`, `AuthorizedXmlAsync` e a leitura conferida de um XML de NF-e de fora (chave, emitente, destinatário, total, impostos).
- **Fiscal:** rotas de prévia e de emissão em conjunto (`fiscal.create`), reaproveitando `IssueCheckAsync` e `IssueAsync`.
- **Marketplaces:** consumidores de `OrderInvoiced`, `InvoiceCancelled` e `InvoiceRejected`; `SendInvoice` na fila; job de emissão por consentimento; rotas de "Emitir todas", reenviar, enviar XML e consentimento.
- **Front:** etapas da lista de pedidos, diálogo do conjunto, aba Nota do pedido, consentimento na Conta do canal; OpenAPI e cliente gerado.

## Telas e estados
- **Lista de pedidos do canal**, etapas **Emitir nota (N)** e **Aguardando o canal aceitar a nota (N)**, conforme [telas](../integracoes/marketplaces/04-telas.md) §7.2 (a fila de trabalho passa a ser esta lista).
- **Pedido do canal**, aba **Nota**: situação, chave, "Emitir nota", "Baixar XML", "Ver DANFE", "Aguardando o canal aceitar", "Nota aceita pelo canal" ou "Falhou o envio ao canal: tentar de novo", e "Enviar o XML da nota" (telas §8).
- **Conta do canal → Parâmetros:** "Emitir a nota a partir de" e o consentimento.
- **Minha pauta:** nota rejeitada ou recusada pelo canal, para quem tem `fiscal.approve`.

## Plano de testes
- **Unidade:** validação da chave e do XML de fora; montagem da prévia; estados do envio; regra do consentimento.
- **Integração (Testcontainers + emissor falso + conector de teste):** `ChannelInvoiceTests`: lista e etapas, parâmetro "a partir de", prévia, conjunto misto, parada no meio, repetição sem duplicar, nenhuma emissão sem consentimento, consentimento (exigências, quedas, pausa, teto), entrega do XML e cada desfecho, nota de homologação não enviada, canário no XML, cancelamento depois de enviada, DIFAL bloqueado e liberado, XML de fora (cada recusa, diferença de valor, encaminhamento), tenant sem `fiscal`, IDOR.
- **Regressão:** o caso na varredura da MKT-00a; `OutgoingInvoiceTests`, testes da VND-02b-2 e da VND-02b-3, `OpenApiDocumentTests`.
- **Arquitetura:** `Marketplaces` não referencia `Fiscal.Application`.
- **Vitest:** etapas, barra de ações, prévia, confirmação única, resultado em `aria-live`, consentimento, versão do celular.

## Entrega em partes (09/12/2026)
A história é grande para um PR só. Ela foi dividida em três, na ordem abaixo; os CAs não mudam de texto.

| Parte | CAs | O que entra |
|---|---|---|
| **00p1** (este PR) | 1 a 9, 13 a 16, 17 (só a pendência `InvoiceBlocked` com o texto do Fiscal e o tenant sem `fiscal`), 21 e 22 (sem "Enviar o XML da nota") | Etapas na lista e "Emitir a nota a partir de"; intermediador da NT 2020.006 (CNPJ nos Parâmetros da conta, identificação do vendedor = apelido da conta); prévia e emissão em conjunto **no Fiscal** (contrato `ISalesOrderInvoicing`, teto 50); bloqueio pela linha com produto genérico (revisão M5 da MKT-00j2) na emissão uma a uma e no conjunto; entrega do XML ao canal pela fila (`orders.invoice`), "Reenviar nota", cancelada depois de entregue. |
| **00p2** | 10 a 12 | Emissão sem clique por consentimento permanente (2FA, `fiscal.approve`, teto diário e pausa). O CA 10 já vale em 00p1: não existe job nem consumidor que emita. |
| **00p3** | 17 ("Enviar o XML da nota"), 18 a 20 | O XML emitido por fora pelo lojista, como entrada não confiável, conferido e encaminhado. |

**Desvios de 00p1 em relação ao texto dos CAs (para o PO):**
- **CA 4 × Fiscal.** O Fiscal exige o pedido **separado** para emitir a nota de venda (VND-02b-2 M2). Com "pago no canal" (o padrão), o pedido aparece em "Emitir nota", mas a prévia o recusa com "Separe o pedido antes de emitir a nota." e a ação "Separar o pedido". Decisão do PO: (a) trocar o padrão para "separado", ou (b) aceitar a nota antes da separação no pedido de canal (muda a regra do Fiscal).
- **CA 5:** o teto do conjunto é fixo (50), não configurável.
- **CA 9:** a tarefa de nota rejeitada ou recusada pelo canal ainda **não** notifica quem tem `fiscal.approve`; a falha fica na pendência do pedido (`InvoiceNotSent`) e no resultado do conjunto.
- **CA 13:** `coalesce_key` é a chave do pedido no canal (a fila coalesce por tipo + chave). Os conectores reais ainda não declaram `InvoiceUpload` (formato do XML de cada canal é a MKT-01f): até lá, a nota do pedido fica "não precisa".
- **CA 16:** o pedido não volta de etapa por esta história (o cancelamento da nota no Vendas é da VND-02b-2); abre o alerta com "Já fiz".
- **Presença do comprador com intermediador:** a nota de pedido de marketplace sai com `indPres = 2` (operação não presencial, pela internet) e `indIntermed = 1`. **Confirmar com a contadora.**
- **Revisão (12/12/2026):** a nota não é emitida com o pedido cancelado ou devolvido no canal ("O pedido foi cancelado no canal: a nota não é emitida."), conferido de novo na confirmação; com dois espelhos do mesmo pedido, vale o vigente (conta conectada, depois o lido por último); mudar o CNPJ do intermediador pede também `fiscal.edit`. O aviso de CNPJ igual ao do emitente ficou para depois (o contrato do Fiscal não expõe o CNPJ da empresa).
- **Produto genérico:** o bloqueio vale até a troca pelo produto real, que ainda não tem fluxo (história própria); enquanto isso, a saída é "Nota informada por fora".

**00p2 (12/12/2026): o que entrou e as decisões tomadas.**
- **Consentimento por conta** (`channel_accounts.auto_invoice_*`): autorizar (`PUT /marketplaces/accounts/{id}/auto-invoice`) exige `marketplaces.edit`, `fiscal.approve` e o 2FA no ato (`RequireRecentTwoFactor`), com o aceite marcado e a versão aberta; grava quem, quando e o texto aceito (o texto vem do servidor, `ChannelAutoInvoiceRules.Terms`); a conta é auditada com antes e depois e os Proprietários recebem o aviso. **Pausar** e **desligar** (`/pause`, `/revoke`) só com `marketplaces.edit`, sem 2FA. **Retomar a pausa da conta é autorizar de novo** (com 2FA). **Pausa geral** em `order_settings` (`/marketplaces/auto-invoice/pause` sem 2FA; `/resume` com `fiscal.approve` e 2FA), além da chave da plataforma `Marketplaces:AutoInvoice:Enabled`.
- **Quedas sozinhas:** conta desconectada (por pessoa ou pela plataforma), "Acesso vencido" (inclusive a saída da empresa) e quem autorizou sem `fiscal.approve` ou `marketplaces.edit` (conferido a cada rodada; os Proprietários e a pessoa são avisados). Reautorizar a conta não religa.
- **Rodada** (`ChannelAutoInvoiceJob`, a cada 10 minutos, fila `fiscal`): recebe o `tenantId`, roda só em empresa ativa (base `TenantJob`), fora do sandbox, com `marketplaces` e `fiscal` liberados; o recorrente filtra e o job confere de novo. Por conta conectada, sem pausa e com o canal liberado: os pedidos em "Emitir nota" pagos **depois** do consentimento, sem `InvoiceBlocked`, sem produto genérico e sem cancelamento no canal, até 20 por rodada, por "Despachar até". Cada um passa pela **mesma prévia** e pela **mesma emissão** do clique (`ChannelInvoiceService`, que confere de novo o pedido cancelado no canal, e o Fiscal confere de novo pelo `InvoiceRefusalAsync`).
- **Teto e idempotência:** antes de emitir, a reserva do pedido (`channel_orders.auto_invoice_claimed_at` e o valor) é gravada numa transação com a trava `pg_advisory_xact_lock` da conta, que relê o consentimento, a situação, as pausas e o uso do dia (São Paulo): duas réplicas ou duas rodadas nunca tomam o mesmo pedido nem passam do teto. A nota emitida, em processamento ou rejeitada fica no teto; a falha antes da SEFAZ solta a reserva. O Fiscal continua garantindo uma nota por pedido (versão do rascunho, FIS-03a).
- **Falhas seguidas:** rejeição ou falha da emissão contam; recusa da prévia e recusa do canal não contam. No limite, a conta pausa (pelo sistema) e quem autorizou é avisado. Emissor ou SEFAZ fora do ar param a rodada inteira, sem contar falha.
- **Ator:** a auditoria da rodada leva a origem "Integração {canal}, autorizada por {pessoa} em {data}" (`AuditOrigin`). A nota fica com `IssuedBy` vazio (sistema): o Fiscal não recebe o autor de fora.
- **Homologação:** a rodada emite também em homologação (é como se testa), mas a nota de homologação nunca sai do ERP (regra da 00p1, `ChannelInvoiceConsumer` e `AuthorizedXmlAsync`).
- **Tela:** "Emitir a nota sem clique" na Conta do canal → Parâmetros, com carregando, erro e o estado desligado; ajuda em `Ajuda/canais-conta.md`.

**Revisão do PR #452 (12/12/2026):**
- **M1:** a conta pausada por cópia de outro ambiente e a reautorização (qualquer uma) encerram o consentimento; religar é autorizar de novo, com 2FA.
- **M2:** a reserva do teto só sai quando é certo que nada foi criado: não tentada, recusada antes do Fiscal, ou falha com a nota ainda em rascunho, lida na fonte (`IOutgoingInvoices.ForSalesOrderAsync`). Na dúvida (parada, erro depois do envio), a reserva fica e conta no teto.
- **M3:** a tela mostra o texto vigente vindo do servidor e envia o hash dele (SHA-256); se o texto mudou, o servidor recusa com 409 (`auto_invoice_terms_changed`).
- **B1:** a parada do Emissor ou da SEFAZ não conta falha. **B2:** a queda por permissão não leva o ator da integração. **B3:** o consentimento e as pausas são lidos de novo logo antes de emitir. **B5:** a chave `Enabled` vale sem reiniciar (`IOptionsMonitor`). **B6:** a prévia em falha também espera os 30 minutos. **B7:** o teto em valor aceita "1.000,50".
- **B4 (mantido):** o 2FA no ato usa a janela de 15 minutos do padrão da plataforma (`RecentTwoFactorEndpoints.Window`, BNK-01a), não os 5 minutos do texto do ADR 0008.
- Quem autorizou e os Proprietários são avisados quando outra pessoa pausa ou desliga (por conta ou em todas as contas).

**Desvios de 00p2 em relação ao texto dos CAs:**
- **CA 12, "quando um pedido entra em Emitir nota":** a rodada é periódica (10 min), não um consumidor do pagamento; o atraso máximo é o intervalo.
- **CA 12, pedidos anteriores:** só os pagos depois do consentimento são emitidos sozinhos (o acumulado fica para "Emitir todas"). Premissa conservadora; ver abaixo.
- **CA 4 x Fiscal (desvio da 00p1, ainda aberto):** com "pago no canal", a prévia recusa "Separe o pedido antes de emitir a nota."; na emissão sem clique o pedido fica na lista com o motivo e é olhado de novo a cada 30 minutos, sem contar como falha.
- **Permissão:** não há ação nova no catálogo: o consentimento usa `fiscal.approve` e `marketplaces.edit`, já do seed.

**Premissas para o PO (00p2), escolhidas pela opção mais conservadora:**
- Só pedidos pagos depois do consentimento são emitidos sem clique.
- Os tetos do dia (notas e valor) não têm padrão: quem autoriza escolhe (até 500 notas e R$ 10.000.000,00 por dia); falhas seguidas de 1 a 10, padrão 3.
- Retomar a pausa (da conta ou geral) pede o mesmo que autorizar (`fiscal.approve`, `marketplaces.edit` e 2FA).
- O consentimento é permanente (não vence por tempo); cai com a conta desconectada, o acesso vencido ou a perda da permissão de quem autorizou.
- Conta pausada por pessoa (situação "Pausada") não emite sem clique, mas o consentimento fica.

**Dependências de 00p1:** MKT-00o (#440, na main: documento gravado usa o dado inteiro; a nota usa `FiscalInfoAsync`). O MKT-00k1 (#439, cancelamento) não é pré-requisito; quando entrar, a tarefa "Cancelar ou devolver a nota" passa a conviver com o alerta `InvoiceCancelled` deste PR.

**00p3 (13/12/2026): o que entrou.**
- **Rota:** `POST /marketplaces/orders/{id}/invoice/external` (multipart, um arquivo), com `marketplaces.edit` e, com o Fiscal liberado, `fiscal.create`; limite de taxa das planilhas; corpo até 2 MB + 64 KB.
- **Leitura no Fiscal** (contrato `IOutsideInvoiceReader`, Marketplaces não enxerga o Fiscal por dentro): a mesma leitura segura da nota de entrada (`NfeXmlReader`: DTD proibido, sem resolvedor de URL, profundidade 32, 2 MB), o XSD da NF-e, `nfeProc` com `protNFe` e cStat 100 ou 150, chave com DV e igual à do protocolo, modelo 55, produção (no `tpAmb` da nota e do protocolo), CNPJ do emitente e da chave iguais ao da empresa (do catálogo), assinatura com a cadeia ICP-Brasil sem rede e o CNPJ do certificado igual ao do emitente. A chave de uma nota emitida pelo próprio sistema é recusada. As mensagens são fixas: nada do arquivo volta.
- **Anexo:** dono `ChannelExternalInvoice` (só XML, 2 MB, antivírus antes de gravar e falha fechada, leitura com `view_buyer_data` e auditada, só verificado); o arquivo é baixado de novo só pela fila de envio, que confere o SHA-256 gravado. Não há rota de download. O conteúdo sai com a eliminação do dado do comprador (MKT-00o) e quando o XML é trocado.
- **Pedido:** colunas `external_invoice_*` (quem, quando, anexo, SHA-256, impostos em jsonb, motivo) e índice único da chave entre os XML de fora. Os impostos lidos (ICMS, ST, FCP, DIFAL, IPI, PIS, COFINS) alimentam o Resultado do canal com a origem `ExternalXml`.
- **Idempotência:** o mesmo arquivo (hash) de novo não muda nada nem reenvia; a chave já usada em outro pedido é recusada; a nota do sistema (em processamento, autorizada ou em contingência) recusa o XML de fora, e o XML de fora recusa a emissão do sistema (prévia e Fiscal), cada um com a mensagem.
- **Recusas do pedido:** não importado, cancelado ou devolvido no canal, entregue pelo canal (fulfillment), espelho que não é o vigente, pedido de venda cancelado. Nada é gravado.
- **Pendências:** o XML aceito resolve `InvoiceBlocked` e `InvoiceNotSent`; a pendência `InvoiceBlocked` ganha a ação "Enviar o XML da nota", que abre a aba Canal do pedido de venda.

**Desvios de 00p3 em relação ao texto dos CAs:**
- **CA 19, `invoice_send_status = External`:** a origem por fora fica nas colunas `external_invoice_*` (chip "Nota emitida por fora"); o estado de envio segue Pendente, Enviada, Aceita, Falhou ou Não precisa, como a nota do sistema, para o envio e a etapa usarem o mesmo caminho.
- **CA 19, itens:** além de destinatário e total, compara a soma das quantidades (unidades por venda quando há); pedido sem documento do comprador conta como diferença.
- **CA 20, "segue para enviado e entregue pela VND-02b-2":** o pedido com XML aceito vai para "Imprimir etiqueta" na lista; o avanço do pedido de venda continua com a VND-02b-2.

**Premissas para o PO (00p3), escolhidas pela opção mais conservadora:**
- Confirmar diferença pede `fiscal.create` mesmo em tenant sem o Fiscal liberado (sem ele, ninguém confirma; a saída é corrigir o pedido ou o XML). Tolerância do total: R$ 0,01 (`Marketplaces:ExternalInvoice:TotalTolerance`).
- Trocar o XML pede motivo (10 a 300 caracteres) e só vale antes de o canal aceitar.
- CNPJ da empresa = o do cadastro da empresa (catálogo); nota de filial com outro CNPJ é recusada.
- A situação da chave na SEFAZ não é consultada (ponto em aberto já registrado); a ajuda diz isso.
- O XML de fora sai com a eliminação do dado do comprador, mesmo com a nota na guarda fiscal: a guarda é do sistema que emitiu.

**Revisão do PR #456 (13/12/2026):**
- **M1:** pedido com o dado do comprador já eliminado recusa o XML (`external_invoice_purged`); a eliminação, também no pedido já eliminado, apaga o conteúdo de todo anexo `ChannelExternalInvoice` do pedido.
- **M2:** a eliminação usa a remoção em massa por dono e pedido; a troca apaga o XML anterior sem depender do cancelamento da requisição.
- **B1:** `ScreenAsync` continua fechado para dono só verificado; `ScreenCheckedAsync` (acesso conferido por quem chama, só dono `CheckedOnly`) é o usado no envio do XML.
- **B2 (risco aceito):** a assinatura da SEFAZ no `protNFe` (opcional no leiaute e ausente na maioria das autorizadoras) não é conferida, e a chave não é consultada na SEFAZ: uma nota cancelada na SEFAZ passa. Conferir a assinatura do protocolo não resolveria o cancelamento posterior; a consulta da situação fica para quando o EmissorFiscal oferecer. Dito na ajuda.
- **B3:** a entrega ao canal confere de novo o pedido cancelado ou devolvido no canal e o pedido de venda cancelado; nesses casos a nota fica como "não precisa" e o canal não é chamado.
- **B4:** se a nota do sistema for autorizada para o pedido que já tem o XML de fora (corrida entre o envio e a emissão), ela não entra por cima: abre a pendência "Nota do sistema a cancelar" e o alerta crítico `order_duplicate_invoice` na Saúde. A reserva do pedido antes de emitir não entrou (a recusa do Fiscal pelo `InvoiceRefusalAsync` cobre o caso comum).
- **B5:** a quantidade compara com as unidades quando alguma linha tem unidades por venda; sem nenhuma, com a quantidade vendida.

## Fora do escopo
- Cálculo ou emissão com DIFAL: pendência do Fiscal e do EmissorFiscal (D-03, P-27).
- Formato de entrega do XML ao Mercado Livre: **MKT-01f**.
- Etiqueta: **MKT-01g**.
- Nota de devolução e cancelamento da nota por cancelamento no canal: **MKT-00k1** e **MKT-00k2**.
- Carta de correção, pedido com mais de uma nota, envio parcial.
- E2E: **MKT-01z**.

## Pontos em aberto
- **Emissão sempre com um clique (D-06, [PO, contadora]).** **Decidido pela U-9 [PO]:** clique por padrão; emissão sem clique só com o consentimento permanente da conta.
- **DIFAL e VND-02b como pré-requisito (D-03).** **Decidido pela U-8 e pela revisão §2.2:** o DIFAL é o portão da entrega M4; sem ele, o XML do lojista; a VND-02b virou três, e a 02b-2 e a 02b-3 são dependências.
- **Nota por fora não libera a etiqueta em canal que exige o XML.** **Decidido pela U-8:** o ERP aceita o XML do lojista, confere e encaminha.
- **Emitir a partir de pago ou de separado.** **Decidido pela revisão §7:** parâmetro, padrão pago no canal.
- **Frete do pedido na nota; arquivo da nota de venda; nota informada por fora.** **Decididos pela revisão §2.2:** VND-02b-3 e VND-02b-2.
- **Quem pode enviar o XML de fora.** **Decidido aqui (CA 19):** `marketplaces.edit`, mais `fiscal.create` quando o fiscal está liberado.
- **XML pelo contrato do Fiscal (modelo §10 pontos 11 e 18).** Premissa mantida: `AuthorizedXmlAsync`.
- **Botão único "Emitir nota e imprimir etiqueta" (telas §17 item 6).** Premissa mantida: fora; a etiqueta não pede confirmação (U-7) e é o próximo passo oferecido.
- **Endereço de entrega diferente do fiscal na nota.** Premissa mantida: decisão da VND-02b-2.
- **(novo) Conferir o XML de fora na SEFAZ.** A história confere estrutura, assinatura, emitente e valores; não consulta a situação da chave. Premissa: consulta pelo EmissorFiscal quando ele oferecer; até lá, o risco de nota cancelada depois do envio fica com o lojista e é dito na ajuda.
- **(novo) Limites da emissão automática [PO].** Premissa: teto diário e pausa por falhas seguidas, em configuração, com valores a definir na implantação.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M4), com o Contexto conferido no código e a lista do que falta na VND-02b. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): U-7 (uma fila só, a lista de pedidos; "Emitir todas (N)" com uma confirmação; estado "Aguardando o canal aceitar a nota"); U-8 (sem DIFAL, o lojista envia o XML emitido por fora, tratado como entrada não confiável, e o ERP confere e encaminha); U-9 (consentimento permanente por conta, com 2FA e `fiscal.approve`, desligado por padrão); emitir a partir de pago no canal, por parâmetro; dependências VND-02b-2 e VND-02b-3 e ids novos; caso na varredura da MKT-00a (A-13). | Claude |
| 09/12/2026 | 0.3 | Revisão de segurança da MKT-00j2 (M5): nota bloqueada enquanto o pedido tiver linha com produto genérico, até a troca pelo produto real. | Claude |
| 09/12/2026 | 0.4 | Dividida em 00p1, 00p2 e 00p3. 00p1 implementada: etapas e parâmetro da conta, intermediador (NT 2020.006) na NF-e de marketplace, prévia e emissão em conjunto no Fiscal, bloqueio do genérico, entrega do XML ao canal pela fila e reenvio; desvios listados em "Entrega em partes". | Claude |
| 12/12/2026 | 0.5 | Correções da revisão do PR #447: pedido cancelado no canal segura a nota, espelho vigente, conjunto sem repetição de pedido ou nota, nota cancelada com a entrega pendente abre o alerta, conflito de versão depois do envio recarrega e reaplica, `fiscal.edit` para o CNPJ do intermediador, erro de um item não derruba o lote, limite de taxa na prévia. | Claude |
| 12/12/2026 | 0.7 | Correções da revisão do PR #452 (M1 a M3, B1 a B7 e o aviso de quem parou). | Claude |
| 13/12/2026 | 0.9 | Correções da revisão do PR #456 (M1, M2, B1 a B5; B2 como risco aceito). | Claude |
| 13/12/2026 | 0.8 | 00p3 implementada: "Enviar o XML da nota" com a leitura segura no Fiscal, anexo verificado, conferência com o pedido e confirmação com motivo, troca com motivo, idempotência pelo hash e pela chave, entrega pela fila; desvios e premissas em "Entrega em partes". | Claude |
| 12/12/2026 | 0.6 | 00p2 implementada: consentimento por conta com `fiscal.approve`, `marketplaces.edit` e 2FA, quedas sozinhas, pausa da conta e geral, rodada por tenant com teto diário (notas e valor) sob trava da conta, uma nota por pedido, falhas seguidas e ator na auditoria; desvios e premissas em "Entrega em partes". | Claude |
