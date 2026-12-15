# DEMO-07 — Roteiro de dados: supermercado (Mercado Bairro Modelo)

| Campo | Valor |
|---|---|
| ID | DEMO-07 |
| Título | Roteiro `retail`/`supermarket`, o de maior volume e a **base comum do varejo**: 1.200 produtos com código de barras, três caixas, cerca de 27.000 vendas, venda offline sincronizada, entrada por XML com divergência, validade, inventário, fiado e o aperto de caixa por prazo de fornecedor |
| Tamanho | M |
| Entrega | Ambientes de demonstração — roteiros de dados por ramo |
| Status | Draft (escrita em 15/12/2026) |
| Requisitos | [Dados por ramo](../demo/02-dados-por-ramo.md) §3 e regras gerais · [roteiro de apresentação](../demo/03-roteiros-de-apresentacao.md) §3 · [lacunas](../demo/01-lacunas-por-ramo.md) §3 · [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §5 |
| Dependências | DEMO-03 (motor) e DEMO-04 (tenants) · resposta D9 |
| Bloqueia | DEMO-0z |
| Repositórios | ERP |
| Ordem | 6 da frente DEMO (Fase 2) |

## User story
Como **quem apresenta o BemAqui para supermercado**, quero **uma empresa de exemplo com 90 dias de história coerente e um problema financeiro escondido nos números**, para **mostrar em 15 minutos o que o dono não enxerga hoje**.

## Contexto
- É o primeiro roteiro de varejo: cria a **base comum** que a lanchonete, o restaurante e a loja reaproveitam (gerador de dia de caixa: abrir, vender, sangrar, fechar cego; mistura de formas de pagamento; recebíveis de cartão; compra com recebimento).
- O segmento `supermarket` não tem pacote de dados iniciais; o roteiro cria categorias e tabela de promoção pelos casos de uso.
- Existem: PDV com leitor, vários caixas, offline (subida de eventos do aparelho, ADR 0050), fechamento cego, produto por peso com PLU (peso digitado), tabela de promoção com vigência, lote e validade, inventário cego com PDF, entrada por XML, compras, fiado sem limite.
- Não existem: NFC-e, TEF, balança, etiqueta, promoção por quantidade, sugestão de compra.

## Critérios de aceite

### Cadastro
1. **Dado** o modelo vazio, **quando** `SeedAsync` roda, **então** existem 1.200 produtos em 14 categorias com código de barras válido e de faixa de uso interno, NCM e custo; 60 por peso com PLU; 28 fornecedores; 120 clientes (30 com fiado); tabelas Balcão e Promoção; 1 loja com 3 caixas; 18 funcionários; 7 usuários por papel (teste: integração de contagem).

### Movimento
2. **Dado** um dia, **quando** `RunDayAsync` roda, **então** os três caixas abrem, registram cerca de 300 vendas no total com média de 9 itens, fazem sangria a cada R$ 800 em dinheiro e fecham cego (teste: integração de um dia; o volume do dia é parâmetro).
3. **Dado** o caminho offline, **quando** o roteiro roda o dia marcado, **então** 40 minutos de vendas do caixa 02 entram pela subida de eventos do aparelho, e não pela venda online (teste: integração conferindo a origem).
4. **Dado** os 90 dias, **quando** terminam, **então** há 5 quebras de caixa (3 do mesmo operador), 40 notas de entrada por XML (2 com preço diferente do pedido), promoções semanais de 20 itens, ajustes de perda semanais em hortifrúti e açougue, o inventário de mercearia em D-20 com resultado, e R$ 6.900 de fiado em aberto, R$ 1.250 com mais de 30 dias (teste: carga).
5. **[Dinheiro]** **Dado** os fornecedores, **quando** as compras são lançadas, **então** os prazos de 14, 21 e 28 dias concentram os pagamentos na segunda semana do mês (teste: carga, pelo fluxo de caixa).

### Números-alvo e momento uau
6. **[Dinheiro]** **Dado** o mês fechado anterior, **quando** confiro, **então**: faturamento R$ 410.000, ticket R$ 46,00, margem bruta 23%, perdas R$ 3.100, resultado R$ 14.300, em ±5% (teste: carga).
7. **Dado** `OpenTodayAsync`, **quando** a vitrine abre, **então** os três caixas de hoje estão abertos e há lotes vencendo em 7 dias (teste: integração).

### Volume
8. **Dado** os 90 dias com 300 vendas por dia, **quando** o modelo é construído do zero, **então** termina em até 45 minutos na VPS, e o avanço de um dia em até 2 minutos; se não couber, o volume cai para 150 por dia e o número-alvo de faturamento é mantido pelo ticket, com a decisão registrada (teste: carga; medição no PR).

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
- **Volume:** 240 mil itens por casos de uso, um a um. Se o caso de uso de venda for lento em lote, a correção é de desempenho no produto (bom achado), não atalho por SQL.

## Perguntas [PO]
- **D9** 300 cupons por dia? **Recomendação: sim.**

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita a partir da especificação de dados e do roteiro de apresentação. | Claude |
