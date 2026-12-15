---
titulo: Credenciais do aplicativo parceiro
rota: /plataforma/aplicativos-parceiros/$clientId
aba: credenciais
padrao: false
modulo: plataforma
---

## Para que serve
Gerar, trocar e revogar o segredo do aplicativo, por ambiente (teste e produção).

## Como usar
- **Gerar credencial de teste**: em Em teste, Em homologação ou Homologado. **Gerar credencial de produção**: só em Homologado.
- O segredo aparece **uma vez só**, no diálogo "Guarde o segredo agora". Copie, entregue ao parceiro por um canal combinado (nunca por e-mail junto com o identificador) e marque **Guardei o segredo** para fechar. Aqui fica só uma impressão dele, que não permite recuperá-lo.
- **Trocar segredo**: nasce um segredo novo e o anterior continua valendo por **24 horas**, para o parceiro trocar sem parar. Um ambiente tem no máximo dois segredos valendo: trocar de novo dentro das 24 horas faz o anterior ao atual parar na hora.
- **Revogar**: o segredo para de valer na hora, sem prazo.

Cada segredo aparece com "criado em", "por", "vale até" e a situação (**Ativo**, **Vale até**, **Revogado**, **Vencido**), identificado pelos 4 últimos caracteres do número da linha.

## Importante
**Revogar ou trocar o segredo não derruba os acessos já emitidos**: eles valem até vencer. Em caso de vazamento, revogue **e suspenda o aplicativo junto** (o diálogo de Revogar oferece **Suspender também**).

## Perguntas frequentes
**O parceiro perdeu o segredo.** Não há como mostrá-lo de novo. Use **Trocar segredo** e entregue o novo.

**Onde vale cada credencial?** A de teste (`bqa_test_…`) vale só em empresa de teste. A de produção (`bqa_live_…`) vale só em empresa real. Usada no lugar errado, a resposta diz qual é o ambiente certo.
