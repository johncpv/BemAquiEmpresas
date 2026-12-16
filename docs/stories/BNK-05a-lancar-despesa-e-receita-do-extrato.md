# BNK-05a — Lançar despesa e receita direto da linha do extrato

| Campo | Valor |
|---|---|
| ID | BNK-05a |
| Título | Na conciliação, a linha sem par oferece "Lançar despesa" (saída) ou "Lançar receita" (entrada): título já pago ou recebido, transação e conciliação num clique, sem OP |
| Tamanho | M |
| Status | In Review (aprovada pelo PO em 15/12/2026; substitui o rascunho "Registrar pagamento já feito") |
| Requisitos | R-FIN-8 (conciliação) · R-PRP-1 (propositivo) · objetivo central (visibilidade financeira) · R-FIN-6 (exceção registrada na [ADR 0064](../adr/0064-lancar-do-extrato-sem-op.md)) |
| Dependências | BNK-03b (conciliação), BNK-05c (empilhada nela), FIN-01/FIN-02 (títulos), FIN-04 (regras do extrato) |

## User story
Como **financeiro**, quero **lançar a despesa ou a receita direto da linha do extrato**, para **regularizar em um passo o que o banco já registrou, com o dado do banco e sem fingir uma OP**.

## Contexto
Pix de R$ 599,60 em 12/12 para Ttrs Servicos (passeio dos sócios): hoje, seis passos. O dinheiro já saiu; a OP não protege mais nada. O que importa é categorizar certo (gasto pessoal dos sócios não é despesa da empresa), manter trilha e dar visibilidade ao aprovador.

```
Linha -R$ 599,60 "PIX TTRS SERVICOS"
  └─ Lançar despesa ── fornecedor (opcional) · categoria "Retirada de sócios" · [x] Lembrar
        ├─ título CP já pago em 12/12     ├─ transação de saída     └─ linha conciliada
```

## Critérios de aceite
1. Linha de saída sem par oferece **Lançar despesa** como ação principal, acima de "Vincular a uma OP paga" e "Abrir OP para regularizar"; linha de entrada sem par oferece **Lançar receita**. Aparece com `finance.pay`.
2. O diálogo traz valor e data fixos do extrato; fornecedor (ou cliente) sugerido pelo CNPJ ou nome do Pix, opcional, e que nasce só com o nome se não existe (`parties.create`); categoria obrigatória (despesa: qualquer conta que não é de receita; receita: conta de receita); centro de custo e observação opcionais; a caixa "Lembrar: <palavra> → esta categoria".
3. `POST .../reconciliation/lines/{lineId}/launch`: numa transação atômica, o título pago (`PayableService.PayFromStatementAsync`) ou o título a receber e a baixa de sempre, a transação e a conciliação (`ReconciliationKind.Launch`). Falhou, nada fica (nem o fornecedor novo). Linha já conciliada: 409. Linha de outra conta: 404. Categoria, fornecedor e centro de custo inexistentes ou de tipo errado: 422.
4. A saída pede o 2FA de novo (como o lançamento sem OP numa saída); a entrada não.
5. Acima da alçada de quem lançou: lança e marca "a revisar"; o Proprietário é avisado; quem aprova vê a fila ("A revisar") na conciliação e marca **Revisado**. Dentro da alçada, nada é marcado.
6. Categoria `5.3 Retirada de sócios` (passivo, fora da DRE) por seed idempotente.
7. "Lembrar" cria (ou atualiza) a regra do extrato (`OtherOut`/`OtherIn`) com `finance.edit`; a próxima linha com a palavra vem com a categoria sugerida (`launchAccountId`).
8. Desfazer a conciliação de um lançamento oferece **Estornar também o título e a transação**, com motivo: transação inversa e título cancelado, juntos.
9. Ajuda da conciliação com o exemplo do Pix de R$ 599,60 em 12/12 e a explicação de por que gasto pessoal dos sócios não é despesa da empresa.

## Decisões
- Exceção à regra "pagamento só pela OP" registrada na [ADR 0064](../adr/0064-lancar-do-extrato-sem-op.md); o teste de arquitetura lista o novo escritor.
- O título pago sem OP não tem baixa em `payable_settlements` (a tabela é da OP); sem migration nela.
- A alçada usa as regras de alçada da OP: se alguma faixa que vale para o valor e a conta tem aprovador diferente de quem lançou, ou se não há regra, marca "a revisar". Vale para despesa e receita.
- O estorno da receita reaproveita o estorno da baixa e cancela o título; o da despesa estorna a transação e cancela o título.

## Testes
Integração (Testcontainers): despesa e receita (título, transação, conciliação, saldo), retirada fora da DRE, atomicidade, permissão, IDOR, alçada e fila "Revisado", regra "Lembrar" e desfazer com estorno. Vitest: o diálogo.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | Rascunho "Registrar pagamento já feito" (dívida de produto) | Claude Code |
| 15/12/2026 | 1.0 | Reescrita pela decisão do PO: lançar despesa e receita direto do extrato, sem OP | Claude Code |
