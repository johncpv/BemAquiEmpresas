---
titulo: Canais de venda — Pedidos do canal
rota: /app/canais/pedidos
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra os pedidos que chegaram do canal de venda e o que aconteceu com cada um aqui. O **Pedido do canal** é o pedido como veio do marketplace; com tudo certo, ele vira um pedido de venda pago, com o estoque reservado na hora.

## Como usar
- A lista só recebe pedidos com **Importar pedidos** ligada na conta (Canais de venda → Contas → a conta → Parâmetros). A chave nasce desligada.
- Cada linha mostra o número do pedido no canal, a data, a situação lá (por exemplo, "Pago", com **Pago no canal**), o valor e a situação da importação, sempre com ícone e texto:
  - **Importado**: virou pedido de venda. Use **Abrir o pedido**.
  - **Cancelado no canal**: o pedido foi cancelado no canal antes de virar pedido de venda. Fica só o espelho; a reserva que ele segurava foi liberada e as pendências fecharam.
  - **Importado** com o pedido de venda **Cancelado**: o canal cancelou depois. Sem nota autorizada e antes do envio, o sistema cancela o pedido de venda sozinho, libera a reserva, estorna a venda (o estoque volta) e cancela o título contra o canal sem baixa. Nenhum dinheiro é movimentado: o reembolso ao comprador é do canal.
  - **Importado, cancelado no canal**: o canal cancelou, mas o pedido de venda já tem **nota autorizada**. Nada muda sozinho: nasce a tarefa **Cancelar ou devolver a nota** em Canais de venda → Ocorrências, para quem cuida do fiscal.
  - **Importado, cancelado no canal** depois do envio (ou devolvido): a venda continua de pé até alguém usar **Confirmar cancelamento** na tarefa **Confirmar cancelamento / receber a devolução**, em Ocorrências. O estoque e o título só mudam com a confirmação.
  - **Só no espelho: Recusado: {motivo}**: a resposta do canal não fecha (por exemplo, total zero ou valor acima do limite). Fica só o número, a situação e o valor, sem itens nem comprador. Não adianta tentar de novo: resolva no canal.
  - **Só no espelho: Recusado pelo pedido de venda: {motivo}**: o pedido de venda não aceitou o pedido (por exemplo, produto inativo). Resolva o motivo e use **Tentar de novo**.
  - **Aguardando vínculo**: uma linha é de anúncio sem vínculo com produto. O pedido ainda não virou pedido de venda; as linhas vinculadas já seguram o estoque. Use **Vincular agora** (ou **Usar produto genérico**, quando ligado) em Pendências.
  - **Só no espelho: {motivo}**: o pedido veio do canal, mas ainda não virou pedido de venda. O motivo diz o que falta. Resolva o motivo e use **Tentar de novo**.
  - **Anterior à importação**: o pedido foi criado no canal antes de a chave ser ligada. Fica só para consulta, para o estoque não ser baixado duas vezes.
  - **Não foi possível importar**: o sistema tentou várias vezes e não conseguiu. Aparece um alerta na Saúde da integração. Use **Tentar de novo**.
- Os pedidos chegam sozinhos pelos avisos do canal e por uma varredura a cada 30 minutos, que pega o que se perdeu no caminho.
- **Buscar pedido** traz um pedido pelo número que ele tem no canal, quando ele não chegou sozinho. Só relê com a conta escolhida.
- Escolha a **Conta** (quando houver mais de uma) e filtre pela **Situação da importação**.
- No celular, as linhas viram cartões, com a situação no topo.
- **Carrinho:** vários pedidos do mesmo comprador pagos juntos no canal viram um pedido só, com as linhas de todos e o frete uma vez ("Carrinho com N pedidos").
- **Enviado pelo canal:** o pedido despachado pelo centro do canal vira venda, mas não baixa o seu estoque.
- **Comprador:** na lista e no resumo aparece só o apelido mascarado, a cidade e a UF; o resto é **Dado protegido. Peça acesso a quem administra o grupo Proprietário**, mesmo para quem pode ver o dado inteiro. O dado completo fica nos blocos **Comprador** e **Entrega** da aba Canal do pedido de venda, por permissão, e cada visualização fica registrada. Com CPF ou CNPJ válido, o sistema usa o cliente que já existe com esse documento, sem mudar nada no cadastro dele, ou cria um cliente só com nome, documento e endereço. Telefone e e-mail do canal nunca são guardados. Quando o canal informa um endereço diferente do cadastro, o do pedido é o que vale para a nota.
- Sem documento válido, o pedido entra com um cadastro provisório e a pendência **Comprador sem documento**, com a saída **Completar o cadastro do comprador**.

- **Prazo de eliminação:** depois do cancelamento, da entrega ou da devolução, o sistema elimina o dado do comprador no prazo que a empresa escolheu (Configurações → Integrações → Canais de venda; padrão 90 dias). O pedido enviado e nunca dado como entregue conta como encerrado 90 dias depois do envio; o pedido parado, 180 dias depois do último movimento. Pedido com ocorrência aberta (cancelado no canal depois do pedido de venda, estorno ou tarifa mudada depois da baixa, nota bloqueada pelo produto genérico) espera a ocorrência fechar. O pedido fica com **Dados do comprador eliminados em {data}**.

## Perguntas frequentes
**O pedido foi cancelado no canal. O que o sistema fez?** Veja a aba **Ocorrências** do pedido de venda: ela mostra o que o sistema fez sozinho (por exemplo, "Cancelado pelo comprador no canal. Reserva liberada.") e o que ainda é com você.

**Cancelei o pedido de venda aqui. O canal fica sabendo?** Não. O sistema não cancela venda no canal: aparece a pendência **Cancelar no canal**, com o link do painel do canal. Depois de cancelar lá, use **Já fiz**; a próxima leitura confere.

**O pedido do canal pode ser recusado?** Não. Ele já foi vendido no canal. Quando algo impede o pedido de venda (por exemplo, anúncio sem vínculo), ele fica **Aguardando vínculo** ou **Só no espelho** com o motivo, e nada some.

**O pedido veio com cupom do canal. O valor bate?** Sim. O desconto do cupom (itens + frete − total) entra como desconto do pedido de venda, e o total fica igual ao do canal.

**Vendeu sem saldo ou abaixo do mínimo. E agora?** O pedido de venda é criado mesmo assim, com a pendência em Canais de venda → Pendências. Entrando saldo, a reserva se completa sozinha; no abaixo do mínimo, revise o preço do anúncio e use **Marcar como visto**.

**O comprador vira cliente em Cadastros?** Vira um cliente com origem no canal. Em Cadastros, ele aparece com o nome e o documento mascarados para quem não tem **Ver dados do comprador**, e não pode ser editado por essa pessoa. O cliente que já existia antes continua como sempre.

**Nenhum pedido do canal ainda.** Ligue **Importar pedidos** na conta para começar. Os pedidos novos chegam sozinhos a partir daí.

**Apareceu "Não foi possível carregar os pedidos do canal".** Tente de novo; se continuar, veja a Saúde da integração.
