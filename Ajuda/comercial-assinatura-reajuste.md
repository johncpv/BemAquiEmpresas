---
titulo: Contrato — reajuste anual da assinatura
rota: /app/contratos/$id
aba: reajuste
padrao: false
modulo: subscriptions
---

## Para que serve
Confirmar o reajuste anual da mensalidade sem planilha nem esquecimento. Trinta dias antes do aniversário do contrato, o sistema prepara a proposta com o índice do ano, e você confirma com um clique. O cliente é avisado por e-mail.

## Como funciona
- **Aniversário:** conta da data-base do contrato (o dia em que a assinatura começou), ano a ano.
- **Índice:** IPCA ou IGP-M, buscados nas séries públicas do Banco Central. O sistema soma os 12 meses anteriores ao mês da proposta de forma composta (como os índices são calculados). No contrato com **% fixo**, vale o percentual combinado.
- **Sem deflação:** se o índice do ano der negativo, o reajuste fica em 0%. A mensalidade não cai.
- **Banco Central fora do ar:** a proposta aparece com o índice "a informar". Digite o percentual e o motivo; nada fica travado. Quando o índice chega, a proposta ainda aberta é completada sozinha.

## Como usar
1. Abra o contrato na aba **Assinatura**. A proposta aparece em destaque, assim: "Reajuste de Suporte: IPCA 4,30% — R$ 500,00 → R$ 521,50 a partir de jan/2027".
2. Clique em **Confirmar reajuste**. Confira o percentual. Pode editar, mas aí precisa dizer o motivo.
3. Percentual acima de 30%, ou acima do dobro do índice, pede que você digite **CONFIRMAR**. É uma trava contra erro de digitação.
4. Confirme. É preciso ter a permissão de aprovar em Assinaturas e o código de verificação em dois fatores recente.

Para não reajustar neste ano, use **Dispensar este ano** e informe o motivo.

## A partir de quando vale
O novo valor vale a partir da **primeira mensalidade que ainda não foi emitida** e que vence **pelo menos 30 dias depois do aviso** ao cliente. Ele nunca vale antes do mês do aniversário. Mensalidade já emitida não muda.

A tela mostra até quando confirmar para valer no mês indicado. Se você confirmar depois dessa data, a vigência passa para o mês seguinte.

## Depois de confirmar
- O reajuste entra no histórico do contrato como um **aditivo do tipo Reajuste**, com o valor antes e depois, o índice, o percentual e quem confirmou.
- O cliente recebe um e-mail com o plano, o valor anterior, o novo valor, o índice, o mês em que passa a valer e como contestar.
- Se o cliente não tiver e-mail de cobrança no cadastro, ou se o limite diário de envios tiver acabado, aparece **Aviso não enviado** com o botão **Reenviar**. O reajuste continua confirmado.

## Perguntas frequentes
**O sistema reajusta sozinho?** Não. Ele sugere e você decide. Sem confirmação, o valor não muda. Passado o aniversário, a proposta fica **Vencida**, com alerta no contrato e na sua pauta.

**Quem é avisado da proposta?** Quem pode aprovar Assinaturas recebe uma notificação com o link. A notificação não mostra valores.

**Posso confirmar um reajuste vencido?** Pode. A vigência segue a mesma regra: a primeira mensalidade ainda não emitida que vença pelo menos 30 dias depois do aviso.
