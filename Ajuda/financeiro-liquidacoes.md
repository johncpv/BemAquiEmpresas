---
titulo: Liquidações do aplicativo
rota: /app/financeiro/liquidacoes
aba: liquidacoes
padrao: true
modulo: finance
---

## Para que serve
Ver o resumo do dinheiro que entrou e saiu pela operação de um aplicativo parceiro, por conta e por dia. O aplicativo manda **um lote por conta e data**, e cada linha do lote vira **um lançamento resumido** na conta (por exemplo, "38 repasses do dia" em vez de 38 lançamentos). Assim o caixa fica certo sem milhares de lançamentos, e a conciliação liga as linhas do extrato a esse resumo.

## Como usar
- Cada linha da lista é um lote: **data**, **conta**, **aplicativo**, **entradas**, **saídas**, **líquido** e a **situação**: **Recebido** (nada conciliado), **Parcialmente conciliado** (parte das linhas casou com o extrato, ou um grupo foi confirmado parcial), **Conciliado** ou **Conferido sem extrato**.
- **Ver linhas** abre o lote: o tipo de cada linha, o valor, quantos movimentos ela resume, o contrato, a categoria, a **conta do plano** e o **centro de custo** que o mapa de contas do aplicativo escolheu, e se a linha já foi conciliada (ou está **Parcial**).
- **Ir para a conciliação** abre a conciliação da conta, já no dia do lote. Lá, cada lançamento resumido que junta vários movimentos aparece em **Grupos do lote do aplicativo**, com as linhas do extrato do dia que somam o valor dele: confira, tire as que não são da operação e concilie o grupo de uma vez.
- **Conferido sem extrato**: numa conta de gateway que não tem extrato no dia, quem aprova em Caixa e pagamentos marca o lote como conferido, com o motivo (por exemplo, "Conferido no painel do gateway"). Fica registrado quem conferiu e quando, e pode ser desfeito. Se o aplicativo reenviar o lote com outro conteúdo, a conferência é desfeita e precisa ser feita de novo. Se o extrato do dia chegar depois da conferência, ela deixa de valer: o lote volta a **Recebido** com o aviso "Chegou o extrato do dia: concilie o lote.", para nenhuma diferença ficar escondida.

  ```
  04/12 · Conta do gateway · sem extrato no dia
  Lote do aplicativo: Recebido  →  [Conferido sem extrato] + motivo  →  Conferido sem extrato
  ```
- Filtre por conta e por período.
- Os tipos de linha:
  - **Recebimento**: dinheiro de clientes que ficou disponível na conta naquele dia. No cartão parcelado, cada parcela entra no lote do dia em que cai na conta, não no dia da venda.
  - **Adiantamento de cliente**: recarga pré-paga. Entra numa conta de passivo (Fora da DRE), soma no saldo de adiantamentos do contrato e **nunca é receita**. O consumo baixa esse saldo no fechamento do mês.
  - **Repasse a terceiros**: o total pago a terceiros no dia, sem nome nem documento de ninguém. Sem contrato (bônus de campanha, por exemplo), vai para o centro de custo padrão do aplicativo.
  - **Taxa do gateway**: as tarifas cobradas pela conta de pagamento.
  - **Transferência**: sai da conta do lote e entra na conta de destino (saque do gateway para o banco). Fica fora da DRE.
  - **Ajuste**: correção; com valor negativo, é saída.
- O lote **não** entra no DRE: as contas do caminho Liquidação são todas do grupo Fora da DRE. O resultado do mês chega pelo fechamento do aplicativo.

## Perguntas frequentes
**O aplicativo reenviou o lote. O que acontece?** O lote novo **substitui** o anterior e a lista mostra "Lote substituído em dd/mm". A linha que não mudou continua como estava, inclusive conciliada. A linha que mudou ganha um lançamento novo, pendente de conciliação, e aparece marcada "Mudou": o lançamento anterior é estornado na mesma data e a conciliação dele é desfeita. A versão anterior fica guardada.

**O reenvio foi recusado porque a conciliação está misturada. O que faço?** A linha que mudou foi conciliada junto com movimentos de fora do lote (uma linha do extrato casada com vários lançamentos). O ERP não desfaz essa conciliação sozinho. Desfaça-a na conciliação da conta e peça ao aplicativo para reenviar o lote.

**Posso estornar à mão um lançamento do lote?** Não. A correção é o reenvio do lote pelo aplicativo, para o ERP e o aplicativo não ficarem diferentes.

**O aplicativo recebeu "Falta o mapa de contas". O que faço?** Complete o mapa em Configurações → Integrações → Aplicativos → o aplicativo → Mapa de contas. A chave que faltou aparece lá como "Pendente".

**Até quando o aplicativo pode mandar ou corrigir um lote?** Até 45 dias para trás, nunca com data futura, e só enquanto o período não estiver fechado na conciliação: da conta do lote, das contas de destino das transferências (as novas e as que o reenvio desfaria) e das linhas do extrato cuja conciliação seria desfeita.

**O lote traz dado pessoal?** Não. O texto livre das linhas recusa CPF, telefone, e-mail e chave Pix.
