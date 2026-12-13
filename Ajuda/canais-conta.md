---
titulo: Conta do canal
rota: /app/canais/contas/$id
aba: parametros
padrao: true
modulo: marketplaces
---

## Para que serve
Mostra uma conta do canal de venda: o nome, a situação, o vendedor e os parâmetros que valem para ela no sistema.

## Como usar
- No topo ficam o nome ("Canal — apelido"), a situação, o código do vendedor e a data da conexão.
- **Apelido no sistema** muda só o nome que aparece nas telas; vazio volta ao nome que vem do canal.
- **Loja** liga a conta a uma loja do PDV. **Local de estoque** diz de onde sai o estoque dessa conta: o local principal já vem sugerido.
- As três chaves aparecem nesta ordem, cada uma com uma linha que diz o que passa a acontecer:
  - **Importar pedidos** nasce desligada. Ligada, cada pedido pago no canal vira um pedido de venda aqui e segura o estoque; os pedidos criados no canal antes de ligar ficam só para consulta ("Anterior à importação"), para o estoque não ser baixado duas vezes. Ligada a chave, use **Ver os pedidos do canal**. Desligar com **Enviar estoque** ligada pede confirmação: "Isto também desliga 'Enviar estoque'". As duas desligam juntas.
  - **Enviar estoque** nasce desligada e só liga com **Importar pedidos** ligada. Ao ligar, o sistema pergunta se outro sistema atualiza o estoque desta conta (desligue lá antes) e mostra a prévia de todos os anúncios, agrupada: "vão a zero", "caem mais da metade", "sobem", "ficam iguais", "não lido" e os que não entram, com o motivo. Os que vão a zero pedem uma escolha própria: **Zerar estes N anúncios** ou **Deixar estes N fora por enquanto**. Confirme com **Ligar e enviar**; depois, **Ver o envio**. Se a prévia passar do limite do lote e você não tiver permissão de aprovar, a chave fica **Aguardando aprovação** até alguém aprovar. O limite conta também os anúncios que voltaram ao envio nas últimas 24 horas: ligar aos poucos não evita a aprovação. Quem aprova vê a prévia e a escolha de quem pediu para os que vão a zero, e escolhe de novo; o "Deixar fora" só vale quando a chave liga de fato.
  - **Enviar preço** aparece desabilitada: chega com o preço publicado.
