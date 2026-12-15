---
titulo: Canais de venda — Saúde da integração
rota: /app/canais/saude
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Responde, em uma linha por conta, a pergunta do dono: a ligação com o canal está funcionando? Quando não está, a tela diz o que fazer. Ela só lê o que o sistema já registrou, então abre mesmo quando a fila está parada.

## Exemplo
A Loja Exemplo vende em dois canais. Numa manhã, a tela mostra:

```
Saúde da integração
├─ [✓ Tudo certo] Canal A — Loja Exemplo   Tudo funcionando.
└─ [! Atenção]    Canal B — Loja Exemplo   O acesso à conta vence em 3 dias.

Fila ............ 4 chamadas esperam; a mais antiga desde 08:12.
Falhas .......... O canal não respondeu. (2×)          [Tentar agora]
Acesso à conta .. O acesso à conta vence em 3 dias.
```

Números do dia (a Loja Exemplo no Canal A):

```
Avisos recebidos ............ 14
Recuperados pela conferência   3   (o canal não tinha conseguido entregar; já foram pedidos de novo)
```

O que aconteceu ao longo do dia, na linha do tempo:

```
08:10  o Canal B não responde ──► a chamada é tentada de novo sozinha
08:40  depois de várias tentativas, 2 chamadas param
       └─► sino: "2 chamadas falharam na conta Loja Exemplo" (um aviso só)
09:05  você clica em "Tentar agora" ──► "Tentativa feita" ──► o chip volta a "Tudo certo"
14:20  os pedidos 2000012, 2000013 e 2000014 são vendidos sem saldo
       └─► um aviso no sino para cada pedido
14:25  um e-mail só para quem edita os canais: "3 pedidos vendidos sem saldo"
       (com os números dos pedidos no canal, sem dados do comprador)
14:30  mais um pedido sem saldo ──► sino na hora; o e-mail espera a janela de 15 min
```

## O que significa cada chip
- **Tudo certo:** a conta está conectada, a fila anda e não há falha aberta.
- **Atenção:** algo pede um olhar, mas nada está parado. Por exemplo: o canal pediu para ir mais devagar, algumas chamadas falharam, o acesso à conta vence em poucos dias ou a fila está com atraso. A frase ao lado do chip diz qual é o caso.
- **Parado:** nada anda até você agir. Por exemplo: acesso vencido, conta pausada ou fila sem andar há muito tempo.
- **Canal não liberado:** o canal dessa conta ainda não está ativo para a sua empresa. A conta continua como estava; não é uma falha.

## Como usar
- **Fila:** quantas chamadas esperam, desde quando a mais antiga espera e, se o canal pediu para ir devagar, a que horas voltamos ao ritmo normal.
- **Falhas:** cada falha vem com a causa em texto simples e o próximo passo: **Reautorizar** (o acesso venceu), **Tentar agora** (o canal não respondeu) ou **Reenviar** (uma chamada parou depois de várias tentativas). Quando o problema é do lado do BemAqui, a tela só informa: suas contas continuam conectadas e nada se perde.
- **Números do dia:** quantos **avisos do canal** chegaram hoje para cada conta e, deles, quantos foram **recuperados pela conferência**. Um aviso do canal é o recado curto que o canal manda quando algo muda na sua conta lá (pedido novo, anúncio alterado). O aviso nunca é verdade sozinho: o sistema sempre confere com o canal antes de mexer em qualquer coisa. A **conferência** busca os avisos que o canal tentou mandar e não conseguiu entregar; o que ela acha é pedido de novo, então nada se perde. Ela é feita pela equipe do BemAqui uma vez para todas as empresas, a cada meia hora, e cada aviso recuperado vai só para a empresa dona da conta; um aviso que já tinha chegado não é pedido duas vezes. Por enquanto ela vem **desligada**: a equipe do BemAqui liga quando o canal confirmar como ela deve funcionar. Enquanto isso, "Recuperados pela conferência" fica em zero, e o que muda na sua conta chega pelos avisos e pela conferência automática de cada assunto (anúncios, pedidos). Sem avisos no dia, o bloco diz "Nenhum aviso recebido ainda.". No celular os números ficam um embaixo do outro.
- **Acesso à conta:** mostra se o acesso está em dia, quando vence (a contagem aparece quando faltam menos de 7 dias) e, se for o caso, que o canal está temporariamente indisponível no BemAqui.
- Sem a permissão de editar os canais, os botões não aparecem e a linha diz que é preciso pedir a quem edita.
- Falhas do dia a dia não enchem o sino: elas chegam juntas, num aviso por conta ("12 chamadas falharam na conta Loja Exemplo"), que abre esta tela.
- No celular os blocos ficam um embaixo do outro, com o chip e a frase de cada conta no topo.

