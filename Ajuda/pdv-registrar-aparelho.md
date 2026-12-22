---
titulo: Caixa (PDV) — registrar o aparelho e entrar por PIN
rota: /pdv
aba:
padrao: true
modulo: pos
---

## Para que serve
Transformar o computador ou o tablet da loja num caixa. O aparelho registrado fica ligado a uma loja e a um caixa, e só ele vende por aquele caixa. Aparelho roubado ou perdido é bloqueado na hora pela retaguarda.

## Como usar
- Abra **/pdv** no próprio aparelho, em Windows com Chrome ou Edge, ou em Android com Chrome. iPhone e iPad não servem de caixa.
- "Este aparelho ainda não é um caixa.": toque em **Registrar este aparelho** e entre com e-mail e senha de quem pode registrar aparelhos (o Gerente de loja, por exemplo).
- Confirme o código do aplicativo autenticador quando a tela pedir: registrar um caixa é uma ação protegida.
- Escolha a **loja** e o **caixa**, dê um nome ao aparelho (por exemplo, Caixa da frente) e toque em **Registrar este aparelho**. O Proprietário recebe o aviso.
- O caixa já tem outro aparelho? A tela pergunta **Trocar?**. Trocando, o aparelho anterior é bloqueado e o novo começa uma numeração nova de vendas (a época do caixa sobe), sem misturar com as vendas do antigo.
- Depois do registro, a entrada de quem registrou não fica salva no aparelho e a tela mostra quem pode entrar neste caixa.

## Entrar no caixa
- Toque no seu nome e digite o seu **PIN** de 6 números. Aparecem só as pessoas que vendem no caixa e que podem entrar nesta loja.
- **Primeira entrada de um usuário de operação:** o PIN que o gerente deu vale uma vez só. A tela pede o seu PIN novo e a confirmação.
- Com a entrada feita, a tela mostra quem está no caixa e até que horas a entrada vale (12 horas). **Sair** encerra a entrada; o PIN continua.
- Um operador por caixa: quando outra pessoa entra, a entrada anterior termina.

## Perguntas frequentes
**O aparelho guarda a minha senha?** Não. Ele guarda só uma chave própria, que não sai dele, e um código do aparelho. A sua entrada termina ao registrar.

**"Este aparelho não está mais ligado a este caixa."** O aparelho foi bloqueado na retaguarda, outro aparelho foi registrado no mesmo caixa, ou o servidor não conhece mais o aparelho (por exemplo, o ambiente de demonstração voltou ao estado inicial de madrugada). O caixa percebe sozinho, na sincronização, e pede o registro. Registre de novo, se for o caso. As vendas que ainda não subiram continuam guardadas no aparelho e sobem depois do novo registro; o que for do registro anterior vai para a conferência em Loja → Pendências do PDV.

**E o turno que estava aberto no aparelho?** No novo registro, o turno guardado do registro anterior sai do aparelho; as vendas e os movimentos dele continuam na fila e sobem. Se o servidor ainda tem aquele turno aberto, aparece "Este caixa já está aberto por Fulano" e o supervisor o encerra (veja "Caixa (PDV) — abertura, sangria e suprimento").

**"PIN incorreto" ou "PIN bloqueado".** Com 5 erros seguidos, o PIN fica bloqueado por 15 minutos; no 10º erro em 24 horas, é apagado. O gerente dá um PIN novo em Usuários e acessos (usuário de operação); quem tem e-mail cria outro em Meu perfil → Segurança. Muitos erros no mesmo caixa bloqueiam a entrada por PIN nele por 15 minutos.

**O meu nome não aparece.** Você ainda não tem PIN do caixa, não vende no caixa ou não trabalha nesta loja. Fale com o gerente.

**"Acerte o relógio deste aparelho."** A data ou a hora do aparelho está diferente da do servidor. Acerte nas configurações do aparelho (de preferência no automático) e toque em **Conferir de novo**.

**Por que pede o código do autenticador?** Para que ninguém registre um caixa só com a senha de outra pessoa. Sem a verificação em duas etapas ativa, a tela leva para ativá-la.
