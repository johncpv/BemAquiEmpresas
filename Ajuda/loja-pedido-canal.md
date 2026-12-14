---
titulo: Pedido: canal
rota: /app/loja/pedidos/$id
aba: canal
padrao: false
modulo: marketplaces
---

## Para que serve
Mostra o resumo do que veio do canal de venda para este pedido: a conta, o número do pedido no canal, a situação lá, o frete e o total. Só aparece em pedido importado de um canal.

## Como usar
- A situação da importação aparece no topo, com ícone e texto.
- As pendências abertas (por exemplo, **Vendido sem saldo** ou **Vendido abaixo do mínimo**) aparecem embaixo, com o detalhe.
- **Cancelado no canal**: o canal cancelou o pedido. Sem nota autorizada e antes do envio, o sistema já cancelou este pedido de venda, liberou a reserva e, se havia venda, estornou a venda e cancelou o título contra o canal sem baixa. Com nota autorizada, nada muda sozinho: a tarefa **Cancelar ou devolver a nota** fica na aba **Ocorrências**. Depois do envio (ou devolvido no canal), a venda continua de pé até alguém usar **Confirmar cancelamento** na tarefa **Confirmar cancelamento / receber a devolução**, na aba **Ocorrências**.
- **Cancelamento parcial no canal**: o canal cancelou só um item ou um pedido do carrinho. O pedido de venda não é editado; decida o que fazer na aba **Ocorrências**.
- **Diferente do pedido de venda**: o canal mandou de novo um pedido que já existia aqui com outros itens ou valores. Confira as linhas e ajuste o pedido de venda.
- Com cupom do canal, o desconto aparece no pedido de venda e o total é o mesmo do canal. No Mercado Livre, enquanto não se sabe quem paga o cupom, ele entra como desconto (receita menor) e a Saúde da integração avisa; se for do canal, o repasse corrige.
- O comprador aparece mascarado no resumo: apelido, cidade e UF. O resto é **Dado protegido**.
- **Pedido no canal** traz o número com a sigla do canal, como no painel dele (por exemplo, **ML 2000012345678**); no carrinho, o número do pacote. **Envio** mostra a modalidade do frete (por exemplo, **Mercado Envios (agência)** ou **Mercado Envios Full**).
- **Abrir no {canal}** (por exemplo, **Abrir no Mercado Livre**) abre o pedido no painel do canal, em outra aba.
- **Ver os pedidos do canal** abre a lista de pedidos da conta.

### Comprador e Entrega
- O bloco **Comprador** mostra o nome, o CPF ou CNPJ e o endereço fiscal que o canal informou. Só quem tem a ação **Ver dados do comprador** (no grupo Proprietário) vê o dado inteiro, e **cada visualização fica registrada** no histórico. Para os outros, aparece **Dado protegido. Peça acesso a quem administra o grupo Proprietário**, sem botão de revelar.
- O bloco **Entrega** mostra o destinatário e o endereço de entrega. Quem tem **Imprimir etiqueta e corrigir o endereço de entrega** (o grupo sugerido **Expedição**) vê a entrega inteira, mas o documento do comprador continua mascarado e o endereço fiscal não aparece. Só quem tem essa ação corrige o endereço: ver o dado do comprador não basta. Cada abertura e cada correção também ficam registradas.
- **Corrigir endereço**: até o despacho, corrija o endereço de entrega. Antes de **Salvar endereço**, o sistema mostra o que muda (antes → depois). O endereço passa pela mesma conferência de CEP, UF e município do pedido que veio do canal.
- **Imprimir etiqueta**: a etiqueta vem do canal. Enquanto a busca da etiqueta não estiver disponível, imprima no painel do canal.
- Sem nenhuma das duas ações, os blocos mostram **Pedir a quem tem acesso**.
- **O canal não informou o endereço**: o pedido chegou sem endereço de entrega. Use **Completar o cadastro do comprador** quando o canal também não mandou o documento.
- **Dados do comprador eliminados em {data}**: passou o prazo da empresa depois do cancelamento, da entrega ou da devolução. O pedido continua com número, valores, tarifas e resultado. Com nota autorizada, nome, documento e endereço fiscal ficam pela guarda fiscal (5 anos do fim do ano da nota) e saem sozinhos depois dela; na hora, saem o apelido, o id no canal e a entrega.