## Envio de estoque
- **Estoque chega ao canal em cerca de 20 s:** o tempo do movimento de estoque até o canal receber o número, medido por conta (a cada 20 envios, 19 chegam nesse tempo ou antes). Acima do alvo (60 segundos), aparece **Envio de estoque atrasado**.
- **Corrigido pela conferência:** a conferência achou no canal um número diferente do publicado e corrigiu. Exemplo: "Corrigido pela conferência: o canal tinha 12, foi para 8." Não pede ação; se acontecer muito, alguém está mudando o estoque direto no canal ou outro sistema ainda atualiza a conta.
- **N envios de estoque retidos: confira antes de publicar:** o sistema segurou envios que mudariam demais de uma vez. Quem aprova recebe um aviso no sino e confere em **Retidos**.
- **Quantidade fora da forma:** o canal devolveu para um anúncio um número que não é inteiro ou é negativo. O anúncio não é corrigido nessa rodada; a próxima conferência tenta de novo.
- Enquanto a importação de pedidos estiver com falha, o estoque só **baixa** no canal: subir poderia devolver uma unidade que já foi vendida lá. O anúncio mostra "Aguardando importar os pedidos".

## Envio de preço
- **N anúncios abaixo do mínimo:** o preço da tabela ficou abaixo do mínimo e o canal não foi chamado. Ação: **Ver tabela de preço**.
- **N anúncios sem preço mínimo:** o produto não tem mínimo cadastrado e o preço não é publicado. Ação: **Definir o mínimo** (Precificação).
- **Sem preço na tabela:** o produto não tem preço na tabela da conta nem na padrão.
- **N preços retidos: confira antes de publicar:** quedas maiores que o limite esperam quem aprova em **Retidos**.
- **A tabela de preço desta conta foi desativada ou saiu da vigência: escolha outra.** O envio de preço da conta foi desligado sozinho.
- **Preço fora da forma:** o canal devolveu um preço negativo, com mais de duas casas ou absurdo. O valor é descartado e vale o que o sistema enviou.
- **N anúncios com o preço no canal abaixo do mínimo:** o preço que está no canal (o publicado ou o lido) ficou abaixo do mínimo, por exemplo porque o mínimo subiu de R$ 25,00 para R$ 30,00 e o anúncio está a R$ 28,00. Aparece mesmo com **Enviar preço** desligada. Ação: ajuste a tabela da conta ou o anúncio.
- **N anúncios com o preço recusado pelo canal** (informativo): o canal não aceitou o preço. O sistema tenta de novo depois de 24 h, ou na hora com **Reenviar preço** no anúncio.
- Conflito do canal (outra mudança no anúncio ao mesmo tempo) não vira alerta: o envio tenta de novo sozinho.

## Por que chega e-mail
Dois avisos não podem esperar você abrir o sistema: **Vendido sem saldo** e **Prazo de despacho vencendo**. Além do sino, eles saem por e-mail para quem edita os canais de venda, agrupados ("3 pedidos vendidos sem saldo"), no máximo um e-mail por conta e por tipo a cada 15 minutos. O e-mail traz o número do pedido no canal, o que fazer e o link para esta tela, e nunca traz dados do comprador. Para desligar um deles, abra a conta e use **Avisos por e-mail**, nos parâmetros.

## Perguntas frequentes
**Por que a conta está em "Atenção" se está tudo conectado?** A frase ao lado do chip diz o motivo. Em geral é passageiro: o canal pediu para esperar ou uma chamada falhou e vai ser tentada de novo.

**O canal está "temporariamente indisponível no BemAqui". O que eu faço?** Nada. Não é um problema da sua conta: ela continua conectada e nada se perde. Quando o canal voltar a aceitar o BemAqui, tudo segue sozinho.

**Apareceu "Os avisos deste canal ainda não estão ligados no BemAqui". E agora?** Nada a fazer do seu lado. A equipe do BemAqui ainda não cadastrou os endereços de onde o canal manda os avisos, e o sistema só aceita aviso que vem desses endereços (é uma proteção contra aviso falso). Enquanto isso, o que muda na sua conta chega pela conferência automática de cada assunto (anúncios, pedidos), só que com um pouco mais de demora. A frase some sozinha quando os avisos forem ligados. Ela é só informação: não muda o chip da conta.

**O que é "Ver o que foi recuperado"?** Pode aparecer em Falhas quando a conferência trouxe avisos que o canal não tinha conseguido entregar. Hoje o mais comum é ver só o número em "Recuperados pela conferência", em Números do dia. Não é um erro seu: o sistema já pediu de novo o que mudou. O botão abre a aba **Avisos** da conta, onde os avisos recuperados aparecem com o assunto e o número. Qualquer pessoa que vê os canais de venda pode abrir.

**Por que não vejo o botão "Tentar agora"?** Só quem tem a permissão de editar os canais de venda pode usá-lo.