- **Estoque publicado** é o número que o canal vê: o disponível do local menos a **Reserva de segurança**, dividido pela quantidade por unidade vendida e arredondado para baixo. A reserva é em unidades inteiras, da conta, com exceção por produto em **Reserva por produto**. Com **Enviar estoque** ligada, mudar o local, a reserva ou uma exceção mostra antes "Isto muda o estoque publicado de N anúncios" e só grava com **Aplicar e reenviar**. Se algum anúncio for a zero, escolha **Zerar** ou **Deixar fora**; se a mudança alterar mais anúncios do que o limite do lote e você não puder aprovar, a conta passa a **Aguardando aprovação** e nada é enviado até alguém aprovar. A reserva é obrigatória: 0 ou mais. Depois de salvar, use **Conferir o estoque publicado**.
- **Origem do estoque no Mercado Livre** (o nome muda com o canal) aparece só quando a conta tem anúncio com estoque por origem: no Mercado Livre, o estoque desses anúncios fica num depósito do vendedor (origem) e não no anúncio. Com uma origem só, o sistema usa ela sem perguntar. Com mais de uma, por exemplo 55501 (São Paulo) e 55502 (Campinas), o estoque desses anúncios fica parado com "Escolha a origem do estoque no Mercado Livre" até você informar aqui o número da origem que recebe o saldo do sistema. Ao salvar, a conferência da conta reenvia, pela fila, os anúncios recusados por falta da origem (ou por uma origem que não está no anúncio); os recusados por outro motivo continuam esperando o anúncio mudar no canal. Com **Enviar estoque** desligada, o reenvio acontece quando você ligar a chave. Vazio tira a escolha. A mudança fica no **Histórico**.
- **Avisos por e-mail** liga ou desliga o e-mail de **Vendido sem saldo** e de **Prazo de despacho vencendo** (os dois nascem ligados). O sino não depende disto. A mudança fica no **Histórico**.
- **Pausar** para o trabalho da conta. A confirmação diz o efeito: enquanto estiver pausada, o sistema não traz pedidos nem mexe no estoque e no preço do canal. **Retomar** faz a conta voltar, e o que aconteceu no canal nesse tempo é importado.
- **Reautorizar** leva você de novo ao canal para renovar a permissão da mesma conta, com o código do 2FA. Aparece em destaque quando a conta está em **Acesso vencido**, quando falta pouco para o acesso vencer ("O acesso à conta vence em N dias") e quando a conta foi conectada em outro ambiente. Volte com a **mesma** conta de vendedor: com outra conta, nada muda e o sistema avisa. As chaves e os parâmetros continuam os mesmos.
- **Desconectar** encerra a conta no sistema, com o código do 2FA. Para confirmar, digite o nome da conta. Os pedidos novos não serão importados e os anúncios deixam de receber estoque e preço; pedidos e vínculos ficam guardados. O sistema pede ao canal que cancele a permissão; se o canal não responder, a conta é desconectada mesmo assim. Os Proprietários recebem um e-mail.
- **Nota fiscal dos pedidos**: **Emitir a nota a partir de** diz quando o pedido entra na etapa **Emitir nota**: **pago no canal** (o padrão) ou **separado**. Vale para os pedidos que ainda não têm nota. **CNPJ do intermediador** é o CNPJ do canal de venda, que a SEFAZ exige na nota de pedido de marketplace (intermediador); a identificação da sua conta no canal vai junto, sozinha. Sem o CNPJ, a nota do pedido do canal não sai por aqui. O CNPJ é conferido pelo dígito; confirme com o canal ou com a sua contadora. Mudar exige poder editar os Canais de venda (e, para o CNPJ, também o Fiscal) e fica no **Histórico**.
- **Emitir a nota sem clique** nasce desligada em toda conta. Ligada, o sistema emite sozinho, a cada 10 minutos, as notas dos pedidos pagos **depois** de ligar que estão em **Emitir nota**, pela mesma prévia e pela mesma emissão do botão **Emitir nota**. Antes de ligar, a tela diz o que muda: "As notas dos pedidos pagos desta conta serão emitidas sem ninguém clicar. Você pode desligar quando quiser." Para ligar:
  - informe o **teto do dia em notas** (até 500) e o **teto do dia em valor** (R$, por exemplo 1.000,50), e quantas **falhas seguidas** pausam a emissão (de 1 a 10, padrão 3);
  - marque **Autorizo emitir sozinho as notas dos pedidos pagos deste canal** e clique em **Autorizar**, com o código do 2FA. Só quem pode **aprovar no Fiscal** e **editar os Canais de venda** autoriza. Quem autorizou, quando e o texto aceito ficam no **Histórico**, e os Proprietários recebem um aviso.
  - O pedido que a prévia recusa (nota com DIFAL, comprador sem endereço, item sem regra fiscal, pedido ainda não separado) **não é emitido**: fica em **Emitir nota** com o motivo, e o sistema olha de novo depois de 30 minutos. Pedido cancelado ou devolvido no canal, com produto genérico ou com a nota bloqueada nunca é emitido sozinho.
  - Ao chegar ao teto do dia, o resto espera o clique ou o dia seguinte, e quem autorizou recebe um aviso. Hoje mostra quantas notas e qual valor já saíram.
  - Depois das falhas seguidas, a emissão da conta **pausa** e quem autorizou é avisado. **Pausar** para na hora, sem 2FA. **Desligar** acaba com a autorização, sem 2FA. Para **retomar**, autorize de novo, com o 2FA.
  - **Pausar em todas as contas** para a emissão sem clique da empresa inteira, na hora. Retomar em todas pede o 2FA e a permissão de aprovar no Fiscal.
  - A autorização cai sozinha quando a conta é desconectada, quando vai a **Acesso vencido** e quando quem autorizou perde a permissão de aprovar no Fiscal ou de editar os Canais de venda. Reautorizar a conta (ou a conta vir de uma cópia de outro ambiente) desliga a emissão sem clique: autorize de novo. Quem autorizou e os Proprietários recebem um aviso quando outra pessoa pausa ou desliga.
  - Nota emitida em homologação (ambiente de teste da SEFAZ) nunca é enviada ao canal.
