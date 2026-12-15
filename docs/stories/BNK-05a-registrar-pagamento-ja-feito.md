# BNK-05a — Registrar pagamento já feito a partir da linha de saída do extrato

| Campo | Valor |
|---|---|
| ID | BNK-05a |
| Título | Na conciliação, a linha de saída sem par oferece "Registrar pagamento já feito": um diálogo cria o título a pagar, a ordem de pagamento e o pagamento com a data, o valor e o recebedor vindos do extrato, com a forma "Já pago no banco", e concilia a linha de uma vez; a aprovação e o 2FA continuam como confirmação |
| Tamanho | M |
| Status | Draft (**dívida de produto**, registrada em 15/12/2026; não implementar antes da revisão de arquitetura, UX e cyber) |
| Requisitos | R-FIN-5 (alçadas e segregação) · R-FIN-6 (pagamento só pela OP) · R-FIN-8 (conciliação) · R-PRP-1 (propositivo) · R-SEC-5 |
| Dependências | BNK-03b (conciliação), FIN-03a/03b (OP e alçada), FIN-10a (autoaprovação configurável), FIN-10b (autoconfirmação da conciliação) |
| Bloqueia | Nenhuma |
| Ordem de execução | Pós-go-live, a definir pelo PO |

## User story
Como **financeiro de uma empresa pequena**, quero **registrar, a partir da linha do extrato, um pagamento que já saiu do banco**, para **regularizar a saída em um passo, com o dado do banco, sem fingir que ainda vou pagar**.

## Contexto
Situação real (PO, 15/12/2026): na conta Inter de uma empresa, "Sem par no banco" mostrou duas saídas, "Pagamento Fatura" de -R$ 472,37 e "Pix Ttrs Servicos" de -R$ 599,60, cada uma com "Vincular a uma OP paga" e "Abrir OP para regularizar". O dinheiro já saiu, mas o caminho de hoje tem seis passos:

```
Hoje (6 passos, 4 telas)                       Com a BNK-05a (1 diálogo)
1. A pagar → Novo título                       Linha -R$ 599,60 "Pix Ttrs Servicos"
2. Forma de pagamento (pede chave Pix!)          └─ Registrar pagamento já feito
3. Criar a ordem                                     ├─ título + OP + pagamento (dados do extrato)
4. Aprovar                                           ├─ aprovação/2FA como confirmação
5. Pagar                                             └─ linha conciliada
6. Voltar à conciliação e vincular
```

- "Abrir OP para regularizar" (`ReconciliationPage.tsx`, `BankOnlyRow`) só abre `/app/financeiro/pagar/novo` com valor, vencimento e descrição na URL.
- A conciliação nunca cria pagamento (BNK-03b CA 8, teste `A_conciliacao_nao_chama_o_pagamento_nem_cria_transacao`): esta story **não** muda isso. Quem cria o pagamento é o caso de uso da OP (`PaymentOrderService`), chamado por um orquestrador fora da pasta `Reconciliation`, e a conciliação só vincula a transação que ele devolveu.
- A forma "Pago fora" (`PaidExternallyMethodContract`, MKT-00i1) existe só do lado do recebimento; o título a pagar não tem forma equivalente.

