---
titulo: Cobranças de assinaturas
rota: /app/financeiro/assinaturas
aba: assinaturas
padrao: true
modulo: finance
---

## Para que serve
Acompanhar a cobrança mensal das assinaturas: todo dia, às 06:00, o sistema lança em A receber o título de cada mensalidade que vence nos próximos dias, emite o boleto com Pix pelo Inter e envia ao contato de cobrança do cliente.

## Como usar
- Cada linha é uma **competência**: o mês a que a mensalidade se refere. O título sai alguns dias antes do vencimento (a **antecedência**, que vem 10 dias).
- Os chips mostram a situação: **Gerado** (título lançado, boleto a caminho), **Boleto enviado**, **Sem boleto**, **Paga**, **Em atraso** e **Cortesia** (mês de carência, sem título).
- Filtre por cliente ou pelo mês da competência.
- **Sem boleto** traz o motivo. O sistema tenta de novo sozinho (3 vezes em 24 horas). Depois disso, use **Tentar de novo** ou, se o cliente precisa saber já, **Enviar sem boleto** (o cliente recebe só o valor e o vencimento). O envio sem boleto fica liberado só depois das tentativas automáticas e vale uma vez por mensalidade. O boleto sai depois, num segundo e-mail, quando você usar **Tentar de novo** e o banco emitir.
- Com a emissão automática desligada, o título é lançado e fica esperando: a linha mostra **Emitir boleto**, e o alerta "assinaturas sem boleto" conta essas mensalidades até alguém emitir.
- Em **Parâmetros**, ajuste a antecedência (de 1 a 45 dias), ligue ou desligue a emissão automática do boleto e veja a conta de receita das mensalidades.

## Perguntas frequentes
**O Inter ainda não liberou a cobrança. E agora?** O título fica salvo em A receber, com o valor e o vencimento certos. O boleto sai quando a conta for liberada: depois disso, use **Tentar de novo**.

**Por que o primeiro mês veio menor?** O contrato escolheu o 1º mês **proporcional**: o valor é a mensalidade vezes os dias de uso dividido pelos dias do mês. A descrição do título mostra "proporcional a n dias".

**O vencimento do primeiro título não caiu no dia combinado.** Quando o dia combinado fica a menos de 3 dias do início, o primeiro vencimento vai para o início mais 3 dias, para o cliente ter tempo de pagar.

**Mudei o valor da assinatura. Os títulos já lançados mudam?** Não. Vale o valor vigente na competência; o que já foi lançado fica como está.

**A mensalidade entra no DRE em que mês?** No mês da competência, na conta "Receita de assinaturas" (a confirmar com a contadora). Para trocar a conta, é preciso a permissão de aprovar no Financeiro.

**Aparece no fluxo de caixa?** Sim. Os meses seguintes das assinaturas ativas, até 12 meses, entram como "Assinaturas previstas", sem criar título.

**A régua de cobrança vale para as mensalidades?** Vale, como para qualquer título com boleto. A pausa por cliente ou por título também. A mensalidade ainda sem boleto fica fora da régua (motivo "Sem boleto"), salvo se você já usou **Enviar sem boleto**: o cliente não recebe lembrete do que ainda não recebeu.
