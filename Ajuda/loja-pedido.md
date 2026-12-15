---
titulo: Pedido de venda
rota: /app/loja/pedidos/$id
aba:
padrao: true
modulo: sales
---

## Para que serve
Levar o pedido do rascunho até a entrega: confirmar (reserva o estoque), cobrar por boleto com Pix do Inter ou registrar o pagamento feito de outro jeito, separar, emitir a nota fiscal, enviar e confirmar a entrega, e cancelar quando o cliente desiste.

## Como usar
- O botão em destaque no topo é sempre o **próximo passo**: **Confirmar pedido**, **Gerar cobrança**, **Registrar pagamento**, **Separar**, **Emitir nota**, **Informar envio** ou **Confirmar entrega**. No celular, ele fica fixo no rodapé.
- **Confirmar pedido** reserva todos os itens de uma vez: se faltar algum, nada é reservado e a tela diz quanto há de cada um.
- **Gerar cobrança** abre o diálogo já preenchido com o total, o vencimento e o e-mail do cliente. Se faltar CPF/CNPJ ou endereço de cobrança, use **Completar cadastro**.
- **Registrar pagamento** é para o valor recebido em dinheiro, na maquininha ou por Pix fora do boleto. Se havia boleto, o sistema confere no banco antes; se o boleto já foi pago, o pedido fica pago pela baixa do banco.
- Quando o pedido é pago, ele vira venda: o link **Ver venda** leva até ela.
- Depois do pagamento, a aba **Entrega** acompanha a separação, o envio e a entrega. **Separar** não mexe no estoque (a baixa foi na venda). Separado, a aba **Nota** emite a NF-e da venda (o rascunho nasce no pagamento); com a nota autorizada, o pedido fica **Faturado** e segue por **Informar envio** ou, se o cliente veio buscar, por **Entregar no balcão**.
- **Pedido pago fora:** o cabeçalho mostra o selo do canal, o número de lá e **Pago no canal** com a data. O preço é o que o comprador pagou lá, e o ERP não cobra: **Gerar cobrança** e **Registrar pagamento** não aparecem, e itens, cliente e preço não mudam aqui (a observação e os termos sim). Pago, o próximo passo é **Separar**; ainda não pago, o pedido aguarda o pagamento no canal. O pedido de canal não é cancelado por aqui: o cancelamento vem do canal.
- **Envio (pedido de canal):** o bloco **Envio** mostra o **frete** pago pelo comprador (ele soma no total, à parte dos itens e fora do desconto), a **forma de envio**, o **Despachar até** e a **cidade e UF** da entrega. O endereço completo é dado pessoal: fica guardado no pedido, mas não aparece aqui. Sem frete, aparece "Sem frete"; sem endereço, "A fonte não informou o endereço de entrega". Frete maior que o valor dos itens entra normalmente, com o selo **Frete acima do valor dos itens** para você conferir no canal. Pedido que já chega com o prazo vencido entra e aparece como **Atrasado**.
- **Vendido sem saldo:** o pedido de canal entra mesmo quando falta peça, reserva o que havia e mostra o selo com o que falta de cada produto. O próximo passo é **Ver o que falta**, que leva aos itens com a falta; com tudo no estoque, é **Separar**. A venda baixa na hora o que havia, e o resto vira uma falta em **Estoque → Divergências**. Quando a mercadoria entrar, **Aplicar baixa** ali fecha a falta e o **Separar** libera.
- **Enviado pelo canal: não baixa o seu estoque:** o pedido despachado pelo centro de distribuição do canal vira venda e título sem reservar nem baixar o seu estoque. Ele não é separado aqui e a nota não nasce sozinha; o custo da venda é o custo médio do item no dia, para a margem (item sem custo deixa a venda **Sem custo**, sem margem). Até o canal mandar o andamento do envio, o pedido fica como pago, sem **Despachar até** nem **Atrasado** ("Acompanhe no canal"), e a entrega só muda até 30 dias depois do pagamento.
- **Devolução (pedido pago fora):** quando o comprador devolve a mercadoria de um pedido já enviado, use **Registrar devolução** (o pedido ainda não enviado se cancela). Você confere o que voltou, escolhe o que **Volta ao estoque** e o que **Não volta** e confirma com **Dar entrada**. Nenhum dinheiro é movimentado: o reembolso é feito pelo canal e aparece no próximo repasse. As devoluções ficam na aba **Devoluções**.
- A faixa colorida no topo avisa problemas, como "Pago depois de cancelado" ou "Desconto para aprovar", com o que fazer.
- **Preço mínimo:** item vendido abaixo do mínimo da Precificação (já com o desconto) mostra **Abaixo do mínimo** e a faixa **Preço mínimo**. Quem não aprova toca em **Pedir aprovação** e segue editando; quem aprova em Vendas toca em **Aprovar preço**. Depois da aprovação, o vendedor confirma sozinho. O valor do mínimo só aparece para quem vê a Precificação ou o custo das vendas; os demais veem só o aviso. Mudar só a observação, o cliente ou o local não apaga a aprovação; mudar preço, quantidade ou desconto apaga, e o preço da tabela que caiu antes da confirmação também pede a aprovação de novo.

