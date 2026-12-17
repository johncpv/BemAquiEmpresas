---
titulo: Canais de venda — Anúncio, estoque e preço publicados
rota: /app/canais/anuncios/$id
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra um anúncio da conta do canal, o bloco **O que o canal enxerga** (o **Estoque publicado** de cada variação, com a conta feita) e o bloco **Preço publicado** (o preço que vai ao canal, nunca abaixo do mínimo).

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
- **Anúncio com estoque por origem** (Mercado Livre): o estoque vai para o depósito do vendedor no canal, nunca para a quantidade do anúncio. Antes de enviar, o sistema lê quanto a origem tem e compara com o alvo: com duas origens, por exemplo 55501 com 0 e 55502 com 30, e a 55501 escolhida, o anúncio mostra 30 no canal, mas a comparação usa o 0 da 55501, e subir para 20 passa pelo limite de alta da conta. Se o canal não informar a quantidade da origem, o sistema trata o envio como alta. Se a conta tiver mais de uma origem e nenhuma escolhida, o canal recusa o estoque com "Escolha a origem do estoque no Mercado Livre" e o anúncio mostra o atalho **Escolher a origem do estoque**, que leva aos **Parâmetros** da conta. Anúncio que passou a ter estoque por origem depois da importação fica recusado até a próxima importação dos anúncios. Anúncio no centro de distribuição do canal (Full) não recebe estoque do sistema.
- **Recusado pelo canal (estoque):** "O anúncio está encerrado no Mercado Livre", "pausou este anúncio" ou "está em revisão". O sistema só tenta de novo quando o anúncio mudar no canal ou com **Reenviar estoque**.
- Com a chave desligada, a legenda "Seria publicado: ainda não enviado ao canal" lembra que nada foi ao canal ainda.
- "No canal hoje" é o número lido do canal. Se a leitura não for um número válido, aparece "Não lido" e o anúncio fica fora do envio, com o motivo "Quantidade no canal não lida", até haver uma leitura válida.
- Sem permissão de ver o Estoque, aparece só o número que vai ao canal ("8 no canal"), sem o físico, o reservado e o componente do kit.
- Sem vínculo, use **Vincular**: sem produto ligado, não há estoque a publicar.
- Na lista de anúncios, a coluna **Estoque publicado** mostra "8 no canal · 10 disponíveis"; clique para abrir este detalhe. No celular, a lista e a prévia viram cartões.

## Preço publicado
- O bloco mostra três valores lado a lado (no celular, um embaixo do outro): **Publicado** (o preço que está no canal), **Tabela da conta** (o preço da tabela de preço da conta, vezes a quantidade por venda) e **Mínimo** (o menor preço permitido, da Precificação). Nunca aparece custo nem margem.
- A conta é simples: o preço da tabela vezes a quantidade por venda, em centavos. Um kit de 2 com o produto a R$ 45,50 sai por **R$ 91,00**.
- O chip diz a situação: **Em dia**, **Aguardando envio**, **Abaixo do mínimo, não atualizado**, **Sem preço mínimo, não publicado**, **Sem preço na tabela**, **Retido: aguarda aprovação**, **Recusado pelo canal**, **Erro no envio** ou **Seria publicado** (a chave **Enviar preço** está desligada).
- **Abaixo do mínimo:** "O preço da tabela (R$ 68,00) está abaixo do mínimo (R$ 72,00). O canal continua com R$ 89,90." O sistema não chama o canal. Use **Ver tabela de preço** para corrigir a tabela ou **Ajustar o mínimo** (Precificação).
- **Sem preço mínimo:** "Este produto não tem preço mínimo. Defina o mínimo para o sistema publicar o preço." Use **Definir o mínimo**; definido o mínimo, o envio é refeito sozinho na conferência seguinte (a cada hora).
- **Retido:** uma queda maior que o limite da conta (padrão 20%) espera alguém aprovar em **Retidos**. De R$ 100,00 para R$ 70,00 é 30%: fica retido. Alta nunca fica retida.
- **Quedas seguidas somam:** a queda é medida contra o **maior preço publicado antes das quedas recentes** (a lembrança dura 24 horas depois da última queda), não só contra o último. Baixar aos poucos não contorna o limite, nem num preço parado há dias:

```
09:00  publicado R$ 100,00
10:00  tabela vai a R$ 85,00 ──► −15%: sai (Em dia)
11:00  tabela vai a R$ 72,00 ──► −15% do último, mas −28% do maior das 24 h: Retido
       └─► em Retidos: "De R$ 100,00 para R$ 72,00 (−28%)"
11:10  alguém aprova ──► sai R$ 72,00; a conta recomeça de R$ 72,00
```

- **Muitas quedas em pouco tempo:** quando o preço de muitos produtos cai um a um (uma planilha importada, por exemplo), só sai, numa janela móvel de 10 minutos, o número de quedas do **limite de lote** da conta (as da conferência contam junto); as outras ficam **Retidas** com o motivo "Lote acima do limite da conta". Altas não contam.
- **Recusado pelo canal:** o canal não aceitou o preço por uma regra dele (preço automático, promoção do canal ativa, faixa da categoria). Não é erro do sistema e não conta na Saúde; o sistema só tenta de novo quando o preço ou o anúncio mudar, ou quando você clica em **Reenviar preço**.
- O motivo da recusa aparece embaixo do chip, em português. No Mercado Livre: "O Mercado Livre controla o preço deste anúncio. Desligue a automatização de preço lá para o sistema voltar a atualizar." (preço automático), "O anúncio está numa promoção do Mercado Livre" (o preço só muda quando a promoção terminar) e "não aceita este preço para a categoria do anúncio" (faixa da categoria). O próximo passo é **Abrir o anúncio no Mercado Livre**, que abre o anúncio no canal em outra aba, para você resolver lá.
- Na lista de anúncios, o chip do preço aparece embaixo do **Preço no canal**.