### Tarifas do canal
- O bloco **Tarifas do canal** mostra o que o canal diz que vai descontar deste pedido, por tipo: a comissão, a tarifa fixa, o frete pago pelo vendedor, a antecipação, o imposto retido, as devoluções e os ajustes. Cada linha diz de onde veio ("informada pelo canal", no pedido ou no envio).
- Embaixo ficam o total das tarifas, o **líquido esperado** (o total do pedido menos as tarifas) e a data prevista do repasse.
- A faixa **Previsto** quer dizer que os valores ainda são os que o canal informou no pedido. Os valores finais chegam com o repasse.
- **Tarifas a confirmar**: o canal não informou as tarifas, estava fora do ar ou mandou valores que o sistema recusou (por exemplo, em outra moeda). Enquanto isso, a tarifa conta como zero. O sistema pede de novo sozinho a cada meia hora, por até 30 dias depois do pedido, e **Atualizar tarifas** pede na hora.
- **Data do repasse a confirmar**: o canal não informou a data do repasse e a conta do canal não tem o prazo depois da entrega. Até lá, vale a data do pagamento. Preencha **Dias para o repasse depois da entrega** na conta do canal.
- Tarifa que o sistema não conhece entra como **Outras tarifas** e aparece na Saúde da integração.

### Financeiro
- Quando o pedido é pago no canal, o sistema grava **um título a receber contra o canal** (não contra o comprador), pelo **líquido esperado**, com o vencimento na data prevista do repasse. O título guarda o bruto, a tarifa e o líquido.
- O título não é cobrado do comprador e não entra na régua de cobrança, no atraso, nos vencidos da Agenda nem na inadimplência: quem paga é o canal, no repasse. A receita do pedido entra no resultado uma vez só, pela venda.
- Se as tarifas mudarem, o título passa a valer o novo líquido. Depois de uma baixa, o título não muda mais: a diferença aparece como pendência do pedido e é acertada no repasse.
- Pedido cancelado ou devolvido no canal cancela o título, se ele não tiver baixa, depois que a venda é estornada (depois do envio ou na devolução, só depois de **Confirmar cancelamento**). Com baixa, o título fica e o pedido ganha a pendência **Repasse a acertar**, que o repasse resolve.
- **Repasse atrasado**: a data prevista do repasse passou e o título continua aberto.
- Sem permissão de ver o Financeiro, o bloco mostra as tarifas e o líquido, sem o título.
- O próximo passo é **Ver quanto sobra neste pedido**, que abre o bloco **Quanto sobrou**.

