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
- O chip mostra a situação, sempre com ícone e texto: **Em dia** (o canal mostra o estoque publicado), **Aguardando envio**, **Retido: aguarda aprovação** (veja abaixo), **Erro** com o motivo curto, **Seria publicado** (a chave **Enviar estoque** está desligada), **Aguardando aprovação**, **Fora do envio de estoque** (com o motivo) ou **Sem vínculo**.
- Com **Enviar estoque** ligada, cada movimento de estoque do produto (entrada, venda, reserva) manda ao canal o número novo, em geral em menos de um minuto. Dez movimentos seguidos viram um envio só, com o número do momento.
- **Retido:** o sistema segurou o envio porque o número mudaria demais de uma vez (por exemplo, de 12 para 412). Nada foi mudado no canal. Quem tem a permissão de aprovar confere em **Canais de venda → Retidos**. Se o número cair abaixo do que está no canal, a queda sai na hora e o retido some.
- **Aguardando importar os pedidos:** a alta espera enquanto a importação dos pedidos do canal estiver atrasada (subir antes pode devolver ao canal uma unidade já vendida lá). Ela retoma sozinha quando um pedido é importado ou na próxima conferência (a cada 15 minutos). Quedas não esperam.
- **Corrigido pela conferência em 09/12/2026: o canal tinha 12, foi para 8.** A cada 15 minutos, a conferência relê o canal. Se alguém mudou o número lá (ou uma chamada se perdeu), ela volta ao estoque publicado e registra a correção aqui e na Saúde da integração.
- **Histórico de envios:** os últimos envios do anúncio, com o que houve (enviado, corrigido, retido, aprovado, descartado, erro), a causa e os números.
- **Reenviar estoque:** aparece quando o envio deu **Erro** (o canal não respondeu depois de várias tentativas) ou o canal recusou o anúncio (pausado, encerrado ou em revisão). O estoque volta para a fila e sai com o número do momento. Envio retido não é reenviado: ele espera a aprovação.
- Com a chave desligada, a legenda "Seria publicado: ainda não enviado ao canal" lembra que nada foi ao canal ainda.
- "No canal hoje" é o número lido do canal. Se a leitura não for um número válido, aparece "Não lido" e o anúncio fica fora do envio, com o motivo "Quantidade no canal não lida", até haver uma leitura válida.
- Sem permissão de ver o Estoque, aparece só o número que vai ao canal ("8 no canal"), sem o físico, o reservado e o componente do kit.
- Sem vínculo, use **Vincular**: sem produto ligado, não há estoque a publicar.
- Na lista de anúncios, a coluna **Estoque publicado** mostra "8 no canal · 10 disponíveis"; clique para abrir este detalhe. No celular, a lista e a prévia viram cartões.

## Exemplo
O Parafuso M6 tem 10 disponíveis e reserva de segurança 2; o canal mostra 8:

```
10:00  venda no balcão de 3 ──► disponível 7 ──► envio: 8 → 5 (Em dia)
10:15  conferência relê o canal: alguém pôs 12 lá
       └─► corrigido: o canal tinha 12, foi para 5
11:00  entrada de 400 por engano ──► seria 405: Retido: aguarda aprovação
```

## Perguntas frequentes
**Por que o anúncio está "Retido: aguarda aprovação"?** O número subiria demais de uma vez, ou muitos anúncios mudariam juntos. Quem aprova confere em **Retidos** e decide: **Aprovar** manda o número do momento; **Descartar** deixa o canal como está.

**Por que o anúncio aparece "Fora do envio de estoque"?** O vínculo foi deixado fora ao ligar a chave (iria a zero), o anúncio é enviado pelo canal (Full) ou o produto foi desativado. O motivo aparece logo abaixo. Para pôr de volta um anúncio deixado fora, use **Enviar estoque deste anúncio**: a prévia mostra o que muda e, se ele for a zero, confirme **Zerar este anúncio no canal**. Com muitos anúncios voltando no mesmo dia, a conta pode passar a **Aguardando aprovação**.

**Dois anúncios do mesmo produto dividem o estoque?** Não. Todos partem do mesmo disponível do local; cada conta aplica a sua reserva e cada vínculo a sua quantidade por venda.

**Não foi possível carregar o estoque publicado.** Clique em **Tentar de novo**; se continuar, veja a Saúde da integração.
