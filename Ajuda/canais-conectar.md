---
titulo: Canais de venda — Conectar conta
rota: /app/canais/contas/retorno
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Liga ao sistema a conta de vendedor que a empresa já tem no canal de venda. Você autoriza no próprio canal e volta para cá; o sistema guarda a permissão de forma protegida e nunca a mostra na tela.

## Como usar
1. Em **Contas** ou em **Primeiros passos**, clique em **Conectar conta** e escolha o canal. Canal com cadeado ainda não foi liberado para a sua empresa.
2. Leia o **Antes de ir**: o que o sistema fará e a pergunta "Outro sistema atualiza o estoque desta conta?". Clique em **Ir para o {canal}**. O sistema pede o código do seu aplicativo autenticador nessa hora.
3. No canal, entre com o **usuário principal** da conta de vendedor e autorize. Faça tudo **no mesmo navegador**.
4. Você volta para a tela **Concluindo a conexão**. Quando termina, ela mostra "Conta conectada: Canal — apelido" e o próximo passo: **Importar anúncios**. Ao lado, **Definir o local de estoque** e **Ver os primeiros passos**.

A conta nasce com **Importar pedidos**, **Enviar estoque** e **Enviar preço** desligados. Nada é enviado ao canal antes de você ligar cada chave.

## Mercado Livre
O cartão **Mercado Livre** aparece em **Conectar conta** quando o canal está liberado para a sua empresa: "Você será levado ao Mercado Livre para autorizar. Nada é alterado nos seus anúncios." O botão é **Ir para o Mercado Livre**.

- **Use o usuário principal da conta de vendedor.** O Mercado Livre não deixa operador nem colaborador autorizar. Se você entrou com um deles, a tela diz "Entre no Mercado Livre com o usuário principal da conta de vendedor e tente de novo."
- **Quem pode conectar.** Além de poder conectar contas, o seu grupo precisa ter o **Mercado Livre** marcado (ação de editar). Sem isso, a tela diz que você não tem permissão para conectar contas do Mercado Livre; peça a quem administra os grupos.
- **Só contas do Mercado Livre Brasil.** Conta de vendedor de outro país não é conectada: "Por enquanto o BemAqui conecta só contas do Mercado Livre Brasil."
- **O que o sistema pede ao Mercado Livre.** O Mercado Livre libera o acesso em três partes, e o sistema pede as três: acesso contínuo (para continuar funcionando sem você entrar de novo a cada poucas horas), leitura e escrita. **Lê** os dados da conta (apelido), os anúncios e, depois, os pedidos. **Escreve** só estoque e preço, e só depois que você ligar cada chave na conta. O sistema não cria, não apaga e não altera o texto dos seus anúncios.
- **Reautorizar com outra conta.** Se em **Reautorizar** você entrar no Mercado Livre com outra conta, nada muda e a tela diz com qual conta reautorizar.
- **Desconectar.** O sistema pede ao Mercado Livre para tirar a autorização do BemAqui da sua conta. Se o Mercado Livre não responder, a conta é desconectada aqui do mesmo jeito; você também pode tirar a autorização no próprio Mercado Livre, na parte de segurança da sua conta, onde ficam os aplicativos autorizados.

Exemplo: a Loja Exemplo conecta a conta LOJAEXEMPLO:

```
Conectar conta ──► cartão "Mercado Livre" ──► Ir para o Mercado Livre
                                               └─► entra com o usuário principal e autoriza
                                                     └─► "Conta conectada: Mercado Livre — LOJAEXEMPLO"
                                                           └─► Próximo: Importar anúncios
```

## O caminho da volta
Depois que você autoriza, o canal devolve o navegador a um endereço único do BemAqui para todas as empresas, e ele leva você para o endereço da sua empresa no domínio do BemAqui. Você não precisa fazer nada nessa passagem: ela leva menos de um segundo.

Exemplo: a Loja Exemplo usa `lojaexemplo.bemaquiapp.com.br`. A Ana clica em "Ir para o canal" às 14h00:

```
14:00  Ana clica em "Ir para o Canal A" ──► tela do Canal A
14:02  Ana autoriza no Canal A
         └─► integracoes.bemaquiapp.com.br  (confere o link, sem abrir os dados da empresa)
               └─► lojaexemplo.bemaquiapp.com.br › Canais de venda › Concluindo a conexão
14:02  "Conta conectada: Canal A — Loja Exemplo"
```

O endereço único só leva para um endereço da própria empresa no domínio do BemAqui. Se o link não confere, ele não leva a lugar nenhum: mostra a página "O link expirou".

## O link expirou
A página **"O link expirou. Por segurança ele vale por poucos minutos."** aparece quando a volta do canal não pode ser conferida: o link passou de 10 minutos, foi aberto de novo depois de usado, foi alterado ou a empresa está suspensa.

O que fazer: volte ao sistema e comece de novo em **Canais de venda → Contas → Conectar conta**, no mesmo navegador, e autorize no canal sem demorar. Se a página aparecer logo depois de autorizar, sem demora, fale com o suporte do BemAqui: pode ser que a sua empresa ainda não tenha o endereço no domínio do BemAqui.

## Perguntas frequentes
**Por que recebi um e-mail de conta conectada?** Sempre que alguém conecta uma conta de canal, os Proprietários da empresa recebem um aviso com o canal, o apelido da conta, quem conectou e quando. Se ninguém da empresa fez isso, desconecte a conta e fale com o suporte.

**"O link expirou."** Por segurança, a ida ao canal vale por poucos minutos e uma vez só. Clique em **Começar de novo**.

**"Conclua a conexão no mesmo navegador em que começou."** A volta precisa acontecer no navegador em que você clicou em "Ir para o canal". Comece de novo nele.

**"Esta conta já está conectada a outra empresa no BemAqui."** Uma conta de vendedor só pode ficar em uma empresa. Se a conta é sua, fale com o suporte: há um procedimento para liberá-la. Você também pode usar outra conta.

**"Esta conta já está conectada."** A conta já está nesta empresa. Abra a conta para ver a situação.

**"O canal ainda não liberou o BemAqui" ou "não está aceitando o BemAqui agora".** É do nosso lado, não é um erro seu: depende da aprovação ou da credencial do aplicativo do BemAqui no canal.

**"Entre com o usuário principal da conta de vendedor."** O canal não deixa usuário colaborador autorizar. Entre no canal com o usuário titular e tente de novo.

**"O canal não respondeu."** O canal está fora do ar ou lento. Tente em alguns minutos.

**Pedi o código do autenticador e errei.** Confira o aplicativo autenticador e digite de novo.
