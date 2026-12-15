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
- **Número do canal:** quando o canal tem sigla, o número aparece com ela, como o lojista vê no painel do canal (por exemplo, **ML 2000012345678** no Mercado Livre). No carrinho, o número é o do pacote do canal.
- **Abrir no {canal}** (na aba Canal do pedido de venda, por exemplo **Abrir no Mercado Livre**) abre o pedido no painel do canal, em outra aba. A aba também mostra o **Envio**: a modalidade do frete, como **Mercado Envios (agência)**, **Mercado Envios Coleta**, **Mercado Envios Flex** ou **Mercado Envios Full** (enviado pelo canal).
- **Frete:** quando o comprador paga em mais de um pagamento, o frete conta uma vez só (o maior dos pagamentos aprovados). Pagamento em outra moeda não conta e gera aviso na Saúde da integração.
- **Situação que o sistema não conhece:** quando o canal informa uma situação nova, o pedido entra como não pago, até a situação ser conhecida, e aparece um aviso na Saúde da integração.
- **Buscar pedido** traz um pedido pelo número que ele tem no canal, quando ele não chegou sozinho. Só relê com a conta escolhida.
- Escolha a **Conta** (quando houver mais de uma) e filtre pela **Situação da importação**.
- No celular, as linhas viram cartões, com a situação no topo.
- **Carrinho:** vários pedidos do mesmo comprador pagos juntos no canal viram um pedido só, com as linhas de todos e o frete uma vez ("Carrinho com N pedidos").
- **Enviado pelo canal:** o pedido despachado pelo centro do canal vira venda, mas não baixa o seu estoque.
- **Comprador:** na lista e no resumo aparece só o apelido mascarado, a cidade e a UF; o resto é **Dado protegido. Peça acesso a quem administra o grupo Proprietário**, mesmo para quem pode ver o dado inteiro. O dado completo fica nos blocos **Comprador** e **Entrega** da aba Canal do pedido de venda, por permissão, e cada visualização fica registrada. Com CPF ou CNPJ válido, o sistema usa o cliente que já existe com esse documento, sem mudar nada no cadastro dele, ou cria um cliente só com nome, documento e endereço. Telefone e e-mail do canal nunca são guardados. Quando o canal informa um endereço diferente do cadastro, o do pedido é o que vale para a nota.
- Sem documento válido, o pedido entra com um cadastro provisório e a pendência **Comprador sem documento**, com a saída **Completar o cadastro do comprador**.

- **Prazo de eliminação:** depois do cancelamento, da entrega ou da devolução, o sistema elimina o dado do comprador no prazo que a empresa escolheu (Configurações → Integrações → Canais de venda; padrão 90 dias). O pedido enviado e nunca dado como entregue conta como encerrado 90 dias depois do envio; o pedido parado, 180 dias depois do último movimento. Pedido com ocorrência aberta (cancelado no canal depois do pedido de venda, estorno ou tarifa mudada depois da baixa, nota bloqueada pelo produto genérico) espera a ocorrência fechar. O pedido fica com **Dados do comprador eliminados em {data}**.

## De onde vêm as tarifas
O bloco **Tarifas do canal** do pedido mostra o que o canal cobra, sempre lido no canal (o sistema nunca calcula tarifa por percentual):

- **Comissão:** a tarifa de venda de cada linha do pedido, informada pelo canal no próprio pedido. No Mercado Livre, a parte fixa vem dentro da comissão.
- **Frete do vendedor:** o que você paga do envio, informado pelo canal no envio. Desconto ou bonificação de frete dada pelo canal aparece como **crédito**, separado, sem sumir dentro do custo.
- **Outras tarifas:** tipo que o sistema ainda não conhece. Entra separado (nunca somado à comissão) e gera um aviso na Saúde da integração.
- No **carrinho**, as tarifas de cada pedido do carrinho entram no mesmo pedido, ligadas à linha certa, e o frete do envio único entra uma vez.

A origem aparece ao lado: **informada pelo canal** (lida no pedido e no envio) ou **trazida pelo repasse** (as finais, do relatório de repasses). A data prevista do repasse é a que o canal informa no pagamento; quando ele não informa, vale o prazo da conta do canal. Quando o canal não responde ou a leitura não fecha com o pedido de venda, o pedido fica com **Tarifas a confirmar** e o título nasce com tarifa zero, até a próxima leitura.

