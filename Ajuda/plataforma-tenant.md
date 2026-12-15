---
titulo: Detalhe do tenant
rota: /plataforma/tenants/$key
aba:
padrao: true
modulo: plataforma
---

## Para que serve
Acompanhar o provisionamento, suspender ou reativar o acesso, mudar o perfil de negócio e liberar módulos para a empresa.

## Como usar
- **Visão geral:** as etapas do provisionamento atualizam sozinhas. Se uma etapa falhar, corrija a causa e clique em **Retomar provisionamento**.
- **Suspender:** informe o motivo. Os usuários veem a página "Acesso suspenso" em segundos. **Reativar** devolve o acesso.
- **Perfis:** os perfis de negócio da empresa, com o histórico. Veja a ajuda da aba.
- **Ambiente de demonstração:** na vitrine, **Restaurar a vitrine agora** a devolve ao estado do modelo de hoje, sem o que os visitantes fizeram (ela fica "em preparo" por alguns minutos). No laboratório, **Recarregar do modelo** faz o mesmo, mas antes guarda uma cópia do banco atual. Nos dois casos, digite a chave da empresa para confirmar. A ação fica na auditoria da Plataforma.
- **Módulos:** ligue ou desligue cada módulo e clique em **Salvar liberação**. O que difere do plano fica marcado como **Exceção** e continua assim se o plano mudar.

## Perguntas frequentes
**Quanto tempo leva para valer?** A liberação e a suspensão valem no próximo acesso dos usuários, sem deploy.

**Quando usar "Restaurar a vitrine agora"?** Antes de uma apresentação, se alguém bagunçou a vitrine de manhã. Exemplo: um visitante cancelou as vendas de ontem na `demo-loja`. Às 9h, você restaura e, às 9h05, a vitrine mostra de novo os 90 dias de história, com o caixa de hoje aberto. A vitrine também volta sozinha toda madrugada, às 3h.

**O laboratório volta sozinho?** Não. O laboratório guarda o que foi feito nele até alguém clicar em **Recarregar do modelo**.
