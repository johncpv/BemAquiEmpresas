---
titulo: Conta do canal — Avisos
rota: /app/canais/contas/$id
aba: avisos
padrao: false
modulo: marketplaces
---

## Para que serve
Mostra os **avisos do canal** que chegaram para esta conta. Um aviso do canal é um recado curto que o canal de venda manda quando algo muda na sua conta lá: um pedido novo, um anúncio alterado, um envio que andou. O aviso só diz **o que mudou** (o assunto e o número no canal). O sistema nunca confia no aviso sozinho: ele consulta o canal de novo, com o acesso da sua conta, para saber o que é verdade.

## Como usar
- Cada linha mostra o **assunto** (Pedido, Anúncio, Envio, Pagamento, Reclamação, Pergunta ou Outro), o **número no canal**, **quando chegou** (horário de Brasília) e a **situação**.
- **Recebido:** o aviso chegou e está na fila para ser tratado.
- **Processado:** o aviso foi tratado.
- **Ignorado:** o aviso chegou, mas não havia o que fazer agora. O motivo aparece na linha. Os mais comuns:
  - **Conta pausada** ou **acesso vencido:** o sistema não consulta o canal enquanto a conta está assim. Ao retomar ou reautorizar, a próxima conferência automática busca o que mudou. Nada se perde.
  - **Conta desconectada:** a conta não recebe mais nada do canal.
  - **Tópico não usado:** o aviso fala de algo que o BemAqui não acompanha (por exemplo, perguntas e mensagens do comprador). Fica registrado e nada mais acontece.
  - **Sem reconsulta para este tópico nesta versão:** o BemAqui ainda não relê esse assunto no canal (pedidos e envios entram numa próxima etapa). A conferência automática cobre depois.
  - **Recurso negado pelo canal há pouco:** o canal disse há poucos minutos que aquele número não existe ou não é desta conta; o sistema espera um pouco antes de perguntar de novo.
- **Parado:** o sistema tentou várias vezes e não conseguiu tratar o aviso. Quem pode editar Canais de venda vê o botão **Processar de novo**.

Exemplo concreto: às 14h00 um cliente compra no canal o pedido 123 da Loja Exemplo.

```
14h00  canal ── aviso: "pedido 123 mudou" ──► BemAqui (guarda só: canal, vendedor, assunto, número)
14h00  BemAqui ── descobre a empresa pelo vendedor ──► Loja Exemplo, esta conta
14h01  aba Avisos:  Pedido · 123 · 14h00 · Recebido
14h01  BemAqui ── pergunta ao canal: "como está o pedido 123?" (com o acesso desta conta)
14h01  aba Avisos:  Pedido · 123 · 14h00 · Processado
```

Se a conta estivesse pausada às 14h00:

```
Avisos da conta
├── Pedido · 123 · 14h00 · Ignorado — Conta pausada: a varredura confere depois de retomar
└── (ao retomar, a conferência automática busca o pedido 123)
```

**Avisos recuperados pela conferência.** O canal tenta entregar cada aviso algumas vezes; se não consegue, guarda o aviso numa lista de perdidos por pouco tempo. Quando a conferência dos avisos perdidos está ligada, o BemAqui confere essa lista de tempos em tempos e traz os avisos desta conta que não tinham chegado. Eles aparecem aqui como qualquer outro aviso e seguem o mesmo caminho: o sistema pergunta ao canal o que mudou. Por enquanto ela vem **desligada** (a equipe do BemAqui liga quando o canal confirmar como ela deve funcionar); enquanto isso, nenhum aviso recuperado aparece aqui.

```
14h00  canal tenta avisar "anúncio 4567 mudou" ──► não chega (rede fora)
15h00  canal desiste e guarda o aviso na lista de perdidos
15h10  conferência automática ──► acha o aviso desta conta
15h10  aba Avisos:  Anúncio · 4567 · 15h10 · Processado (o sistema releu o anúncio no canal)
       Saúde da integração: "recuperou avisos que não tinham chegado" [Ver o que foi recuperado]
```

## Perguntas frequentes
**Não aparece nada.** Nenhum aviso chegou ainda. Os avisos chegam quando algo muda na sua conta do canal.

**O aviso mostra o valor do pedido ou o nome do cliente?** Não. O BemAqui não guarda o conteúdo do aviso, só o assunto e o número. Os dados do pedido vêm da consulta ao canal.

**Ignorado é erro?** Não. Quer dizer que não havia o que fazer naquele momento, pelo motivo da linha.

**Quem vê os avisos?** Quem pode ver Canais de venda. Para **Processar de novo**, é preciso poder editar Canais de venda.
