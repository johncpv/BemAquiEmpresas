# MKT-01h — Tarifas por pedido e repasses do Mercado Pago

| Campo | Valor |
|---|---|
| ID | MKT-01h |
| Título | O conector do Mercado Livre lê as tarifas de cada pedido (tarifa de venda por item e frete do vendedor) e o relatório de repasses do Mercado Pago, pelo acesso direto da conta ou por arquivo enviado por uma pessoa, conforme a MKT-000 responder, e os traduz para os tipos neutros da base, que grava o título, confere os repasses e mostra o resultado |
| Tamanho | M |
| Status | Done (14/12/2026; caminho A pronto e desligado até a MKT-000b responder) |
| Requisitos | [Revisão independente](../integracoes/marketplaces/05-revisao.md) §2.1, §3 (S-7, S-10), §4 (A-3, A-7, A-13), §5 (U-6), §6 e §8 (item 4) · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §6 e §8.2 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.4 (`channel_order_fees`), §2.5 e §5.1 (`GetFeesAsync`, `GetPayoutReportAsync`, `ParsePayoutFile`) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §12 e §13 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §1.1 (conferência de recebíveis), §4 (linhas "Comissão" e "Repasse") e §6 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §2 e §10 · [MKT-00l](MKT-00l-tarifas-e-titulo-contra-o-canal.md) · [MKT-00m1](MKT-00m1-importar-os-repasses-e-conferir.md) · [MKT-00m2](MKT-00m2-confirmar-baixa-despesas-e-resultado.md) · [dúvidas](../integracoes/marketplaces/duvidas.md) D-04 e D-13 |
| Dependências | **MKT-000** (responde se o acesso do Mercado Livre alcança o relatório do Mercado Pago; respostas e arquivos gravados) · MKT-00l · MKT-00m1 · MKT-00m2 · MKT-01e · MKT-01a (conector e autenticador) · MKT-00a (varredura "módulo desligado, nada muda") |
| Bloqueia | MKT-01z |
| Repositórios | ERP |
| Ordem / Marco | Entrega M5 — Repasse (última da entrega). A parte de tarifas (CAs 2 a 6) só depende da MKT-00l e pode ir a produção com a entrega M2 |

> **Texto de tela.** A base já tem os rótulos: **Tarifas do canal** (com a comissão dentro) e **Repasses**. Os tipos aparecem em português ("Comissão", "Tarifa fixa", "Frete do vendedor", "Antecipação", "Impostos retidos", "Ajustes e estornos"). "Liberação" só aparece no detalhe e na ajuda, como termo do canal (revisão §6). Nenhum nome de campo do canal aparece na tela.

## User story
Como **dono que vende no Mercado Livre**, quero **que as tarifas de cada pedido e o que o Mercado Pago repassou entrem sozinhos no sistema**, para **conferir o repasse pedido a pedido sem baixar planilha e sem digitar comissão**.

## Contexto (conferido no código em 03/12/2026)
- **Não há conector no código** (`src/Modules/` não tem `Marketplaces`). Esta história só implementa métodos do conector do Mercado Livre; título, conferência e confirmação são da base.
- **A tarifa que o ERP conhece hoje é percentual fixo de tabela:** `AcquirerFee` por forma, bandeira e parcela, com vigência (`Finance.Domain/PaymentMethod.cs:79-120`), aplicada pelo consumidor de recebíveis (`SaleReceivablesConsumer.cs:83-85`). Não há leitura de tarifa por documento vinda de terceiro: o conector é o primeiro caso.
- **O único leitor de arquivo financeiro de terceiro é o do extrato** (OFX: `Finance.Application/Statements/OfxParser.cs`, `BankStatementImportService.Ofx.cs`), com a segregação de quem importou (`ReconciliationService.SelfConfirm.cs:282-291`). O relatório do canal é CSV, é do módulo de canais e segue a mesma cautela.
- **A decisão A-7 tirou o lote de liquidação.** A conta do lojista no Mercado Pago é uma conta de recebimento comum, **"Onde o dinheiro cai"**; os repasses são conferidos pedido a pedido (MKT-00m1) e baixados pela conciliação de vários títulos para um lançamento que já existe (`ReconciliationService.Cards.cs:51-135`, MKT-00m2). O conector não sabe de nada disso: devolve linhas neutras.
- **O que se sabia do canal veio de trecho de busca** (benchmark §4): a comissão vem como tarifa de venda por item do pedido; o repasse vem de um relatório do Mercado Pago, em CSV, gerado a pedido ou agendado. A data do repasse e os impostos retidos ficaram sem fonte (benchmark §6).
- **A pergunta que decide o caminho** (revisão §8 item 4): o acesso que o lojista deu ao aplicativo no Mercado Livre alcança o relatório de repasses do Mercado Pago? **A MKT-000 responde**, lendo a documentação oficial com login e testando com a conta de teste. Esta história descreve os dois caminhos e liga o que a resposta permitir.

