---
titulo: Minhas horas
rota: /app/projetos/minhas-horas
aba:
padrao: true
modulo: projects
recurso: projects.service_execution
---

## Para que serve
Ver as suas horas da semana nos projetos de serviço, dia a dia, e lançar o que faltou. Assim nenhuma hora trabalhada fica sem custo no projeto.

## Como usar
- A tela abre na semana de hoje (segunda a domingo). Use **Semana anterior** e **Próxima semana** para navegar.
- Cada dia mostra os seus lançamentos, com o projeto, a etapa e a duração, e o total do dia. No alto, o total da semana.
- **Lançar horas** já vem com o projeto e a etapa que você usou por último. Informe o dia, a duração (ex.: `1:30`, `1,5` ou `45min`) e, se quiser, o que foi feito.
- **Iniciar cronômetro** liga o cronômetro na etapa escolhida. Ele aparece no topo de todas as telas até você parar.
- Valores em reais aparecem só para quem tem **Ver custo e margem**.

## Cronômetro
- O início e o fim são marcados pelo relógio do servidor, não pelo seu aparelho. Pode trocar de aba ou de aparelho: a barra mostra o mesmo cronômetro.
- Ao clicar **Parar**, as horas viram um lançamento no dia em que o cronômetro começou, com o custo do cargo.
- Você tem um cronômetro aberto por vez. Para trocar de etapa, pare o atual e inicie outro.
- Aberto há mais de 12 h, a barra avisa: "Cronômetro aberto há {n} h. Pare ou corrija."
- Passou de 24 h, ele não grava: use **Corrigir à mão** e lance as horas pelo diálogo, com o motivo.
- O cronômetro para sozinho quando o projeto é encerrado, o contrato é cancelado ou o funcionário é desligado. Você recebe o aviso "Seu cronômetro em {projeto} foi parado: {motivo}."

## Perguntas frequentes
**Aparece "Seu usuário não está ligado a um funcionário. Peça ao RH."** O RH precisa ligar o seu usuário ao seu cadastro de funcionário. Sem isso, você não lança horas nem usa o cronômetro.

**O projeto que eu quero não aparece na lista.** Só aparecem projetos de serviço em execução ou entregues, nas etapas prontas, em andamento ou aguardando aprovação. Etapa concluída só aceita horas pela aba Horas do projeto, por quem edita projetos.

**Parei o cronômetro e não lançou nada.** Ele ficou menos de 1 minuto aberto, passou de 24 h ou a soma do dia passaria de 24 h. A mensagem diz qual foi; nos dois últimos casos, lance à mão.
