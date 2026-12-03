---
titulo: Empresas do aplicativo parceiro
rota: /plataforma/aplicativos-parceiros/$clientId
aba: empresas
padrao: false
modulo: plataforma
---

## Para que serve
Escolher quais empresas enxergam o aplicativo e acompanhar a conexão e o último uso de cada uma.

## Como usar
- **Liberar para empresa**: procure a empresa (só as ativas aparecem) e confirme com o código do autenticador. Empresa real recebe só aplicativo **Homologado**. Empresa de teste (chip **Teste**) recebe aplicativo Em teste, Em homologação ou Homologado, e **um aplicativo só**. A liberação vale na hora.
- **Módulo da empresa**: o aplicativo só aparece para a empresa que tem o módulo **Aplicativos parceiros**. Liberar o aplicativo não liga o módulo: se ele estiver desligado, a linha mostra "Módulo desligado" e o diálogo leva aos módulos da empresa.
- **Retirar liberação**: pede o motivo e o código. A conexão da empresa é encerrada **agora** e não volta sozinha: se liberar de novo, o Proprietário terá de conectar outra vez. O Proprietário recebe o aviso "o BemAqui retirou este aplicativo da empresa", sem o motivo.
- **Retiradas em andamento**: se o banco da empresa não respondeu na hora, o acesso já está cortado e o encerramento termina sozinho em instantes. **Tentar de novo** reenvia o encerramento. Enquanto houver retirada em andamento, a empresa não pode ser liberada de novo.

## O que a tabela diz
Empresa, liberado em, por quem, o módulo, a conexão ("Conectado", "Não conectado", "Precisa autorizar de novo") e o **último uso**. No topo, a **Última chamada** do aplicativo. O último uso é atualizado no máximo uma vez por minuto por empresa: serve para saber se o aplicativo está em uso, não para auditoria. Empresa que não respondeu a tempo aparece como "indisponível".

## Perguntas frequentes
**Liberei, mas a empresa não vê o aplicativo.** Confira o módulo **Aplicativos parceiros** da empresa: sem ele, o aplicativo não aparece. A liberação em si vale na hora.

**Retirei por engano.** Libere de novo depois que a retirada terminar. O Proprietário precisa conectar outra vez: a conexão antiga não volta.