## Critérios de aceite
1. **Dado** uma linha de saída em "Sem par no banco" que não é tarifa, IOF nem juros, **quando** abro a linha, **então** vejo "Registrar pagamento já feito" antes de "Vincular a uma OP paga" e "Abrir OP para regularizar".
2. **Dado** o diálogo aberto, **então** ele vem preenchido com a data e o valor da linha (travados), o recebedor pelo nome e documento da contraparte do extrato (terceiro existente com o mesmo CPF/CNPJ; sem cadastro, a opção "Cadastrar recebedor" com nome e documento preenchidos), a conta do plano mais usada para esse recebedor (ou a mais usada nas saídas) e a descrição da linha. A forma de pagamento fica "Já pago no banco", sem chave Pix, código de barras nem dados bancários.
3. **Dado** que confirmo, **quando** tenho `finance.pay` e a autoaprovação permite (FIN-10a: Nunca, Só o Proprietário ou Qualquer aprovador, só no 1º nível), **então**, na mesma transação, nascem o título a pagar, a OP aprovada e paga (com a data da linha) e a transação de pagamento, e a linha fica conciliada com ela. A tela mostra "Pagamento registrado" e o próximo passo ("Ver a OP" ou "Próxima linha sem par").
4. **Dado** que a autoaprovação **não** me permite aprovar (modo "Nunca" com mais de um Proprietário, ou alçada de 2 níveis, ou valor acima da minha alçada), **quando** confirmo, **então** o título e a OP nascem "Aguardando aprovação" com a marca "Já pago no banco", a linha fica **pendente e reservada** para essa OP, e quem aprova recebe o aviso. Ao aprovar, a OP é marcada paga com a data da linha e a linha se concilia sozinha; ao recusar, a OP é cancelada e a linha volta a "Sem par no banco".
5. **Dado** a confirmação, **então** o sistema pede o código da verificação em duas etapas de novo (como pagar a OP e lançar sem OP numa saída), e o 2FA vale para quem aprova a OP no caso do CA 4.
6. **Dado** uma linha de arquivo OFX, **então** valem a segregação de quem importou (BNK-03b CA 5, FIN-10b) e o teto `ofx_bank_entry_cap`: quem importou o extrato não registra o pagamento da própria linha, salvo a regra da FIN-10b, que aqui não se aplica (registrar a partir da linha continua com outra pessoa).
7. **Dado** a linha que já foi conciliada ou reservada (outra aba, outra pessoa), **quando** confirmo, **então** 409 "A linha já foi conciliada ou ignorada. Recarregue." e nada é gravado.
8. **Dado** o período de conciliação fechado na data da linha, **então** valem as regras do período fechado (`finance.approve` e motivo).
9. **Dado** qualquer caminho, **então** a auditoria registra o título, a OP, a decisão (com o selo da autoaprovação, se houver), o pagamento e a conciliação, ligados pelo id da linha; o Proprietário é avisado como num pagamento de OP.

## Permissões
- `finance.pay` para registrar; `finance.approve` para a aprovação (ou a autoaprovação da FIN-10a); `parties.create` só para "Cadastrar recebedor".
- Nenhuma ação nova no `ModuleCatalog`. Se a revisão pedir separar "registrar pagamento já feito" de "pagar", a ação entra pelo catálogo com ADR.

## Testes
- Integração (Testcontainers): CA 3 com cada modo da FIN-10a; CA 4 com a reserva da linha, a aprovação que concilia e a recusa que libera; CA 5 sem a prova do 2FA (403 `two_factor_required`); CA 6 (segregação e teto); CA 7 (dupla conciliação, inclusive duas requisições ao mesmo tempo); CA 8.
- Arquitetura: a pasta `Reconciliation` continua sem `PaymentOrderService` nem `PayAsync(`; o orquestrador fica fora dela.
- Vitest: o preenchimento do diálogo a partir da linha (recebedor pelo documento, conta mais usada) e a escolha entre "Pagamento registrado" e "Aguardando aprovação".

## Fora do escopo
- Linha de entrada (recebimento já feito): já existe "Baixar título".
- Pagamento em lote de várias linhas numa OP só.
- Mudar a forma de pagamento de títulos que ainda vão ser pagos.
- Importar a nota fiscal do fornecedor a partir da linha.

## Perguntas ao PO
1. No CA 4 (sem autoaprovação), a linha fica **reservada** para a OP ou continua livre para "Vincular a uma OP paga"? Recomendação: reservada, para não pagar duas vezes no sistema.
2. "Já pago no banco" é uma forma de pagamento nova (visível no título) ou só uma marca da OP? Recomendação: marca da OP, sem aparecer nas formas da tela de cadastro.
3. A conta do plano vem da mais usada para o recebedor ou exige escolha? Recomendação: vem preenchida, editável.
4. Recebedor sem CPF/CNPJ no extrato (descrição só com nome): permitir sem documento? Recomendação: permitir com o nome, marcando "documento a completar".

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | Registrada como dívida de produto (pedido do PO de 15/12/2026), junto com a BNK-05b | Claude Code |
