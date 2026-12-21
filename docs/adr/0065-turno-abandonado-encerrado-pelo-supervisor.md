# ADR 0065 — Turno abandonado: o supervisor encerra o turno de outro operador

| Campo | Valor |
|---|---|
| Status | **Aceita (21/12/2026).** Decisão do PO (John) em 21/12/2026, na story PDV-18 |
| Complementa | **ADR 0048** (operador do caixa, PIN e aparelho). A exceção do PIN de supervisor (PP-11: quem tem `*.approve` tem PIN só para aprovar no caixa de outro, nunca para operar) ganha **uma** ação a mais: encerrar o turno aberto de outro operador |
| Não altera | Uma sessão aberta por caixa; fechamento cego; cálculo da quebra e tolerância (CX-02); lançamentos do fechamento (CX-03); "nada entra depois do Fechar caixa" (venda atrasada vai para as Pendências do PDV); quem tem `*.approve` continua sem entrar no caixa por PIN |

## Contexto

Em 21/12/2026, na vitrine do supermercado, o Caixa 01 tinha um turno aberto pelo aparelho anterior. O aparelho novo mostrava "Este caixa já está aberto por Caio Amostra desde 11:47" e ninguém seguia: o operador que abriu não estava mais lá, o supervisor não entra no caixa por PIN (ADR 0048) e a retaguarda só sabia **reabrir** caixa fechado. O caixa ficou preso.

Isso acontece em loja de verdade em três situações: o operador vai embora sem fechar, o aparelho quebra ou é trocado no meio do turno, e a troca de turno em que o anterior esquece de fechar. A revisão de varejo de 20/12/2026 já tinha marcado o caso como pendente de decisão.

Havia um segundo defeito, escondido: o aparelho novo (época nova do caixa) não sabia do turno aberto no servidor, deixava abrir outro turno por cima, e a abertura ia para as Pendências do PDV.

## Decisão

1. **No aparelho**, a tela "Este caixa já está aberto por X" ganha **Encerrar turno com o supervisor**. O supervisor informa o motivo, faz a **contagem cega** da gaveta e dos comprovantes e confirma com o **PIN de supervisor** (o mesmo dos cancelamentos). O turno é encerrado e o operador que está no caixa abre o dele em seguida.
2. **Na retaguarda**, em Loja → Caixas, o turno aberto ganha **Encerrar turno** para quem tem `sales.approve`. Pede o motivo e a contagem, ou **Sem contagem**.
3. **Quem pode.** No aparelho, o supervisor precisa de `pos.cancel_sale` (a mesma permissão do cancelamento de venda; não nasce permissão nova). Na retaguarda, `sales.approve` (a mesma de aprovar e reabrir caixa). **Quem abriu o turno não o encerra por esse caminho**, em nenhum dos dois: ele fecha o próprio caixa pelo "Fechar caixa".
4. **Conferência no servidor.** O encerramento sobe como evento `CashSessionEndedBySupervisor`, citando a aprovação. A aprovação é da ação `CloseShift`, presa à loja, ao caixa, ao aparelho, ao operador que pediu, ao supervisor, **àquele turno** e **àquela contagem** (leva o total contado e o fundo que fica); vale 10 minutos, pelo relógio do servidor, e **um evento só**. Sem ela, com a aprovação de outra ação ou com contagem diferente da aprovada, o evento vai para a quarentena e o turno continua aberto. **Esse evento não se libera da quarentena**: o caminho, nesse caso, é o "Encerrar turno" da retaguarda. Quem abriu o turno também não **pede** o encerramento dele a um supervisor.
5. **Só com internet.** O código sem internet do supervisor não vale para encerrar turno: o aparelho precisa do servidor para saber que o turno existe e o servidor precisa conferir o PIN.
6. **Sempre passa pela conferência.** O esperado é calculado no servidor e a quebra por forma é a de sempre, mas o turno encerrado por outra pessoa vai **sempre** para a conferência (motivo "Turno encerrado por outra pessoa"), mesmo dentro da tolerância: quem encerrou contou a gaveta de outro e, na retaguarda, vê o esperado. Aprovada a conferência, o recolhimento ao Cofre e os lançamentos financeiros são os do fechamento normal. O caixa fica livre para o próximo turno já no encerramento, sem esperar a conferência. O número de vendas esperado é o das vendas que **já chegaram**: o encerramento não espera venda do aparelho antigo.
7. **Sem contagem** (só na retaguarda): o contado entra **zerado** e o turno vai **sempre** para a conferência, com o motivo "Turno encerrado sem contagem". Quem aprova o fechamento depois assume a diferença, com motivo, como em qualquer conferência.
   **Quem encerrou não aprova nem reabre o próprio encerramento** (como quem operou ou contou). A exceção é o **Proprietário**: numa loja em que só ele aprova vendas, o fechamento ficaria parado para sempre; o Proprietário responde pelo caixa inteiro e o ato fica no nome dele.
8. **Rastro.** O turno guarda quem encerrou, quando e o motivo (`ended_by`, `ended_at`, `end_reason`), a auditoria registra a mudança, o Proprietário recebe um aviso e, quando feito no aparelho, a aprovação aparece em Loja → Aprovações com o tipo "Encerramento de turno".
9. **O aperto de mão passa a dizer o turno aberto do caixa** (`openCashSession`: turno, operador, desde quando e época). Com isso o aparelho de época nova mostra a tela de caixa ocupado em vez de abrir outro turno por cima.

## Consequências

- O caixa nunca fica preso por falta de quem abriu: há sempre dois caminhos (aparelho e retaguarda), os dois com outra pessoa, motivo e rastro.
- Venda do aparelho antigo que chegar depois do encerramento segue a regra de sempre: Pendências do PDV.
- O supervisor conta a gaveta de outra pessoa. É o risco aceito: a contagem é cega, fica no nome dele, passa pela conferência de um terceiro e o Proprietário é avisado.
- Na retaguarda a contagem não é cega (quem aprova vendas vê o esperado). Por isso o encerramento vai sempre para a conferência de outra pessoa.
- Se o evento de encerramento cair na quarentena, o aparelho já liberou a abertura do próximo turno; essa abertura vai para as Pendências do PDV (comportamento anterior a esta ADR) até alguém encerrar o turno antigo pela retaguarda.
- O encerramento pelo supervisor no aparelho **não imprime** o comprovante de fechamento; o relatório sai pela retaguarda (Via do gerente).
- Migration aditiva: três colunas anuláveis em `pos.cash_sessions`.

## Alternativas descartadas

- **Deixar o supervisor entrar no caixa por PIN e fechar como operador.** Quebra a ADR 0048 (quem aprova não opera) e apagaria a diferença entre quem vendeu e quem fechou.
- **Permissão nova (`pos.close_shift`).** Exigiria configurar grupos antes de destravar o caixa. O perfil que já cancela venda é o fiscal de caixa; o que já aprova caixa é o gerente.
- **Fechar sozinho depois de N horas.** Fecharia sem contagem e sem responsável; contraria o princípio de que efeito financeiro exige confirmação.
