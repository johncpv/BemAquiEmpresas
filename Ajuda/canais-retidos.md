---
titulo: Canais de venda — Envios retidos
rota: /app/canais/retidos
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra os envios de estoque e de preço que o sistema calculou e **segurou** antes de mandar ao canal. Um envio fica **Retido** quando o número muda demais de uma vez: assim, um erro de cadastro ou um inventário lançado pela metade não zera nem infla centenas de anúncios no canal. Nada foi mudado no canal enquanto o envio está retido.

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

A aprovação vale **até o número que você viu**. Se, entre a aprovação e o envio, o saldo subir acima dele, o anúncio volta para **Retidos** e é preciso conferir de novo:

```
10:25  você aprova vendo "Seria publicado 412"
10:26  entra mais estoque: o cálculo vai a 450 ──► 450 passa de 412: Retido de novo
```

## Como usar
- Cada linha mostra o anúncio, **No canal** (o que o canal mostra hoje), **Seria publicado** (o que o sistema mandaria agora), a diferença e a causa: movimento de estoque, conferência, mudança de parâmetros, mudança de vínculos ou rajada de movimentos.
- **Aprovar** (um, vários ou **Aprovar todos**): o envio volta para a fila e sai com o saldo do momento da execução, até o número aprovado; acima dele, fica retido de novo. A aprovação fica registrada com quem aprovou e os números. Se a importação dos pedidos do canal estiver atrasada, o aprovado espera por ela, como qualquer alta.
- **Aprovar todos** vale para a lista que você está vendo. Se outro envio for retido enquanto a tela está aberta, o sistema avisa "Há envios retidos novos desde que você abriu a lista" e recarrega a lista para você conferir antes.
- **Descartar:** o anúncio fica com o número que já está no canal e sai do envio de estoque até alguém religar **Enviar estoque deste anúncio**, no detalhe do anúncio. O descarte também fica registrado.
- Depois de aprovar, o próximo passo é **Ver o estoque publicado**, na lista de anúncios da conta.
- Quem não tem a permissão de aprovar vê a lista, mas não os botões: a tela diz "Aguarda aprovação de quem administra".
- No celular, cada envio vira um cartão com **Aprovar** em botão grande.

## O que retém um envio
- **Alta acima do limite da conta:** em unidades (padrão 50) ou em proporção (padrão 2 vezes, só para altas de 10 unidades ou mais). Baixar nunca é retido: vender o que não tem é o risco maior.
- **Muitos anúncios de uma vez:** uma mesma conferência que mudaria mais anúncios que o limite por conferência (padrão 50) retém as altas, as idas a zero e as quedas de mais da metade; as quedas pequenas seguem.
- **Rajada de movimentos:** muitas **altas** nascidas de movimentos de estoque em 10 minutos, acima do mesmo limite. Vendas não contam: a venda que esgota o produto vai ao canal na hora.
- Os limites ficam na conta do canal, em **Parâmetros → Limites do envio de estoque**. Eles podem ser ajustados por quem aprova, mas nunca desligados.

## Preços retidos
- Embaixo dos envios de estoque ficam os **Preços retidos**, cada um com a frase "De R$ 89,90 para R$ 61,00 (−32%)", o mínimo e a causa.
- Um preço fica retido quando **cai** mais que o limite da conta (padrão 20%) ou quando uma mesma causa (troca da tabela, reajuste da tabela, conferência) mudaria o preço de mais anúncios que o limite por conferência: nesse caso as quedas ficam retidas e as altas seguem.
- **Quedas somadas:** a queda é medida contra o maior preço publicado antes das quedas recentes; essa lembrança dura 24 horas depois da última queda. Se o preço caiu aos poucos (R$ 100,00, depois R$ 85,00, depois R$ 72,00), o retido mostra "De R$ 100,00 para R$ 72,00 (−28%)" e, embaixo, o preço que está no canal agora. Vale também para um preço parado há dias: a primeira queda não apaga o valor de antes. Quando a queda aprovada chega ao canal, a conta recomeça do valor aprovado.
- **Muitas quedas em pouco tempo:** quedas de preço avisadas produto a produto (uma planilha importada, por exemplo) ou reenviadas também passam pelo limite de lote da conta, numa janela móvel de 10 minutos que já conta as quedas da conferência; as que passam dele ficam retidas como **Lote acima do limite da conta**.
- **Alta passageira:** a alta também fica na lembrança. Exemplo: o preço vai de R$ 100,00 para R$ 120,00 numa ação de manhã e volta a R$ 95,00 à tarde. Contra o maior (R$ 120,00), a volta é −21% e fica retida, mesmo sendo só −5% contra o preço de ontem. Confira e use **Aprovar**.
- **Aprovar** recalcula o preço e confere o mínimo de novo antes de enviar: se o mínimo subiu enquanto o preço esperava, o anúncio fica **Abaixo do mínimo** e nada vai ao canal.
- **Descartar** deixa o canal com o preço publicado até o preço da tabela mudar de novo.
- Exemplo: o anúncio está a R$ 100,00 e a tabela passa a R$ 70,00. Com limite de 20%, a queda de 30% fica retida; ao aprovar, sai R$ 70,00.
- **Aprovar vale para o valor que você viu.** Se o preço da tabela mudar enquanto a lista está aberta (por exemplo, de R$ 70,00 para R$ 61,00), o sistema não aprova o valor novo no escuro: avisa que o retido mudou, recarrega a lista e você confere de novo. O mesmo vale para **Aprovar todos** e para os envios de estoque.
- Cada preço retido mostra o motivo: **Queda acima do limite** ou **Lote acima do limite da conta**. Um preço retido só sai com **Aprovar** (ou fica com o publicado com **Descartar**), mesmo que depois a queda fique pequena. Exemplo: retido por lote a R$ 90,00; a tabela muda para R$ 95,00; continua retido até alguém aprovar.
- O selo **Promoção** indica que o preço veio de uma promoção. A promoção passa pelo mesmo limite de queda e de lote.
- O preço descartado não volta com **Reenviar preço**: ele volta ao envio quando o preço da tabela mudar.

## Perguntas frequentes
**O retido some sozinho?** Some quando o saldo volta ao número que já está no canal (não há mais nada a enviar) ou cai abaixo dele (a queda é enviada na hora, porque baixar é o lado seguro). Fora isso, só sai por **Aprovar** ou **Descartar**.

**Mudei a reserva de um produto e aprovei a prévia. Os outros retidos foram aprovados junto?** Não. A prévia confirmada aprova só os anúncios que ela mostrou mudando; os retidos continuam nesta tela.

**Nenhum envio retido. O estoque do canal está em dia.** É o normal: o envio de estoque segue sozinho.

**Não foi possível carregar os envios.** Clique em **Tentar de novo**; se continuar, veja a Saúde da integração.
