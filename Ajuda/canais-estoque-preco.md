---
titulo: Canais de venda — Anúncio e estoque publicado
rota: /app/canais/anuncios/$id
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra um anúncio da conta do canal e o bloco **O que o canal enxerga**: o **Estoque publicado** de cada variação, com a conta feita.

## Como usar
- A conta aparece assim: "Físico 14 − reservado 4 = disponível 10 · − reserva de segurança 2 = 8 no canal". Quando o vínculo vende mais de uma unidade por venda (caixa com 6), o disponível é dividido e arredondado para baixo: 20 disponíveis ÷ 6 = 3 no canal.
- Para um **kit**, o disponível é o de kits inteiros montáveis com o componente que tem menos saldo. A linha "Limitado por" diz qual componente segura o kit.
- O chip mostra a situação, sempre com ícone e texto: **Seria publicado** (a chave **Enviar estoque** está desligada), **Aguardando envio**, **Aguardando aprovação**, **Fora do envio de estoque** (com o motivo) ou **Sem vínculo**.
- Com a chave desligada, a legenda "Seria publicado: ainda não enviado ao canal" lembra que nada foi ao canal ainda.
- "No canal hoje" é o número lido do canal. Se a leitura não for um número válido, aparece "Não lido" e o anúncio fica fora do envio, com o motivo "Quantidade no canal não lida", até haver uma leitura válida.
- Sem permissão de ver o Estoque, aparece só o número que vai ao canal ("8 no canal"), sem o físico, o reservado e o componente do kit.
- Sem vínculo, use **Vincular**: sem produto ligado, não há estoque a publicar.
- Na lista de anúncios, a coluna **Estoque publicado** mostra "8 no canal · 10 disponíveis"; clique para abrir este detalhe. No celular, a lista e a prévia viram cartões.

## Perguntas frequentes
**Por que o anúncio aparece "Fora do envio de estoque"?** O vínculo foi deixado fora ao ligar a chave (iria a zero), o anúncio é enviado pelo canal (Full) ou o produto foi desativado. O motivo aparece logo abaixo. Para pôr de volta um anúncio deixado fora, use **Enviar estoque deste anúncio**: a prévia mostra o que muda e, se ele for a zero, confirme **Zerar este anúncio no canal**. Com muitos anúncios voltando no mesmo dia, a conta pode passar a **Aguardando aprovação**.

**Dois anúncios do mesmo produto dividem o estoque?** Não. Todos partem do mesmo disponível do local; cada conta aplica a sua reserva e cada vínculo a sua quantidade por venda.

**Não foi possível carregar o estoque publicado.** Clique em **Tentar de novo**; se continuar, veja a Saúde da integração.
