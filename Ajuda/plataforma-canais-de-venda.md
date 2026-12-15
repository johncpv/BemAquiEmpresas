---
titulo: Canais de venda
rota: /plataforma/canais-de-venda
aba:
padrao: true
modulo: plataforma
---

## Para que serve
Cadastrar o aplicativo do BemAqui em cada canal de venda (o `client_id`, o segredo e a URL de retorno que o canal deu) e liberar um vendedor que ficou preso a uma empresa. As empresas só conseguem conectar contas de um canal com o aplicativo **Em teste** ou **Ativo**.

## Como usar
1. Clique em **Cadastrar aplicativo**, informe o código do canal, o `client_id`, o **segredo** e a URL de retorno (`https://integracoes.bemaquiapp.com.br/oauth/{canal}/callback`; outro domínio é recusado).
2. Escolha a situação e digite o **código do 2FA**. O segredo fica cifrado e **nunca volta** para a tela: depois de salvo, aparece só "configurado" e a data. Para trocar, preencha de novo; em branco, mantém o gravado.
3. Se o conector do canal não usa PKCE, o aplicativo só fica **Ativo** com a **exceção de PKCE** registrada, com o motivo.

## Situações
- **Rascunho:** cadastro em andamento; ninguém conecta.
- **Em teste:** só para contas de teste.
- **Ativo:** as empresas conectam.
- **Pausado** e **Suspenso:** ninguém conecta; as contas já conectadas não mudam de situação por isso.

## Trocar o segredo do aplicativo
1. Gere o segredo novo no canal, clique em **Trocar segredo**, cole o segredo novo e digite o **2FA**. O anterior continua aceito por alguns dias: se o canal recusar o novo numa renovação, o sistema tenta uma vez com o anterior. Nenhuma conta precisa reautorizar.
2. Depois de revogar o anterior no canal, clique em **Concluir a troca** com o **2FA**. Sem concluir, o anterior deixa de valer sozinho no fim do prazo mostrado no cartão.

## Aplicativo pausado
Quando o canal recusa a credencial do aplicativo em várias empresas, ou muitas contas diferentes dão erro em pouco tempo, o aplicativo fica **pausado** com o motivo no cartão ("pausado: …") e a plataforma recebe um alerta. Nesse tempo, as renovações e as chamadas daquele canal param em todas as empresas, e nenhuma conta muda de situação. As empresas veem "O canal está temporariamente indisponível no BemAqui". Corrija a causa e clique em **Retomar** com o **2FA**.

## Usuários de teste
O canal não tem tela para criar usuário de teste: o BemAqui cria pela API, na **conta dona do aplicativo**. Os usuários de teste servem para testar anúncio, pedido e entrega sem mexer em conta real (só negociam entre si).

1. No cartão do canal, clique em **Usuários de teste**. A janela mostra quantos **faltam** (o Mercado Livre deixa até 10) e a lista dos já criados, com apelido, id, tipo e data.
2. Clique em **Criar usuário de teste**. O sistema abre a página do canal: entre com a conta dona do aplicativo (não com operador ou colaborador) e autorize.
3. Na volta, escolha **Vendedor** ou **Comprador** (o sistema sugere vendedor quando ainda não há nenhum), digite o **código do 2FA** e clique em **Criar usuário de teste**.
4. Aparecem o **apelido** e a **senha**, cada um com **Copiar**. **Guarde agora; não aparece de novo**: o canal não mostra a senha depois e não há como recuperar. Marque "Guardei a senha" e clique em **Concluir**.

Exemplo: para testar uma venda no Mercado Livre, crie primeiro um vendedor (por exemplo, apelido `TESTE0548`) e depois um comprador. Entre com o vendedor no Mercado Livre, publique um anúncio com o título "Item de Teste – Por favor, NÃO OFERTAR!", e compre com o comprador usando um cartão de teste.

```
Criar usuário de teste ─► página do canal (conta dona) ─► volta ─► tipo + 2FA ─► apelido e senha (uma vez)
```

- O aplicativo precisa estar **Em teste** ou **Ativo**. Em **Rascunho**, a janela explica o motivo e não deixa começar.
- O sistema guarda só o id, o apelido, o tipo e quem criou. A senha não fica gravada em lugar nenhum, nem na auditoria.
- O canal remove o usuário de teste que fica **60 dias sem uso**. A contagem é do sistema: quando o canal remover, clique em **Tirar da lista** (com o 2FA) para liberar a vaga.
- A autorização vale por 10 minutos e cria um usuário só. Para criar outro, clique de novo em **Criar usuário de teste**.
- **Conta dona registrada.** A primeira criação registra a conta que autorizou como dona do aplicativo, e a janela mostra o id dela (por exemplo, "Conta dona do aplicativo: 99887766"). Daí em diante, só essa conta cria: se você entrar no canal com outra conta (a de um cliente, por exemplo), o sistema recusa **antes** de criar e nada fica gravado. Registrou a conta errada? Clique em **Trocar conta dona** (com o 2FA); a próxima autorização registra a nova, e o limite passa a ser contado para ela.
- Enquanto o canal responde, a vaga fica reservada e aparece como **Em criação**. Se a lista não puder ser gravada depois que o canal criou, a senha aparece mesmo assim, com um aviso: guarde-a e confira no canal.

## Liberar vendedor
Uma conta de vendedor só pode ficar em uma empresa. Quando a empresa antiga não usa mais o sistema, ou a conexão falhou no meio e deixou o vendedor reservado, procure o canal e o vendedor, confira a empresa atual e clique **Liberar vendedor** com o **motivo** e o **2FA**. A conta antiga é desconectada, a permissão guardada é apagada e os Proprietários da empresa antiga recebem um e-mail. O motivo fica só na auditoria da plataforma. Siga o procedimento em `docs/infra/marketplaces-liberar-vendedor.md` antes de liberar.

## Perguntas frequentes
**Errei o 2FA.** Cinco erros seguidos bloqueiam o seu acesso à plataforma por 15 minutos, como no login.

**"Este canal não cria usuário de teste pelo BemAqui."** O conector do canal não tem essa função. Crie o usuário de teste no próprio canal, se ele oferecer.

**"Quem autorizou não é o titular da conta."** Você entrou no canal com um operador ou colaborador. Saia, entre com a conta dona do aplicativo e comece de novo.

**"A conta X autorizou, mas a dona do aplicativo é a conta Y."** Você entrou no canal com outra conta. Saia, entre com a conta Y e comece de novo. Nada foi criado. Se a conta dona mudou de verdade, use **Trocar conta dona**.

**"Esta autorização não vale mais."** Passaram os 10 minutos, a autorização já criou um usuário foi aberta em outro navegador ou por outro operador. Clique em **Criar usuário de teste** de novo.

**"Este canal ainda não tem conector nesta versão do sistema."** O aplicativo pode ficar em rascunho, mas só vai a teste ou ativo quando o conector do canal existir.
