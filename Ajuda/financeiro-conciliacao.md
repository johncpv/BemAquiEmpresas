---
titulo: Conciliação bancária
rota: /app/financeiro/conciliacao
aba:
padrao: true
modulo: finance
---

## Para que serve
Conferir, lado a lado, o extrato que o banco informou com o que o sistema registrou, e achar na hora o que entrou ou saiu sem registro. Com tudo conciliado e o saldo do banco igual ao do sistema, quem aprova em Caixa e pagamentos fecha o período.

## Como usar
- Escolha a **conta** e o **período**. Cada linha mostra um **par**: a linha do banco à esquerda, a transação do sistema à direita e, no meio, o motivo da sugestão e a confiança.
- **Conciliar** aceita a sugestão. Com o foco na linha, a tecla **Enter** faz o mesmo. **Aceitar todas de confiança alta** concilia de uma vez os pares de confiança Alta, depois de mostrar a lista com os valores e o total.
- **Escolher à mão** abre as transações não conciliadas da conta para você marcar uma ou mais. A soma precisa ser igual ao valor da linha. Também dá para juntar várias linhas do banco numa só transação, em "No sistema, não no banco" → **Escolher linhas**.
- **Sem par no banco** lista as linhas do banco sem transação no sistema:
  - Tarifa, IOF, juros ou rendimento: **Lançar sem OP**. O diálogo vem com o tipo, a conta do plano mais usada e a data e o valor da linha (travados). Lançar é de quem paga em Caixa e pagamentos; numa saída, o sistema pede de novo o código da verificação em duas etapas. O Proprietário é avisado e o lançamento entra em "Movimentos sem OP" no extrato da conta.
  - Resgate de aplicação (a descrição tem CDB, LCI, LCA, resgate ou poupança, ou "aplicação" ou "fundo" com contexto financeiro, como "Aplicação automática" ou "Fundo DI"; ou a linha é do tipo Rendimento): a linha mostra o aviso **"Resgate de aplicação não é receita"**. Use **Resgate de aplicação**: o valor aplicado volta como **transferência** da conta de aplicação para esta conta (fora da DRE) e só o **rendimento** entra como receita, pela conta de receita financeira mais usada. O diálogo vem com a linha inteira como valor aplicado; informe o rendimento e o valor aplicado acompanha. A soma precisa ser igual à linha. Sem conta de aplicação, quem cadastra contas cria a "Conta de aplicação" ali mesmo, marcando a confirmação, e informa **quanto estava aplicado antes deste resgate** (vem com o valor aplicado que voltou, e a conta fica em zero depois do resgate); esse valor vira o saldo inicial da conta na data da linha, e a dica logo abaixo mostra o saldo calculado (por exemplo, R$ 502,65 aplicados menos R$ 400,80 que voltaram: "a conta fica com R$ 101,85 depois deste resgate"; só diz "zero" quando zera). Se a conta de aplicação escolhida for ficar negativa, o diálogo avisa e oferece **Ajustar saldo**. Lançar é de quem paga em Caixa e pagamentos, como a transferência. Se a linha for só o rendimento (sem dinheiro aplicado voltando), use **Só rendimento (sem resgate)**. Na linha do tipo Rendimento sem palavra de resgate, **Só rendimento** vem primeiro, e o resgate, se escolhido, não vem com a linha inteira como valor aplicado.

    Exemplo: você aplicou R$ 400,00 e resgatou R$ 400,80.

    ```
    Linha do banco: Cdb Credito Banco Inter S A   +R$ 400,80
    ├── Transferência  Conta de aplicação Inter → Inter   R$ 400,00  (fora da DRE)
    └── Rendimento sem OP  1.3 Receitas financeiras       R$   0,80  (receita na DRE)
    Soma R$ 400,80 = linha  →  Conciliar o resgate
    ```

    Lançar os R$ 400,80 inteiros como Rendimento faria a DRE mostrar R$ 400,80 de receita que é só o seu dinheiro voltando.
  - Aplicação financeira (uma **saída** cuja descrição tem CDB, LCI, LCA ou poupança, ou "aplicação" ou "fundo" com contexto financeiro, como "Aplicação automática" ou "Fundo DI"): a linha mostra o aviso **"Aplicação financeira não é despesa"**. Use **Aplicação financeira**: o valor da linha sai desta conta como **transferência** para a conta de aplicação (fora da DRE, sem despesa nem receita) e a linha fica conciliada com ela. O diálogo vem com o valor da linha e a primeira conta de aplicação; sem conta de aplicação, quem cadastra contas cria a "Conta de aplicação" ali mesmo, marcando a confirmação, com saldo inicial **zero** (altere só se já havia dinheiro aplicado). O valor aplicado precisa ser igual ao da linha. O campo **Motivo da data** só aparece quando a data da linha é mais antiga que o limite de dias para trás ou está em período fechado. Lançar é de quem paga em Caixa e pagamentos, como a transferência; a aplicação é saída de dinheiro, então pede de novo o código da verificação em duas etapas e, acima da alçada de quem aplicou (ou em Pix repetidos para o mesmo destino), fica em **A revisar** para quem aprova; uma aplicação ainda não revisada só se desfaz depois do "Revisado". Uma conta criada há menos de 30 dias só recebe transferência de quem aprova. Entrada nunca oferece Aplicação, e saída nunca oferece Resgate. Se o dinheiro saiu para pagar uma despesa que tem nome de aplicação, use **Vincular a uma OP paga**.

    Exemplo: em 12/12 você aplicou R$ 1.000,00 em CDB e em 20/12 resgatou R$ 1.012,00.

    ```
    12/12  Linha do banco: APLICACAO CDB   -R$ 1.000,00
           └── Transferência  Inter → Conta de aplicação Inter   R$ 1.000,00  (fora da DRE)
    20/12  Linha do banco: Cdb Credito Banco Inter S A   +R$ 1.012,00
           ├── Transferência  Conta de aplicação Inter → Inter   R$ 1.000,00  (fora da DRE)
           └── Rendimento sem OP  1.3 Receitas financeiras       R$    12,00  (receita na DRE)
    ```

    A DRE de dezembro mostra só os R$ 12,00 de rendimento. O caixa disponível cai R$ 1.000,00 em 12/12 e volta em 20/12; no meio, os R$ 1.000,00 aparecem em **Aplicações financeiras**.
  - Entrada de um cliente com título em aberto do mesmo valor: **Baixar título**. A baixa usa a data e a conta da linha; juros, multa e desconto seguem os limites do financeiro.
  - Depósito da maquininha (lojas que vendem): **Baixar recebíveis de cartão**. Um depósito baixa vários recebíveis de cartão de uma maquininha, cada um pelo líquido previsto; se o depósito vier menor, a diferença fica em aberto no último.
  - **Lançar despesa** (saída) e **Lançar receita** (entrada): para o que o banco já registrou e o sistema não. Um clique cria o título **já pago** (ou já recebido) na data do extrato, a transação e a conciliação, sem ordem de pagamento e sem aprovação. O diálogo traz o valor e a data da linha (travados); o **fornecedor** (ou cliente) vem sugerido pelo CNPJ ou pelo nome do Pix, é opcional e, se não existe, nasce só com o nome (quem pode criar terceiros); a **categoria** é obrigatória; centro de custo e observação são opcionais. A caixa **Lembrar: <palavra> → esta categoria** guarda uma regra: a próxima linha com a palavra já vem com a categoria. Lançar é de quem paga em Caixa e pagamentos e, numa saída, o sistema pede de novo o código da verificação em duas etapas. Se o valor está acima da alçada de quem lançou, o lançamento acontece mesmo assim (o dinheiro já saiu) e fica em **A revisar**: quem aprova em Caixa e pagamentos vê a lista no alto da conciliação e marca **Revisado**; abaixo da alçada, nada é marcado. A alçada é a mesma da OP: conta a soma dos últimos 30 dias para o mesmo fornecedor ou o mesmo destino do Pix (vários Pix pequenos para o mesmo lugar sobem de faixa), e quem lançou não marca o próprio lançamento como revisado (salvo onde a regra de autoaprovação da OP permite). **Retirada de sócios** (fora da DRE) sempre vai para a revisão. Se já existe uma transação em aberto de mesmo valor, perto da data, o sistema avisa para conciliar com ela e só lança de novo se você confirmar. A palavra do **Lembrar** tem no mínimo 5 letras, e uma regra que alguém desativou não é reativada. Quem não vê a contraparte inteira (sem poder editar o financeiro) escolhe o fornecedor da lista ou digita o nome: o nome mascarado do extrato nunca vira cadastro.

    Exemplo: em 12/12 saiu um Pix de R$ 599,60 para Ttrs Servicos, o passeio dos sócios.

    ```
    Linha do banco: PIX TTRS SERVICOS   -R$ 599,60   (12/12)
    └── Lançar despesa
        ├── Fornecedor  Ttrs Servicos (criado só com o nome)
        ├── Categoria   5.3 Retirada de sócios   (fora da DRE)
        ├── [x] Lembrar: Ttrs Servicos → Retirada de sócios
        └── cria: título já pago em 12/12 + transação de saída + linha conciliada
    ```

    **Por que "Retirada de sócios" e não uma despesa?** Gasto pessoal dos sócios não é despesa da empresa: lançá-lo como despesa baixaria o lucro e o imposto sem motivo. A categoria **Retirada de sócios** fica fora da DRE (é uma retirada, não um custo). Confirme com o contador como tratar cada caso.
  - Outra saída: o sistema **não** cria pagamento sem a sua confirmação. Use **Lançar despesa** (acima), **Vincular a uma OP paga** (a transação do pagamento já existe) ou **Abrir OP para regularizar** (o título segue a aprovação e só depois é pago; a linha espera pendente).
