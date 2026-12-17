---
titulo: Canais de venda — Anúncios
rota: /app/canais/anuncios
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra os anúncios que a sua conta já tem publicados no canal de venda. Os anúncios do canal são importados e mostrados aqui. Na aba **A publicar**, você começa a ficha do anúncio que o sistema vai publicar a partir do produto.

## Como os anúncios chegam aqui
- Quando a conta é conectada, o sistema importa os anúncios sozinho. Depois, a importação roda todo dia de madrugada e quando o canal avisa que um anúncio mudou.
- **Importar anúncios de novo** pede a importação na hora. Enquanto ela roda, a tela mostra "Importando os anúncios… N até agora" e se atualiza sozinha.
- Anúncio que deixou de existir no canal não é apagado: sai da lista, mas fica guardado. Se ele voltar, volta para a lista.
- A conta pausada, com o acesso vencido ou desconectada deixa a lista só para consulta; o botão de importar mostra o motivo.

## Como usar
- Escolha a conta (quando houver mais de uma), busque pelo título, pelo SKU do anúncio ou pelo código do produto vinculado e filtre pela situação ou só pelos novos. As abas Sem vínculo, Sugestão de vínculo, Vinculados e Com erro mostram a contagem; a tela abre na primeira aba que tem anúncio.
- Cada linha mostra o título, o código no canal, o SKU, a situação (ativo, pausado, encerrado ou em revisão), a quantidade e o preço **que o canal informou**. Os números do canal podem ser diferentes dos do seu estoque e da sua tabela de preço.
- Anúncio com variações (cor, tamanho) aparece como uma linha-mãe: abra a seta para ver uma linha por variação. Veja "Variações", abaixo.
- Quando a importação termina com esta tela aberta, o sistema oferece o próximo passo: **Ver sugestões** (ou **Ver anúncios sem vínculo**, quando não há sugestão).
- **Abrir no canal** (por exemplo, "Abrir no Mercado Livre") abre o anúncio no próprio canal, em outra aba. O link só aparece quando é um endereço seguro do canal.
- **Criar anúncio no canal** abre o canal em outra aba. Depois de criar, volte aqui: o anúncio aparece na próxima importação ou em "Importar anúncios de novo".
- Quando aparecem anúncios novos depois da primeira importação, o sino avisa "1 anúncio novo para vincular" (ou "N anúncios novos para vincular") e o aviso leva a esta tela já filtrada nos novos.
- No celular, as linhas viram cartões.

## Variações
A **variação** é cada combinação de cor, tamanho ou outra opção de um anúncio, com SKU, preço e quantidade próprios. Na lista, a linha-mãe mostra o anúncio e, ao abrir a seta, cada variação aparece em texto, só com os valores ("Azul · M"). No celular, cada variação é um cartão dentro do cartão do anúncio.

Exemplo: o anúncio "Camiseta básica" com duas cores e três tamanhos vira seis linhas:

```
Anúncio "Camiseta básica"
├── Azul · P   (SKU CAM-AZ-P)
├── Azul · M   (SKU CAM-AZ-M)
├── Azul · G   (SKU CAM-AZ-G)
├── Verde · P  (SKU CAM-VD-P)
├── Verde · M  (SKU CAM-VD-M)
└── Verde · G  (SKU CAM-VD-G)
```

- Cada variação é vinculada separadamente, e a sugestão por SKU também é por variação.
- **Variação nova no canal** aparece em Sem vínculo (ou em Sugestão de vínculo, se o SKU bater). As variações já vinculadas não mudam.
- **Variação que saiu do canal** ganha o chip "Saiu do canal". Se ela tinha vínculo, o vínculo vai para **Com erro** com "O anúncio mudou no canal e não bate com o vínculo".
- **Anúncio que ganhou ou perdeu variações**: o vínculo antigo (do anúncio inteiro ou das variações) não é reaproveitado. Ele vai para **Com erro**, e nada é enviado ao canal por ele.
- Nesses casos, use **Conferir vínculo**: o painel explica o que mudou e oferece **Desvincular**. Depois, vincule a linha certa.

