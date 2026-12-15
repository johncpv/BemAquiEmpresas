---
titulo: Aplicativo parceiro
rota: /plataforma/aplicativos-parceiros/$clientId
aba:
padrao: true
modulo: plataforma
---

## Para que serve
Acompanhar e mudar a situação do aplicativo, ajustar o cadastro e o logo e ver o histórico de tudo que foi feito com ele.

## Como usar
Comece pelo cartão **Situação**. Ele mostra a situação atual, desde quando, quem mudou, o motivo e **um** botão, o do próximo passo:
- **Liberar para teste** (Rascunho), com o cadastro completo.
- **Enviar para homologação** (Em teste), com a credencial de teste gerada.
- **Promover a Homologado** (Em homologação), com o 2FA e a observação do que foi conferido. Só libera com o checklist da aba **Homologação** cumprido; enquanto houver pendente, o botão fica desabilitado com o motivo. **Voltar para teste** pede um motivo.
- **Voltar para rascunho** (Em teste ou Em homologação), com o 2FA e o motivo. Voltar não devolve o direito de descartar nem o de alterar sem 2FA.
- **Suspender** e **Reativar**, com o 2FA e o motivo.

## Alterar o cadastro
Depois que o aplicativo sai de Rascunho pela primeira vez, toda alteração (inclusive o logo) pede o **código do autenticador**. O que cada troca causa nas empresas já conectadas:
- **Tirar um escopo ou um tipo de aviso** vale na chamada e no aviso seguintes.
- **Acrescentar um escopo** não muda a conexão: o Proprietário vê que o aplicativo pode ganhar algo e autoriza de novo.
- **Trocar o endereço de avisos**: as empresas conectadas param de receber avisos até autorizarem de novo. Nada é enviado ao endereço antigo, e os Proprietários são avisados.
- **Tirar um endereço de retorno** recusa, a partir daí, a autorização que o use.
- **Trocar o nome** de um aplicativo homologado avisa os Proprietários das empresas conectadas.

O logo é PNG ou JPEG de até 1 MB e 1024 × 1024 px.

## Suspender e reativar
**Suspender** para o aplicativo em todas as empresas **em segundos**. Se o catálogo estiver instável, a parada completa pode levar **até 2 minutos**: nesse caso a tela avisa que a suspensão foi gravada. Os avisos ficam guardados até a volta e nada é apagado. Os Proprietários das empresas conectadas são avisados, **sem o motivo**: o motivo fica só aqui.

**Reativar** volta o aplicativo a Homologado. As conexões que não foram desfeitas voltam a funcionar sem novo consentimento, e os avisos guardados saem em até 5 minutos.

## Histórico
No fim da aba **Cadastro**, o **Histórico** lista cada ação, da mais nova para a mais antiga, com quem fez e quando. Nem o segredo nem o código do 2FA aparecem ali.

## Perguntas frequentes
**"O aplicativo foi alterado por outra pessoa".** Outra pessoa (ou outra aba) gravou antes. Recarregue e faça de novo.

**Errei o 2FA.** Cinco erros seguidos bloqueiam o seu acesso à plataforma por 15 minutos.
