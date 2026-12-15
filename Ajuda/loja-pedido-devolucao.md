---
titulo: Registrar devolução
rota: /app/loja/pedidos/$id/devolucao
aba:
padrao: true
modulo: sales
---

## Para que serve
Registrar a mercadoria que o comprador devolveu num pedido **pago fora** (vendido num canal de venda) e já **enviado** e dar entrada dela no estoque com um clique conferido. O saldo volta a bater com a prateleira, a venda devolvida sai do resultado e você não precisa inventar um ajuste de estoque. Nenhum dinheiro é movimentado aqui: o reembolso ao comprador é feito pelo canal e aparece no próximo repasse.

## Exemplo
A Loja Exemplo vendeu 3 luminárias no canal (pedido PV-2026-0042). O comprador devolveu 2: uma chegou perfeita e a outra com a cúpula quebrada.

```
Registrar devolução — Pedido PV-2026-0042
├─ 1. O que voltou
│     Luminária de mesa   vendido 3 · já devolvido 0 · pode voltar 3   → 2
├─ 2. Estoque                           (local: Depósito)
│     Luminária de mesa (1)  [Volta ao estoque]
│     Luminária de mesa (1)  [Não volta] avariada: cúpula quebrada
│     "1 unidade volta ao estoque do Depósito. 1 não volta: avariada."
│                                         → Dar entrada
└─ 3. Nota de devolução  (venda com nota autorizada, depois da entrada)
      Emita ou confira no Fiscal          → Abrir no Fiscal
```

Linha do tempo:

```
10/12  pedido pago no canal → venda, estoque baixa 3
14/12  o canal aprova a devolução → nasce a tarefa "Receber a devolução"
16/12  a mercadoria chega → você registra e toca em "Dar entrada"
       estoque +1 no Depósito (a avariada entra e sai como perda), venda parcialmente devolvida
       a tarefa "Receber a devolução" fecha sozinha, com o seu nome
próximo repasse → o reembolso do comprador aparece como linha do repasse
```

## Como usar
- Abra pelo pedido (**Registrar devolução**, no topo ou na aba **Devoluções**) ou pela tarefa **Receber a devolução** em **Canais → Ocorrências** (**Registrar a devolução**). Vindo da tarefa, as linhas já vêm marcadas com o que ainda pode voltar.
- **1. O que voltou:** escolha a quantidade de cada item. O máximo é o vendido menos o que já voltou. A devolução pode ser parcial, e pode haver mais de uma por pedido. **Continuar** guarda a devolução em registro, sem mexer em nada.
- **2. Estoque:** para cada linha, escolha **Volta ao estoque** ou **Não volta** (com o motivo da lista e, se quiser, um texto curto). No kit, você escolhe por componente, e o resumo conta componente a componente ("1 unidade volta ... 4 não voltam: incompleta."). Item com lote ou série não entra por aqui: a tela avisa antes de confirmar e ele fica para o estoquista lançar pelo Estoque. O local vem preenchido com o local do pedido e pode ser trocado por outro local ativo. O resumo diz o efeito antes do botão; só **Dar entrada** grava.
- **Pedido enviado pelo canal:** a mercadoria não volta para o seu estoque por aqui. Não há passo de estoque: **Concluir devolução** só reduz a venda.
- **3. Nota de devolução:** aparece depois da entrada, quando a venda tem nota autorizada. **Abrir no Fiscal** leva à nota da venda, onde você emite ou confere a nota de devolução (pede a permissão de aprovar no Fiscal). A entrada no estoque e a nota são dois atos separados, cada um com a sua confirmação.
- Feita a entrada, o próximo passo é **Emitir nota de devolução** (quando a venda tem nota) ou **Ver repasses**.
- Uma devolução em registro que não vai seguir pode ser descartada em **Descartar**. A devolução concluída nunca é apagada.
- No celular, cada linha vira um cartão com os botões **Volta ao estoque** e **Não volta**.

## O que o sistema faz sozinho
- Nada. A devolução só nasce pelo clique de uma pessoa, mesmo quando o canal já diz que a mercadoria chegou.
- Ao concluir: a venda fica **Parcialmente devolvida** ou **Devolvida**, a receita cai pelo valor devolvido na data da devolução, e a tarefa **Receber a devolução** do pedido fecha com quem e quando.

## Perguntas frequentes
**Apareceu "Esta venda é devolvida pelo caixa ou pelo cancelamento do pedido."** Esta tela é só para pedido pago fora. Venda do caixa se devolve no próprio caixa; pedido cobrado pelo sistema se resolve pelo cancelamento do pedido.

**Apareceu "O pedido ainda não foi enviado: para desfazer a venda, cancele o pedido."** A mercadoria ainda não saiu, então não há o que devolver: cancele o pedido, e o cancelamento estorna a venda e o estoque. O pedido enviado pelo próprio canal é a exceção e pode ser devolvido aqui.

**Um item ficou "para o estoquista lançar (lote ou série)".** Item com controle de lote ou série precisa do lote ou da série na entrada. A devolução não dá entrada nele nem conta o custo dele na margem: lance a entrada pelo Estoque.

**A venda foi de brinde (valor zero). Dá para devolver?** Dá: a devolução de item de estoque pode ter valor zero. A mercadoria volta ao estoque e a receita não muda.

**Apareceu "A venda foi cancelada: não há o que devolver."** O pedido foi cancelado (no canal ou aqui) e a venda já foi estornada, com o estoque de volta.

**O que acontece com a peça que "Não volta"?** Ela fica registrada como perda da devolução: entra e sai do estoque na mesma hora, sem aumentar o disponível, com o motivo escolhido.

**E o dinheiro do comprador?** O reembolso é feito pelo canal. O sistema não lança reembolso, vale-troca, estorno no cartão nem saída de caixa: o efeito no dinheiro aparece no próximo repasse.

**A entrada entrou com qual custo?** Com o custo da saída original da venda. No kit, cada componente volta com o custo da baixa dele, e a margem da venda só desconta o custo dos componentes que voltaram.

**Apareceu "Já há uma devolução em registro neste pedido".** Continue a que está em registro (ela aparece na aba **Devoluções**) ou descarte-a antes de registrar outra.

**Apareceu "Não foi possível carregar a devolução".** Use **Tentar de novo**; se continuar, recarregue o pedido.