- **No sistema, não no banco** lista o que o sistema registrou e ainda não apareceu no extrato. Há mais de 5 dias, a transação fica em alerta: abra a origem e confira.
- **Grupos do lote do aplicativo** aparece quando um aplicativo parceiro mandou o lote de liquidação do dia: cada linha do lote vira um **lançamento resumido** (por exemplo, "Repasse a terceiros, 38 movimentos, R$ 3.800,00"), e o banco mostra as 38 saídas uma a uma. O sistema sugere o grupo: as linhas do extrato do **mesmo dia e sentido** cuja soma é o valor do lançamento, com a **soma**, a **quantidade** e a **diferença**.
  - Marque ou desmarque as linhas: tire do grupo a que não é da operação (um fornecedor pago no mesmo dia, por exemplo). O sistema já tenta deixá-la de fora quando a soma bate sem ela.
  - **Conciliar o grupo**, com a soma igual, liga todas as linhas ao lançamento de uma vez.
  - Com a soma diferente, a tela mostra quanto falta e só oferece **Confirmar parcial**: as linhas marcadas ficam conciliadas, o lançamento continua aberto com o que falta e o lote fica **Parcialmente conciliado**. Quando o resto aparecer no extrato, o grupo volta sugerindo só o que falta. Linhas que somam **mais** que o lançamento não são aceitas.
  - Linha que já está conciliada não aparece em outro grupo.
  - **Desfazer conciliação** do grupo (em Conciliadas, com motivo) solta todas as linhas de uma vez, sem estornar nada, e a situação do lote volta.
  - Quem importou o OFX de alguma linha do grupo não confirma o grupo, mesmo com a regra "Quem importou o extrato pode confirmar a conciliação dele?" ligada (ela vale só para uma linha com uma transação). Peça a outra pessoa do Financeiro.

  Exemplo: no dia 04/12 o aplicativo mandou o repasse de R$ 3.800,00 (38 movimentos). No extrato há 38 Pix de R$ 100,00 e um pagamento de R$ 1.234,56 a um fornecedor.

  ```
  Lançamento resumido: Repasse a terceiros · 38 mov. · -R$ 3.800,00
  ├── [x] PIX ENVIADO        -R$ 100,00   (38 linhas marcadas)
  ├── ...
  └── [ ] PAGTO FORNECEDOR   -R$ 1.234,56 (fica de fora)
  Soma -R$ 3.800,00 · 38 linhas · diferença R$ 0,00  →  Conciliar o grupo
  ```

  Se só 37 Pix tivessem caído no dia: soma -R$ 3.700,00, diferença -R$ 100,00 → **Confirmar parcial**; o lote fica "Parcialmente conciliado" até o 38º aparecer.