### Quanto sobrou
- Mostra a conta do pedido: **receita − custo − tarifas do canal (comissão, tarifa fixa, frete…) − imposto = sobrou**, em R$ e em %. As tarifas abrem por tipo.
- **Previsto** usa as tarifas informadas no pedido; **Realizado**, as do repasse importado. Quando os dois existem, aparecem lado a lado.
- O imposto é o da nota, o **Imposto estimado** (o percentual da conta do canal) ou **Sem imposto: falta a nota**, com a sobra "Antes do imposto" e a ação **Informar o imposto estimado**.
- **Sem custo**: o produto não tem custo de estoque, e o pedido fica sem margem. **Ver o produto** abre o cadastro.
- **Repasse ainda não conferido**: o pedido foi entregue e o repasse ainda não chegou; a conta usa as tarifas esperadas.
- **Tarifas a confirmar**: o canal ainda não informou as tarifas; a sobra fica em "—" até elas chegarem.
- As devoluções do pedido, de qualquer data, já aparecem descontadas da receita; o custo do item que voltou ao estoque sai do custo.
- Só aparece para quem tem a permissão de custo e margem. **Ver o resultado do canal** abre a tela com todos os pedidos.
- **Nota no canal**: depois da nota autorizada, mostra se ela já foi ao canal (**Enviando ao canal**, **Aguardando o canal aceitar a nota**, **Nota aceita pelo canal**, **Não precisa enviar** ou **Nota não entregue ao canal**, com o motivo). Na recusa, **Reenviar nota** manda de novo (exige poder editar os Canais de venda).
- **Enviar o XML da nota**: quando a nota foi emitida fora do sistema (outro emissor, a contadora), envie o XML autorizado (arquivo .xml de até 2 MB, o que tem o protocolo da SEFAZ). O sistema confere antes de aceitar: assinatura digital válida, CNPJ do emitente igual ao da empresa, chave de acesso válida, nota de produção (homologação é recusada) e autorizada (com protocolo). Depois confere com o pedido: o documento do destinatário, o total e a quantidade de itens. Aceito, o pedido fica com **Nota emitida por fora** e a nota vai sozinha ao canal (ou **Não precisa enviar**, se o canal não recebe nota por aqui). Exige poder editar os Canais de venda e, com o Fiscal liberado, poder emitir no Fiscal. No celular, fica no computador.
- Se o XML não bate com o pedido, o sistema lista as diferenças e não encaminha. Quem pode emitir no Fiscal pode usar **Encaminhar mesmo assim**, com o motivo, que fica no histórico.
- **Trocar o XML da nota**: enquanto o canal não aceitou a nota, dá para enviar outro XML, com o motivo. O XML anterior é apagado. Enviar o mesmo arquivo de novo não muda nada nem reenvia.
- O sistema não consulta a chave na SEFAZ nem confere a assinatura do protocolo: ele confia no protocolo que vem no arquivo. Uma nota cancelada na SEFAZ passa na conferência; se a nota for cancelada, confira no canal.
- Pedido com o dado do comprador já eliminado não recebe XML.
- Se o sistema também autorizar uma nota para o pedido que já tem o XML de fora, o pedido ganha a pendência **Nota do sistema a cancelar**: cancele a nota do sistema no Fiscal e use **Marcar como visto**.

## Perguntas frequentes
**Por que não vejo o nome nem o endereço do comprador?** São dado pessoal: só quem tem **Ver dados do comprador** vê o dado inteiro, e a expedição vê só a entrega. Peça a quem administra o grupo Proprietário.

**Quem vê o dado do comprador fica registrado?** Sim. Cada abertura do bloco Comprador ou Entrega grava quem viu e quando, sem o dado, no histórico do pedido (só o Proprietário vê esse registro).

**Apareceu "Não foi possível carregar o comprador".** Use **Tentar de novo**. O resto do pedido continua funcionando.

**Não vejo a aba Canal.** Ela só aparece em pedido importado de um canal de venda e para quem pode ver os Canais de venda.

**O título do pedido do canal pode ser cancelado ou ter o valor mudado no Financeiro?** Não. Ele muda pelo pedido: pelas tarifas e pelo repasse. No Financeiro só a descrição muda, e a baixa aceita só o valor recebido (sem desconto, juros nem multa): a diferença se acerta no repasse.

**Apareceu "Não foi possível carregar as tarifas".** Use **Tentar de novo**. O resto do pedido continua funcionando.

**Emiti a nota em outro sistema. Como ela chega ao canal?** Use **Enviar o XML da nota** na aba Canal. A nota emitida pelo sistema e o XML enviado não convivem: com uma, a outra é recusada com o motivo.

**O XML foi recusado. Por quê?** A mensagem diz o que faltou: XML inválido, sem o protocolo da SEFAZ, de homologação, de outro CNPJ, com a assinatura inválida, com a chave de acesso errada ou já usado em outro pedido. Pedido cancelado ou devolvido no canal não recebe XML.

**Quanto tempo o XML fica guardado?** Até a eliminação do dado do comprador do pedido (no prazo da empresa). Cada leitura do XML fica registrada.

**Apareceu "Não foi possível carregar o pedido do canal".** Tente de novo; se continuar, veja a Saúde da integração.