## Etapas e nota fiscal
- Acima da lista ficam as **etapas** do trabalho, cada uma com quantos pedidos tem: **A separar**, **Emitir nota**, **Aguardando o canal aceitar a nota** e **Imprimir etiqueta**. Os pedidos de cada etapa vêm pelo prazo de despacho ("Despachar até"), o mais urgente primeiro. **Todos** volta à lista completa.
- Quando o pedido entra em **Emitir nota** depende do parâmetro **Emitir a nota a partir de** da conta: **pago no canal** (o padrão) ou **separado**.
- Em **Emitir nota**, marque os pedidos (ou nenhum, para todos os da página) e use **Emitir todas (N)**. Antes de emitir, o sistema mostra a **prévia**: quantas notas vão sair, o valor total e, separadas, as que não vão, cada uma com o motivo e o que fazer (por exemplo, "Separe o pedido antes de emitir a nota", "Troque o produto genérico pelo real antes de emitir a nota" ou o que falta no cadastro). Nada é emitido na prévia.
- A confirmação é uma só para o conjunto e diz o efeito: as notas são emitidas e não podem ser desfeitas, só canceladas dentro do prazo da SEFAZ. O botão repete o número: **Emitir N notas**. Até 50 pedidos de cada vez.
- No fim, cada nota tem o seu resultado (emitida, em processamento, rejeitada ou não tentada). Se o emissor ou a SEFAZ não responder, a emissão **para** e as que faltam continuam na lista; a que ficou sem resposta é conferida sozinha, sem nova numeração.
- Emitir notas exige poder emitir no Fiscal, além de ver os Canais de venda. Sem isso, o botão não aparece. No celular, **Emitir todas** fica no computador.
- **Pedido de marketplace leva o intermediador** na nota (exigência da SEFAZ): o CNPJ do canal, informado em Contas → a conta → Parâmetros, e a identificação da sua conta no canal. Sem o CNPJ, a nota não sai por aqui.
- Autorizada a nota de produção, ela vai **sozinha** ao canal. Enquanto o canal não confirma, o pedido fica em **Aguardando o canal aceitar a nota**. Se o canal recusar, o pedido ganha a pendência **Nota não entregue ao canal** e, na aba Canal do pedido de venda, **Reenviar nota**. Nota de homologação nunca é enviada. Canal que ainda não recebe a nota por aqui fica como **Não precisa enviar**.
- **Nota emitida fora do sistema**: na aba Canal do pedido de venda, **Enviar o XML da nota** confere o XML (assinatura, CNPJ da empresa, chave, produção e autorização) e o compara com o pedido; aceito, ele segue ao canal como a nota emitida aqui. O pedido com **Nota bloqueada** pelo produto genérico tem, na pendência, a ação **Enviar o XML da nota**. Se o sistema também autorizar uma nota para ele, abre **Nota do sistema a cancelar** (e o alerta na Saúde da integração): cancele a do sistema no Fiscal e marque como visto. Pedido cancelado no canal, ou com o pedido de venda cancelado, não leva a nota ao canal.
- Nota cancelada depois de enviada abre o alerta **A nota foi cancelada: confira o pedido no canal**. O sistema não retira nada do canal sozinho; confira lá e use **Já fiz**.
- Depois de **Nota aceita pelo canal**, o próximo passo é **Imprimir etiqueta**.

## Quando a nota não chega ao canal
No Mercado Livre, a nota vai para o **envio** do pedido, e só quando o envio está esperando a nota. Exemplo: pedido pago às 10h, nota autorizada às 10h05; às 10h06 o sistema relê o pedido e o envio, vê que o envio espera a nota, envia o XML e o pedido passa a **Nota aceita pelo canal**.

```
Nota autorizada ──► relê o pedido e o envio ──► envio espera a nota? ──sim──► envia o XML ──► aceita
                                                  │
                                                  ├─ em preparação ──► espera 1 hora e tenta de novo (até 48 vezes)
                                                  ├─ já saiu, entregue, cancelado ou Full ──► Não precisa enviar
                                                  ├─ nota recusada ──► envia a nota corrigida ──► aguardando o canal
                                                  ├─ situação que o sistema não conhece ──► avisa na Saúde e espera (até 48 vezes)
                                                  └─ já tem nota ──► confere: é a mesma? aceita : "o envio já tem outra nota"
```