## Pausar, reativar e encerrar
Qualquer anúncio da conta (publicado pelo sistema ou feito no canal) pode ser pausado, reativado e encerrado por quem tem a ação "Publicar e encerrar anúncio". O pedido vai pela fila e a situação muda quando o canal confirma.
- **Pausar**: o anúncio sai do ar e fica **Pausado por você**. O envio de estoque continua, mas **não reativa** o anúncio. É diferente do **Pausado** sem estoque, que o próprio canal faz e desfaz sozinho quando o estoque volta.
- **Reativar**: o anúncio volta a **Ativo**. Sem estoque publicado, o sistema avisa "O anúncio fica pausado sem estoque até entrar estoque". Sem preço mínimo, ou com o preço abaixo dele, reativar é recusado com o motivo (a mesma regra de publicar).
- **Encerrar** é **definitivo**: pede o código da verificação em duas etapas e a confirmação com o mesmo verbo. Encerrado, o anúncio nunca volta a ficar ativo, a ficha também fica Encerrada e o vínculo para de receber estoque e preço (fica como histórico). Os pedidos já importados seguem normalmente. O próximo passo é **Criar outra ficha a partir desta**.
- **Vários de uma vez**: marque os anúncios na lista (a caixa na frente de cada linha) e use Pausar, Reativar ou Encerrar na barra que aparece. O pedido retido fica no topo da lista, em **Pedidos retidos para aprovar**. Quando os anúncios do pedido, **somados aos pedidos da mesma ação das últimas 24 horas** na conta, passam do limite de lote, o pedido fica **retido** até alguém com a ação Aprovar confirmar, com a lista dos anúncios. Vale também para o pedido de um anúncio só: pausar ou encerrar um a um não contorna o limite. Encerrar em lote pede o código de quem pediu e de quem aprova. Quem pediu não aprova o próprio pedido: outra pessoa com Aprovar confirma. O pedido retido vale por **7 dias**; depois aparece como **Expirado** e precisa ser pedido de novo.
- O canal pode recusar (por exemplo, com uma venda em andamento): o motivo aparece no anúncio e nada é repetido sozinho.
- Enquanto o canal não confirma, a linha mostra "Pausando no canal…" (ou "Reativando", "Encerrando"). No celular estreito, as ações ficam no menu **Ações**.
- Com a conta parada, o pedido fica **Aguardando a conta** e sai quando ela voltar. Com a fila da conta cheia (ou a conta desconectada), o pedido é recusado na hora com o motivo e nada fica a caminho: tente de novo depois.
- Reativar confere o preço mínimo de novo quando o pedido sai da fila: se o mínimo sumiu no meio, o anúncio continua pausado e o motivo aparece na linha.
- Dois pedidos ao mesmo tempo no mesmo anúncio: vale o primeiro; o outro recebe "O anúncio mudou desde que você abriu. Recarregue.".

Exemplo, na linha do tempo:

```
09:00  Pausar           ─► Pausado por você (o estoque continua indo, o anúncio não volta sozinho)
10:30  Entrou estoque   ─► continua Pausado por você
11:00  Reativar         ─► Ativo
18:00  Encerrar (2FA)   ─► Encerrado (definitivo; o vínculo vira histórico)
```

## Alterado no canal
O anúncio publicado pelo sistema ganha a faixa âmbar **Alterado no canal** quando alguém muda o conteúdo dele direto no painel do canal (título, descrição, fotos, ficha técnica). O sistema **nunca sobrescreve calado**: abra a ficha e escolha entre **Trazer para a ficha** ou **Reenviar a ficha**. O anúncio feito no canal (importado) não é editado por aqui: o conteúdo dele muda no próprio canal.

## Adotar anúncio importado
O anúncio que você já tinha no canal antes do sistema chega **importado**: dá para vincular, mandar estoque e preço, pausar e encerrar, mas o conteúdo (título, descrição, fotos, ficha técnica) só muda no próprio canal. **Adotar** cria a ficha desse anúncio a partir do que o canal mostra e, daí em diante, você edita o conteúdo por aqui, como o publicado pelo sistema. **Adotar não muda nada no canal**: o anúncio, as vendas, as avaliações, o vínculo, o estoque e o preço continuam como estão.

