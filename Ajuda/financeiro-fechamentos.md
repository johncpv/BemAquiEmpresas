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
- **Aguardando aceite**: o fechamento passou nas conferências. Até alguém do Financeiro aceitar, **nada entra no DRE** nem no resultado do contrato.
- **Recusados na chegada** lista as tentativas que não passaram, com o motivo de cada contrato. O aplicativo corrige e manda outra.

## O que o ERP confere na chegada
- A soma das linhas por tipo, o número de linhas e de contratos e o resultado batem com os totais enviados.
- Todo contrato existe, é deste aplicativo e está ativo na competência.
- Todo tipo de linha tem conta e centro de custo no mapa de contas. O tipo sem conta aparece como **Pendente** no mapa.
- O saldo de adiantamentos (carteira pré-paga) fecha: saldo inicial + recargas − consumo = saldo final, no total e em cada contrato.
- A diferença entre o caixa que o aplicativo informou e os lotes de liquidação do mês aparece como aviso **Em trânsito: R$ X**. Não recusa: caixa e competência têm datas diferentes.

## Ordem das competências
Os fechamentos de um aplicativo entram em ordem: o mês seguinte só entra depois do anterior aceito. Mês em andamento ou futuro não entra. Mês já fechado não recebe outro fechamento: a correção vem como **ajuste** no fechamento seguinte, com a competência corrigida.

## Perguntas frequentes
**Por que o fechamento não aparece no DRE?** Porque ainda está **Aguardando aceite**. O resultado só entra no DRE depois do aceite.

**O aplicativo pode encerrar o contrato com fechamento aguardando aceite?** Não. O encerramento espera o aceite ou a recusa do fechamento.

**Quem vê esta tela?** Quem pode ver o Financeiro. Ela só aparece no menu quando a empresa usa aplicativos parceiros.
