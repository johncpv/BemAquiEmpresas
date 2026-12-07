---
titulo: Baixas de aplicativos
rota: /app/financeiro/baixas-de-aplicativos
aba:
padrao: true
modulo: finance
---

## Para que serve
Aprovar ou recusar as operações que um aplicativo parceiro pediu (**baixa**, **cancelamento** ou **redução de valor** de um título) e que passaram do **teto de baixas automáticas** do dia. O teto é configurado em Configurações → Integrações → Aplicativos → o aplicativo → **Limites de baixa**.

Exemplo: o teto do aplicativo é de 10 baixas por dia. Às 16h ele informa a 11ª baixa, de R$ 800,00. Ela aparece aqui como **Aguardando aprovação**, com o motivo "Passou da quantidade de baixas do dia". O título continua em aberto e a régua de cobrança fica pausada até alguém decidir.

## Como usar
- A fila abre nas operações **Aguardando aprovação**. Troque a **Situação** para ver as aprovadas, recusadas e não executadas. Com mais de um aplicativo, filtre pelo **Aplicativo**.
- Cada linha mostra o pedido, o título (clique para abrir), a operação, o valor, o motivo e o que ainda resta do teto hoje.
- **Aprovar** executa a operação como o aplicativo pediu e pede o código do 2FA. Se o título mudou desde o pedido (alguém deu baixa, cancelou ou o aplicativo mandou outra versão), a operação fica **Não executada** e o aplicativo é avisado.
- **Aprovar selecionadas**: marque as linhas e aprove até 100 de uma vez. A que não puder ser executada não barra as outras; o resumo mostra quais não passaram e por quê.
- **Recusar** pede o **motivo que vai ao aplicativo** (não reconhecido, duplicidade, valor diferente ou outro) e o **motivo interno**, que fica só no ERP. O título continua como está.

## Quem pode
Quem aprova em Caixa e pagamentos. Quem alterou os limites do aplicativo nas últimas 24 horas não aprova operação dele (segregação de função). Aprovar um cancelamento também pede permissão de editar o Financeiro, e uma baixa de título novo pede a de criar.

## Perguntas frequentes
**Por que o fechamento do mês não aceita?** Enquanto houver operação do aplicativo aguardando na competência, o aceite do fechamento e o fechamento da conciliação ficam barrados. Decida a fila primeiro.
**O aplicativo fica sabendo?** Sim. Ele recebe a resposta 202 com o endereço da operação e, na decisão, o aviso de recusa ou de não execução. A aprovação aparece no próprio título.
