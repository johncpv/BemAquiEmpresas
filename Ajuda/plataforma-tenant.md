---
titulo: Detalhe do tenant
rota: /plataforma/tenants/$key
aba:
padrao: true
modulo: plataforma
---

## Para que serve
Acompanhar o provisionamento, suspender ou reativar o acesso, mudar o perfil de negócio, liberar módulos e decidir a cobrança real e a emissão fiscal da empresa.

## Como usar
- **Visão geral:** as etapas do provisionamento atualizam sozinhas. Se uma etapa falhar, corrija a causa e clique em **Retomar provisionamento**.
- **Suspender:** informe o motivo. Os usuários veem a página "Acesso suspenso" em segundos. **Reativar** devolve o acesso.
- **Perfis:** os perfis de negócio da empresa, com o histórico. Veja a ajuda da aba.
- **Ambiente de demonstração:** na vitrine, **Restaurar a vitrine agora** a devolve ao estado do modelo de hoje, sem o que os visitantes fizeram (ela fica "em preparo" por alguns minutos). No laboratório, **Recarregar do modelo** faz o mesmo, mas guarda o laboratório atual como cópia (substituída a cada recarga). Nos dois casos, digite a chave da empresa para confirmar. O pedido fica na auditoria da Plataforma, mesmo quando é recusado.
- **Liberações:** a cobrança real e a emissão com valor fiscal pedidas pela empresa: aprovar, recusar ou suspender, com o código do autenticador. Veja a ajuda da aba.
- **Módulos:** ligue ou desligue cada módulo e clique em **Salvar liberação**. O que difere do plano fica marcado como **Exceção** e continua assim se o plano mudar.

## Perguntas frequentes
**Quanto tempo leva para valer?** A liberação e a suspensão valem no próximo acesso dos usuários, sem deploy.

**Quando usar "Restaurar a vitrine agora"?** Antes de uma apresentação, se alguém bagunçou a vitrine de manhã. Exemplo: um visitante cancelou as vendas de ontem na `demo-loja`. Às 9h, você restaura e, às 9h05, a vitrine mostra de novo os 90 dias de história, com o caixa de hoje aberto. A vitrine também volta sozinha toda madrugada, às 3h.

**O laboratório volta sozinho?** Não. O laboratório guarda o que foi feito nele até alguém clicar em **Recarregar do modelo**.

**Por que apareceu "Já há uma operação em andamento neste ramo"?** Cada ramo faz uma coisa por vez: gerar o modelo, avançar, restaurar a vitrine ou recarregar o laboratório. Exemplo: às 3h10, a madrugada ainda está avançando o modelo da `loja`; quem pedir **Restaurar a vitrine agora** nessa hora recebe o aviso. Espere alguns minutos e tente de novo.

**E se a recarga do laboratório falhar?** Ele fica "em preparo" e uma nova recarga é recusada, para não apagar a cópia do laboratório anterior. Peça a quem opera a plataforma para conferir pelo runbook dos ambientes de demonstração.
