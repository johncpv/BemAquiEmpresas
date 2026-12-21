# DEMO-05 — Roteiro de dados: lanchonete (Lanches Faz de Conta)

| Campo | Valor |
|---|---|
| ID | DEMO-05 |
| Título | Roteiro `retail`/`snack_bar`: 42 produtos, 5 combos, 35 insumos, cerca de 5.900 vendas no caixa em 90 dias, fechamentos cegos com quebra, compras, contas e o aumento do bacon que derruba a margem |
| Tamanho | M |
| Entrega | Ambientes de demonstração — roteiros de dados por ramo |
| Status | Draft (escrita em 15/12/2026) |
| Requisitos | [Dados por ramo](../demo/02-dados-por-ramo.md) §1 e regras gerais · [roteiro de apresentação](../demo/03-roteiros-de-apresentacao.md) §1 · [lacunas](../demo/01-lacunas-por-ramo.md) §1 · [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §5 |
| Dependências | DEMO-03 (motor) e DEMO-04 (tenants) · DEMO-07 (base comum do varejo: caixa, formas de pagamento, recebíveis de cartão) |
| Bloqueia | DEMO-0z |
| Repositórios | ERP |
| Ordem | 8 da frente DEMO (Fase 3) |

## User story
Como **quem apresenta o BemAqui para lanchonete**, quero **uma empresa de exemplo com 90 dias de história coerente e um problema financeiro escondido nos números**, para **mostrar em 15 minutos o que o dono não enxerga hoje**.

## Contexto
- Perfil `retail` com o pacote de dados iniciais do varejo (loja, Caixa 01, formas de pagamento, grupos Gerente de loja, Operador de caixa e Estoquista) e o pacote `inventory.food` (unidades).
- Existem: venda no PDV com observação, kit (combo), caixa com abertura, sangria e fechamento cego, troca, recebíveis de venda com taxa por forma de pagamento, estoque, compras, entrada por XML, contas, fluxo de caixa e DRE.
- Não existem: NFC-e, adicionais, impressão na cozinha, iFood, ficha técnica. O custo da mercadoria sai por compras e pelo custo do produto.

## Critérios de aceite

### Cadastro
1. **Dado** o modelo vazio, **quando** `SeedAsync` roda, **então** existem a empresa, os 42 produtos em 6 categorias com preço e custo, os 5 combos como kit, os 35 insumos com mínimo, 6 fornecedores, 25 clientes (4 com fiado), 5 funcionários, as formas de pagamento com as taxas (débito 1,4%, crédito 3,2%) e os 4 usuários por papel (teste: integração de contagem).

### Movimento
2. **Dado** um dia aberto (terça a domingo), **quando** `RunDayAsync` roda, **então** abre o caixa, registra as vendas do dia pela sazonalidade (média de 76, com os picos do almoço e da noite), faz uma sangria, fecha o caixa cego e gera os recebíveis de cartão; segunda-feira não tem movimento (teste: integração de um sábado e de uma segunda).
3. **Dado** os 90 dias, **quando** terminam, **então** há três fechamentos com quebra (−38,00, −12,50 e +5,00), 12 trocas ou cancelamentos de item, compras duas vezes por semana com entrada de estoque, duas notas de entrada por XML, o inventário de D-30 com ajuste de perda, e as contas fixas do mês com uma energia paga com 6 dias de atraso (teste: carga, por contagem).
4. **[Dinheiro]** **Dado** o aumento de 18% do bacon em D-40, **quando** olho o DRE do mês anterior e do que veio antes, **então** o custo da mercadoria sobe de cerca de 33% para cerca de 38% com o faturamento estável (teste: carga, ±5%).

### Números-alvo e momento uau
5. **[Dinheiro]** **Dado** o mês fechado anterior, **quando** confiro, **então**: faturamento R$ 62.000, ticket médio R$ 27,00, taxas de cartão R$ 1.490, resultado R$ 6.200, todos em ±5% (teste: carga).
6. **Dado** o fluxo de caixa projetado, **quando** abro, **então** há 3 dias negativos na semana em que folha e aluguel coincidem (teste: carga).
7. **Dado** `OpenTodayAsync`, **quando** a vitrine abre, **então** o caixa de hoje está aberto, com vendas proporcionais à hora, e o bacon está abaixo do mínimo (teste: integração).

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
- A história fala em seis mesas, mas não há mesa no sistema. **Recomendação:** manter só balcão no dado e não citar mesas na apresentação.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita a partir da especificação de dados e do roteiro de apresentação. | Claude |
| 20/12/2026 | 1.0 | Roteiro implementado (`src/Demo/BemAqui.DemoScripts/Lanchonete`). Decisões: os pratos e os combos são kits dos insumos, porque não há ficha técnica (CAT-06); o reajuste de 18% em D-40 vale para a tabela de frios toda, com o bacon à frente, e o custo vai de cerca de 34% para 37%; com o mês de R$ 62 mil e ticket de R$ 27, são cerca de 88 vendas por dia aberto, e não 76. Pendentes: as duas notas por XML (CA 3) e a garantia dos 3 dias negativos no fluxo projetado (CA 6). | Claude |
