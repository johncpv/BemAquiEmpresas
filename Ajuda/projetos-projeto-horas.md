---
titulo: Projeto de serviço — horas
rota: /app/projetos/$id
aba: horas
padrao: false
modulo: projects
recurso: projects.service_execution
---

## Para que serve
Lançar as horas trabalhadas em cada etapa do projeto de serviço e ver quanto já foi usado contra o previsto. O custo dessas horas entra no custo de mão de obra do projeto (aba **Custos**), para saber se o projeto deu lucro e onde o tempo foi.

## Como usar
- Clique **Lançar horas**. A etapa atual já vem marcada; informe o dia, a duração (ex.: `1:30`, `1,5` ou `45min`) e, se quiser, o que foi feito (até 500 caracteres). Confirme com **Lançar horas**.
- Depois de lançar, o sistema oferece **Lançar outra** e, se o checklist da etapa já estiver completo, **Concluir etapa**.
- Aceitam horas as etapas **Pronta para começar**, **Em andamento** e **Aguardando aprovação**. Etapa que ainda não começou não aceita. Etapa concluída só aceita para quem edita projetos, com motivo.
- O projeto precisa estar **Em execução** ou **Entregue**.
- O dia vai de hoje até o prazo retroativo (7 dias, se a empresa não mudou em Configurações → Parâmetros). A soma das suas horas num dia, neste módulo, não passa de 24 h.
- Quem edita projetos também lança horas para outro funcionário: escolha o funcionário no diálogo. O lançamento mostra "Lançado por" com o nome de quem lançou.

## O que cada um vê
- **Previsto × lançado por etapa:** todos que veem o projeto. A barra fica âmbar acima de 90% do previsto e vermelha acima de 100%, sempre com o número.
- **Por pessoa e todos os lançamentos:** só quem edita projetos ou tem **Ver custo e margem**.
- **Seus lançamentos:** você sempre vê os seus.
- **Valores em reais:** só com **Ver custo e margem**. O salário nunca aparece: o custo vem do custo-hora do cargo.

## Corrigir e excluir
- Você corrige ou exclui os seus lançamentos dentro do prazo retroativo, sem motivo.
- Quem edita projetos corrige ou exclui qualquer lançamento, a qualquer momento, com motivo (até 200 caracteres).
- A correção guarda o antes e o depois no histórico. A exclusão tira o custo do projeto, mas o registro fica guardado.

## Como o custo é calculado
- Custo = minutos × custo-hora do cargo ÷ 60, com 2 casas.
- O cargo e o custo-hora ficam guardados no momento do lançamento. Mesmo numa hora retroativa, vale o custo-hora de hoje.
- **Sem custo-hora:** o cargo não tinha custo-hora no lançamento e o custo ficou zero. Cadastre o custo-hora do cargo em RH > Cargos.
- Corrigir ou excluir grava só a diferença no custo do projeto, então o total sempre bate.

## Perguntas frequentes
**Aparece "Seu usuário não está ligado a um funcionário. Peça ao RH."** O RH precisa ligar o seu usuário ao seu cadastro de funcionário. Sem isso, você não lança horas.

**Aparece "Funcionário afastado nessa data." ou "Funcionário desligado nessa data."** O cadastro do funcionário está afastado ou desligado hoje. Fale com o RH.

**Por que não consigo lançar de uma semana atrás?** Passou do prazo retroativo. Peça a quem edita o projeto para lançar, com motivo.

**As horas de apontamento da fábrica entram nas 24 h?** Não. A soma das 24 h é só das horas lançadas nos projetos de serviço.

**Aparece "Projeto encerrado: custos congelados."** O projeto foi encerrado ou o contrato foi cancelado. As horas não mudam mais.

**Outra pessoa corrigiu o mesmo lançamento ao mesmo tempo.** O sistema grava só uma correção e avisa a outra: recarregue e tente de novo.

**A descrição aparece para o cliente ou em relatórios?** Não. A descrição é dado pessoal: aparece só nesta aba, para quem vê por pessoa (e para você, nos seus lançamentos). Na auditoria, ela aparece mascarada.

## Cronômetro
- **Iniciar cronômetro**, na etapa, liga o cronômetro para você. Ele aparece no topo de todas as telas, com o tempo pelo relógio do servidor, até você clicar **Parar**.
- Ao parar, as horas viram um lançamento do dia em que o cronômetro começou, com origem "Cronômetro". Passou de 24 h, não grava: lance à mão, com o motivo.
- Um cronômetro aberto por pessoa. Quem edita projetos vê os cronômetros abertos neste projeto e pode **Parar** o de outra pessoa.
- O cronômetro para sozinho quando o projeto é encerrado, o contrato é cancelado ou o funcionário é desligado, e a pessoa recebe um aviso.
- Suas horas da semana, de todos os projetos, ficam em **Minhas horas**.

## Exportar e custo recomposto
- **Exportar → Excel** leva os lançamentos que você vê nesta aba. A coluna do funcionário só sai para quem edita projetos ou tem **Ver custo e margem**; o valor em reais, só com **Ver custo e margem**. A descrição nunca sai no arquivo.
- Quando o RH informa o custo-hora de um cargo que estava sem, os lançamentos **Sem custo-hora** desse cargo, nos projetos abertos, ganham o custo sozinhos. Os que já tinham custo não mudam, e projeto encerrado não muda.
