---
titulo: Contrato — resultado
rota: /app/contratos/$id
aba: resultado
padrao: false
modulo: projects
---

## Para que serve
Ver num lugar só se o contrato dá dinheiro: quanto ele vale, quanto já foi faturado e recebido, quanto custou e qual a margem, somando o projeto e a assinatura do mesmo contrato.

## Como usar
- **Contratada:** nos **Marcos**, o valor vigente do contrato (o original mais os aditivos aprovados); na **Assinatura**, as mensalidades, multas e diferenças já emitidas. A cortesia não tem título e não entra.
- **Faturada:** os títulos já emitidos. A parcela prevista (que ainda espera o evento, como a entrega) e a cancelada ficam de fora. Não é a nota fiscal. O marco recebido antes da implantação conta como faturado e recebido.
- **Recebida:** a soma das baixas. **A receber** é a faturada menos a recebida. **Vencida** é o saldo dos títulos com vencimento antes de hoje: o link **cobrar** abre o contas a receber do cliente só com os vencidos.
- **Custo e margem** (só para quem tem a permissão de ver o custo dos projetos): o custo orçado, o realizado e o projetado do projeto do contrato, pela mesma conta da aba Custos do projeto. A **margem prevista** é a contratada menos o custo orçado; a **margem atual** é a contratada menos o custo projetado (o que já foi gasto mais o que ainda falta). Quando a atual fica abaixo da prevista, aparece o desvio e o link **Ver custos do projeto**.
- **MRR do contrato** (só para quem vê Assinaturas): a receita recorrente do contrato neste mês, pela mesma conta do painel Receita recorrente, e o ARR (MRR × 12).
- A tabela mostra cada número por origem (Marcos, Assinatura e Total). No celular, cada origem vira um cartão. Quem não vê Assinaturas não vê a linha **Assinatura** (aparece "Assinatura: sem acesso"), mas o **Total** continua somando tudo.
- **Fechamentos do aplicativo** (contrato externo de aplicativo parceiro): cada fechamento mensal **aceito** no Financeiro aparece por competência, com a receita, as deduções, o custo de repasse, a taxa, os ajustes e o resultado do contrato. Não há título a pagar por trás: o número vem do fechamento. O ajuste de um mês anterior mostra a origem ("ajusta 10/2026"). Custo de repasse, taxa e resultado só para quem vê o custo dos projetos. A competência leva ao fechamento.

  Exemplo: o contrato CTR-0001 teve dois fechamentos aceitos.

  ```
  CTR-0001 → Resultado → Fechamentos do aplicativo
     10/2026  receita 1.000,00 − taxa 50,00                       = 950,00
     11/2026  receita   100,00 + ajuste −20,00 (ajusta 10/2026)   =  80,00
     Total                                                        = 1.030,00
  ```

## Perguntas frequentes
**Por que não vejo a aba Resultado?** Ela mostra faturado e recebido, que são dados do financeiro: precisa da permissão de ver o financeiro. Fale com o administrador.

**Por que não aparece o custo?** Custo e margem exigem a permissão de ver o custo dos projetos.

**O contrato só de assinatura não tem custo?** O custo direto é lançado no projeto (títulos a pagar, horas, material e impostos das notas). Contrato sem projeto mostra custo zero e o aviso "Contrato sem projeto: não há custo direto lançado".

**Por que a margem prevista está "Sem orçamento de custo"?** O projeto não tem custo orçado. A margem seria 100%, o que é falta de orçamento, não um bom negócio. Preencha o orçado do projeto.

**E o contrato externo (de aplicativo parceiro)?** A aba funciona igual, mas sem custo orçado: a receita vem dos títulos que o aplicativo enviar e o custo é o lançado no projeto de serviço. Enquanto o aplicativo não enviar títulos, os números ficam em zero. O resultado do mês que o aplicativo manda no fechamento aparece em **Fechamentos do aplicativo**, depois do aceite no Financeiro.