## Perguntas frequentes
**Apareceu "Este pedido mudou desde que você abriu".** Outra pessoa (ou o banco) mexeu no pedido ao mesmo tempo. Toque em **Recarregar** e veja como ele ficou antes de tentar de novo.

**Cancelei um pedido pago. E o dinheiro?** Para cancelar um pedido pago ou separado, quem aprova em Vendas marca "Já devolvi o valor ao cliente". A venda é estornada (o estoque volta) e, no boleto, a devolução fica registrada no Financeiro. Depois de enviado ou entregue não há cancelamento: é devolução. Pedido **Faturado** só cancela depois de cancelar a NF-e ("Cancele a NF-e 1/42 antes.").

**Tentei cancelar a venda em Loja → Vendas e apareceu "Cancele pelo pedido".** A venda que nasceu de um pedido só é cancelada pelo pedido, para o título, o estoque e a linha do tempo ficarem juntos. Abra o pedido e use **Cancelar pedido e estornar venda**.

**Por que não consigo aprovar o preço que eu mesmo coloquei?** Quem gravou um preço abaixo do mínimo ou pediu a aprovação, desde a última aprovação, não aprova: outra pessoa com aprovação em Vendas aprova. Só quando não existe outro aprovador o sistema deixa passar, com a marca "Autoaprovado" e aviso ao Proprietário.

**Aprovei e o pedido voltou a pedir aprovação.** Mudar itens ou descontos depois da aprovação apaga a aprovação: o preço aprovado tem de ser o que vai ser confirmado.

**Apareceu "Este pedido foi pago fora do sistema e não pode ser alterado aqui".** O pedido veio pago de um canal de venda: o preço e o pagamento são os de lá. Para corrigir itens ou valores, ajuste no canal.

**O comprador devolveu a mercadoria do pedido do canal. Faço ajuste de estoque?** Não. Use **Registrar devolução**: a entrada sai com o custo da venda, a venda fica devolvida e a tarefa do canal fecha sozinha.

**Apareceu "Este pedido veio de um canal de venda: o cancelamento vem do canal".** Cancele a venda no próprio canal; o pedido daqui acompanha o cancelamento de lá.

**O canal mudou o endereço ou o prazo. E agora?** O pedido recebe a mudança até ser enviado, e a linha do tempo mostra **Entrega atualizada** com quem mudou (sem o endereço no texto). Depois do envio, a entrega não muda mais por aqui.

**Pedido do Conecta abaixo do mínimo.** O aplicativo nunca confirma abaixo do mínimo: o pedido fica em rascunho até alguém que aprova em Vendas conferir e confirmar aqui.
