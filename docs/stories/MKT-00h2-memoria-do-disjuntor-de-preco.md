# MKT-00h2 — Preço publicado: memória do disjuntor e lote no caminho do evento

| Campo | Valor |
|---|---|
| ID | MKT-00h2 |
| Título | O disjuntor de preço lembra das quedas recentes e o lote da conta vale também para os avisos de preço por produto |
| Tamanho | P |
| Entrega | M3 — Estoque e preço |
| Status | Done (acompanhamento da revisão de segurança da MKT-00h, achado M2, 09/12/2026; implementada em 12/12/2026) |
| Dependências | MKT-00h |

## User story
Como dono da loja, quero que várias quedas pequenas seguidas, ou muitas quedas avisadas produto a produto, fiquem retidas como uma queda grande, para que ninguém derrube o preço no canal "fatiando" a mudança.

## Cenário da revisão (M2)
1. **Quedas fatiadas.** O limite de queda da conta é 20%. Alguém muda o preço de um produto de R$ 100,00 para R$ 85,00 (−15%), espera o envio, depois para R$ 72,00 (−15%) e depois para R$ 61,00 (−15%). Cada envio passa pelo disjuntor, porque cada queda é medida contra o último publicado. No fim, o preço no canal caiu 39% sem nenhuma aprovação.
2. **Lote pelo evento.** Uma importação de planilha muda o preço de 300 produtos da tabela da conta, um a um. Cada mudança chega como `PriceChanged` e vira um `price.publish` por vínculo. O limite de lote da conta (por exemplo, 50) só vale na conferência (`price.sweep`), então as 300 quedas pequenas saem sem retenção.

## Decisões (12/12/2026, sem pergunta ao PO, dentro do que a revisão pediu)
- **D1. Janela de 24 h** para a memória da queda (`PriceBreaker.PeakWindow`).
- **D2. A memória guarda só o maior preço publicado da janela e a hora**, em duas colunas de `published_states` (`price_peak numeric(18,2)`, `price_peak_at timestamptz`). Nenhum histórico de valores. Quando a memória vence, o publicado anterior ainda conta se saiu há menos de 24 h (é o mais alto que se sabe da janela); a linha anterior à story, ainda sem memória, também começa assim.
- **D3. A base da queda** passa a ser o maior entre o publicado, o lido no canal (revisão M3) e o maior publicado das 24 h, no envio (`price.publish`) e na conferência (`price.sweep`), pela mesma regra (`PublishedState.PriceReference`).
- **D4. A aprovação (`marketplaces.approve`) zera a memória do vínculo** — "Aprovar" em Retidos e a prévia confirmada. A memória recomeça no próximo publicado (o valor aprovado), sem o publicado anterior; `price_peak` nulo com `price_peak_at` preenchido marca a hora da aprovação.
- **D5. Lote no caminho do evento:** contagem por conta numa janela curta, a mesma da rajada do estoque (`Marketplaces:PublishedStock:BurstWindowMinutes`, padrão 10 min), com o limite de lote da conta (`publish_batch_limit`). A reserva é atômica no banco, como o orçamento da fila: um `UPDATE` condicionado ao limite na linha da conta em `channel_throttle` (colunas novas `price_drop_window_start` e `price_drops_in_window`), então trabalhadores ao mesmo tempo nunca passam dele. A janela começa na primeira reserva e vira sozinha.
- **D6. O que conta para o lote do evento:** só a **queda** com causa "Preço do produto mudou" (`PriceEvent`) não coberta por aprovação. Alta nunca conta (nem é retida); o envio que veio da conferência (`PriceSweep`, `Repriced`, `PriceParams`) já passou pelo lote dela; o reenvio por pessoa e o envio aprovado (`PriceManual`) não contam.
- **D7. A queda que não chegou ao canal devolve o lugar** no lote da janela (falha passageira, conflito, recusa do canal): a nova tentativa reserva de novo.
- **D8. Migration só aditiva** (`PriceBreakerMemoryMkt00h2`): quatro colunas novas, nulas ou com padrão 0.
- **D9. Tela:** o preço retido traz `peakPublished` (o maior publicado das 24 h, só quando passa do publicado agora); a frase vira "De R$ 100,00 para R$ 72,00 (−28%)", com a linha "Quedas somadas nas últimas 24 h: o maior preço publicado foi R$ 100,00; no canal agora: R$ 72,00." A variação mostrada é a mesma que o disjuntor mediu.

## Critérios de aceite
1. **Dado** um vínculo com preço publicado nas últimas 24 h, **quando** a nova queda, medida contra o maior publicado da janela (D3), passar do limite da conta, **então** fica retida (`PriceHeldKind = Drop`) até `marketplaces.approve`, no envio e na conferência. Exemplo: 100 → 85 sai; 85 → 72 fica retido (−28% contra 100).
2. **Dado** um preço retido por quedas somadas, **quando** a lista de Retidos abrir, **então** a frase e a variação usam o maior publicado da janela e a linha de apoio mostra o preço no canal agora (D9).
3. **Dado** que alguém aprovou a queda, **quando** o preço for publicado, **então** a memória recomeça do valor aprovado (D4): de 72 para 61 (−15%) sai; de 72 para 52 (−28%) fica retido.
4. **Dado** mais quedas avisadas produto a produto (`PriceChanged`), na mesma conta, numa janela de 10 min, do que o limite de lote, **quando** o envio por evento processar, **então** as quedas acima do lote ficam retidas (`Batch`), como na conferência; altas seguem (D5, D6).
5. **Dado** dois trabalhadores processando avisos da mesma conta ao mesmo tempo, **então** a soma das quedas enviadas na janela nunca passa do lote (reserva atômica, D5).
6. A memória não guarda valores além do maior publicado da janela e da hora (D2), a contagem do lote só guarda a janela e o número (D5) e nada muda no estoque.

## Testes
- Unidade (`PublishedPriceRulesTests.Memoria_guarda_o_maior_publicado_das_24_h_e_a_aprovacao_zera`): janela, vencimento com o publicado anterior, alta como novo maior, aprovação zerando, e o que conta para o lote.
- Integração (`PriceBreakerMemoryTests`, Testcontainers): quedas fatiadas pelo evento com aprovação e recomeço (CA 1 a 3) e lote por evento com alta fora da contagem (CA 4).

## Fora do escopo
- Qualquer mudança na regra do mínimo (MKT-00h).
- A prévia da troca de tabela (MKT-00h) continua medindo contra o publicado e o lido: ela é aprovada por quem confirma, e a aprovação zera a memória.
