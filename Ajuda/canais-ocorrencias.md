---
titulo: Canais de venda — Ocorrências
rota: /app/canais/ocorrencias
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Junta o que aconteceu no canal **depois da venda**: reclamação, devolução, mediação, estorno e cancelamento de parte do pedido. Junta também as tarefas dos pedidos cancelados no canal que o sistema não resolve sozinho, como **Cancelar ou devolver a nota**. Cada linha mostra o tipo, a situação, o prazo, o valor e a saída.

## Exemplo
A Loja Exemplo abre a tela numa manhã e vê:

```
Ocorrências (Abertas)
├─ [Atrasada]   Pedido 2000010   Reclamação            Responder até 08/12 às 18h
│     Motivo no canal: Produto não recebido   → Responder no Mercado Livre (abre em outra aba) · Já fiz
├─ [Vence hoje] Pedido 2000011   Cancelar ou devolver a nota
│     Dá para cancelar até 09/12 às 10h32. Depois disso, só com nota de devolução.
│                                          → Cancelar a nota · Marcar como resolvida
└─              Pedido 2000012   Devolução            Andamento: Mercadoria a caminho
      A entrada no estoque é feita em "Registrar a devolução", com a sua confirmação
                                           → Registrar a devolução · Marcar como recebida
```

Linha do tempo do pedido 2000011:

```
08/12 10:32  nota autorizada
09/12 08:00  o comprador cancela no canal → o sistema relê o pedido: tem nota, então nada muda sozinho
09/12 08:00  nasce a tarefa "Cancelar ou devolver a nota" (só para quem cuida do fiscal)
09/12 09:15  você cancela a nota no Fiscal → a tarefa fecha e o pedido de venda é cancelado na próxima leitura
```

## Como usar
- Use os filtros **Abertas**, **Aguardando você** e **Resolvidas**.
- O prazo aparece em destaque: faixa vermelha com **Atrasada**, âmbar com **Vence hoje**, sempre com o texto.
- **Reclamação** e **Mediação**: responda no painel do canal com **Responder no {canal} (abre em outra aba)** e volte para marcar **Já fiz**. O sistema não responde pelo lojista.
- **Devolução** aprovada no canal: nasce a tarefa **Receber a devolução**. Quando o produto chegar, use **Registrar a devolução**: ela abre a devolução do pedido com as linhas já marcadas; você escolhe o que volta ao estoque e confirma com **Dar entrada**. Concluída a devolução, a tarefa fecha sozinha com o seu nome. **Marcar como recebida** fica para quando não há mercadoria a dar entrada. Nada entra no estoque sozinho. Se o pedido também tem a tarefa **Confirmar cancelamento / receber a devolução**, a entrada vem pelo estorno ao confirmar: não faça o ajuste, para não contar duas vezes.
- **Mercado Livre**: o sistema relê as reclamações, devoluções e mediações dos pedidos pagos nos últimos 60 dias, de tempos em tempos (algumas horas), e as que estão abertas até fecharem. O motivo e o andamento aparecem em português (por exemplo, **Produto não recebido**, **Mercadoria a caminho**, **Mercadoria recebida pelo Mercado Livre**); o prazo é o que o canal dá para responder. A reclamação do Mercado Livre não informa o valor em disputa: a linha fica sem valor e o dinheiro aparece no repasse. Tipo ou situação que o sistema ainda não conhece entra como reclamação aberta, com o motivo **Outro motivo** e um aviso na Saúde da integração: confira no canal.
- **Estorno** e valores devolvidos: nenhum lançamento nasce aqui. O efeito no dinheiro aparece no próximo repasse.
- **Cancelar ou devolver a nota**: o canal cancelou o pedido depois da nota autorizada. A tarefa mostra até quando dá para cancelar a nota, com o prazo do Fiscal. Dentro do prazo, **Cancelar a nota**; vencido, **Emitir nota de devolução**. As duas levam ao Fiscal. Só quem cuida do fiscal vê e conclui esta tarefa; os outros veem "Há uma nota a cancelar ou devolver: avise quem cuida do fiscal".
- **Confirmar cancelamento / receber a devolução**: o canal cancelou o pedido depois do envio, ou o comprador devolveu. A venda continua de pé até você confirmar. Quando a devolução chegar (ou depois de conferir que ela não volta), use **Confirmar cancelamento**: o pedido de venda é cancelado, a venda é estornada em seu nome, a mercadoria volta ao estoque pelo estorno (uma vez só) e o título contra o canal é cancelado sem baixa. Pede permissão de editar os Canais e de cancelar pedidos de venda. Com nota autorizada, cancele ou devolva a nota no Fiscal antes.
- **Cancelamento parcial no canal**: o canal cancelou só um item ou um pedido do carrinho. O pedido de venda não é editado; decida o que fazer e use **Marcar como resolvida**.
- **Cancelar no canal**: o pedido de venda foi cancelado aqui e o canal ainda mostra o pedido ativo. Cancele no painel do canal e use **Já fiz**; a próxima leitura confere e fecha, ou reabre se o canal não mostrar o cancelamento.
- Concluir uma tarefa grava quem e quando. Não movimenta estoque, não emite nem cancela nota.
- Concluída a tarefa, o próximo passo é **Ver repasses** (quando há valor) ou **Voltar para a fila**; depois de **Confirmar cancelamento**, **Ver o pedido**.
- A lista vem com o prazo de resposta mais perto primeiro (o atrasado no topo) e depois a mais recente.
- No celular, as linhas viram cartões, com o prazo e a situação no topo.

## O que o sistema faz sozinho
- Pedido cancelado no canal **antes da nota e antes do envio** (até a separação): cancela o pedido de venda, libera a reserva, estorna a venda (o estoque volta) e cancela o título contra o canal sem baixa. Nenhum dinheiro é movimentado.
- Pedido cancelado no canal **depois do envio**, ou devolvido: só solta o que ainda estava reservado e abre a tarefa **Confirmar cancelamento / receber a devolução**. O estoque e o título não mudam até você confirmar.
- Só isso. Cancelar nota, emitir nota de devolução, registrar a devolução e dar entrada no estoque, estornar a baixa de um título e lançar reembolso são sempre de uma pessoa.

## Perguntas frequentes
**Fiz o ajuste de estoque da devolução antes desta mudança. Registro a devolução também?** Não: a mercadoria já entrou. Use **Marcar como recebida** para fechar a tarefa.

**Não vejo o que o comprador escreveu.** O sistema guarda só o motivo em código e mostra o nome dele (por exemplo, **Produto diferente ou com defeito**). O texto do comprador, a conversa e os anexos ficam no canal: use **Responder no {canal}** para ler e responder.

**A reclamação apareceu horas depois de aberta no canal.** O canal não avisa reclamação na hora: o sistema confere de tempos em tempos. Para não perder prazo, as que estão perto do prazo de resposta avisam quem responde.

**Apareceu "Nenhuma ocorrência aberta."** Tudo certo: nada pede ação agora. **Ver pedidos do canal** abre a lista de pedidos.

**Apareceu "Não foi possível carregar as ocorrências".** Use **Tentar de novo**; se continuar, veja a Saúde da integração.
