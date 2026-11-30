---
titulo: Novo título a receber
rota: /app/financeiro/receber/novo
aba: novo
padrao: true
modulo: finance
---

## Para que serve
Lançar o que um cliente vai pagar: um título só, ou várias parcelas pela condição de pagamento.

## Como usar
- O campo **Projeto** é opcional: liga o recebimento a um projeto aberto.
- Escolha o **cliente**. Só aparecem terceiros ativos com o papel Cliente.
- Informe a descrição, a **conta de receita** (vem "Venda de equipamentos") e, se quiser, o centro de custo.
- Informe o valor e a emissão (vem hoje).
- Em **Título único**, informe o vencimento. Em **Parcelar pela condição**, escolha a condição (vem a padrão do cliente) e a data base: a tabela mostra as parcelas antes de salvar.
- Clique em **Salvar título a receber** (ou **Salvar títulos a receber**, no parcelamento), na barra presa no rodapé, logo acima do menu.

## Perguntas frequentes
**Não achei o que procuro na lista. Preciso sair da tela?** Não. Use **+ Novo cliente**, **+ Nova conta**, **+ Novo centro de custo** ou **+ Nova condição** ao lado do campo (ou **Cadastrar …** no fim da busca): o cadastro abre num painel ao lado, com o mesmo formulário da tela de cadastro. Ao salvar, o painel fecha e o novo já fica escolhido; o que você já digitou continua aqui.

**Criei a conta e ela não ficou escolhida. Por quê?** O título a receber só aceita conta de receita que receba lançamentos. O painel já vem com o tipo Receita; se você trocar o tipo, a conta fica cadastrada, mas não é escolhida, e um aviso explica o motivo. O botão só aparece para quem pode cadastrar naquele módulo.

**Por que a última parcela tem um centavo a mais?** A divisão arredonda cada parcela e a última absorve a diferença, para a soma dar o valor exato.

**Cliquei duas vezes em Salvar. Lançou duas vezes?** Não. O sistema reconhece o mesmo envio e grava uma vez só.

**E o projeto?** O campo de projeto aparece quando os orçamentos aprovados passarem a gerar projetos.
