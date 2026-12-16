---
titulo: Contas e caixas
rota: /app/financeiro/contas
aba: contas
padrao: true
modulo: finance
---

## Para que serve
Cadastrar as contas bancárias, os caixas e as contas de pagamento (gateway) da empresa, com o saldo de partida. O fluxo de caixa começa desse saldo.

## Como usar
- Clique em **Nova conta bancária**. Em **Banco**, escolha o banco pelo nome ou pelo código e informe a agência e a conta com o dígito. Em **Caixa**, basta o nome. Em **Conta de pagamento (gateway)**, também só o nome: é a conta onde o gateway de pagamento guarda o dinheiro até repassar ao banco. Em **Aplicação financeira**, só o nome: é onde fica o dinheiro aplicado (veja abaixo).
- O **saldo inicial** é opcional. Quando você digita o saldo, a data vem com hoje; ajuste para o dia do saldo. Saldo e data só valem juntos.
- A primeira conta já nasce **padrão**: ela vem escolhida nos lançamentos novos. Para trocar, marque **Conta padrão** em outra conta.
- Conta sem saldo mostra **Saldo inicial não informado** e o atalho **Informar saldo inicial**.
- A coluna **Saldo atual** mostra o saldo até hoje, e o rodapé, o consolidado. Clique no saldo para abrir o **extrato** da conta.
- No extrato, **Transferir** move dinheiro entre contas e **Lançar tarifa ou rendimento** registra tarifas, IOF, juros e rendimentos **sem OP**. O Proprietário é avisado.
- Toda conta nova avisa o Proprietário.

## Conta de pagamento (gateway)
- Entra no saldo, no fluxo de caixa e na conciliação como qualquer outra conta.
- O extrato entra por **arquivo**: na aba **Extrato do banco** da conta, use **Importar OFX** ou **Importar CSV**. No CSV, baixe o **modelo** e preencha as colunas `data;descricao;valor;id` (valor com sinal, id opcional).
- Quando o gateway repassa ao banco, use **Transferir** no extrato da conta: sai de uma conta e entra na outra, sem passar pela DRE. Depois, na conciliação de cada conta, concilie a linha do extrato com o seu lado da transferência (a saída no gateway, a entrada no banco), sem lançar de novo: o saldo consolidado não muda.
- Ela **não tem** banco, agência, conta, integração com o Banco Inter, boleto nem pagamento pelo sistema. O sistema recusa essas configurações.

## Aplicação financeira
- Para o dinheiro aplicado em CDB, LCI, LCA, poupança ou fundo. Basta o nome (por exemplo, "Conta de aplicação Inter").
- Aplicar e resgatar é **transferência** entre a conta corrente e a aplicação: não entra na DRE. Só o rendimento é receita.
- Na conciliação, a saída "Aplicacao CDB" usa **Aplicação financeira** (transferência da corrente para a conta de aplicação, com saldo inicial zero se a conta for criada ali) e a linha "Cdb Credito" ou "Resgate" usa **Resgate de aplicação**, que faz a transferência desta conta e lança o rendimento. Se ainda não houver conta de aplicação, quem cadastra contas pode criá-la ali mesmo.
- O saldo dela **não entra no Consolidado** (o caixa disponível): aparece à parte, em **Aplicações financeiras**, no rodapé desta lista e no fluxo de caixa. Continua sendo patrimônio da empresa.
- Ela não é conta padrão, não paga ordem de pagamento e não tem extrato nem boleto pelo sistema. Para pagar com o dinheiro aplicado, resgate antes (transferência para a conta corrente).

## Perguntas frequentes
**Posso cadastrar saldo negativo?** Pode. O sistema só avisa, para você conferir se a conta começa no cheque especial.

**Por que a conta de gateway não pede banco e agência?** Ela não é uma conta bancária: o gateway só guarda o saldo. Por isso também não aparece em **Integrações → Banco Inter**.

**Por que não consigo mudar o saldo inicial?** A conta já tem movimentação. Ajuste o saldo por um lançamento.

**Por que não consigo trocar o banco, a agência ou a conta?** Essa troca exige ser do grupo Proprietário ou poder aprovar no financeiro. Toda troca fica no histórico e avisa o Proprietário.

**Por que vejo a agência e a conta com asteriscos?** Seu grupo só consulta o financeiro. Os dados completos aparecem para quem pode editar.

**Como tiro uma conta de uso?** Inative. Conta com movimentação não pode ser excluída. A conta padrão precisa ser trocada antes.

**Por que a conta importada está sem saldo?** A importação traz só o cadastro da conta. O saldo começa no BemAqui: clique em **Informar saldo inicial** e informe o saldo e a data.
