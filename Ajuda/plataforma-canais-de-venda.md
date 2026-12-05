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

## Liberar vendedor
Uma conta de vendedor só pode ficar em uma empresa. Quando a empresa antiga não usa mais o sistema, ou a conexão falhou no meio e deixou o vendedor reservado, procure o canal e o vendedor, confira a empresa atual e clique **Liberar vendedor** com o **motivo** e o **2FA**. A conta antiga é desconectada, a permissão guardada é apagada e os Proprietários da empresa antiga recebem um e-mail. O motivo fica só na auditoria da plataforma. Siga o procedimento em `docs/infra/marketplaces-liberar-vendedor.md` antes de liberar.

## Perguntas frequentes
**Errei o 2FA.** Cinco erros seguidos bloqueiam o seu acesso à plataforma por 15 minutos, como no login.

**"Este canal ainda não tem conector nesta versão do sistema."** O aplicativo pode ficar em rascunho, mas só vai a teste ou ativo quando o conector do canal existir.
