---
titulo: Fechamento do aplicativo
rota: /app/financeiro/fechamentos/$id
aba:
padrao: true
modulo: finance
---

## Para que serve
Mostra um fechamento de competência enviado pelo aplicativo parceiro: os totais por tipo, as **conferências** feitas na chegada, os avisos e as **linhas por contrato**, com a conta e o centro de custo que o mapa de contas deu a cada linha.

## Como usar
- **Resumo**: receita, deduções, repasses, taxas, ajustes e o **resultado** (receita − deduções − repasses − taxas + ajustes).
- **Conferências**: cada uma mostra **Confere**, **Aviso** (não recusa), **Sem dado para conferir** (por exemplo, sem lotes de liquidação no mês) ou **Não enviada** (o aplicativo não mandou aquela parte).
- **Avisos**: **Em trânsito: R$ X** é a diferença entre o que o aplicativo diz que recebeu no mês e a soma dos lotes de liquidação.
- **Adiantamentos de clientes**: saldo inicial, recargas, consumo e saldo final da carteira pré-paga, quando o aplicativo envia.
- **Linhas por contrato**: abra um contrato para ver as linhas, a categoria, a conta, o centro de custo e o memo. O número do contrato leva ao contrato no Comercial.

## Perguntas frequentes
**Mudei o mapa de contas depois que o fechamento chegou. A conta da linha muda?** Não. A linha guarda a conta e o centro de custo que valiam na chegada.

**Como aceitar o fechamento?** O aceite e a recusa por pessoa ainda não estão nesta versão. Enquanto isso, o fechamento fica **Aguardando aceite** e nada entra no DRE.