- **O envio ainda não aceita nota** (pagamento ou envio em preparação no canal): não é falha. O sistema espera e tenta de novo sozinho; depois de 48 horas, o pedido fica com **Nota não entregue ao canal** e **Reenviar nota**.
- **Recusada pelo canal**: o motivo aparece no pedido, em texto fixo (arquivo inválido, emitente diferente do vendedor da conta, valor ou destinatário diferente do pedido). Corrija e use **Reenviar nota**. O motivo que o sistema não conhece aparece como "O canal recusou a nota", e o código vai para a Saúde da integração, agrupado por causa.
- **Acesso vencido**: a conta pede **Reautorizar**; a nota segue na fila e vai depois.
- **Pedido com mais de um envio**: a nota não vai pelo sistema. Use **Enviar a nota no Mercado Livre (abre em outra aba)** na pendência e, depois de enviar lá, **Já fiz**: o pedido conta como aceito e segue para a etiqueta. O **Já fiz** desta pendência pede a permissão de emitir notas no Fiscal; se a nota foi cancelada nesse meio tempo, ele não fecha a pendência.
- **O canal responde que o envio já tem nota**: o sistema só dá a nota por aceita depois de conferir no canal que é a mesma nota (mesma chave). Nota recusada no canal nunca volta como aceita: corrija no Fiscal e use **Reenviar nota**; a nota corrigida vai para o envio e fica aguardando o canal.
- **Situação que o sistema não conhece** (logística ou situação nova do envio): a nota não é dada como "não precisa". O aviso vai para a Saúde da integração e o sistema espera e tenta de novo, como no envio em preparação.
- **Pedido do Full**: o canal despacha e emite; o sistema não envia nota.
- **Aguardando o canal aceitar a nota por mais de 2 horas**: abre o alerta **O canal ainda não aceitou a nota** e o sistema relê o pedido. Ele **nunca reenvia sozinho**: confira no canal e, se for o caso, use **Reenviar nota** (o prazo de 2 horas volta a contar da nova entrega, e o alerta fecha quando a nota é entregue, falha ou é cancelada).
- Se a conexão cair no meio do envio, a próxima tentativa **confere no canal** antes de mandar de novo: a nota não vai em dobro.
- **Limite de homologação:** "nota aceita pelo canal" foi provada com respostas montadas; de ponta a ponta, só com a primeira nota real acompanhada na implantação. Nota de homologação nunca é enviada ao canal, nem para conta de teste. Enquanto o envio da nota ao Mercado Livre não for ligado (a confirmar com o cadastro do aplicativo), a nota fica **Não precisa enviar** e você a envia no próprio canal.

## Perguntas frequentes
**O pedido foi cancelado no canal. O que o sistema fez?** Veja a aba **Ocorrências** do pedido de venda: ela mostra o que o sistema fez sozinho (por exemplo, "Cancelado pelo comprador no canal. Reserva liberada.") e o que ainda é com você.

**Cancelei o pedido de venda aqui. O canal fica sabendo?** Não. O sistema não cancela venda no canal: aparece a pendência **Cancelar no canal**, com o link do painel do canal. Depois de cancelar lá, use **Já fiz**; a próxima leitura confere.

**O pedido do canal pode ser recusado?** Não. Ele já foi vendido no canal. Quando algo impede o pedido de venda (por exemplo, anúncio sem vínculo), ele fica **Aguardando vínculo** ou **Só no espelho** com o motivo, e nada some.

**O pedido veio com cupom do canal. O valor bate?** Sim. O desconto do cupom (itens + frete − total) entra como desconto do pedido de venda, e o total fica igual ao do canal. No Mercado Livre, o pedido não diz quem paga o cupom: o sistema lança o cupom como desconto (a receita fica menor) e avisa na Saúde da integração; se o cupom for do canal, o repasse corrige.

**O canal devolveu parte do pedido ou o comprador estornou o pagamento.** O pedido segue pago e ganha a ocorrência **Cancelamento parcial no canal** (com o valor devolvido) ou **Estorno**. O pedido de venda não é editado: decida o que fazer em Ocorrências. O efeito no dinheiro aparece no próximo repasse.

**O canal não mandou os dados de faturamento do comprador.** O pedido entra mesmo assim, com a pendência **Comprador sem documento** e um alerta na Saúde da integração. O sistema tenta ler de novo algumas vezes, de hora em hora; se não vier, complete o cadastro do comprador.

**Vendeu sem saldo ou abaixo do mínimo. E agora?** O pedido de venda é criado mesmo assim, com a pendência em Canais de venda → Pendências. Entrando saldo, a reserva se completa sozinha; no abaixo do mínimo, revise o preço do anúncio e use **Marcar como visto**.

**O comprador vira cliente em Cadastros?** Vira um cliente com origem no canal. Em Cadastros, ele aparece com o nome e o documento mascarados para quem não tem **Ver dados do comprador**, e não pode ser editado por essa pessoa. O cliente que já existia antes continua como sempre.

**Nenhum pedido do canal ainda.** Ligue **Importar pedidos** na conta para começar. Os pedidos novos chegam sozinhos a partir daí.

**O pedido está em "Emitir nota", mas a prévia diz "Separe o pedido antes de emitir a nota".** A nota de venda só sai do pedido separado. Separe o pedido no Vendas e emita de novo, ou mude **Emitir a nota a partir de** para **separado** na conta.

**"Pedido de marketplace sem o intermediador".** Informe o CNPJ do intermediador nos Parâmetros da conta do canal. Confira o CNPJ com o canal ou com a sua contadora.

**"Troque o produto genérico pelo real antes de emitir a nota."** O pedido tem uma linha com o produto genérico. A nota com ele não sai; até existir a troca, use **Nota informada por fora** no pedido de venda.

**"O pedido foi cancelado no canal: a nota não é emitida."** O pedido foi cancelado ou devolvido no canal, mesmo que depois da prévia. A nota não sai; cancele o pedido de venda.

**Apareceu "Não foi possível carregar os pedidos do canal".** Tente de novo; se continuar, veja a Saúde da integração.
