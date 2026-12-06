---
titulo: Fechamento do aplicativo
rota: /app/financeiro/fechamentos/$id
aba:
padrao: true
modulo: finance
---

## Para que serve
Mostra um fechamento de competência enviado pelo aplicativo parceiro: os totais por tipo, as **conferências** feitas na chegada, os avisos e as **linhas por contrato**, com a conta e o centro de custo que o mapa de contas deu a cada linha. É aqui que o Financeiro **aceita** ou **recusa** o fechamento.

## Como usar
- **Resumo**: receita, deduções, repasses, taxas, ajustes e o **resultado** (receita − deduções − repasses − taxas + ajustes).
- **Conferências**: cada uma mostra **Confere**, **Aviso** (não recusa), **Sem dado para conferir** (por exemplo, sem lotes de liquidação no mês) ou **Não enviada** (o aplicativo não mandou aquela parte).
- **Avisos**: **Em trânsito: R$ X** é a diferença entre o que o aplicativo diz que recebeu no mês e a soma dos lotes de liquidação.
- **Adiantamentos de clientes**: saldo inicial, recargas, consumo e saldo final da carteira pré-paga, quando o aplicativo envia.
- **Linhas por contrato**: abra um contrato para ver as linhas, a categoria, a conta, o centro de custo e o memo. O número do contrato leva ao contrato no Comercial.
- **Aceitar fechamento** (quem tem a permissão de aprovar no Financeiro): confira os totais na confirmação e clique **Aceitar**. O resultado entra no DRE e no resultado de cada contrato, na competência, e o mês trava para o aplicativo.
- **Recusar**: escreva o motivo (até 500 caracteres, sem nome, CPF, e-mail ou telefone: ele vai para o aplicativo). Nada entra no DRE; o aplicativo corrige e manda outro.
- Depois do aceite, a tela mostra quem aceitou e quando (ou **Aceito automaticamente**) e oferece **Ver no DRE** e **Ver resultado do contrato**.

## Exemplo
O aplicativo mandou o fechamento de 11/2026 com um contrato, CTR-0001:

| Linha | Valor | Efeito no resultado |
|---|---|---|
| Receita | R$ 1.000,00 | + 1.000,00 |
| Taxa | R$ 50,00 | − 50,00 |
| Ajuste de 10/2026 | − R$ 20,00 | − 20,00 |
| **Resultado** | | **R$ 930,00** |

E consumiu R$ 30,00 de adiantamento do cliente. Ao aceitar:

```
Fechamento 11/2026 (Aguardando aceite)
        │  Aceitar fechamento → confirma R$ 930,00
        ▼
DRE 11/2026 ── conta do mapa: + 930,00 (o ajuste de 10/2026 entra em 11/2026, com a origem)
        │
        ├─ Adiantamentos de clientes: − 30,00 (o consumo baixa o saldo; a receita já está nas linhas)
        ├─ Contrato CTR-0001 → aba Resultado → "Fechamentos do aplicativo": 11/2026 = 930,00
        └─ Aplicativo recebe "period_closing.accepted"; 11/2026 e os meses antes dele travam
```

Depois disso, um lote de liquidação ou outro fechamento com data em 11/2026 é recusado com `period_closed`. O lançamento manual do Financeiro continua livre.

## Contrato cancelado depois do envio
Se um contrato do fechamento foi cancelado (ou concluído antes da competência) depois que o aplicativo mandou o fechamento, o aceite avisa e mostra a lista. Contrato concluído durante ou depois da competência continua valendo para ela. Para lançar o resultado nesses contratos, marque **Confirmo o lançamento nos contratos inativos** e aceite de novo. Sem a confirmação, nada entra.

## Perguntas frequentes
**Mudei o mapa de contas depois que o fechamento chegou. A conta da linha muda?** Não. A linha guarda a conta e o centro de custo que valiam na chegada.

**Duas pessoas clicaram em Aceitar ao mesmo tempo. Lança duas vezes?** Não. Uma vence; a outra vê "Este fechamento já foi aceito por …" e recarrega.

**Errei ao aceitar. Dá para reabrir?** Não existe reabrir competência. Peça ao aplicativo um **ajuste** no próximo fechamento, com a competência corrigida.

**O aplicativo pode aceitar o próprio fechamento?** Não. Aceitar e recusar são só de uma pessoa do Financeiro.