Quem pode ser adotado: o anúncio **vinculado** a um produto (o anúncio inteiro), ativo, pausado ou em revisão, sem ficha. Sem vínculo, o sistema leva a **Vincular**. Anúncio encerrado, de catálogo ou com variações ainda não é adotado. Adota quem tem a ação **Editar**; enviar alterações ao canal depois continua pedindo **Publicar e encerrar anúncio**.

- **Um anúncio**: abra o anúncio e use **Adotar anúncio**. O sistema lê o anúncio no canal pela fila (só leitura) e mostra a prévia: título, categoria, ficha técnica (marcada **Do canal**), descrição, condição e quantas fotos. Confirme com **Adotar anúncio**.
- **Vários**: marque **Sem ficha e vinculados** nos filtros, marque os anúncios e use **Adotar os selecionados**. A prévia diz quantos entram, quantos ficam fora (e por quê) e quantos estão abaixo do mínimo. Cada adoção tem teto de 50 anúncios e a conta tem teto de 200 por dia. Quando a adoção, somada às das últimas 24 horas, passa do limite de lote da conta, o lote fica **retido** até alguém com Aprovar confirmar (quem pediu não aprova o próprio; vale 7 dias). A aprovação confere de novo o teto do dia: se a conta já chegou nele, aprove depois. Lote recusado ou expirado não volta pelo **Tentar de novo**: os anúncios ficam livres para uma adoção nova. O resultado aparece em **Adoções recentes**, por exemplo "47 adotados · 2 não elegíveis · 1 com erro", com **Tentar de novo** para os que o canal não deixou ler.
- **Desfazer adoção**: enquanto a ficha não foi editada, desfazer apaga a ficha e o anúncio volta a importado, sem tocar o canal. Depois de editar, a ficha fica; para parar de editar por aqui, encerre pela ficha.
- **Fotos**: a ficha usa as fotos que já estão no canal ("Foto do canal 1 de 4"). Nenhuma imagem é baixada. Para trocar, use **Escolher fotos do produto** na ficha.
- **Abaixo do mínimo**: se o preço do sistema para o anúncio fica abaixo do mínimo (ou o produto não tem mínimo), a adoção vale, mas **Enviar alterações** fica bloqueado até corrigir o preço. O canal continua com o preço de antes.

Exemplo concreto: a dobradiça de aço inox anunciada há dois anos no canal, com 300 vendas.

```
Antes de adotar                       Depois de adotar
Anúncio importado                     Anúncio adotado (chip "Adotado")
  conteúdo: só no canal                 ficha criada com o título, a descrição,
  estoque e preço: pelo sistema         a ficha técnica e as 4 fotos do canal
                                        conteúdo: edita na ficha e envia
No canal: nada muda (mesmo anúncio, mesmas 300 vendas, mesmo preço)
```

Na linha do tempo:

```
09:00  Adotar anúncio     ─► Lendo o anúncio no canal… (fila, só leitura)
09:01  Prévia             ─► confere título, ficha técnica, fotos; Adotar anúncio
09:01  Adotado            ─► ficha em Publicado; o canal não mudou
09:10  Editou o título    ─► Enviar alterações (pede Publicar) ─► só o título vai ao canal
```

## Anúncio de catálogo
O chip **Catálogo** marca o anúncio ligado à ficha de produto do canal, que concorre pela venda na página do produto. Ele é vinculado como qualquer outro. É normal ter o anúncio comum e o de catálogo do mesmo produto: são dois anúncios ligados ao mesmo produto, e o sistema não supõe que o canal junte o estoque dos dois.

## Enviado pelo canal
O chip **Enviado pelo canal** marca o anúncio cujo estoque fica no depósito do próprio canal (no Mercado Livre, o Full). Ele pode ser vinculado, para o pedido e o custo, mas **nunca recebe estoque do sistema**. Se o canal mudar a logística do anúncio, a próxima releitura atualiza o chip.

Quando o canal controla o estoque do anúncio por origem (depósito), a linha mostra **Estoque controlado por origem no canal**. Por enquanto é só informação: o envio de estoque leva isso em conta numa próxima etapa.

## Vínculo: qual produto é vendido em cada anúncio
O **vínculo** liga o anúncio (ou cada variação dele) a um produto do seu cadastro. Só o vínculo **confirmado** vale: é ele que, nas próximas etapas, baixa o estoque, envia estoque e preço ao canal e reconhece o pedido. Sugestão não vale para nada até você confirmar.

