---
titulo: Pedido: ocorrências
rota: /app/loja/pedidos/$id
aba: ocorrencias
padrao: false
modulo: marketplaces
---

## Para que serve
Mostra, no pedido de venda vindo de um canal, o que aconteceu lá depois da venda (reclamação, devolução, mediação, estorno, cancelamento) e o que o sistema fez sozinho. Só aparece em pedido importado de um canal de venda.

## Exemplo
O comprador cancelou o pedido 2000020 no canal antes da nota:

```
O que o sistema fez sozinho
└─ Cancelado pelo comprador no canal. Reserva liberada.
```

Na linha do tempo do pedido aparece "Cancelado pelo comprador no canal", com o autor "Integração Mercado Livre (conta LOJAEXEMPLO)".

## Como usar
- **O que o sistema fez sozinho** diz o cancelamento e a reserva liberada.
- Cada ocorrência mostra o tipo, a situação, o prazo e as saídas, as mesmas de Canais de venda → Ocorrências.
- **Cancelar ou devolver a nota** aparece quando o canal cancelou o pedido depois da nota autorizada. Só quem cuida do fiscal vê o prazo e as ações.
- **Confirmar cancelamento / receber a devolução** aparece quando o canal cancelou o pedido depois do envio, ou o comprador devolveu. **Confirmar cancelamento** estorna a venda em seu nome: a mercadoria volta ao estoque pelo estorno, uma vez só, e o título contra o canal é cancelado sem baixa. Depois, **Ver o pedido**.
- Concluir as outras tarefas grava quem e quando, sem mexer no estoque nem na nota.

## Perguntas frequentes
**Não vejo a aba Ocorrências.** Ela só aparece em pedido importado de um canal de venda e para quem pode ver os Canais de venda.

**Apareceu "Não foi possível carregar as ocorrências".** Use **Tentar de novo**.
