---
titulo: Canais de venda — Repasse
rota: /app/canais/repasses/$id
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra um repasse do canal por inteiro: esperado × repassado × diferença, pedido a pedido. Abrir e conferir é só leitura; nada é baixado nem lançado até alguém **Confirmar repasse**.

```
esperado    R$ 480,00   (o líquido dos títulos contra o canal)
repassado   R$ 479,50   (o que o canal moveu, sem o saque)
diferença  −R$ 0,50
```

## Como usar
- **Situação** em chip com texto: Repasse ainda não conferido, Sem diferença, Com diferença ou Confirmado.
- O selo **arquivo enviado por {pessoa}** quando o repasse veio de um arquivo enviado pela tela. O selo não sai; a confirmação desse repasse sempre vai exigir a linha do extrato e outra pessoa.
- **Pedidos:** cada pedido com esperado, repassado e diferença (com sinal), o motivo ("Valor diferente", "Dentro da tolerância", "Título já baixado à mão") e as liberações do canal (o termo do canal para cada movimentação). Abra o pedido pelo número.
- **Movimentações sem pedido:** o que o canal moveu e não aponta para um pedido do sistema (ajuste, tarifa avulsa, saque).
- **Despesas:** tipo de tarifa → conta de "Onde lançar cada tarifa" → valor. Sem conta escolhida, aparece "Escolha a conta para lançar {tipo}", com o link para a conta do canal. Só para quem vê o Financeiro.
- **Extrato:** a linha do extrato da conta "Onde o dinheiro cai" com o valor do saque, até alguns dias depois do repasse, ou "Nenhuma linha do extrato encontrada". Com mais de uma linha do mesmo valor, **Confirmar repasse** pede **Linha do extrato do saque**: a primeira da lista é a da data do saque; a outra fica pendente para o repasse dela.
- **Confirmar repasse** (quem aprova nos canais, no computador, com a verificação em duas etapas): mostra antes o efeito, por exemplo "Serão baixados 3 títulos contra o canal, no valor de R$ 720,00, e lançadas despesas de R$ 180,00. Diferença aceita: R$ 0,00.", as decisões que faltam e o que bloqueia, com a ação que resolve. Depois de confirmar, o próximo passo é **Ver o resultado do canal**.
- **A confirmar com a contadora:** selo do bloco Despesas enquanto "Onde lançar cada tarifa" não foi conferido. Não bloqueia.
- **Autoconfirmado:** selo quando quem confirmou também importou o extrato, dentro do parâmetro de autoconfirmação da conciliação (modo e tetos) e com uma única linha do mesmo valor perto da data; os outros Proprietários são avisados. Com outra linha igual, outra pessoa confirma.
- **Relatório do canal:** o arquivo enviado fica disponível até o prazo de guarda do dado do comprador (contado da importação) e só para quem vê o dado do comprador; cada download fica registrado.

## Perguntas frequentes
**O repasse está com diferença. O que faço?** Confira o pedido no painel do canal e, se for o caso, conteste lá. Depois, em **Confirmar repasse**, decida a diferença de cada pedido ("Aceitar como tarifa", "Lançar ajuste" ou "Deixar em aberto") e escreva a justificativa. Nenhuma diferença é resolvida sozinha.

**Confirmei errado. E agora?** **Desfazer a confirmação**, com o motivo e a verificação em duas etapas. As baixas e as despesas são estornadas (nada é apagado), a linha do extrato volta para conciliar e o repasse volta a conferido. Com a data num período de conciliação fechado, o Financeiro recusa. Se um repasse confirmado depois baixou um título do mesmo pedido, desfaça antes a confirmação dele (a mensagem diz qual); depois, desfaça esta. O "Desfazer conciliação" da conciliação bancária não desfaz repasse: ele manda usar **Desfazer a confirmação** aqui.

**Por que não consigo confirmar o repasse que eu enviei?** Quem enviou o arquivo do repasse não confirma: outra pessoa com a permissão de aprovar nos canais confirma (segregação de função).

**Por que não vejo o bloco Despesas nem o extrato?** Eles exigem a permissão de ver o Financeiro. Sem ela, **Confirmar repasse** mostra o efeito em valores, sem a linha do extrato nem as contas contábeis.

**Por que o relatório do canal não aparece para baixar?** Ele só aparece para quem vê o dado do comprador e some no prazo de guarda, contado da importação.

**Um relatório corrigido muda o repasse?** Sim, enquanto o repasse não foi confirmado. O selo "arquivo enviado por" fica, e quem enviou cada arquivo fica registrado.