## Exemplo
O Parafuso M6 tem 10 disponíveis e reserva de segurança 2; o canal mostra 8:

```
10:00  venda no balcão de 3 ──► disponível 7 ──► envio: 8 → 5 (Em dia)
10:15  conferência relê o canal: alguém pôs 12 lá
       └─► corrigido: o canal tinha 12, foi para 5
11:00  entrada de 400 por engano ──► seria 405: Retido: aguarda aprovação
```

## Pausar, reativar e encerrar
Qualquer anúncio da conta (publicado pelo sistema ou feito no canal) pode ser pausado, reativado e encerrado por quem tem a ação "Publicar e encerrar anúncio". O pedido vai pela fila e a situação muda quando o canal confirma.
- **Pausar**: o anúncio sai do ar e fica **Pausado por você**. O envio de estoque continua, mas **não reativa** o anúncio. É diferente do **Pausado** sem estoque, que o próprio canal faz e desfaz sozinho quando o estoque volta.
- **Reativar**: o anúncio volta a **Ativo**. Sem estoque publicado, o sistema avisa "O anúncio fica pausado sem estoque até entrar estoque". Sem preço mínimo, ou com o preço abaixo dele, reativar é recusado com o motivo (a mesma regra de publicar).
- **Encerrar** é **definitivo**: pede o código da verificação em duas etapas e a confirmação com o mesmo verbo. Encerrado, o anúncio nunca volta a ficar ativo, a ficha também fica Encerrada e o vínculo para de receber estoque e preço (fica como histórico). Os pedidos já importados seguem normalmente. O próximo passo é **Criar outra ficha a partir desta**.
- **Vários de uma vez**: marque os anúncios na lista. Acima do limite de lote da conta, o pedido fica **retido** até alguém com a ação Aprovar confirmar, com a lista dos anúncios. Encerrar em lote pede o código de quem pediu e de quem aprova.
- O canal pode recusar (por exemplo, com uma venda em andamento): o motivo aparece no anúncio e nada é repetido sozinho.
- Com a conta parada, o pedido fica **Aguardando a conta** e sai quando ela voltar.

Exemplo, na linha do tempo:

```
09:00  Pausar           ─► Pausado por você (o estoque continua indo, o anúncio não volta sozinho)
10:30  Entrou estoque   ─► continua Pausado por você
11:00  Reativar         ─► Ativo
18:00  Encerrar (2FA)   ─► Encerrado (definitivo; o vínculo vira histórico)
```

O anúncio publicado pelo sistema também mostra **O que muda no canal** (veja a ajuda da ficha do anúncio). O anúncio feito no canal mostra "Feito no canal: edite o conteúdo lá", com o link para o canal.

## Adotar anúncio
No anúncio importado e vinculado, o bloco **Adotar anúncio** lê o anúncio no canal (só leitura, pela fila) e mostra a prévia do que vira a ficha, com o preço no canal e o preço pelo sistema. Confirme com **Adotar anúncio**: a ficha nasce em Publicado e o anúncio no canal não muda. Sem vínculo, use **Vincular** antes. Depois de adotar, o próximo passo é **Editar a ficha**; enquanto ela não foi editada, **Desfazer adoção** volta o anúncio a importado. Os detalhes e um exemplo estão na ajuda dos Anúncios, em **Adotar anúncio importado**.

## Perguntas frequentes
**Por que o anúncio está "Retido: aguarda aprovação"?** O número subiria demais de uma vez, ou muitos anúncios mudariam juntos. Quem aprova confere em **Retidos** e decide: **Aprovar** manda o número do momento; **Descartar** deixa o canal como está.

**Por que o anúncio aparece "Fora do envio de estoque"?** O vínculo foi deixado fora ao ligar a chave (iria a zero), o anúncio é enviado pelo canal (Full) ou o produto foi desativado. O motivo aparece logo abaixo. Para pôr de volta um anúncio deixado fora, use **Enviar estoque deste anúncio**: a prévia mostra o que muda e, se ele for a zero, confirme **Zerar este anúncio no canal**. Com muitos anúncios voltando no mesmo dia, a conta pode passar a **Aguardando aprovação**.

**Dois anúncios do mesmo produto dividem o estoque?** Não. Todos partem do mesmo disponível do local; cada conta aplica a sua reserva e cada vínculo a sua quantidade por venda.

**O Mercado Livre recusou o preço. Por que o sistema não tenta de novo?** A recusa é uma regra do canal, não uma falha: repetir daria a mesma resposta. O sistema volta a enviar quando o preço da tabela mudar, quando o anúncio mudar no canal (por exemplo, você desligou a automatização de preço lá) ou quando você clicar em **Reenviar preço**. A recusa não conta como erro na Saúde da integração.

**Não foi possível carregar o estoque publicado.** Clique em **Tentar de novo**; se continuar, veja a Saúde da integração.

**Mudei o preço na tabela. Quando chega ao canal?** Em geral em menos de um minuto, se a chave **Enviar preço** da conta estiver ligada e o novo preço não ficar abaixo do mínimo nem cair mais que o limite.

**"Esta conta ainda não tem tabela de preço".** Crie a tabela em **Catálogo → Tabelas de preço** (canal Marketplace, por exemplo "Balcão + 10%") e escolha-a na conta, em **Parâmetros → Tabela de preço**.
