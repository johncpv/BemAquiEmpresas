---
titulo: Limites de baixa do aplicativo
rota: /app/configuracoes/integracoes/aplicativos/$clientId
aba: limites-de-baixa
padrao: false
modulo: partner_apps
---

## Para que serve
Definir até quanto o aplicativo parceiro pode **dar baixa, cancelar ou reduzir o valor** de títulos sozinho, por dia. Passou do teto, a operação não é feita: ela vai para a fila **Financeiro → Baixas de aplicativos** e espera alguém aprovar. Enquanto espera, o título não muda e a régua de cobrança fica pausada.

Exemplo: teto de 10 baixas e R$ 20.000,00 por dia, até R$ 5.000,00 por baixa. A 10ª baixa do dia, que soma exatamente R$ 20.000,00, passa. A 11ª, ou uma baixa de R$ 6.000,00, vai para a fila.

## Como usar
- **Baixas por dia**, **Valor total por dia** e **Valor máximo de uma baixa**: os três limites. O dia é o de Brasília (vira à meia-noite).
- **Uso de hoje** mostra quanto o aplicativo já usou do teto.
- **Últimos 3 meses** mostra a média, o p95 e o maior dia de baixas, contando os dias sem baixa. A **sugestão** é cerca de 2 × o p95, arredondada para cima. **Usar a sugestão** preenche os campos com ela; confira e salve.
- **Alterar limites** pede o código do 2FA. Quem altera os limites não aprova operação do mesmo aplicativo nas 24 horas seguintes.
- **Afrouxar** (subir um limite ou desligar o teto) pede também quem aprova em Caixa e pagamentos. **Apertar** qualquer um que altera os limites pode. O Proprietário é avisado de toda alteração.
- Os valores aparecem e mudam só para quem tem acesso ao Financeiro. Sem esse acesso, só a quantidade de baixas aparece.

## Quando o teto começa
- Aplicativo conectado depois desta versão: o teto nasce ligado, com os padrões da empresa (10 baixas, R$ 20.000,00 por dia e R$ 5.000,00 por baixa) ou com a sugestão, o que for maior.
- Aplicativo que já estava conectado: o teto passa a valer na data mostrada no topo da seção (15 dias depois da atualização), com o maior entre o padrão e o dobro do p95 do histórico. Até lá vale só o aviso do volume do dia.
- Quando o uso passa de 80% do teto em 5 dias do mês, a sua pauta mostra **Ajustar limite**, que abre esta seção já com a sugestão.

## Perguntas frequentes
**Desligar o teto é seguro?** Com o teto desligado, o aplicativo dá baixa em qualquer valor sem aprovação. Desligue só se você confere todo recebimento do aplicativo na conciliação.
**O que acontece com a operação que está na fila se eu subir o teto?** Nada: ela continua esperando a aprovação. O teto novo vale para as próximas.
