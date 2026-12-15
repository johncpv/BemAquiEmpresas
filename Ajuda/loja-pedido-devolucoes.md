---
titulo: Pedido: devoluções
rota: /app/loja/pedidos/$id
aba: devolucoes
padrao: false
modulo: sales
---

## Para que serve
Mostra as devoluções do pedido pago fora: as concluídas, com o que voltou, o local da entrada e o efeito, e a que está em registro, para continuar. Só aparece em pedido pago fora (vendido num canal de venda).

## Exemplo
```
Devoluções — Pedido PV-2026-0042
├─ DEV-2026-0007  [Concluída] 16/12   R$ 120,00
│     1 unidade volta ao estoque do Depósito. 1 não volta: avariada.
└─ DEV-2026-0009  [Em registro]        R$ 60,00   → Continuar · Descartar
```

## Como usar
- **Registrar devolução** abre a tela com as linhas da venda e o que ainda pode voltar.
- A devolução **Em registro** ainda não mexeu em nada: use **Continuar** para dar entrada ou **Descartar** se ela não vai seguir.
- Cada devolução concluída mostra o efeito gravado na confirmação e o local onde a mercadoria entrou.
- O reembolso ao comprador é feito pelo canal; o efeito no dinheiro aparece no próximo repasse.

## Perguntas frequentes
**Apareceu "Nenhuma devolução registrada neste pedido."** Ainda não houve devolução. Quando a mercadoria chegar, use **Registrar devolução**.

**Por que não vejo o botão Registrar devolução?** Registrar pede a permissão de aprovar em Vendas, e só existe para pedido pago fora com venda concluída.