- **Onde lançar cada tarifa** diz em qual conta do plano de contas cada tarifa do canal vai ser lançada quando o repasse chegar (comissão, tarifa fixa, frete pago pelo vendedor, antecipação, imposto retido, devoluções, ajustes e outras tarifas). A conta sugerida aparece ao lado, mas só vale depois de você escolher e salvar. Linha sem conta fica em âmbar ("Escolha a conta para lançar a comissão"). Só aceita conta ativa, que aceita lançamento e que não é de receita bruta nem do grupo Fora da DRE.
- **A confirmar com a contadora** aparece até alguém marcar as contas como conferidas em **Marcar como confirmado** (todas as linhas precisam de conta). Quem confirmou e quando ficam na linha e no **Histórico**. Mudar a conta de uma linha tira a confirmação dela.
- **Dias para o repasse depois da entrega**: quando o canal não informa a data do repasse, o sistema usa a entrega prevista mais estes dias. Vazio, a data fica "a confirmar".
- **Centro de custo** dos títulos contra o canal desta conta (opcional).
- **Imposto estimado sobre a venda (%)**: enquanto o pedido não tem nota emitida pelo sistema, o Resultado do canal calcula o imposto como a receita do pedido vezes este percentual, com o chip **Imposto estimado**. Vazio, o pedido mostra "Sem imposto: falta a nota". Vai de 0 ao teto da plataforma, com duas casas, e exige poder editar os Canais de venda. O estimado é recalculado a cada consulta: mudar o percentual muda também o imposto estimado dos pedidos já feitos que ainda não têm nota. Quem mudou e quando ficam no **Histórico**. Confira o percentual com a sua contadora.
- Mudar onde lançar as tarifas exige poder editar os Canais de venda **e** o Financeiro. No celular, esta parte fica só para leitura. Sem permissão de ver o Financeiro, os nomes das contas não aparecem.
- Sem a permissão de editar, ou com o canal não liberado, a tela fica em leitura.
- Quem alterou e quando fica na aba **Histórico**.

## Perguntas frequentes
**Onde acho o número da origem do estoque?** No painel do canal, na lista de depósitos (origens) da sua conta de vendedor. Use só os números, como aparecem lá.

**O que é "Acesso vencido"?** A permissão que o canal deu ao sistema acabou: o canal recusou a conta, a validade terminou ou a empresa ficou suspensa ou com o módulo desligado. Pedidos e estoque ficam parados até a conta ser reautorizada. Clique em **Reautorizar**.

**O sistema renova a permissão sozinho?** Sim. Enquanto o canal aceitar, o sistema renova antes de vencer, sem você fazer nada. Uma falha passageira do canal não muda a conta: o sistema tenta de novo mais tarde.

**"O canal está temporariamente indisponível no BemAqui."** O aplicativo do BemAqui no canal foi pausado pela equipe da plataforma. Não é um problema da sua conta e você não precisa fazer nada; tudo volta quando a plataforma retomar.

**"Esta conta foi conectada em outro ambiente."** A conta veio de uma cópia do banco de outro ambiente. Ela fica pausada até ser reautorizada aqui; **Retomar** não serve nesse caso.

**Recebi "Outra pessoa alterou esta conta".** Duas pessoas mexeram ao mesmo tempo. Recarregue a página, confira os dados atuais e refaça a mudança.

**Por que a tarifa vai para uma conta de despesa e não diminui a venda?** A venda entra pelo valor cheio; a tarifa é o custo de vender no canal. Assim a margem do canal aparece certa. Confirme a conta com a sua contadora.

**Por que não consigo escolher a loja ou o local?** Só aparecem lojas e locais ativos da sua empresa. Cadastre ou reative em Loja e em Estoque.

**O que é a "Reserva de segurança"?** Uma folga que nunca vai ao canal, para não vender o que acabou de sair no balcão. Com reserva 2, um produto com 10 disponíveis aparece com 8 no canal. Nunca fica negativo: com 1 disponível e reserva 2, o canal vê 0.

**"O estoque mudou desde a prévia. Confira de novo."** Entre a prévia e a confirmação, o saldo ou a leitura do canal mudou. A prévia é montada de novo; confira e confirme.

**Por que não consigo ligar "Enviar estoque"?** Ligue **Importar pedidos** antes: sem os pedidos, o sistema devolveria ao canal a unidade que já foi vendida lá. A conta também precisa de um **Local de estoque**.

**Quem aparece como autor da nota emitida sem clique?** No **Histórico**, a nota e o pedido aparecem como "Integração (nome do canal), autorizada por (pessoa) em (data)": a pessoa que autorizou, e quando.

**A emissão sem clique emite os pedidos antigos?** Não. Só os pedidos pagos depois de autorizar. Os anteriores continuam no **Emitir todas** da lista de pedidos.

**A conta está pausada. A chave vale?** A decisão fica guardada, mas nada é enviado enquanto a conta estiver pausada, com acesso vencido ou com o canal não liberado.
