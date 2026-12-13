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

## Decisões (12/12/2026, sem pergunta ao PO, dentro do que a revisão pediu; revistas na revisão do PR #451)
- **D1. Janela de 24 h** para a memória da queda (`PriceBreaker.PeakWindow`), contada **a partir da última queda** (revisão A1), não de quando o maior saiu.
- **D2. A memória guarda só o maior preço e uma hora**, em duas colunas de `published_states` (`price_peak numeric(18,2)`, `price_peak_at timestamptz`). Nenhum histórico de valores. Em toda queda publicada, a memória guarda o maior entre a memória válida e o publicado substituído, com a hora desta queda: o publicado nunca sai da memória ao ser trocado. Preço estável há dias (ou de linha anterior à story) conta nas quedas seguintes. Alta acima do maior vira o novo maior; alta abaixo dele e publicar o mesmo valor não renovam a hora.
- **D3. A base da queda** passa a ser o maior entre o publicado, o lido no canal (revisão M3) e a memória, no envio (`price.publish`), na conferência (`price.sweep`) e na prévia da troca de tabela (revisão M4), pela mesma regra (`PublishedState.PriceReference`).
- **D4. Aprovar não mexe na memória** (revisões M1 e M2). Ela recomeça no valor publicado só quando o envio publicou uma **queda** (abaixo do que está no canal) coberta por uma aprovação (`marketplaces.approve`, em Retidos ou na prévia). Aprovação que falha ou é recusada pelo canal não zera nada; alta e "sem leitura" aprovadas não mexem na memória.
- **D5. Lote no envio:** contagem por conta numa janela de 10 min (`Marketplaces:PublishedStock:BurstWindowMinutes`), com o limite de lote da conta (`publish_batch_limit`). A reserva é atômica no banco, como o orçamento da fila: um `UPDATE` condicionado ao limite na linha da conta em `channel_throttle` (colunas novas `price_drop_window_start`, `price_drops_in_window` e `price_drops_prev_window`). A contagem é deslizante por duas janelas alinhadas ponderadas (revisão B1): a anterior pesa o que falta dela dentro da janela móvel, então a virada não deixa passar o dobro do lote.
- **D6. O que conta para o lote do envio** (revisão M3): toda **queda** não coberta por aprovação, qualquer que seja a causa gravada no pedido (um "Reenviar preço" pendente absorve os avisos seguintes, porque a fila junta pedidos da mesma chave), exceto as que vieram da conferência (`PriceSweep`, `Repriced`, `PriceParams`). A conferência consome do mesmo lote as quedas que manda (revisão B2). Alta nunca conta.
- **D7. A queda que não chegou ao canal devolve o lugar** no lote (falha passageira, conflito, recusa ou exceção, num `finally`, revisão B3).
- **D8. Migration só aditiva** (`PriceBreakerMemoryMkt00h2`): cinco colunas novas, nulas ou com padrão 0.
- **D9. Tela:** o preço retido traz `peakPublished` — a base gravada no histórico ao reter (revisão B4), só quando passa do publicado agora; a frase vira "De R$ 100,00 para R$ 72,00 (−28%)", com a linha "Quedas somadas nas últimas 24 h: o maior preço publicado foi R$ 100,00; no canal agora: R$ 72,00.". A prévia da troca de tabela mostra a mesma base na queda (`PricePreviewLineDto.peakPublished`). O histórico do envio (`Sent`) grava a mesma base que o disjuntor mediu.
- **D10. Alta temporária retém a volta** (revisão B5, mantido): de R$ 100,00 para R$ 120,00 e de volta a R$ 95,00 no mesmo dia é −21% contra o maior e fica retido. Documentado na ajuda de Retidos.

## Critérios de aceite
1. **Dado** um vínculo com preço publicado (há qualquer tempo), **quando** a nova queda, medida contra a memória (D2, D3), passar do limite da conta, **então** fica retida (`PriceHeldKind = Drop`) até `marketplaces.approve`, no envio e na conferência. Exemplos: 100 → 85 sai; 85 → 72 fica retido (−28% contra 100); com 100 publicado há 3 dias, 100 → 85 → 72 também fica retido.
2. **Dado** um preço retido por quedas somadas, **quando** a lista de Retidos abrir, **então** a frase e a variação usam a base gravada ao reter e a linha de apoio mostra o preço no canal agora; a prévia da troca de tabela mede a queda pela mesma base (D9).
3. **Dado** que alguém aprovou a queda, **quando** ela for publicada, **então** a memória recomeça do valor aprovado (D4): de 72 para 61 (−15%) sai; de 72 para 52 (−28%) fica retido.
4. **Dado** mais quedas (aviso do produto ou reenvio), na mesma conta, numa janela de 10 min, do que o limite de lote, **quando** o envio processar, **então** as quedas acima do lote ficam retidas (`Batch`), como na conferência; altas seguem (D5, D6).
5. **Dado** dois trabalhadores processando avisos da mesma conta ao mesmo tempo, **então** a contagem da janela nunca passa do lote (reserva atômica, D5).
6. A memória não guarda valores além do maior e de uma hora (D2), a contagem do lote só guarda a janela e os números (D5) e nada muda no estoque.

## Testes
- Unidade (`PublishedPriceRulesTests.Memoria_vence_24_h_depois_da_ultima_queda_e_so_a_queda_aprovada_recomeca`): vencimento a partir da última queda, o publicado substituído na memória, alta abaixo do maior, publicação igual, aprovação sem efeito até a queda aprovada, e o que conta para o lote.
- Integração (`PriceBreakerMemoryTests`, Testcontainers): preço estável há 3 dias com duas quedas (A1); quedas fatiadas com aprovação e recomeço (CA 1 a 3); lote por evento com alta fora da contagem (CA 4).

## Fora do escopo
- Qualquer mudança na regra do mínimo (MKT-00h).
- Desfazer a retenção da volta de uma alta temporária (D10).