- **Desfazer conciliação** solta a linha e as transações, com motivo, sem estornar nada. No resgate de aplicação, estorne também a transferência e o rendimento no extrato da conta antes de conciliar de novo; na aplicação financeira, estorne a transferência. Um lançamento ou uma baixa feitos pela conciliação só saem pelo estorno no extrato da conta ou no título. Num lançamento feito por **Lançar despesa** ou **Lançar receita**, marque **Estornar também o título e a transação**: o título é cancelado e a transação estornada juntos, com o motivo. Estornar pede quem aprova em Caixa e pagamentos e o código da verificação em duas etapas; se algo falhar no meio, nada é desfeito pela metade. Um lançamento que ainda espera revisão só se desfaz estornando, ou depois de revisado. A conciliação de um repasse de canal de venda confirmado não se desfaz aqui: use **Desfazer a confirmação** no repasse, em Canais de venda.
- **Fechar conciliação** aparece quando a conta está "Conciliada até dd/mm/aaaa": todas as linhas até o dia estão conciliadas ou ignoradas e o saldo do banco no dia é igual ao do sistema.

## Imprimir e exportar
- Clique em **Exportar** e escolha **Excel (.xlsx)** ou **Relatório de conciliação (PDF)**. Valem a conta e o período da tela.
- A planilha tem uma aba por bloco: **Conciliados**, **Sugestões** (com motivo e confiança), **Sem par no banco**, **No sistema, não no banco** (com "Há mais de 5 dias") e **Resumo** (saldos do banco e do sistema, diferença, conciliada até e fechada até), além da aba **Filtros**.
- O relatório em PDF traz o resumo no topo e os blocos em seções. Enquanto o período não estiver fechado, ele sai com a marca **Prévia** em todas as páginas: os números ainda podem mudar.
- Depois de **Fechar conciliação**, o próximo passo **Baixar relatório de conciliação** baixa o PDF do período fechado.
- A contraparte sai mascarada como na tela.
- O limite é de 10.000 linhas no Excel e 2.000 no PDF. Acima disso, o sistema avisa e pede para refinar os filtros (período, situação ou busca).
- Toda exportação fica registrada na auditoria (quem, quando, formato, quantas linhas e os filtros). Com a lista vazia, **Exportar** fica desabilitado.

