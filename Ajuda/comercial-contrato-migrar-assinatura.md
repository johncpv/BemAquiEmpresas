---
titulo: Contrato — transformar em assinatura
rota: /app/contratos/$id
aba: migrar-assinatura
padrao: false
modulo: subscriptions
---

## Para que serve
Converter um contrato que hoje tem as mensalidades lançadas à mão em assinatura. Depois disso, o ERP passa a cobrar sozinho, sem gerar de novo o que já foi lançado.

## Como usar
1. No contrato, abra a aba **Assinatura** e clique em **Transformar em assinatura**. O botão aparece só em contrato ativo e sem assinatura.
2. **Plano:** escolha o plano (item recorrente). O assistente já traz a mensalidade e o dia do vencimento mais comuns nos títulos, e o início no mês do primeiro título. Confira e ajuste.
3. **Títulos:** o assistente mostra todos os títulos do contrato e do cliente sem contrato: abertos, pagos e com boleto. Ele sugere a competência de cada um pelo mês do vencimento e pelo valor. Nada é vinculado sem você marcar. Corrija a competência quando precisar.
4. **Prévia:** mostra a partir de qual mês o ERP vai gerar, o dia, o valor e as competências já lançadas que ele vai respeitar. Também lista os meses passados sem título, que o ERP **não** vai gerar.
5. **Confirmar:** clique em **Criar assinatura** e informe o código da verificação em duas etapas.

## O que muda nos títulos
Nada. O título continua com o mesmo número, valor, vencimento, boleto e origem. A migração só liga o título à competência. O vínculo fica na auditoria.

## Competências futuras já lançadas
Para cada título aberto de mês futuro, escolha:
- **Manter e cobrar pelo título existente** (padrão): o título segue como está, com a régua de cobrança de sempre.
- **Manter e não enviar nada:** o financeiro cuida dessa competência à mão. A régua não manda lembrete desse título.

O assistente não cancela título. Para trocar um título pela cobrança do ERP, cancele o título pelo fluxo normal do Financeiro e use **Gerar competência agora** em Cobranças de assinaturas.

## Perguntas frequentes
**O que é competência?** O mês a que a mensalidade se refere. Cada competência tem uma única cobrança: o título lançado à mão ou o gerado pelo ERP.

**O ERP pode cobrar em dobro?** Não. Competência com título vinculado nunca ganha outro título, nem pelo job nem pelo "Gerar competência agora".

**E o mês passado sem título?** O ERP não gera sozinho para não nascer título vencido. Se for cobrar, use **Gerar competência agora** em Cobranças de assinaturas.

**Errei a migração. E agora?** Enquanto o ERP não gerou nenhuma cobrança, use **Desfazer migração** na aba Assinatura. A assinatura é cancelada e os títulos ficam como estavam. Depois disso, só pelo cancelamento da assinatura.

**Quem pode migrar?** Quem aprova Assinaturas e vê o Financeiro, com a verificação em duas etapas recente.

**Posso lançar parcelas de mensalidade à mão depois?** Não lance: as mensalidades desse contrato passam a ser cobradas pela assinatura.
