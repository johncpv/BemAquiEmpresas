# DEMO-08 — Roteiro de dados: oficina mecânica (Oficina Roda Fictícia)

| Campo | Valor |
|---|---|
| ID | DEMO-08 |
| Título | Roteiro `services`/`workshop`: 30 serviços, 220 peças, 420 orçamentos com peças e mão de obra, projetos de serviço com etapas e checklist, compra de peça sob demanda, NFS-e e NF-e em homologação, frota com boleto vencido e retorno em garantia |
| Tamanho | M |
| Entrega | Ambientes de demonstração — roteiros de dados por ramo |
| Status | Em revisão (roteiro em código, PR da DEMO-08; fiscal fora, ver 0.2; balcão do PDV na DEMO-08b, ver 0.3) |
| Requisitos | [Dados por ramo](../demo/02-dados-por-ramo.md) §4 e regras gerais · [roteiro de apresentação](../demo/03-roteiros-de-apresentacao.md) §4 · [lacunas](../demo/01-lacunas-por-ramo.md) §4 · [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §5 |
| Dependências | DEMO-03 (motor) e DEMO-04 (tenants) · resposta D4 (emitente de teste e NFS-e) |
| Bloqueia | DEMO-0z |
| Repositórios | ERP |
| Ordem | 9 da frente DEMO (Fase 3) |

## User story
Como **quem apresenta o BemAqui para oficina mecânica**, quero **uma empresa de exemplo com 90 dias de história coerente e um problema financeiro escondido nos números**, para **mostrar em 15 minutos o que o dono não enxerga hoje**.

## Contexto
- Perfil `services` com o pacote de modelos de etapas; o segmento `workshop` não tem pacote próprio. Desde a DEMO-08b, junto do perfil `retail` / `counter` (decisão do PO de 16/12/2026: "não existe oficina sem PDV"), que traz a loja, o caixa 01, as formas de pagamento e o grupo Operador de caixa.
- Não existem OS de oficina, cadastro de veículo, histórico por placa, checklist com fotos nem agenda (frente OFI). **Contorno:** placa e modelo no título do orçamento e do projeto ("ABC1D23 — Hatch 1.0 2019"); execução pelo projeto de serviço com o modelo de etapas "Revisão".
- Existem: orçamento com itens e PDF por e-mail, funil comercial, projeto de serviço com etapas e checklist, compras, estoque, NF-e e NFS-e pelo EmissorFiscal, boleto do Inter, régua de cobrança, custo orçado × real do projeto.
- Lançamento de horas (EXE-04) não existe: a mão de obra entra pelo preço do serviço, sem apontamento.

## Critérios de aceite

### Cadastro
1. **Dado** o modelo vazio, **quando** `SeedAsync` roda, **então** existem 30 serviços, 220 peças com garantia padrão e custo, 180 clientes pessoa e 4 frotas, 9 fornecedores, 3 modelos de etapas (Revisão, Reparo, Troca rápida), 6 funcionários e os 4 usuários por papel; as placas seguem o formato de placa sem corresponder a veículo real (geradas e marcadas como fictícias) e os modelos são genéricos, sem marca (teste: integração de contagem; teste de nomes).

### Movimento
2. **Dado** um dia útil, **quando** `RunDayAsync` roda, **então** cria cerca de 6 orçamentos com peças e serviços, aprova, recusa ou deixa em aberto conforme a taxa (78%, 14%, 8%), e cada aprovado vira projeto de serviço com as etapas do modelo (teste: integração).
3. **Dado** os projetos em andamento, **quando** os dias passam, **então** as etapas avançam com o checklist marcado, 35% dos serviços geram pedido de compra de peça com recebimento, e o projeto conclui com o recebimento em Pix ou cartão; frotas recebem boleto mensal (teste: integração de um projeto ponta a ponta).
4. **[Fiscal]** **Dado** os serviços concluídos, **quando** o roteiro fatura, **então** 20 atendimentos do período têm NFS-e do serviço e NF-e das peças **em homologação**, pelo emitente de teste e na série da empresa; os demais ficam com recebimento sem nota; fora da homologação nada é emitido (teste: integração com o emissor simulado; conferência manual de uma nota em homologação, registrada no PR).
5. **Dado** os 90 dias, **quando** terminam, **então** há 420 orçamentos, cerca de 310 projetos concluídos, 12 em andamento (3 parados aguardando peça), 2 retornos em garantia com custo de peça e sem receita, e uma frota com R$ 7.200 vencidos há 20 dias com a régua rodando (teste: carga).

### Números-alvo e momento uau
6. **[Dinheiro]** **Dado** o mês fechado anterior, **quando** confiro, **então**: faturamento R$ 96.000 (peças 55%, mão de obra 45%), ticket R$ 685, margem das peças 32%, resultado R$ 13.400, garantia R$ 1.180, em ±5% (teste: carga).
7. **Dado** o serviço de embreagem do roteiro, **quando** abro o custo do projeto, **então** o real está acima do orçado pela peça comprada mais cara (teste: integração).
8. **Dado** `OpenTodayAsync`, **quando** a vitrine abre, **então** há 8 orçamentos sem resposta há mais de 5 dias e os 3 serviços parados por peça (teste: integração).

### Regras de todo roteiro
- **Dado** o roteiro, **quando** o teste de arquitetura e o de nomes rodam, **então** ele só chama casos de uso, nenhum nome bate com a lista proibida, e-mails terminam em `.example` e documentos são da lista de teste (teste: os da DEMO-03, sem teste novo).
- **Dado** o roteiro rodado duas vezes, **quando** comparo, **então** os totais são iguais (teste: o de determinismo da DEMO-03, com este roteiro num período de 7 dias).
- **Dado** uma lacuna do ramo, **quando** o roteiro é escrito, **então** ele **não** simula a funcionalidade que não existe; o contorno usado é o descrito em [lacunas](../demo/01-lacunas-por-ramo.md).
- **Dado** os usuários por papel, **quando** cada um faz login na vitrine, **então** vê só o que o grupo permite; grupo que não vem do pacote do perfil é criado pelo roteiro, pelo caso de uso de grupos (teste: integração de um login por papel).
- **Dado** o roteiro de apresentação do ramo, **quando** alguém do time o executa na vitrine com cronômetro, **então** cada passo abre a tela e mostra o dado descrito, dentro do tempo; o que divergir é corrigido no roteiro de dados ou no de apresentação, no mesmo PR.

## Permissões
Nenhuma ação nova no catálogo. O roteiro cria usuários e grupos pelos casos de uso do Identity; só roda em empresa de demonstração e só pelo motor (super admin ou job).

## Plano de testes
- **Integração (Testcontainers), com 7 dias de roteiro:** cadastros criados; um dia gera as contagens esperadas; números-alvo proporcionais dentro da tolerância; login por papel.
- **Carga (`[Trait(LoadTest.Trait, LoadTest.Value)]`, só na rodada completa):** os 90 dias inteiros, com o tempo registrado e os números-alvo do mês fechado em ±5%.
- Sem E2E aqui: o E2E da vitrine é da DEMO-0z.

## Fora do escopo
- Implementar qualquer lacuna do ramo. Material comercial (slides, vídeo).

## Perguntas [PO]
- **D4** NFS-e em homologação depende do município do emitente de teste. **Recomendação:** emitir só onde o emissor atende hoje; se não atender, mostrar a NFS-e pelo emissor simulado com o aviso.
- A frente OFI muda este roteiro inteiro. **Recomendação:** fazer agora no contorno, pequeno, e refazer quando a OFI-01 sair.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita a partir da especificação de dados e do roteiro de apresentação. | Claude |
| 15/12/2026 | 0.2 | Roteiro em código (`src/Demo/BemAqui.DemoScripts/Oficina`), testes de 7 dias (PR) e de 90 dias (carga). Feito: 30 serviços, 220 peças com garantia padrão e saldo (as de pedido sob encomenda sem saldo), 180 clientes pessoa, 4 frotas e 9 fornecedores, 6 funcionários, 3 modelos de etapas (segmento Oficina, Revisão como padrão), 6 usuários (`mecanico@` no grupo Mecânica, criado pelo roteiro), cerca de 6 orçamentos por dia útil com 78% aprovados, 14% recusados e 8% em aberto, projeto de serviço por orçamento aprovado com etapas e checklist, pedido de peça para 35% dos serviços (a embreagem sobe 22% do dia 40 em diante), reposição semanal do estoque, recebimento no ato, fatura mensal das 4 frotas (a da primeira fica vencida há 20 dias) e dois retornos em garantia como despesa. **Fora desta versão:** (a) **fiscal (CA 4)**: NFS-e e NF-e não saem, no mesmo estado da DEMO-10 (D4 respondida, mas o emitente de teste ainda não está ligado nos tenants de demonstração; emitir sem ele cairia no emissor simulado sem nota que se possa conferir); entra quando a D4 e a configuração fiscal da demonstração existirem; (b) **boleto do Inter e régua de cobrança**: a fatura da frota é lançada como título, sem boleto, e a régua não roda no modelo; (c) **comissão do mecânico e folha**: entram como uma despesa mensal (contorno) e a folha não é fechada; (d) **login por papel** e os números-alvo exatos (a calibragem fina depende da rodada completa de carga). **Achados:** (1) orçamento com peça de estoque e serviço vira projeto de **fabricação**, não de serviço, porque o tipo da linha sai do tipo do item (mercadoria = produto): o roteiro lança a peça como linha de serviço sem vínculo ao estoque, e o custo da composição aponta para a peça; (2) o projeto de serviço não baixa estoque de peça, então o custo da peça de estoque entra pela reposição semanal; (3) a Entrega exige a situação do projeto vista na tela (`ExpectedStatus`). | Claude |
| 16/12/2026 | 0.3 | **DEMO-08b — caixa do balcão (PDV).** Decisão do PO: "Não existe oficina sem PDV. Oficina é um comércio que vende serviço e produto." A oficina nasce com **Serviços + Comércio** (`ProvisioningService.DemoBranchProfiles`), e o pacote `pos.retail` traz a loja e o caixa 01. O roteiro (versão 2) renomeia a loja para "Balcão de peças", liga ao mesmo estoque da oficina (Almoxarifado principal), põe a loja em modo não fiscal, cadastra 48 produtos de balcão (óleo, filtros de óleo, ar e cabine, fluido de freio, aditivo, palheta e lâmpada, nas 6 classes, com código de barras interno), as taxas da maquininha e o PIN do novo usuário `caixa@` (grupo Operador de caixa). Todo dia útil, pela mesma subida de eventos do aparelho (`Retail/RetailTill` e o novo `Retail/RetailCounter`, que o supermercado também passou a usar): abertura com R$ 150, de 8 a 16 vendas avulsas (5 a 8 no sábado) em Pix, cartão e dinheiro, o óleo de 1 em 3 trocas de óleo de cliente pessoa comprado no balcão (venda com o cliente; o orçamento fica com a mão de obra e o filtro), e o fechamento com contagem; a venda baixa o estoque pelo PDV e a reposição de segunda-feira repõe o que ficou abaixo do ponto de pedido. As vendas sobem depois do recebimento de compra da manhã, como no supermercado. O cadastro reaproveita o que o perfil cria (a "Conta bancária principal" vira a "Conta movimento (DEMO)"; nada duplicado) e o faturamento da oficina nos números exclui o recebível do balcão, que tem número próprio (vendas, faturamento, margem e caixas fechados). A vitrine abre o caixa do dia com as primeiras vendas e baixa o Pix de ontem. Testes: o de 7 dias confere vendas de balcão, margem e caixa fechado; o de 90 dias (carga) ganha as faixas do balcão. **Verificado e registrado em [lacunas](../demo/01-lacunas-por-ramo.md) §4, sem implementar:** (a) **orçamento no balcão não existe** (a pré-venda é a PDV-15, não feita; o caixa só tem a venda em espera): lacuna A; (b) **cupom não fiscal existe** (IMP-01: recibo com "NÃO É DOCUMENTO FISCAL" pela impressão do navegador, modo não fiscal com aceite do Proprietário): usado no roteiro e na apresentação. Placa e cadastro de veículo ficam como estavam (levantamento depois da validação do PO). | Claude |
| 19/12/2026 | 0.4 | **Calibragem: o teste de carga falhava na `main`** (ticket de 30 dias de R$ 727,05 na noturna; faixa de R$ 650 a R$ 720). **Causa:** (1) o sorteio era pela data do dia (`DemoRandom.For(ramo, versão, data)`), então a história mudava com o dia em que a vitrine era refeita, e a reposição de segunda-feira consumia sorteios antes dos orçamentos: fixando o "hoje" (`BQ_DEMO_TODAY`), o ticket ia de R$ 637 a R$ 755 e o faturamento de R$ 78 mil a R$ 93 mil; (2) o faturamento pedia vencimento até D+10, o que deixava de fora o serviço da frota (vence 30 dias depois da entrega) e o que estava em andamento (uns 15 de cerca de 110); (3) os números do fim do dia eram calculados antes da entrega dos eventos do dia, então o título dos orçamentos aprovados no último dia (de 3 a 7) ficava fora; (4) o que o cliente pagou no ato no sábado (título do serviço entregue e Pix do balcão, que nascem dos eventos do fim do dia) aparecia como vencido no domingo. **Correção (roteiro versão 3):** o plano dos orçamentos (`OficinaPlan`) tira a quantidade do dia do dia da história (de 5 a 7 no dia útil e de 2 a 4 no sábado, com os acréscimos embaralhados a cada 3 dias) e o n-ésimo orçamento de baralhos fixos (serviço pelo peso, desfecho 78/14/8, troca rápida a mais em 1 de 4, veículo em passo fixo); a reposição e o balcão usam sorteios próprios por dia da história (`DemoDay.Stream`); o faturamento conta o título do serviço emitido nos 30 dias (inclusive o previsto, sem vencimento); os números do dia saem depois da entrega dos eventos do dia (`DemoDay.DeliverEventsAsync`, que o motor liga ao mesmo esvaziamento do outbox do fim do dia); o domingo recebe o que venceu no sábado; o catálogo foi reescalado (mão de obra 1,66 e peças 0,86, antes 1,55 e 0,80). Resultado: depende só do dia da semana; faturamento de R$ 91.976 a R$ 99.789 e ticket de R$ 673 a R$ 695 nos sete casos, conferido no CI em 11 datas (vencido sempre R$ 7.200, em andamento de 13 a 18). O `DemoCalibrationTests` confere o plano sem banco em sete datas (dia útil, fim de semana, fins de mês e dia 1). Os números da apresentação não mudaram. | Claude |
