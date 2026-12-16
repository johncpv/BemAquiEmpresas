# ADR 0064 — Lançar despesa e receita a partir do extrato, sem OP

| Campo | Valor |
|---|---|
| Status | **Aceita (15/12/2026).** Decisão do PO (John) em 15/12/2026, na story BNK-05a |
| Altera | **R-FIN-6 / FIN-03a** ("pagamento só pela OP aprovada"): abre **uma** exceção, o pagamento que **já saiu do banco**. O teste de arquitetura ganha o arquivo `PayableService.StatementPayment.cs` como segundo escritor de `Type = TransactionType.Payment` e de `Status = PayableStatus.Paid` |
| Não altera | R-FIN-5 (a conciliação nunca paga: quem cria o título e a transação é o `PayableService`/`ReceivableService`, nunca a pasta `Reconciliation`); a OP continua sendo o único caminho para **sair** dinheiro |

## Contexto

Na conta Inter de uma empresa, saídas como o Pix de R$ 599,60 em 12/12 para "Ttrs Servicos" (passeio dos sócios) ficam em "Sem par no banco". Hoje só se regularizam em seis passos (título, forma de pagamento com chave Pix, OP, aprovação, pagamento, vínculo). O dinheiro **já saiu**: o controle que a OP exerce (impedir uma saída não aprovada) não existe mais, e o passo a passo só produz um papel para fechar a conta.

## Decisão

1. **Lançar despesa** (linha de saída) e **Lançar receita** (linha de entrada) a partir da linha sem par: numa transação só nascem o título (a pagar já pago, ou a receber já recebido) **com a data do extrato**, a transação e a conciliação da linha. Sem OP, sem aprovação, sem forma de pagamento.
2. **Permissão e 2FA:** `finance.pay`, a mesma do lançamento sem OP; a **saída** pede o 2FA de novo (D6), a entrada não.
3. **Compensação do controle perdido:** (a) acima da **alçada** de quem lançou (as regras de alçada da OP: se alguma faixa que vale para o valor e a conta tem aprovador diferente de quem lançou, ou não há regra), o lançamento acontece e a conciliação fica **"a revisar"**, com aviso ao Proprietário e uma fila para quem aprova, com a ação "Revisado" (`finance.approve`); (b) a origem fica no histórico da conciliação ("Lançado a partir do extrato") e na auditoria; (c) valem a segregação de quem importou o OFX, o teto do OFX, a data antiga com motivo e o período fechado.
4. **Fornecedor ou cliente é opcional:** o sugerido pelo CNPJ ou nome do Pix; sem cadastro, nasce **só com o nome** (`IQuickParties`, exige `parties.create`). Categoria obrigatória.
5. **Categoria "Retirada de sócios"** (`5.3`, passivo, **fora da DRE**), por seed idempotente, para gasto pessoal dos sócios, que não é despesa da empresa (confirmar o tratamento com o contador).
6. **Regra "Lembrar":** a caixa guarda uma regra do extrato (palavra → categoria) com os tipos `OtherOut` (saída) e `OtherIn` (entrada), pelo mecanismo que já existe; a próxima linha com a palavra vem com a categoria sugerida. Exige `finance.edit`.
7. **Desfazer:** a conciliação do lançamento oferece "Estornar também o título e a transação": transação inversa e título cancelado, juntos, com motivo.

## Revisão de segurança de 15/12/2026

Decisões que endurecem o desenho acima (relatório de segurança, Opus):

- **A1 desfazer e estornar é atômico:** `UndoCoreAsync` abre transação (a do chamador, se houver) e só confirma no fim; o limite de cancelamento é checado antes de qualquer estorno.
- **M1 estorno exige aprovador e 2FA:** `reverseLaunch` pede `finance.approve` e o 2FA de novo (rota de desfazer), aplica `CancelApprovalAmount` e avisa o Proprietário (despesa e receita).
- **M2 alçada igual à da OP:** a resolução usa o solicitante (autoaprovação da OP, solicitante só no nível 1), exige revisão quando há mais de um nível e usa o valor de referência com a soma de 30 dias por fornecedor e por contraparte do extrato (CNPJ/CPF, senão o nome), contra o fracionamento.
- **M3 quem lançou não revisa:** `review_by_author` (403), salvo a regra de autoaprovação da OP (Proprietário único ou o parâmetro).
- **M4 a fila não se lava por desfazer:** desfazer sem estorno um lançamento (ou aplicação) a revisar é recusado (`review_pending`); com estorno, o lançamento sai da fila porque o dinheiro volta.
- **M5 contraparte mascarada (LGPD):** sem `finance.edit` o servidor nunca usa o nome do extrato; exige `partyId` ou nome digitado.
- **M6 a Aplicação (BNK-05c) entra na mesma alçada e na fila a revisar, e pede 2FA** (é saída de dinheiro). A fila só existe nesta entrega, então a correção vive aqui.
- **B1** lançar ou aplicar recusa (409 `possible_duplicate`, com confirmação) quando há transação em aberto de mesmo valor a até 3 dias; **B2** `PayFromStatementAsync` é `internal` e um teste de arquitetura garante o único chamador; **B3** a palavra de Lembrar tem 5 caracteres no mínimo e não reativa regra inativa; **B4** conta fora da DRE (Retirada de sócios) sempre vai para a revisão; **B8** teste de corrida com duas requisições na mesma linha.
- Fora desta rodada: B5, B6, B7 e B9 do relatório.

## Consequências

- O título pago sem OP **não tem baixa em `payable_settlements`** (a tabela é amarrada à OP). O DRE por competência lê o título; a parte de juros e multa, só da baixa, é zero aqui. Sem migration na tabela de baixas.
- Migration aditiva: `bank_reconciliations.review_required`, `reviewed_at`, `reviewed_by` (e índice parcial da fila).
- O teste de arquitetura continua garantindo que a pasta `Reconciliation` não cria transação nem chama a OP.
