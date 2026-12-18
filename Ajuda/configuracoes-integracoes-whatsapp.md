---
titulo: WhatsApp
rota: /app/configuracoes/integracoes/whatsapp
aba:
padrao: true
modulo: conecta
---

## Para que serve
Mandar os avisos do ERP pelo **WhatsApp oficial que a empresa já usa no Conecta**, sem contratar outro parceiro. O ERP decide se e quando a mensagem sai; o Conecta só entrega e a conversa aparece na caixa de entrada do atendimento.

## Como usar
1. **Conecte o Conecta** em Configurações → Integrações → Conecta.
2. Se a página pedir, **Autorize de novo** para o Conecta mandar WhatsApp.
3. **Ative o WhatsApp oficial no Conecta** (lá, no cadastro do número).
4. Volte aqui e ligue **Enviar avisos pelo WhatsApp do Conecta**. Ligar e desligar pedem o código do autenticador.

A lista **Mensagens recentes** mostra as últimas mensagens, com o telefone mascarado e a situação: aguardando, enviada, entregue, lida, parada no limite do dia, falhou ou cancelada.

## Quem pediu para sair
Quando o cliente pede por telefone, e-mail ou no balcão para não receber mais avisos pelo WhatsApp, informe o telefone dele (com DDI e DDD, como +5511999998888) e clique em **Marcar que pediu para sair**. O ERP para de mandar avisos para esse telefone e cancela os que ainda não saíram. Se o Conecta estiver conectado, ele fica sabendo na hora e também para de mandar os avisos dele para esse número; sem o Conecta, a marca vale só no ERP e, quando ele for conectado, recebe as marcas que já existem. Se a tela pedir **Autorize de novo o Conecta para ele receber estas marcas**, a conexão é de antes desse recurso: autorize de novo em Integrações > Conecta. A resposta é a mesma para o telefone novo e para o que já estava marcado, para a tela não mostrar quem já tinha pedido para sair.

Se o cliente mudar de ideia, use **Marcar que pediu para voltar** e escreva o motivo (por exemplo, "pediu por e-mail em 08/12"). O sistema pede o código da verificação em duas etapas antes de marcar. A marca de saída é limpa, mas os avisos só voltam quando ele aceitar de novo no portal. Quem pediu para sair respondendo SAIR no WhatsApp não volta por aqui: ele volta mandando VOLTAR no WhatsApp. Só quem pode editar as configurações faz essas marcações, e cada uma fica na auditoria, com o motivo e sem o número.

## Limites
- No máximo **500 mensagens por dia** pela conexão e **3 por dia** para o mesmo telefone. Passou disso, a mensagem fica para o dia seguinte e os Proprietários recebem um aviso. Volume fora do normal pode ser abuso.
- A mensagem que o Conecta não confirma em 15 minutos é avisada de novo uma vez. Passado o prazo dela, fica como "O Conecta não confirmou o envio".

## Passos na Central
- Conecta conectado e autorizado a mandar WhatsApp (em Integrações → Conecta, **Autorizar de novo** se a página pedir).
- Número do WhatsApp oficial ativado no Conecta, no cadastro do número. Quem faz: a empresa, no Conecta.
- Avisos pelo WhatsApp ligados nesta tela.

## Checklist na Central
Em **Configurações → Integrações**, o cartão do WhatsApp abre **Passos** com os três passos acima, marcados sozinhos. O número ativado no Conecta fica feito quando a primeira mensagem sai pelo Conecta (enviada, entregue ou lida): até lá, o passo diz "O BemAqui confirma quando a primeira mensagem sair pelo Conecta."

O primeiro passo mostra a situação da conexão do Conecta: "Conexão do Conecta suspensa" (com os avisos ligados, o cartão fica em vermelho, porque as mensagens não saem) ou "A autorização do Conecta vence em 12 dias" (a partir de 30 dias antes, com o cartão em alerta e o botão **Autorizar de novo**, que leva à página do Conecta).

**Baixar roteiro** gera o PDF dos passos com a situação de hoje, sem o número, telefone ou e-mail de ninguém.

## Perguntas frequentes
**Quanto custa?** As mensagens são cobradas pela Meta na conta do WhatsApp que a empresa usa no Conecta.

**O cliente pode parar de receber?** Sim. Se ele responder SAIR no WhatsApp, o Conecta avisa o ERP, que para de mandar avisos para aquele telefone e cancela os que ainda não saíram. Se depois ele mandar VOLTAR, a marca de saída é limpa, mas os avisos só voltam quando ele aceitar de novo no portal. O pedido feito fora do WhatsApp é marcado aqui mesmo, em **Quem pediu para sair**, e o Conecta também fica sabendo.

**O ERP funciona sem o Conecta?** Sim. Sem o Conecta, simplesmente não sai mensagem pelo WhatsApp.

**O código de verificação do atendimento sai por aqui?** Sim. Quando o atendente do Conecta pede o código pelo telefone, ele sai como "Código de verificação" por este envio, com os mesmos limites.

**Quais avisos saem?** Hoje, o código de verificação. Os lembretes de cobrança e de etapa do projeto chegam com as notificações de WhatsApp do portal do cliente.