Exemplo: o anúncio "Kit 6 copos" com SKU `COPO-01` vende uma caixa com 6 copos do produto `COPO-01`. O vínculo fica assim:

```
Anúncio "Kit 6 copos" (SKU COPO-01)
└── Produto COPO-01 · Quantidade por unidade vendida: 6
    → cada venda de 1 kit baixa 6 copos do estoque
```

- **Quantidade por unidade vendida**: se o anúncio vende uma caixa com 6, informe 6. Sempre um número inteiro, a partir de 1.
- Anúncio com variações (cor, tamanho) é vinculado **por variação**: abra a seta e vincule cada linha.
- Produto que é **kit** ganha o chip "Kit", e o painel mostra quanto de cada componente a venda vai baixar.
- Anúncio **Enviado pelo canal** (o canal guarda e envia o produto) pode ser vinculado, mas nunca recebe estoque do sistema.
- A busca aceita também o código do produto vinculado.

## Aba Sem vínculo
Anúncios sem vínculo e sem sugestão. Quando há dado de venda, vêm primeiro os que mais venderam nos últimos 30 dias, com a quantidade vendida na linha, e o topo mostra o peso: "21 anúncios sem vínculo respondem por 34% das suas vendas". Sem dado de venda, a ordem é alfabética e a frase não aparece.
- **Vincular** abre o painel: busque o produto por código, nome ou código de barras, informe a quantidade por unidade vendida e confirme com **Vincular**.
- Produto que ainda não tem anúncio vinculado ganha **Copiar o código para o SKU do anúncio**: cole o código no campo SKU do anúncio, no canal. Na próxima importação o sistema sugere o vínculo sozinho.

## Aba Sugestão de vínculo
A cada importação o sistema sugere o produto de cada anúncio, nesta ordem:
1. **SKU igual**: o SKU do anúncio é igual ao código de um, e só um, produto ativo.
2. **Código de barras igual**: o código de barras do anúncio é o de um, e só um, produto ativo.
3. **Quase igual: confira**: o SKU e o código só diferem em maiúsculas, minúsculas ou espaços (por exemplo, `mesa 01` e `MESA01`).

**Vincular sugestões** abre a prévia: as sugestões exatas (SKU igual e código de barras igual) já vêm marcadas; as "Quase igual: confira" vêm desmarcadas, com os dois códigos lado a lado, e "Marcar todas" não as inclui. Linha com conflito (por exemplo, produto inativo) vem sem caixa e nunca entra no lote. O botão diz quantos vão ser vinculados ("Vincular 87 anúncios"). Depois, o resultado aparece na hora, com os que não puderam ser vinculados e o motivo, e **Desfazer** volta o lote inteiro para sugestão por 10 minutos.

## Quase igual: confira
É a sugestão em que o SKU do anúncio e o código do produto são o mesmo texto escrito de outro jeito (maiúsculas, minúsculas ou espaços). Como pode ser coincidência, ela nunca vem marcada: confira os dois códigos e marque à mão.

## Aba Vinculados
Anúncios com vínculo confirmado. **Trocar vínculo** muda o produto ou a quantidade; **Desvincular** devolve o anúncio para Sem vínculo. As duas ficam na auditoria. Se outra pessoa mudou o mesmo vínculo antes, o sistema avisa para recarregar.

## Aba Com erro
Vínculo confirmado que deixou de valer. Enquanto o erro não é resolvido, o vínculo não vale para estoque, preço nem pedido.
- "Produto vinculado está inativo": o produto foi desativado. Use **Trocar vínculo** ou reative o produto: a pendência fecha sozinha.
- "O anúncio mudou no canal e não bate com o vínculo": uma variação saiu do canal, ou o anúncio ganhou ou perdeu variações. Use **Conferir vínculo** e **Desvincular**; depois, vincule a linha certa. Trocar o produto não resolve, porque o vínculo antigo não é reaproveitado.

