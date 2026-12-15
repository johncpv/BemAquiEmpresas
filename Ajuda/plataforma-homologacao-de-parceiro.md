---
titulo: Homologação do aplicativo parceiro
rota: /plataforma/aplicativos-parceiros/$clientId
aba: homologacao
padrao: false
modulo: plataforma
---

## Para que serve
Liberar produção com evidência, não por conversa. O checklist de homologação mostra, item por item, o que o parceiro já fez na empresa de teste, com a data e a chamada que provam. Só com tudo cumprido o aplicativo é promovido a Homologado e a credencial de produção pode ser gerada.

## Como usar
- **Itens do sistema** viram **Cumprido** sozinhos quando o parceiro faz o passo na empresa de teste (nos últimos 30 dias). Cada um mostra a evidência (data e chamada) e, enquanto falta algo, o passo que falta.
- **Itens manuais** (fila de envio, termo de parceiro e contato de segurança) aparecem como **Manual** até você conferir e clicar em **Marcar como conferido**, com a observação do que viu. Fica registrado quem marcou e quando. Marcou errado? **Desmarcar** (a auditoria guarda a marca anterior).
- O item **8b** (releitura de avisos) é **Sistema + teste guiado**: o sistema confere a falha de entrega simulada e você confere, junto com o parceiro, que ele releu os avisos por `GET /events` e não bloqueou cliente sem conferir o título.
- **Não se aplica**: o passo depende de um escopo que o aplicativo não tem (ex.: sem `finance.create`, não há lote de liquidação) ou de avisos, quando o aplicativo não tem endereço de avisos.
- **Promover a Homologado** fica desabilitado, com o motivo, enquanto houver item Pendente ou Manual. Com tudo cumprido, escreva a observação e confirme com o código do autenticador. Próximo passo: **Gerar credencial de produção** (aba Credenciais) e liberar as empresas reais (aba Empresas).
- **Conferir de novo** lê de novo as empresas de teste. Se alguma não pôde ser lida, a tela avisa e os itens dela ficam pendentes.

## Exemplo
O parceiro "Aplicativo Exemplo" está Em homologação, com a empresa de teste `sbx-exemplo`:

```
Checklist de homologação — 9 de 11 itens cumpridos
├─ 5  Lote de liquidação ............ Cumprido
│     06/12 15:20 · POST /api/v1/integration/settlement-batches (linha ajuste)
├─ 6  Fechamento recusado e aceito .. Pendente
│     Falta: Ter um fechamento aceito
├─ 11 Fila de envio ................. Manual  → Marcar como conferido
└─ 12 Termo e contato de segurança .. Cumprido (marcado por você em 05/12)
```

Linha do tempo:

```
05/12  você marca o 12 ("Termo assinado em 05/12; contato de segurança: seguranca@exemplo")
06/12  o parceiro envia o lote, reenvia corrigido e manda um ajuste → item 5 vira Cumprido sozinho
07/12  o fechamento de novembro é aceito na empresa de teste → item 6 vira Cumprido
07/12  você confere a fila de envio numa chamada e marca o 11
07/12  "Promover a Homologado" libera → observação + código → Homologado → Gerar credencial de produção
```

## Importante
- A evidência vale por **30 dias** (é quanto ficam guardados os registros de token, idempotência e recusas). Teste antigo não conta: peça ao parceiro para repetir o passo.
- O item 10 pede uso da API nos **últimos 7 dias** sem nenhuma recusa por dado pessoal (`personal_data_not_allowed`). Se o aplicativo atingiu o teto diário de recusas nesse período, ou se alguma empresa de teste não foi lida, o item fica Pendente: sem todos os registros, o sistema não afirma que não houve recusa.
- O 429 (item 9) só é registrado em empresa de teste. O item só é cumprido se, nos 30 dias, **nenhum** 429 chegou antes de acabar o `Retry-After` do anterior e o mais recente teve a espera cumprida. Exemplo: 429 às 10:00:00 com `Retry-After: 30 s` e outro às 10:00:02 → Pendente, mesmo que depois o aplicativo tenha esperado.
- O cancelamento de título do item 4 conta só quando feito pelo aplicativo (`POST /receivables/{externalId}/cancel`); cancelar pela tela do Financeiro não vale.
- Se uma empresa de teste aparecer como **não lida**, a promoção fica bloqueada com "A empresa de teste X não foi lida; tente de novo." Clique em **Conferir de novo**.
- A evidência só é lida na promoção depois do código de dois fatores válido.
- Voltar para **Em teste** fica na auditoria com o motivo. As marcas dos itens manuais continuam; desmarque o que precisar ser conferido de novo.
- Nada da empresa real é lido: o checklist só olha as empresas de teste liberadas para o aplicativo.

## Perguntas frequentes
**O parceiro diz que já fez, mas o item continua Pendente.** Clique em **Conferir de novo**. Se continuar, veja o passo que falta: ele precisa ter sido feito na empresa de teste liberada para este aplicativo, com a credencial de teste, nos últimos 30 dias.

**O item 7 (uso de assinatura) está como Manual.** O aplicativo tem o escopo de uso de assinatura. Até a rota de uso existir, confira com o parceiro e marque. Sem esse escopo, o item não se aplica.

**Posso promover sem empresa de teste?** Não. Sem empresa de teste, os itens do sistema ficam pendentes. Libere uma na aba Empresas.