## Perguntas frequentes
**O que é a confiança?** Alta: o boleto do Inter com o mesmo identificador do banco, ou o mesmo valor e a mesma data sem outra transação igual. Média: mesmo valor com até 3 dias de diferença e o CPF/CNPJ do terceiro ou o número do título ou da OP na descrição. Linha "não verificada pelo banco" (OFX de contingência) nunca tem confiança Alta.

**Por que não consigo conciliar uma linha?** Quem importou um arquivo OFX não confirma a conciliação dele. Peça a outra pessoa do Financeiro. A linha mostra o motivo exato.

**Sou a única pessoa da empresa. Como concilio o extrato que eu mesmo importei?** O Proprietário pode ligar, em Configurações → Parâmetros → Limites do financeiro, "Quem importou o extrato pode confirmar a conciliação dele?" (**Só o Proprietário** ou **Qualquer aprovador**), com o código do autenticador. Vem desligado. Mesmo ligado, vale só para quem aprova em Caixa e pagamentos e só para casar a linha com uma transação que já existe e que **outra pessoa** lançou, baixou ou pagou (o que você mesmo lançou, baixou ou pagou e também importou precisa de outra pessoa para conferir): o par exato e único (sugestão de confiança alta, sem outro valor igual perto da data), até o valor máximo por par e o valor máximo do dia; na saída, só com o pagamento de uma OP, um lançamento sem OP ou uma transferência; na entrada, só com o recebimento de um título, de um boleto ou de uma liquidação (nunca um estorno). Lançar ou baixar **a partir da linha** continua com outra pessoa: lance pelo Financeiro e depois concilie a linha com a transação. Numa conta sem integração com o banco, o arquivo OFX conta como verificado pelo banco, por isso esses limites são a proteção. Na tela, o Proprietário vê o atalho **Permitir que eu confirme o que importei**.

