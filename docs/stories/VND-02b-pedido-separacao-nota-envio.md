# VND-02b — Pedido de venda: separação, nota, envio e entrega (índice)

Esta story foi **dividida em duas em 07/12/2026**, depois da revisão de segurança, arquitetura e UX (a original, de 26/11/2026, tinha 11 critérios e misturava logística e fiscal).

| Story | O que cobre | Tamanho | Status |
|---|---|---|---|
| [VND-02b-1](VND-02b-1-pedido-separacao-envio-entrega.md) | Separação (lista em PDF), envio, entrega e cancelamento do pedido separado, **sem fiscal**. Estados `Picked`, `Shipped`, `Delivered`. Pré-requisito do M2 de marketplaces | M | Ready (revisada 07/12/2026) |
| [VND-02b-2](VND-02b-2-pedido-nota-fiscal.md) | Nota da venda: rascunho da NF-e, "Emitir nota", `Invoiced`, DANFE e XML, nota informada por fora, "Enviar sem nota" endurecido e frete (`vFrete` e modalidade) | M | Draft (revisada 07/12/2026); depende da VND-02b-1 |

**VND-02b-3 (frete na venda e na nota):** foi **absorvida na VND-02b-2**. O id continua citado em algumas stories de marketplaces (MKT) só como referência; leia "VND-02b-2 (frete absorvido)".

Ordem: VND-02a (Done) → VND-02b-1 → VND-02b-2.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 26/11/2026 | 0.1 | Recomendação aceita (PO 24/10), revisões de 26/11/2026: separada da VND-02; NF-e só por "Emitir nota"; "Enviar sem nota" por parâmetro do tenant (desligado). | Claude (planejamento) |
| 07/12/2026 | 0.2 | Dividida em VND-02b-1 e VND-02b-2; a VND-02b-3 (frete) foi absorvida na -2. Este arquivo virou índice. | Claude (planejamento) |