## Aba A publicar
As **fichas do anúncio** desta conta: o que o sistema vai publicar no canal, cada uma com a situação (Rascunho, Pronta para publicar e as da publicação) e quantas pendências tem.
- **Novo anúncio** começa uma ficha a partir de um produto. No cadastro do produto, o mesmo caminho é **Publicar este produto**.
- **Publicar vários** escolhe muitos produtos de uma vez (por categoria, marca, "sem anúncio nesta conta"), cria as fichas, mostra numa grade o que falta e publica as prontas com teto por envio e por dia. Veja a ajuda de **Publicar vários**.
- Lote de publicação **retido para conferência** aparece aqui para quem tem **Aprovar**, com a prévia que quem pediu viu e a de agora.
- Clique na ficha para abrir, completar, ver o que falta e publicar. Depois de publicar, a ficha mostra o andamento: faixa âmbar em **Conferindo no canal**, vermelha em **Reprovado pelo canal** e **Não publicado: erro**.
- O anúncio criado pelo sistema já chega vinculado ao produto (vínculo de origem "Publicado").
- O botão só aparece quando o canal da conta já publica anúncio pelo sistema. Antes disso, continue criando o anúncio no canal: ele chega aqui pela importação.
- Sem ficha, a aba mostra "Nenhum anúncio a publicar. Escolha um produto para começar." com **Escolher produto**.

## Vincular pela planilha
1. **Exportar vínculos** baixa uma planilha com uma linha por anúncio ou variação: conta, código e título do anúncio, variação, SKU, código do produto vinculado, quantidade por unidade vendida e situação. A sugestão vem numa coluna à parte, "Produto sugerido (confira e copie)".
2. Preencha só **Código do produto** e **Quantidade por unidade vendida**. Não use fórmula: linha com fórmula é recusada.
3. Envie a planilha (.xlsx, até 2 MB e 2.000 linhas). A prévia mostra quantas linhas vinculam, quantas trocam, quantas não mudam e cada linha com erro e o motivo. **Nada é gravado antes de "Vincular N anúncios"**.
4. Confirmado, vale como um lote, com **Desfazer** por 10 minutos.
5. Se alguém mudar um vínculo depois da prévia, nada é gravado: aparece "Algum vínculo mudou depois da prévia" e **Refazer a prévia** confere a mesma planilha de novo. O mesmo vale para o lote de sugestões, que recarrega a lista.
6. **Desfazer** devolve o vínculo ao produto de antes; se esse produto estiver inativo, o vínculo volta "Com erro" e não vale até você trocá-lo.

A planilha também serve para levar os vínculos de uma conta desconectada para a conta nova.

## Conta em leitura e celular
- Conta pausada, com o acesso vencido, desconectada ou com o canal não liberado deixa os vínculos só para consulta, com o motivo na tela.
- No celular, as linhas viram cartões e dá para vincular um anúncio por vez. Vincular em lote e pela planilha ficam "Disponível no computador".

## Perguntas frequentes
**Criei um anúncio no canal e ele não apareceu.** O anúncio criado no canal chega pela importação. Use "Importar anúncios de novo" ou espere a importação do dia. Se ainda não aparecer, confira se o anúncio está ativo e se é da mesma conta que você conectou.

**Por que não vejo a foto?** Por segurança, o sistema não carrega imagem de fora. A foto fica no canal: use "Abrir no canal" para ver o anúncio inteiro.

**Por que a quantidade e o preço são diferentes dos meus?** Aqui aparece o que o canal informou. Enviar estoque e preço para o canal é outra etapa, que só liga depois da conferência.

**A importação parou e o sistema falou de limite.** Há um limite técnico de anúncios por conta. Fale com o suporte para ajustar.

**Apareceu "Não foi possível carregar os vínculos".** Use "Tentar de novo". Se continuar, veja a Saúde da integração.

**A sugestão está errada.** Sugestão não vale para nada até você confirmar. Vincule à mão o produto certo, ou corrija o SKU do anúncio no canal: na próxima importação a sugestão é refeita.

**Adotei e o anúncio mudou no canal?** Não. Adotar só cria a ficha aqui; nada vai ao canal até alguém com Publicar enviar alterações.

**Por que um anúncio ficou "Não adotado"?** O motivo aparece no resultado: por exemplo, "o canal não deixou ler este anúncio" ou "o canal não respondeu". Use **Tentar de novo** no lote.

**Dois anúncios podem ter o mesmo produto?** Sim. É comum ter o anúncio comum e o de catálogo do mesmo produto.
