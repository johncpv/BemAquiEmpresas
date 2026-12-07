---
titulo: Título a receber
rota: /app/financeiro/receber/$id
aba: dados
padrao: true
modulo: finance
---

## Para que serve
Ver e corrigir os dados de um título a receber e registrar o que o cliente pagou.

## Como usar
- O campo **Projeto** é opcional: liga o recebimento a um projeto aberto.
- **Dar baixa**: informe a conta, a data, o principal recebido e, se houver, juros, multa e desconto. O diálogo mostra o saldo antes e depois e quanto entra na conta.
- **Quitar o saldo com desconto**: zera um saldo que o cliente não vai pagar, sem movimentar a conta.
- **Alterar vencimento**: muda a data de um título em aberto, com o motivo. O Proprietário é avisado.
- **Cancelar título**: tira o título dos totais em aberto, com o motivo. Nada é apagado.
- Na aba Dados, corrija a descrição, a conta e o centro de custo e clique em **Salvar título a receber**.

## Título de aplicativo
O título com a etiqueta **Aplicativo** veio de um aplicativo parceiro conectado (Configurações → Integrações), quando a fatura fechou no sistema dele.
- **Valor, vencimento, conta, centro de custo e projeto ficam só leitura.** Quem muda é o aplicativo: ele reenvia o título e o ERP cancela o boleto antigo e emite outro com o valor e o vencimento novos. Aqui só a descrição muda, sem CPF, telefone, e-mail ou chave Pix (ela volta para o aplicativo).
- Se o banco recusar o cancelamento do boleto antigo, ou ele expirar antes, o boleto novo não sai: a cobrança fica **Pendente de configuração**, o título sai da régua e você recebe o aviso do cancelamento recusado. Cancele o boleto antigo (aqui ou no Internet Banking do Inter) e use **Emitir boleto**.
- Quem tem permissão de editar o Financeiro recebe um aviso a cada título que o aplicativo **cancela**, tem o **valor reduzido** ou **informa como pago**, com o link para o título. Com mais de 5 na mesma hora, chega um resumo da hora.
- **Dar baixa, estornar e cancelar** seguem as regras de sempre.
- **Recebimento informado pelo aplicativo.** Quando o cliente já pagou fora do ERP (no próprio aplicativo, por exemplo), o aplicativo manda o título já pago, com a data e a conta financeira do mapa. A aba Baixas mostra o recebimento com a etiqueta **Aplicativo**, e o lançamento entra na **conciliação** da conta para parear com o extrato. Se o título tinha boleto aberto, o ERP cancela o boleto no banco e o aplicativo deixa de receber a linha digitável, o Pix e o PDF dele. Quem tem permissão de editar o Financeiro recebe um aviso. O Proprietário também é avisado quando a data do recebimento é mais antiga que o limite de data retroativa (Configurações → Parâmetros) e quando o aplicativo passa, no dia, de 10 recebimentos ou de R$ 50.000,00 recebidos.
- **Aguardando aprovação.** Se o aplicativo informa uma baixa, um cancelamento ou uma redução de valor acima do **teto de baixas automáticas** do dia (Configurações → Integrações → o aplicativo → Limites de baixa), a operação não é feita: o título mostra a faixa **Aguardando aprovação** e a operação vai para **Financeiro → Baixas de aplicativos**. Até alguém aprovar ou recusar, o título não muda e a régua de cobrança fica pausada. O link **Ver a fila** abre a lista.
- **Boleto pago também no banco.** Se o cliente pagar o boleto depois do recebimento informado pelo aplicativo, o pagamento vai para **Pagamentos a conferir** (lista de contas a receber) e só quem aprova em Caixa e pagamentos decide.
- **Estornar o recebimento do aplicativo** pede quem aprova em Caixa e pagamentos e o código do 2FA, como a baixa do Banco Inter. Estorne só se o dinheiro não entrou na conta. Um mesmo recebimento entra por um caminho só: ou no título, ou no lote de liquidação do dia, nunca nos dois.
- A conta e o centro de custo vêm do **mapa de contas do aplicativo** (caminho Título). Se a fatura tem uma parte que é repasse a terceiros, essa parte vai para a conta Fora da DRE do mapa e não conta como receita; só a receita própria entra no DRE, no mês da competência.
- Quando a cobrança é do ERP, o boleto com Pix sai sozinho e o título entra na régua de cobrança. Sem conta do Banco Inter conectada, ou com o cadastro do cliente sem documento ou endereço de cobrança, o título nasce e a cobrança fica **Pendente de configuração**: conecte o Inter ou complete o cadastro, e o boleto sai no próximo envio do aplicativo (ou use **Emitir boleto** aqui).
- Quando a cobrança é do próprio aplicativo, o ERP não emite boleto e o título fica fora da régua.

## Imprimir e exportar
- **Baixar PDF** (no cabeçalho do título) baixa a ficha do título; **Imprimir** abre o mesmo PDF numa aba nova. Sai com o número, o cliente, a origem (manual, contrato, implantação, aplicativo…), a conta do plano e o centro de custo, a emissão, o vencimento, o valor, o recebido e o saldo, cada baixa (data, valor, juros, multa, desconto, conta e se foi estornada) e o boleto (situação e linha digitável, quando há).
- Título **cancelado** sai com a marca **Cancelado** e o motivo na faixa. Parcela **prevista** sai com a faixa "Previsto: aguarda …" (o marco do contrato) ou com o vencimento estimado.
- O PDF mostra o título como ele está na hora; cada download fica na auditoria.
- Com o boleto **emitido** ou **pago**, o cabeçalho do título tem **Baixar boleto**: o mesmo PDF da aba Boleto (`boleto-{número}.pdf`). Boleto cancelado ou expirado não mostra o atalho.

## Perguntas frequentes
**Por que o valor não muda?** Título que já teve baixa não troca o valor: estorne as baixas antes. Título de contrato muda pelo contrato ou pelo aditivo. Título de aplicativo muda pelo aplicativo.

**Por que pede aprovação para o desconto?** Desconto acima do limite de Configurações → Parâmetros só é confirmado por quem aprova em Caixa e pagamentos.

**Apareceu "O título mudou desde que você abriu".** Outra pessoa mexeu no título ao mesmo tempo. Clique em **Recarregar** e confira antes de repetir.