## Glossário
- **Tarifa de venda:** o que o canal cobra por item vendido. Tipo neutro `Commission` (e `FixedFee` quando o canal separa a parte fixa).
- **Relatório de repasses:** o extrato do dinheiro que o canal tornou disponível, linha a linha (no Mercado Pago, "liberações").
- **Layout:** o conjunto de colunas do relatório. O conector reconhece os layouts que conhece e recusa os outros.
- **Linha neutra:** `OrderRelease`, `Fee`, `Refund`, `Chargeback`, `Withdrawal` ou `Adjustment`.
- **Caminho A, acesso direto:** o sistema lê o relatório com o acesso da conta já autorizada. **Caminho B, arquivo enviado:** uma pessoa baixa o relatório no canal e o envia pela tela.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplace_mercadolivre`, **quando** a varredura única "módulo desligado, nada muda" da MKT-00a roda, **então** o caso desta história passa: vender, receber, conciliar e abrir o DRE dão o mesmo resultado e nenhuma chamada de tarifa ou de relatório sai; com `marketplaces` ligado e só o canal desligado, os repasses já importados ficam em leitura (teste: caso acrescentado à varredura da MKT-00a, contando chamadas; A-13).

### Tarifas por pedido
2. **Dado** um pedido do Mercado Livre importado, **quando** a base chama `GetFeesAsync`, **então** o conector devolve a tarifa de venda **por item** (ligada à linha do pedido), como `Commission`, e a parte fixa como `FixedFee` quando o canal a informa separada, cada uma com origem `OrderResource` e a referência externa (teste: integração com a resposta gravada na MKT-000).
3. **Dado** o envio do pedido, **quando** o custo de frete do vendedor existe, **então** entra como `SellerShipping`, com origem `ShipmentResource`; bonificação ou desconto de frete dado pelo canal entra como crédito (`Credit`), sem abater calado do custo (teste: integração).
4. **Dado** um componente de tarifa que o conector não reconhece, **quando** aparece, **então** entra como `Other` com a referência do canal e alerta na Saúde; nunca é somado à comissão (teste: integração).
5. **Dado** um carrinho (vários pedidos, um espelho), **quando** as tarifas são lidas, **então** as de cada pedido do carrinho entram no mesmo espelho, ligadas às linhas certas, e o frete do vendedor entra uma vez (teste: integração).
6. **Dado** a data prevista do repasse, **quando** o canal a informa no pedido ou no pagamento, **então** o conector a devolve e o título usa essa data; quando não informa, devolve vazio e a base usa o parâmetro da conta; o conector **não calcula** data por regra fixa (teste: integração nos dois casos).

### Caminho A: acesso direto ao relatório
7. **Dado** a MKT-000 respondendo que o acesso do Mercado Livre **alcança** o relatório do Mercado Pago, **quando** `ImportPayouts` roda para a conta, **então** o conector declara a capacidade `PayoutReport`, pede o relatório do período, acompanha a geração e baixa o arquivo, em passos retomáveis da fila (pedir, consultar, baixar), sem prender um worker esperando; cada passo roda com `tenantId` e usa o autenticador da conta (A-3); o repasse nasce com origem `Api` (teste: integração simulando relatório que demora).
8. **[Segurança]** **Dado** o caminho A, **quando** é configurado, **então** usa **só o acesso da conta do canal já autorizada**; o sistema nunca pede usuário, senha ou credencial do Mercado Pago em campo de texto; o host de relatórios só entra na lista fixa do cliente HTTP depois de confirmado na MKT-000; a capacidade pode ser desligada por configuração, e aí vale o caminho B (teste: integração; revisão da configuração).

### Caminho B: arquivo enviado
9. **Dado** a MKT-000 respondendo que o acesso **não alcança** o relatório (ou a conta sem permissão, ou a capacidade desligada), **quando** o job roda, **então** o conector devolve "não disponível por acesso direto", o job não falha, e a aba Repasses oferece **"Enviar o relatório do canal"**, com o passo a passo na ajuda; o repasse nasce com origem `File` e leva o selo **"arquivo enviado por {pessoa}"** da MKT-00m1 (teste: integração).
10. **[Segurança]** **Dado** um repasse do caminho B (S-10), **quando** segue para a base, **então** vale tudo o que a MKT-00m2 exige de arquivo enviado por pessoa: confirmação só com o extrato da conta "Onde o dinheiro cai", segregação, sem autoconfirmação; o conector **não tem como** marcar um arquivo enviado como `Api` (a origem é decidida pela base, pelo caminho de entrada, nunca por campo do arquivo ou da requisição) (teste: integração tentando forjar a origem).
11. **[Segurança]** **Dado** um relatório enviado para uma conta do canal, **quando** é lido, **então** o conector confere que ele é **daquela conta**: pelo identificador do vendedor, se o relatório o traz; senão, pela proporção de linhas cujo pedido existe naquela conta, com o mínimo em configuração; abaixo do mínimo a importação fica `Rejected` com "Este relatório não parece ser desta conta" (teste: integração com relatório de outra conta).

### Ler o arquivo (os dois caminhos usam o mesmo leitor)
12. **Dado** um arquivo de relatório, **quando** `ParsePayoutFile` o lê, **então** identifica as colunas **pelo nome do cabeçalho** (a ordem não importa), reconhece o layout e devolve as linhas neutras; arquivo de layout desconhecido, sem as colunas obrigatórias ou vazio é recusado com "Relatório não reconhecido", e nada é gravado (teste: unidade com os layouts gravados na MKT-000 e três inválidos).
13. **Dado** cada linha do relatório, **quando** é traduzida, **então**: repasse de venda vira `OrderRelease` com bruto, tarifa e líquido; tarifa avulsa vira `Fee` com o tipo neutro; reembolso vira `Refund`; contestação vira `Chargeback`; saque para o banco vira `Withdrawal`; o resto vira `Adjustment` com sinal; a descrição do canal é guardada só como código curto, sem texto livre (teste: unidade com uma linha de cada).
14. **Dado** linha de antecipação ou de parcelamento, **quando** é lida, **então** o custo entra como `Fee` do tipo `Advance`, separado da comissão; linha de imposto retido entra como `Fee` do tipo `WithheldTax`; nenhum percentual é fixado no código (teste: unidade).
15. **Dado** uma linha de repasse, **quando** é ligada ao pedido, **então** usa a referência do pedido ou do carrinho que o relatório traz; referência de carrinho casa com o espelho único do carrinho; sem referência, a linha fica sem pedido para a base tratar como `NoOrder` (teste: unidade; integração).
16. **Dado** as datas do relatório, **quando** são lidas, **então** são convertidas do fuso do arquivo para a data de negócio de `America/Sao_Paulo`, e a data do repasse é a de **disponibilidade** do dinheiro (teste: unidade com movimentação perto da meia-noite).

### Segurança
17. **[Segurança]** **Dado** um arquivo de relatório, de qualquer caminho, **quando** é lido, **então** é tratado como não confiável: limite de tamanho e de linhas (configuração), codificação conferida, número lido com cultura fixa e em `decimal` (nunca ponto flutuante), valor fora de faixa ou coluna numérica com texto rejeita o arquivo inteiro, linha repetida pela referência externa é descartada com contagem, e a soma das linhas é comparada com o total que o relatório informa, quando informa (teste: unidade com arquivo gigante, com separador decimal trocado, com fórmula em célula e com linhas duplicadas).
18. **[Segurança]** **Dado** as colunas do relatório que identificam o comprador (nome, e-mail, documento, se existirem), **quando** o arquivo é lido, **então** são **descartadas na leitura** e nunca chegam a `payout_releases`, a log, à Saúde nem a mensagem de erro; o arquivo bruto fica só no anexo protegido, com a retenção **contada da importação** (S-7, MKT-00m1); as rotas de tarifas e de relatório respondem 404 para pedido, conta ou importação de outro tenant ou inexistente, e a leitura das tarifas usa o id do pedido do espelho, nunca o de um aviso (teste: unidade com canário nas colunas de comprador; varredura; integração de IDOR).

### Configuração, testes, tela e ajuda
19. **Dado** os nomes de campo, de coluna e de tipo do Mercado Livre e do Mercado Pago, os limites e os caminhos usados aqui, **quando** o conector é configurado, **então** ficam em tabelas de configuração do conector (tradução de componente de tarifa, layouts do relatório, tradução de tipo de linha), com o valor conferido na MKT-000; o que ficou sem fonte leva a marca **"a confirmar na documentação oficial"**; os testes de contrato usam as respostas e os arquivos gravados na MKT-000, sem dado pessoal, completados por montados, com vendedor, pedido e valores fictícios (teste: varredura de nome de canal fora do conector; varredura de dado real nos testes).
20. **Dado** a aba Repasses e o bloco Tarifas do canal de um pedido do Mercado Livre, **então** os tipos aparecem com os rótulos em português e a origem ("informada pelo canal" ou "trazida pelo repasse"); estados de carregando, vazio e erro como na base, mais "O relatório ainda está sendo gerado pelo canal" e "Relatório não reconhecido: baixe de novo no Mercado Livre (abre em outra aba)"; a 400 px o envio de arquivo mostra "Disponível no computador"; `Ajuda/canais-repasse.md` ganha "Como baixar o relatório de repasses no canal" (só quando o caminho B está em uso) e `Ajuda/canais-pedido.md`, "De onde vêm as tarifas", no mesmo commit; depois de um relatório lido, o próximo passo é "Conferir os repasses" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **O conector traduz e não decide:** não grava título, não confere repasse, não escolhe conta contábil. Devolve tipos neutros e linhas neutras.
- **Dois caminhos, um leitor:** o arquivo do acesso direto e o enviado passam pelo mesmo `ParsePayoutFile`. O que muda é a origem do repasse e, com ela, o que a base exige para confirmar (S-10).
- **O caminho é decidido pela MKT-000**, e não por tentativa em produção.
- **Tarifa nunca é calculada pelo ERP** a partir de percentual do canal: é lida. Sem leitura, a base usa tarifa zero e o selo "Tarifas a confirmar" (MKT-00l CA 6).
- **Tudo que é número, nome ou prazo do canal é configuração** (D-13).
- **Jobs com `tenantId`**, na fila `channels`, com a menor prioridade para o relatório.
- **Sem migration**, salvo chaves novas em `connector_settings`.

## O que muda
- **Conector do Mercado Livre:** `GetFeesAsync`, `GetPayoutReportAsync`, `ParsePayoutFile`, capacidade `PayoutReport` (ligada só se a MKT-000 confirmar o caminho A), tabelas de tradução e layouts.
- **Fila:** passos `FetchFees` e `ImportPayouts` do canal.
- **Front:** rótulos e estados; nenhum componente novo.
- **Ajuda:** `canais-repasse.md` e `canais-pedido.md`.

## Telas e estados
- **Pedido do canal**, bloco **Tarifas do canal** (da MKT-00l), com os tipos do canal traduzidos.
- **Repasses** (da MKT-00m1): importação pelo acesso direto ou "Enviar o relatório do canal".

## Plano de testes
- **Unidade:** tradução de componentes de tarifa; leitura por cabeçalho; cada tipo de linha; antecipação e imposto retido; fuso; validações do arquivo; descarte das colunas de comprador.
- **Integração:** `MercadoLivreFeesTests` e `MercadoPagoPayoutTests` com cliente HTTP falso e os arquivos gravados na MKT-000: tarifas de pedido simples e de carrinho, componente desconhecido, data do repasse presente e ausente, caminho A em passos, caminho B, origem que não se forja, arquivo de outra conta, IDOR.
- **Regressão:** o caso na varredura da MKT-00a; testes da MKT-00l, da MKT-00m1 e da MKT-00m2 com o conector de teste continuam verdes.
- **Vitest:** rótulos, estados novos.

## Fora do escopo
- Título, conferência e confirmação: **MKT-00l**, **MKT-00m1** e **MKT-00m2**.
- Quanto sobra: **MKT-00n**.
- Saque do Mercado Pago para o banco como transferência entre contas do Financeiro: aqui só vira linha `Withdrawal`; o lojista escolhe em "Onde o dinheiro cai" a conta que quer conferir.
- Segunda autorização do lojista, só para o Mercado Pago.
- Contestar tarifa ou diferença no canal.
- Tarifas de publicidade e de assinatura do canal que não são de pedido (entram como `Adjustment`, sem pedido).
- E2E e homologação: **MKT-01z**.

## Implementação (14/12/2026)
A MKT-000b ainda não confirmou se o acesso do Mercado Livre alcança o relatório do Mercado Pago. O código foi escrito pela documentação pública, com os pontos sem fonte marcados **"A confirmar na MKT-000b"** (também na tabela `MercadoLivreLimits.Table`).

- **Caminho A desligado por padrão:** `Marketplaces:MercadoLivre:PayoutReportByApi` (falso). Desligado, a capacidade `PayoutReport` não é anunciada, o host do Mercado Pago não entra na lista de hosts permitidos e nenhuma chamada sai. Ligado: lista os relatórios do período, baixa o que existir ou pede a geração; enquanto o canal gera, a fila reagenda o mesmo pedido (`PayoutOptions.ReportPollMinutes`, 10 min; desiste depois de `ReportMaxPolls`, 12, com aviso na Saúde). O custo de cota declarado (`PayoutReportCalls` = 2) bate com as chamadas reais.
- **Caminho B (arquivo enviado):** o mesmo leitor (`ParsePayoutFile`). O relatório do Mercado Pago não traz o vendedor: o arquivo só é aceito se pelo menos 80% dos pedidos citados forem desta conta (`PayoutOptions.MinOwnOrderShare`); senão, "Este relatório não parece ser desta conta.". Linhas idênticas repetidas são descartadas e contadas.
- **Tarifas por pedido:** pedido e custos de envio (2 chamadas por pedido, declaradas na cota). Carrinho (`pack-<id>`): lê cada pedido do carrinho; carrinho sem membros conhecidos fica "Tarifas a confirmar", sem chamar o canal com a chave do carrinho. Frete do mesmo envio entra uma vez só no carrinho. 403 no pedido = não encontrado; 403 nos custos de envio = recusa neutra.
- **Nenhum valor inventado:** venda que não fecha (bruto − tarifas ≠ líquido) faz a base recusar o relatório inteiro com aviso; venda ou estorno sem pedido vira ajuste para a pessoa classificar. Valores conferidos contra os tetos antes de multiplicar; moeda BRL obrigatória.
- **Sem migration.**

**A confirmar na MKT-000b:** (1) se o token do Mercado Livre alcança `api.mercadopago.com` (relatório de liberações) e o custo real de cota; (2) layout do relatório (colunas, separador, linha de total, fuso das datas, nomes de `DESCRIPTION`); (3) se `shipping.cost` dos custos de envio é líquido do desconto do canal; (4) se a tarifa fixa vem separada ou dentro de `sale_fee` (hoje entra como comissão); (5) se `money_release_date` é a data do repasse do pedido; (6) o endereço da página de relatórios mostrada na tela.

### Revisão do PR #470 (14/12/2026)
- **A1 (corrigido):** a referência da movimentação passa a ser pagamento + descrição + data + líquido (o relatório público não traz o id próprio do estorno; a confirmar na MKT-000b se há coluna de id da operação). O estorno parcial de outro dia vira outra movimentação. A mesma referência já em outro repasse com outros valores recusa o relatório (`payout_movement_changed`); com os mesmos valores, fica onde está.
- **M1 (corrigido):** nada é descartado pelo leitor. Linhas iguais repetidas, com total declarado, ganham o número da ocorrência e a base confere a soma; sem total, ficam com a mesma referência e a base recusa ("O relatório repete a mesma movimentação"). Cada repetição conta uma vez só (A, B, B, B → quatro referências).
- **M2 (corrigido):** o arquivo sem vendedor precisa de pelo menos 3 pedidos encontrados (`PayoutOptions.MinOwnOrders`) e as movimentações sem pedido, sem o saque, até 20% do valor (`MaxNoOrderShare`). O envio do arquivo exige `marketplaces.edit` e `marketplaces.approve` (a ação que a base 00m já usa para confirmar repasses); a tela só mostra o envio para quem tem as duas.
- **B2 (corrigido):** com ponto e vírgula como separador, a vírgula decimal vale ("10,50"); separador de milhar continua recusado.
- **B4 (corrigido):** se o próximo passo do relatório não entra na fila (fila cheia ou módulo desligado), o aviso "gerando" fecha e fica o aviso de que a leitura não continuou; juntado a um pedido igual, quem decide é ele.
- **B5 (corrigido):** célula lida que começa com `=`, `+`, `@` ou tabulação recusa o arquivo inteiro, como o comentário do leitor dizia.
- **B1 e B3:** registrados como pontos da revisão do #470, sem mudança de código nesta story.

## Pontos em aberto
- **O acesso do Mercado Livre alcança o relatório do Mercado Pago? (revisão §8 item 4).** **Respondido pela MKT-000.** Os dois caminhos estão descritos: acesso direto (A) ou arquivo enviado (B). Sem o caminho A, a entrega M5 vai a produção só com o B; a segunda autorização fica como evolução, a decidir pelo PO.
- **Lote de liquidação (D-04).** **Decidido pela A-7:** não há lote; a conta do lojista no canal é "Onde o dinheiro cai".
- **Números e nomes do canal (benchmark §4 e §6).** **Decidido pela revisão §2.2:** conferidos na MKT-000.
- **Segregação de quem envia o arquivo.** **Decidido pela S-10:** extrato e segregação sempre, sem autoconfirmação.
- **Contas das tarifas (D-13).** Premissa da MKT-00l mantida.
- **Data do repasse por pedido.** Premissa mantida: usar a que o canal informar; senão, o parâmetro da conta (MKT-00l CA 9). A MKT-000 confere.
- **Impostos retidos pelo canal.** Premissa mantida: tipo `WithheldTax`, conta com o selo da contadora; nenhuma regra fiscal no conector.
- **Custos que não são de pedido** (publicidade, assinatura, armazenagem do Full). Premissa mantida: `Adjustment` sem pedido, que a pessoa classifica na confirmação.
- **Relatório agendado × a pedido.** Premissa mantida: a pedido, pelo job diário.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M5). | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): A-7 (sem lote de liquidação; a conta no canal é "Onde o dinheiro cai"); a pergunta "o acesso do Mercado Livre alcança o relatório do Mercado Pago?" passa a ser respondida pela MKT-000, com os dois caminhos descritos (acesso direto ou arquivo enviado); S-10 e S-7 no arquivo enviado; autenticador (A-3); testes sobre o que a MKT-000 gravou; vocabulário §6 ("Repasses"); caso na varredura da MKT-00a (A-13); dependências 00m1 e 00m2. | Claude |
| 14/12/2026 | 1.0 | Implementação: tarifas por pedido, leitor do relatório de liberações, caminho A desligado até a MKT-000b, conferência de dono do arquivo e reagendamento enquanto o relatório é gerado. | Claude |
| 14/12/2026 | 1.1 | Revisão do #470: referência com data e valor, conflito de referência recusa o relatório, nada descartado pelo leitor, conferência de dono com mínimo de pedidos e teto de ajustes, envio exige aprovar repasses, vírgula decimal com ponto e vírgula, fila cheia avisa e fórmula recusa. | Claude |
