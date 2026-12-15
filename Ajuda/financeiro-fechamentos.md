---
titulo: Fechamentos do aplicativo
rota: /app/financeiro/fechamentos
aba:
padrao: true
modulo: finance
---

## Para que serve
O aplicativo parceiro manda, a cada mês encerrado, o **resultado do mês por contrato**: receita, deduções de imposto, custo de repasse, taxas e ajustes. O ERP confere tudo na chegada e só guarda o fechamento que fecha. Aqui você vê, por competência, a situação de cada fechamento, os totais por tipo e o resultado.

Antes do primeiro fechamento, complete o mapa de contas do aplicativo (Configurações → Integrações → Aplicativos → o aplicativo → Mapa de contas), no caminho Fechamento.

## Como usar
- Cada linha é um fechamento: **competência** (o mês), aplicativo, **situação** e os totais. Clique na competência para ver as conferências e as linhas por contrato.
- Com mais de um aplicativo, escolha o **Aplicativo** no filtro.
- **Aguardando aceite**: o fechamento passou nas conferências. Até alguém do Financeiro aceitar, **nada entra no DRE** nem no resultado do contrato. Quem pode aceitar recebe uma notificação quando o fechamento chega.
- **Aceito** / **Aceito automaticamente**: o resultado já está no DRE e no resultado dos contratos, e o mês está travado para o aplicativo. **Recusado**: uma pessoa recusou, com o motivo; nada entrou.
- **Recusados na chegada** lista as tentativas que não passaram, com o motivo de cada contrato. O aplicativo corrige e manda outra.
- Recusado por **Falta o saldo de abertura dos adiantamentos**: clique **Informar saldo de abertura** no próprio aviso (o valor vem preenchido com o que o aplicativo mandou), confira e salve. Depois o aplicativo manda de novo.

## O que o ERP confere na chegada
- A soma das linhas por tipo, o número de linhas e de contratos e o resultado batem com os totais enviados.
- Todo contrato existe, é deste aplicativo e está ativo na competência.
- Todo tipo de linha tem conta e centro de custo no mapa de contas. O tipo sem conta aparece como **Pendente** no mapa.
- O saldo de adiantamentos (carteira pré-paga) fecha: saldo inicial + recargas − consumo = saldo final, no total e em cada contrato.
- A diferença entre o caixa que o aplicativo informou e os lotes de liquidação do mês aparece como aviso **Em trânsito: R$ X**. Não recusa: caixa e competência têm datas diferentes.

## Ordem das competências
Os fechamentos de um aplicativo entram em ordem: o mês seguinte só entra depois do anterior aceito. Mês em andamento ou futuro não entra. Mês já fechado não recebe outro fechamento: a correção vem como **ajuste** no fechamento seguinte, com a competência corrigida.

## Saldo de abertura dos adiantamentos
Se o cliente já tinha crédito pré-pago antes de a empresa ligar o aplicativo, o ERP não conhece esse saldo e recusa o primeiro fechamento que o traz (falha fechada). O Financeiro informa o saldo uma vez, por contrato. Depois que um fechamento aceito usou o saldo, ele não muda mais: a correção é por ajuste.

Exemplo: o contrato CTR-0001 tinha R$ 100,00 de crédito antes da integração e, em 11/2026, consumiu R$ 30,00.

```
Aplicativo manda 11/2026: saldo inicial 100,00 · consumo 30,00 · saldo final 70,00
        │  ERP conhece 0,00 → recusa "Falta o saldo de abertura dos adiantamentos"
        ▼
Financeiro → Informar saldo de abertura: CTR-0001 = 100,00 (a partir de 10/2026)
        │
        ▼
Aplicativo manda de novo → confere (100,00 = 100,00) → Aguardando aceite → Aceitar
        │
        ▼
DRE: Adiantamentos de clientes 100,00 → 70,00
```

## Aceitar sozinho quando não há divergência
Só o Proprietário liga ou desliga esta regra, com o código do aplicativo autenticador; os outros Proprietários são avisados. Ligada, o fechamento que chega com o **caixa conferido com os lotes do mês**, **sem nenhum aviso**, **sem linha de ajuste** e com **todos os contratos ativos** é aceito na chegada e fica marcado **Aceito automaticamente**. Fechamento sem a conferência de caixa, com ajuste ou com qualquer aviso (caixa em trânsito, conferência sem lote) espera uma pessoa. A regra vale para todos os aplicativos da empresa.

## Perguntas frequentes
**Por que o fechamento não aparece no DRE?** Porque ainda está **Aguardando aceite** ou foi **Recusado**. O resultado só entra no DRE depois do aceite.

**O aplicativo pode encerrar o contrato com fechamento aguardando aceite?** Não. O encerramento espera o aceite ou a recusa do fechamento.

**Quem vê esta tela?** Quem pode ver o Financeiro. Ela só aparece no menu quando a empresa usa aplicativos parceiros.
