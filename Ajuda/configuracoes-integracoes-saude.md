---
titulo: Saúde da integração
rota: /app/configuracoes/integracoes/aplicativos/$clientId
aba: saude
padrao: false
modulo: partner_apps
---

## Para que serve
Mostrar num lugar só se o aplicativo está mandando tudo e o que está pendente, para você agir antes de o mês não fechar. A aba junta a conexão, o lote de cada dia, o fechamento do mês, os avisos do ERP ao aplicativo, as chaves sem mapa, as conferências automáticas e as últimas chamadas recusadas.

## Como usar
- **Conexão**: a situação e até quando a autorização vale. Para conectar ou autorizar de novo, use a aba **Visão geral**.
- **Pendências**: cada linha diz o que falta e tem o botão que leva direto à tela que resolve: **Ver liquidações**, **Conciliar**, **Abrir o mapa**, **Abrir o fechamento** ou **Ver eventos enviados**.
- **Lote por conta**: a data e a situação do último lote, quantos dias úteis sem lote e o aviso "Falta o lote de dd/mm".
- **Fechamento de competência**: a competência aberta, o último fechamento e as recusas dos últimos 30 dias.
- **Conferências**: cada uma mostra **Confere** ou a diferença em valor.
- **Últimas recusas**: data, rota, código e mensagem das chamadas que o ERP recusou.
- **Prazo do lote**: quantos dias úteis o aplicativo tem para mandar o lote de um dia. O padrão é 2. Só quem pode editar aplicativos parceiros e o Financeiro altera.

## Exemplo
O aplicativo manda todo dia o lote da conta "Gateway". Na segunda-feira, 10/11, entrou dinheiro na conta (o extrato mostra), mas o lote de 10/11 não chegou. Com o prazo de 2 dias úteis:

```
seg 10/11  movimento no extrato, sem lote
ter 11/11  1º dia útil do prazo
qua 12/11  2º dia útil do prazo
qui 13/11  "Falta o lote de 10/11" aparece aqui e na pauta do Financeiro
```

Dia sem extrato não cobra lote: sem movimento, não há o que o aplicativo mandar.

## Quem vê o quê
- Quem pode ver aplicativos parceiros vê a aba.
- Os valores (líquido do lote, resultado do fechamento e a diferença das conferências) aparecem só para quem também tem acesso ao Financeiro.
- O lote que falta entra na **Minha pauta** de quem tem acesso ao Financeiro.

## Perguntas frequentes
**Por que a aba diz "Ainda não recebemos nada deste aplicativo."?** O aplicativo ainda não mandou lote, fechamento, cadastro nem teve chamada recusada. Depois do primeiro envio, a saúde aparece.

**As recusas mostram o que o aplicativo mandou?** Não. Ficam só a data, a rota, o código e a mensagem do ERP, sem o conteúdo da chamada e sem dado pessoal. Elas somem depois de 30 dias.

**Como corrijo um lote recusado?** Quem corrige é o aplicativo, mandando o lote de novo. Use o código da recusa para conversar com o suporte do aplicativo.

**O que é "O aplicativo cancelou, reduziu o valor ou informou o recebimento de … títulos hoje"?** Um alerta: no dia, o aplicativo cancelou, baixou o valor ou informou como pagos 10 títulos ou mais, ou 20% ou mais dos títulos abertos dele. Pode ser uma correção em lote legítima, mas confira com o aplicativo antes de seguir. **Ver títulos** abre a lista de contas a receber.

**Os títulos recusados ficam zerados.** A contagem considera as chamadas de título a receber dos últimos 7 dias. Se o aplicativo não manda títulos pelo ERP, ela fica em zero.
