# BNK-05c — Aplicação financeira na conciliação bancária

| Campo | Valor |
|---|---|
| ID | BNK-05c |
| Título | Na conciliação, a saída que parece aplicação (CDB, LCI, LCA, poupança, "aplicação" ou "fundo" com contexto financeiro) oferece "Aplicação financeira": transferência da conta do extrato para a conta de aplicação, sem despesa |
| Tamanho | P |
| Status | Done (em produção pelo #492, junto da BNK-05a, em 16/12/2026; o #489 foi fechado e absorvido pelo #492) |
| Requisitos | R-FIN-8 (conciliação) · R-FIN-2 · R-PRP-1 (propositivo) · objetivo central (visibilidade financeira) |
| Dependências | BNK-05b (resgate, conta `Investment`, `investmentSignal`, linha "Aplicações financeiras"), FIN-04 (transferência) |
| Bloqueia | Nenhuma |

## User story
Como **financeiro**, quero **conciliar a saída "APLICACAO CDB" como transferência para a conta de aplicação**, para **não lançar como despesa (nem vincular a uma OP paga) um dinheiro que continua sendo da empresa**.

## Contexto
No extrato aparece uma saída "APLICACAO CDB R$ 1.000,00". Antes desta story, a única ação era "Vincular a uma OP paga", que é errada: não houve despesa. A BNK-05b criou o resgate (entrada), a conta `Investment`, o saldo inicial perguntado no diálogo e a linha "Aplicações financeiras" fora do caixa; a BNK-05c fecha o outro lado.

```
12/12  APLICACAO CDB   -R$ 1.000,00        20/12  Cdb Credito   +R$ 1.012,00
       └─ Transferência Inter → Aplicação        ├─ Transferência Aplicação → Inter  R$ 1.000,00
          R$ 1.000,00 (fora da DRE)               └─ Rendimento sem OP                R$    12,00 (DRE)
```

## Critérios de aceite
1. Saída detectada como aplicação mostra o aviso com `<Dica>` e a ação **Aplicação financeira**; `investmentSignal` devolve `application` só para saída; entrada nunca oferece Aplicação e saída nunca oferece Resgate.
2. `POST /api/v1/finance/bank-accounts/{id}/reconciliation/lines/{lineId}/application` (`finance.pay`, sem 2FA de novo, como o resgate e a transferência) cria a transferência (`TransferAsync`) da conta da rota para a conta de aplicação, com a data e o valor da linha, e concilia a linha com a perna desta conta (`ReconciliationKind.Application`, texto em coluna, sem migration). Sem receita, despesa ou lançamento sem OP; sem efeito na DRE.
3. A conta de aplicação pode ser criada no diálogo (`finance.create`), com saldo inicial zero por padrão e editável.
4. Tudo na mesma transação: se a transferência ou a criação da conta falhar, nada fica e a linha segue pendente.
5. 422 em PT-BR: linha de entrada; destino que não é `Investment` ativo, é a própria conta ou não existe neste tenant (ids de outro tenant não existem no banco do tenant); sem destino nem nome; valor diferente do da linha, com mais de 2 casas ou acima do limite. 409 se a linha não está pendente. Valem a segregação do OFX, o teto do OFX e o período fechado.
6. Desfazer a conciliação avisa para estornar a transferência (nada é estornado).
7. Ajuda da conciliação e de contas atualizadas, com o exemplo de 12/12 e 20/12 (R$ 12,00 de rendimento).

## Decisões
- **2FA:** o resgate não pede 2FA e a transferência entre contas também não; a aplicação segue igual.
- **Conta nova e a regra dos 30 dias:** a transferência para conta criada há menos de 30 dias exige `finance.approve` (regra da FIN-04, mantida). Quem só cadastra e paga cria a conta no diálogo, mas a transferência é recusada (403) e nada fica; escolha uma conta existente ou peça a quem aprova.
- **Detecção na saída:** só CDB, LCI, LCA e poupança, ou aplicação/fundo com contexto financeiro. "Resgate" numa saída não é sinal.
- "Vincular a uma OP paga" continua disponível como segunda opção (a saída pode ser pagamento de algo com nome parecido).