**O que é o selo "Confirmada por quem importou o extrato"?** A conciliação foi confirmada pela mesma pessoa que importou o arquivo OFX, com a regra ligada. O selo aparece na lista de conciliadas e no histórico, a auditoria guarda quem, quando e a regra, e os outros Proprietários recebem um aviso (num lote grande, um aviso a cada 50 conciliações). Com um único Proprietário, não há a quem avisar: só a auditoria registra. Para conferir de novo, use **Desfazer conciliação**: a linha volta a pendente e, a partir daí, só outra pessoa a confirma. O valor desfeito continua contando no valor máximo do dia.

**O que é um lançamento resumido?** É um lançamento só para tudo o que uma linha do lote do aplicativo resume (por exemplo, os 38 repasses do dia). Ele não é conciliado com uma linha do extrato, e sim com o **grupo** das linhas do dia que somam o valor dele.

**A conta do gateway não tem extrato. Como fecho o lote?** Em Financeiro → Liquidações do aplicativo, quem aprova em Caixa e pagamentos marca o lote como **Conferido sem extrato**, com o motivo. Só vale para conta de gateway sem nenhuma linha de extrato no dia.

**Por que pede aprovação para lançar uma tarifa?** A partir de uma linha de arquivo OFX, valor acima do teto (padrão R$ 500,00, em Configurações → Parâmetros, limites do financeiro) só com quem aprova em Caixa e pagamentos.

**O resgate do CDB é receita?** Não. O valor que você aplicou é seu e só volta para a conta: é transferência entre contas. Receita é só o rendimento (a diferença). Por isso a linha de resgate oferece primeiro **Resgate de aplicação**.

**A aplicação em CDB é despesa?** Não. O dinheiro continua seu, só mudou de conta: é transferência entre a conta corrente e a conta de aplicação, fora da DRE. Por isso a saída "APLICACAO CDB" oferece **Aplicação financeira** e não "Vincular a uma OP paga", que é para pagamento de despesa.

**Já lancei o resgate inteiro como Rendimento. Como corrijo?** Em Conciliadas, use **Desfazer conciliação** (com motivo) e estorne o lançamento sem OP no extrato da conta. A linha volta a "Sem par no banco"; aí use **Resgate de aplicação**.

**Como o sistema reconhece uma tarifa?** Pelo tipo que o banco informou ou pelas regras do extrato. Quando o mesmo tipo de linha se repete, use **Criar regra a partir desta linha**: a palavra da descrição, o tipo do lançamento e a conta do plano ficam guardados para as próximas.

**O que muda depois de fechar?** Desfazer conciliação, ignorar linha ou lançar qualquer movimento com data no período fechado (lançamento sem OP, transferência, baixa, pagamento de OP) passa a exigir quem aprova em Caixa e pagamentos e um motivo, e o Proprietário é avisado.

**A conferência do boleto some ao conciliar?** Não. O pagamento do Inter que aguarda conferência é casado com a linha do banco, mas a conferência do título continua no filtro "Pagamentos a conferir" de A receber.
