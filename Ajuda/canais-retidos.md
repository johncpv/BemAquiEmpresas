---
titulo: Canais de venda — Envios retidos
rota: /app/canais/retidos
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra os envios de estoque que o sistema calculou e **segurou** antes de mandar ao canal. Um envio fica **Retido** quando o número muda demais de uma vez: assim, um erro de cadastro ou um inventário lançado pela metade não zera nem infla centenas de anúncios no canal. Nada foi mudado no canal enquanto o envio está retido.

## Exemplo
A Loja Exemplo tem o limite de alta em 50 unidades. Às 10h alguém lança uma entrada de 400 parafusos que deveria ser de 40:

```
Retidos (1)
└─ Parafuso M6 — anúncio MLB123
   ├─ No canal ............ 12
   ├─ Seria publicado ..... 412   (+400)
   └─ Causa ............... Movimento de estoque     [Aprovar] [Descartar]
```

O que acontece ao longo do dia:

```
10:00  entrada de 400 lançada ──► o envio é calculado: 12 → 412
       └─► a alta passa do limite (50): fica Retido; sino para quem aprova
10:20  o estoque corrige a entrada para 40 ──► o saldo vira 52
10:25  você clica em "Aprovar" ──► sai o valor do momento: 52 (não 412)
```

## Como usar
- Cada linha mostra o anúncio, **No canal** (o que o canal mostra hoje), **Seria publicado** (o que o sistema mandaria agora), a diferença e a causa: movimento de estoque, conferência, mudança de parâmetros, mudança de vínculos ou rajada de movimentos.
- **Aprovar** (um, vários ou **Aprovar todos**): o envio volta para a fila e sai com o saldo do momento da execução, não com o número da retenção. A aprovação passa pelo limite uma vez e fica registrada com quem aprovou e os números.
- **Descartar:** o anúncio fica com o número que já está no canal e sai do envio de estoque até alguém religar **Enviar estoque deste anúncio**, no detalhe do anúncio. O descarte também fica registrado.
- Depois de aprovar, o próximo passo é **Ver o estoque publicado**, na lista de anúncios da conta.
- Quem não tem a permissão de aprovar vê a lista, mas não os botões: a tela diz "Aguarda aprovação de quem administra".
- No celular, cada envio vira um cartão com **Aprovar** em botão grande.

## O que retém um envio
- **Alta acima do limite da conta:** em unidades (padrão 50) ou em proporção (padrão 2 vezes, só para altas de 10 unidades ou mais). Baixar nunca é retido: vender o que não tem é o risco maior.
- **Muitos anúncios de uma vez:** uma mesma conferência que mudaria mais anúncios que o limite por conferência (padrão 50) retém as altas e as idas a zero; as quedas parciais seguem.
- **Rajada de movimentos:** muitos envios nascidos de movimentos de estoque em 10 minutos, acima do mesmo limite.
- Os limites ficam na conta do canal, em **Parâmetros → Limites do envio de estoque**. Eles podem ser ajustados por quem aprova, mas nunca desligados.

## Perguntas frequentes
**O retido some sozinho?** Some quando o saldo volta ao número que já está no canal (não há mais nada a enviar). Fora isso, só sai por **Aprovar** ou **Descartar**.

**Nenhum envio retido. O estoque do canal está em dia.** É o normal: o envio de estoque segue sozinho.

**Não foi possível carregar os envios.** Clique em **Tentar de novo**; se continuar, veja a Saúde da integração.
