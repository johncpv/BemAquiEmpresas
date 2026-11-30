---
titulo: Forma de pagamento
rota: /app/financeiro/formas-de-pagamento/$id
aba: forma-de-pagamento
padrao: true
modulo: finance
recurso: finance.payment_methods
---

## Para que serve
Ver e ajustar uma forma de pagamento e a tabela de taxas e prazos da maquininha.

## Como usar
- Ajuste os dados e clique em **Salvar forma de pagamento**.
- Em **Taxas e prazos**, clique em **Nova taxa** e informe a bandeira (ou "Qualquer bandeira"), a partir de quantas parcelas (só no crédito parcelado), a taxa em %, o prazo **D+N** (em quantos dias o dinheiro cai na conta depois da venda) e a data em que passa a valer.
- Para mudar uma taxa, clique em **Alterar taxa** e informe a nova data de início. A taxa anterior vale até a véspera e fica no **Histórico das taxas**, com quem cadastrou e quando.
- Forma sugerida pelo sistema mostra **A confirmar**: depois de conferir com o contrato da maquininha, clique em **Marcar como conferido**. Fica registrado quem conferiu e quando.

## Perguntas frequentes
**Posso corrigir uma taxa que já passou?** Não. Taxa passada não se altera: cadastre a nova a partir de hoje.

**Qual taxa vale numa venda?** A da bandeira do cartão; se a bandeira não tem taxa própria, a de "Qualquer bandeira". No crédito parcelado, vale a faixa "a partir de N parcelas" mais alta que cabe no número de parcelas da venda.

**Troquei a maquininha. E as taxas?** As taxas são da adquirente. Ao trocar a adquirente da forma, cadastre as taxas da nova.

**A conta onde o dinheiro cai ainda não existe. Preciso sair da tela?** Não. Use **+ Nova conta bancária** ao lado de "Conta de destino": o cadastro abre num painel ao lado, com o mesmo formulário da tela de cadastro. Ao salvar, o painel fecha e o novo já fica escolhido; o que você já digitou continua aqui. Enter num campo do painel também salva. O botão só aparece para quem pode cadastrar naquele módulo. Na forma Dinheiro, o painel já vem como Caixa, porque dinheiro só cai num caixa.
