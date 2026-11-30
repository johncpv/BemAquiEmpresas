---
titulo: Contrato — trocar plano, suspender e cancelar a assinatura
rota: /app/contratos/$id
aba: ciclo-de-vida
padrao: false
modulo: subscriptions
---

## Para que serve
Fazer a cobrança acompanhar o que foi combinado com o cliente: trocar de plano ou de valor, pausar a assinatura, cancelar com a multa certa e encerrar no fim do prazo. Tudo fica no histórico da assinatura, com quem fez, quando e o motivo.

## Como usar
As ações ficam no cartão da assinatura, na aba **Assinatura** do contrato. Cada uma aparece só quando cabe na situação e na sua permissão.

### Trocar plano
1. No cartão da assinatura, clique em **Trocar plano**. O formulário já vem com o plano e o valor de hoje.
2. Escolha o novo plano (ou mantenha o mesmo e mude só o valor), a fidelidade e o prazo. Marque **Reiniciar a fidelidade** se o cliente assumiu um novo período mínimo.
3. Informe o motivo (até 200 caracteres, sem dado pessoal) e **Propor troca**. Quem aprova Assinaturas é avisado.
4. A aprovação mostra o antes e o depois e o mês em que o plano novo começa a valer. Ela pede o código de verificação em dois fatores recente. Quem propôs não aprova a própria troca, a não ser que seja o único Proprietário com essa permissão.

**A partir de quando vale:** do primeiro mês que ainda não tem título. Mensalidade já emitida não muda. A troca vira um **aditivo do tipo Assinatura** no contrato.

**Diferença proporcional (opcional):** com a opção ligada, o aumento dos dias que faltam no mês corrente (e dos meses já titulados até a vigência) sai num título à parte. Só entram os meses com mensalidade emitida e não cancelada: mês suspenso, de cortesia ou migrado não entra. Queda de plano não gera crédito.

**Reajuste:** a troca dispensa o reajuste anual que estava aberto. O próximo reajuste conta um ano a partir da vigência do plano novo e incide sobre o valor novo.

### Suspender e retomar
- **Suspender** pede o motivo. A partir daí, nenhuma mensalidade nova é gerada. As que já foram geradas continuam em aberto: a tela lista os títulos para você cancelar pelo Financeiro, se não for cobrar. Sem acesso ao Financeiro, você vê só a quantidade e o total.
- **Retomar** volta a cobrar a partir do próximo vencimento depois do dia da retomada. Os meses em que ficou suspensa não são cobrados depois.
- **Sugerir suspensão por atraso:** ligue a regra e escolha os dias (de 5 a 90). Quando uma mensalidade passar desse atraso, quem pode editar Assinaturas recebe o aviso e o cartão mostra **Suspender**. O sistema nunca suspende sozinho. O lembrete ao cliente continua pela régua de cobrança.

### Cancelar
1. Clique em **Cancelar assinatura** e informe a data do pedido do cliente e o motivo. A data vai até 3 dias atrás; mais antiga, só quem aprova Assinaturas.
2. Antes de confirmar, a prévia mostra:
   - a **última mensalidade cobrada**: a do mês em que termina o aviso prévio;
   - os **meses de fidelidade** que faltam depois dela e a **multa** (mensalidade vigente × meses que faltam × % do contrato);
   - os títulos de meses posteriores que serão cancelados (com o boleto) e os que ficam porque já têm baixa (sem acesso ao Financeiro, só a quantidade e o total);
   - os títulos **vencidos** que serão cancelados, com o total.
3. Digite **CANCELAR** e confirme. É preciso a permissão de cancelar assinatura e o código de verificação em dois fatores recente. Se o cancelamento cancelar título vencido, ou se os títulos somarem mais que o limite de cancelamento do Financeiro, só quem aprova em Caixa e pagamentos confirma. O Proprietário é avisado dos títulos cancelados.

A multa sai num título próprio, "Multa por rescisão antecipada", com vencimento em 10 dias, boleto e e-mail como a mensalidade.

**Dispensar ou reduzir a multa:** só quem aprova Assinaturas, informando o motivo. Fica no histórico como "Multa dispensada" e o Proprietário é avisado.

**Desfazer o cancelamento:** até o dia do fim e com a multa ainda sem baixa, quem aprova Assinaturas pode desfazer (com o código em dois fatores). A multa é cancelada. Se o cancelamento cancelou mensalidades já geradas, não dá para desfazer: crie uma assinatura nova.

## Encerramento e contrato
- Sem prazo final (o padrão), a assinatura renova sozinha até ser cancelada. A fidelidade é o período mínimo, não o fim.
- Com prazo final (definido na troca de plano), a assinatura vai a **Encerrada** depois do último dia do prazo, mesmo se estiver suspensa.
- Quando todas as assinaturas acabaram (encerradas, ou canceladas com o fim já passado) e não há projeto aberto, o contrato fica **Concluído**.
- Para cancelar o contrato inteiro, cancele antes as assinaturas por aqui (com a prévia e a multa).

## Perguntas frequentes
**Por que a última mensalidade é a do mês que vem?** Por causa do aviso prévio. Com 30 dias de aviso, um pedido no dia 10 termina no dia 10 do mês seguinte, e esse mês é cobrado.

**O que escrevo no motivo?** Só o motivo comercial, em até 200 caracteres. Não registre dado pessoal (CPF, telefone, saúde): o motivo fica no histórico e na auditoria.

**Título com baixa é cancelado?** Nunca. Ele fica, e a tela avisa para falar com o financeiro.

**O que acontece se a cobrança do dia rodar enquanto eu cancelo?** Nada em dobro: a cobrança e o cancelamento esperam um pelo outro, e a cobrança confere de novo se o mês ainda deve ser cobrado.
