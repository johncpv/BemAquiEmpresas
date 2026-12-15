# DEMO-06 — Roteiro de dados: restaurante (Restaurante Sabor Inventado)

| Campo | Valor |
|---|---|
| ID | DEMO-06 |
| Título | Roteiro `retail`/`restaurant`, só de retaguarda: 68 pratos, 90 insumos com validade, cerca de 7.300 vendas, contas mensais de empresas com boleto e régua de cobrança, perdas com motivo, folha calculada e conciliação bancária |
| Tamanho | M |
| Entrega | Ambientes de demonstração — roteiros de dados por ramo |
| Status | Draft (escrita em 15/12/2026) |
| Requisitos | [Dados por ramo](../demo/02-dados-por-ramo.md) §2 e regras gerais · [roteiro de apresentação](../demo/03-roteiros-de-apresentacao.md) §2 · [lacunas](../demo/01-lacunas-por-ramo.md) §2 · [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §5 |
| Dependências | DEMO-03 (motor) e DEMO-04 (tenants) · DEMO-05 (base de food) · resposta D8 |
| Bloqueia | DEMO-0z |
| Repositórios | ERP |
| Ordem | 10 da frente DEMO (Fase 3, último ramo) |

## User story
Como **quem apresenta o BemAqui para restaurante**, quero **uma empresa de exemplo com 90 dias de história coerente e um problema financeiro escondido nos números**, para **mostrar em 15 minutos o que o dono não enxerga hoje**.

## Contexto
- O ramo não tem mesa, comanda, garçom, cozinha, ficha técnica nem delivery. **O roteiro cobre só a retaguarda**; a mesa vai na observação da venda e a taxa de serviço como item "Serviço (10%)" (o campo `ServiceFee` da venda não tem tela).
- Existem e são o centro deste ramo: cotação de compra, lote com validade, ajuste de estoque com motivo, contas a receber com boleto do Inter e régua de cobrança, conciliação com OFX, folha calculada (mensal, férias, 13º, rescisão).

## Critérios de aceite

### Cadastro
1. **Dado** o modelo vazio, **quando** `SeedAsync` roda, **então** existem 68 pratos e bebidas em 8 categorias, 90 insumos (perecíveis com controle de lote e validade), 11 fornecedores, 40 clientes (6 empresas com conta mensal), 14 funcionários com cargo e salário para a folha, e os 5 usuários por papel (teste: integração de contagem).

### Movimento
2. **Dado** um dia aberto (segunda a sábado), **quando** `RunDayAsync` roda, **então** registra as vendas do almoço e do jantar (média de 95), com "Mesa N" na observação e o item de serviço no jantar; as vendas das empresas com conta mensal vão no fiado do cliente (teste: integração).
3. **[Dinheiro]** **Dado** o fim de cada mês, **quando** o roteiro roda o dia 30, **então** fecha a conta de cada empresa em um título com boleto (banco simulado ou sandbox, conforme D5) para o dia 10; uma empresa fica com dois boletos vencidos, somando R$ 3.840, e a régua de cobrança registra os avisos, que caem na Caixa de demonstração (teste: integração do fechamento; carga do total).
4. **Dado** os 90 dias, **quando** terminam, **então** há compras diárias de hortifrúti e semanais do resto, uma cotação de carnes por mês com três fornecedores, ajustes semanais de perda com motivo (cerca de 3,5% das compras de perecíveis), a folha calculada dos três meses, uma rescisão, a primeira parcela do 13º quando o período cruza novembro, e a conciliação feita nos dois primeiros meses com 14 lançamentos pendentes no mês corrente (teste: carga, por contagem).

### Números-alvo e momento uau
5. **[Dinheiro]** **Dado** o mês fechado anterior, **quando** confiro o DRE, **então**: faturamento R$ 148.000, mercadoria 32%, folha e encargos 29%, perdas R$ 1.650, resultado R$ 11.800, em ±5% (teste: carga).
6. **Dado** `OpenTodayAsync`, **quando** a vitrine abre, **então** há lotes vencendo nos próximos 3 dias e o extrato do mês corrente por conciliar (teste: integração).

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
- **D8** A vitrine do restaurante vai a cliente? **Recomendação: não por enquanto.**
- Vale gerar este roteiro antes da frente de food service? **Recomendação: sim**, por último e do tamanho mínimo: o laboratório dele é onde a frente será desenhada e testada.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita a partir da especificação de dados e do roteiro de apresentação. | Claude |
