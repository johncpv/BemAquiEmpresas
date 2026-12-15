# DEMO-09 — Roteiro de dados: loja com balcão e Mercado Livre (Casa Exemplo Utilidades)

| Campo | Valor |
|---|---|
| ID | DEMO-09 |
| Título | Roteiro `retail`/`counter` + `ecommerce`: 380 produtos com variações e kits, balcão, pedidos de venda com separação e NF-e, e o Mercado Livre completo pelo **conector de teste** (pedidos, nota, etiqueta, tarifas, repasses, reclamações, fichas a publicar), com seis produtos que vendem no prejuízo |
| Tamanho | G |
| Entrega | Ambientes de demonstração — roteiros de dados por ramo |
| Status | Draft (escrita em 15/12/2026) |
| Requisitos | [Dados por ramo](../demo/02-dados-por-ramo.md) §5 e regras gerais · [roteiro de apresentação](../demo/03-roteiros-de-apresentacao.md) §5 · [lacunas](../demo/01-lacunas-por-ramo.md) §5 · [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §5 |
| Dependências | DEMO-03 (motor) e DEMO-04 (tenants) · DEMO-07 (base do varejo) |
| Bloqueia | DEMO-0z |
| Repositórios | ERP |
| Ordem | 7 da frente DEMO (Fase 2) |

## User story
Como **quem apresenta o BemAqui para loja com balcão e Mercado Livre**, quero **uma empresa de exemplo com 90 dias de história coerente e um problema financeiro escondido nos números**, para **mostrar em 15 minutos o que o dono não enxerga hoje**.

## Contexto
- Módulos `marketplaces` e `marketplace_mercadolivre` são liberados por exceção manual (DEMO-04).
- Na **vitrine**, o canal é o **conector de teste** (MKT-00a): os tokens do Mercado Livre são de uso único e não sobrevivem à cópia do banco (ADR 0063 §5). No **laboratório**, o time conecta o **usuário de teste** real do canal, à mão.
- Existem: variações, kits, tabelas de preço por canal com preço mínimo, locais de estoque, pedido de venda com separação, envio, entrega e NF-e, Pix e boleto, e a cadeia do canal (importar e vincular anúncios, estoque e preço publicados, pedidos, nota, etiqueta, tarifas, repasses conciliados, reclamações e devoluções, publicar com prévia).
- Não existem: NFC-e, Shopee, Amazon, loja virtual, etiqueta de frete fora do canal.

## Critérios de aceite

### Cadastro
1. **Dado** o modelo vazio, **quando** `SeedAsync` roda, **então** existem 380 produtos (60 com variações, 15 kits) com marca genérica, peso, dimensões e foto de exemplo própria (sem imagem de terceiros); tabelas Balcão, Mercado Livre (com mínimo) e Atacado; locais Loja e Depósito com reserva de segurança; 300 clientes; 16 fornecedores; 5 usuários por papel (teste: integração de contagem).
2. **Dado** a conta do canal no conector de teste, **quando** o roteiro a prepara, **então** há 140 anúncios importados e vinculados e 6 fichas "Prontas" a publicar, tudo pelos casos de uso de Canais (teste: integração).

### Movimento
3. **Dado** um dia, **quando** `RunDayAsync` roda, **então** registra cerca de 45 vendas no balcão, 4 pedidos de venda diretos (com separação, envio, entrega e NF-e pelo emissor do roteiro) e 20 pedidos do canal, que entram pelo aviso do conector de teste e seguem até nota, etiqueta e envio (teste: integração de um dia, por origem).
4. **[Dinheiro]** **Dado** os pedidos do canal, **quando** são importados, **então** cada um traz tarifa e frete; os repasses são importados e conciliados por quinzena com o extrato; a soma das tarifas e do frete do mês fechado é R$ 19.900 e há R$ 21.300 de repasses a receber, em ±5% (teste: carga).
5. **Dado** os 90 dias, **quando** terminam, **então** há 9 reclamações e 14 devoluções do canal tratadas, trocas no balcão em 3% das vendas, a semana de campanha com o canal em dobro, 12 produtos sem estoque e um lote de estoque retido pelo disjuntor aguardando aprovação (teste: carga).

### Números-alvo e momento uau
6. **[Dinheiro]** **Dado** o mês fechado anterior, **quando** confiro, **então**: faturamento R$ 185.000 (balcão 40%, canal 45%, pedidos 15%), margem bruta do balcão 38%, sobra média do canal 19%, resultado R$ 14.800, em ±5% (teste: carga).
7. **Dado** o resultado do canal, **quando** ordeno por sobra, **então** seis produtos de alto giro aparecem com sobra negativa por unidade, e a prévia de publicar de uma das fichas mostra "quanto sobra" por tipo de anúncio (teste: integração).
8. **Dado** `OpenTodayAsync`, **quando** a vitrine abre, **então** há 5 pedidos do canal novos para faturar, 3 na separação e o caixa do balcão aberto (teste: integração).

### Laboratório
9. **[Segurança]** **Dado** o `lab-loja`, **quando** o time conecta a conta, **então** só o usuário de teste cadastrado na Plataforma é aceito (trava da DEMO-02), e o runbook da DEMO-04 explica o passo a passo, inclusive a reativação periódica do usuário de teste no modelo novo do canal (teste: revisão do runbook).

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

## Riscos
- **Conector de teste sem algum fluxo** (reclamação, repasse): o que faltar nele é completado nesta story, sem tocar no conector real.
- **Fotos:** só imagens próprias, geradas para o exemplo.

## Perguntas [PO]
- Na vitrine, a tela mostra "Mercado Livre" com conector de teste? **Recomendação:** mostrar como "Canal de demonstração (simula o Mercado Livre)", para não passar por conta real.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita a partir da especificação de dados e do roteiro de apresentação. | Claude |
