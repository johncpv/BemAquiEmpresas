# MKT-00h2 — Preço publicado: memória do disjuntor e lote no caminho do evento

| Campo | Valor |
|---|---|
| ID | MKT-00h2 |
| Título | O disjuntor de preço lembra das quedas recentes e o lote da conta vale também para os avisos de preço por produto |
| Tamanho | P |
| Entrega | M3 — Estoque e preço |
| Status | Draft (acompanhamento da revisão de segurança da MKT-00h, achado M2, 09/12/2026) |
| Dependências | MKT-00h |

## User story
Como dono da loja, quero que várias quedas pequenas seguidas, ou muitas quedas avisadas produto a produto, fiquem retidas como uma queda grande, para que ninguém derrube o preço no canal "fatiando" a mudança.

## Cenário da revisão (M2)
1. **Quedas fatiadas.** O limite de queda da conta é 20%. Alguém muda o preço de um produto de R$ 100,00 para R$ 85,00 (−15%), espera o envio, depois para R$ 72,00 (−15%) e depois para R$ 61,00 (−15%). Cada envio passa pelo disjuntor, porque cada queda é medida contra o último publicado. No fim, o preço no canal caiu 39% sem nenhuma aprovação.
2. **Lote pelo evento.** Uma importação de planilha muda o preço de 300 produtos da tabela da conta, um a um. Cada mudança chega como `PriceChanged` e vira um `price.publish` por vínculo. O limite de lote da conta (por exemplo, 50) só vale na conferência (`price.sweep`), então as 300 quedas pequenas saem sem retenção.

## Critérios de aceite (rascunho)
1. **Dado** um vínculo com quedas enviadas nas últimas 24 h, **quando** a nova queda somada às anteriores (contra o maior publicado da janela) passar do limite da conta, **então** fica retida (`PriceHeldKind = Drop`) até `marketplaces.approve`.
2. **Dado** mais avisos de preço da mesma conta numa janela curta do que o limite de lote, **quando** o envio por evento processar, **então** as quedas acima do lote ficam retidas (`Batch`), como na conferência.
3. A memória não guarda valores além do necessário (maior publicado da janela e hora) e não muda nada do estoque.

## Fora do escopo
- Qualquer mudança na regra do mínimo (MKT-00h).
