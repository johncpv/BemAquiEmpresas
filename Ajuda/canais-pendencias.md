---
titulo: Canais de venda — Pendências
rota: /app/canais/pendencias
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Junta, numa fila só, tudo o que um pedido do canal precisa de você: o problema, o efeito, o prazo de despacho e as saídas. Nenhum pedido some: o que não virou pedido de venda continua também na lista de pedidos, com o prazo.

## Exemplo
A Loja Exemplo abre a tela numa manhã e vê:

```
Pendências
├─ [! Crítico] Pedido 2000001   Aguardando vínculo    Despachar até 05/12 às 14h
│     O anúncio "Cadeira azul" não tem produto.  → Vincular agora · Usar produto genérico
├─ [! Crítico] Pedido 2000002   Vendido sem saldo     Despachar até 06/12 às 10h
│     Mesa de jantar: faltam 2                    → Ajustar estoque · Comprar · Cancelar no canal (abre em outra aba) · Já fiz
└─ [i]         Pedido 2000003   Vendido abaixo do mínimo   R$ 40,00 abaixo
                                                   → Marcar como visto · Ver tabela de preço
```

Linha do tempo do pedido 2000001:

```
08:00  chega do canal, com uma linha sem vínculo → "Aguardando vínculo"; a outra linha reserva o que houver
09:10  você usa "Vincular agora" e escolhe o produto
09:11  o pedido de venda nasce com a reserva dele (a do pedido do canal sai na mesma hora)
```

## Como usar
- Os pedidos mais urgentes vêm primeiro: **Vendido sem saldo** e o **Aguardando vínculo** perto do prazo de despacho ficam marcados como críticos.
- **Aguardando vínculo:** uma linha do pedido é de um anúncio sem vínculo com produto. O pedido de venda ainda não nasceu; as linhas já vinculadas seguram o estoque em nome do pedido do canal.
  - **Vincular agora:** escolha o produto do anúncio. Vinculado, o pedido entra sozinho; o próximo passo oferecido é **Ver o pedido**.
  - **Usar produto genérico:** só aparece quando a empresa ligou o parâmetro (Canais de venda → Pedidos do canal → Parâmetros). Pede confirmação: o pedido entra agora com o produto genérico, o estoque do produto real não é baixado e a nota fiscal com essa linha fica bloqueada até a troca.
- **Vendido sem saldo:** mostra o que falta por produto e o prazo em destaque. Saídas: **Ajustar estoque** (abre o ajuste do Estoque com produto, local e quantidade preenchidos), **Comprar**, **Reservar de outro local** e **Cancelar no canal (abre em outra aba)**. Entrando saldo, a reserva se completa sozinha e a pendência fecha.
- **Já fiz:** depois de resolver no painel do canal, volte e toque em **Já fiz**. A pendência passa a **Aguardando o canal confirmar**; a próxima leitura do pedido fecha a pendência, se o canal mostrar o pedido cancelado, ou a reabre.
- **Vendido abaixo do mínimo:** a venda entrou com preço abaixo do mínimo; nada é bloqueado. **Marcar como visto** guarda quem e quando e tira a pendência da fila.
- **Comprador sem documento:** o canal não informou um CPF ou CNPJ válido. Use **Completar o cadastro do comprador**: só vale para o cadastro criado pelo canal, nunca para um cliente que você já tinha.
- **Carrinho mudou no canal** e **Diferente do pedido de venda:** o pedido de venda não é editado. Confira os pedidos do carrinho com o canal em **Ver o pedido**. A pendência fica na lista até o pedido de venda ser cancelado.
- **Cancelamento parcial no canal:** um item ou um dos pedidos do carrinho foi cancelado depois do pedido de venda. O pedido de venda não é editado; a pendência mostra o valor e leva às **Ocorrências**. Pedido do carrinho cancelado antes de virar pedido de venda já fica de fora das linhas e do total.
- **Cancelar ou devolver a nota:** o canal cancelou o pedido depois da nota autorizada. Só quem cuida do fiscal vê o prazo e as ações (em Ocorrências); os outros veem o aviso para chamar essa pessoa.
- **Confirmar cancelamento / receber a devolução:** o canal cancelou o pedido depois do envio, ou o comprador devolveu. A venda continua de pé até você usar **Confirmar cancelamento** em Ocorrências; a mercadoria volta ao estoque pelo estorno.
- **Cancelar no canal:** o pedido de venda foi cancelado aqui e o canal ainda mostra o pedido ativo. Use **Cancelar no {canal} (abre em outra aba)** e depois **Já fiz**.
- **Repasse a acertar:** o canal cancelou um pedido cujo título já tinha baixa. A baixa não é estornada; a diferença se acerta no repasse.
- **Carrinho com envio misto:** parte do carrinho sai do centro do canal e parte do seu estoque. O sistema não escolhe por você: use **Lançar pedido de venda** e lance à mão só o que sai do seu estoque.
- **Linha com produto genérico:** o pedido entrou com o produto genérico. O estoque do produto real não foi baixado e a nota fiscal com essa linha fica bloqueada até a troca pelo produto real. Use **Ajustar estoque** para acertar o saldo.
- Carrinho com mais de 200 linhas não é importado: fica como **Recusado** com o motivo.
- Resolvida, a pendência some da lista com a mensagem **Pendência resolvida**.
- A lista mostra até mil pendências. Passou disso, aparece **e mais N pendências**: filtre por conta, canal ou tipo.
- No celular, cada pendência vira um cartão com o prazo no topo e a saída principal como botão.
- Os avisos chegam agrupados no sino (por exemplo, "5 pedidos aguardando vínculo") só para quem pode resolver.

## Perguntas frequentes
**Por que o pedido não entrou direto?** Porque o pedido de venda precisa de produto em todas as linhas. Enquanto falta o vínculo, o pedido aparece em "Aguardando vínculo", com o prazo, e o estoque das linhas vinculadas fica guardado para ele.

**O produto genérico baixa estoque?** Não. Ele é um produto do tipo serviço, sem estoque. Use quando precisar faturar no prazo e acerte o estoque do produto real depois.

**Os dados do comprador aparecem aqui?** Não. Aqui aparecem só o apelido mascarado, a cidade e a UF.

**Nenhuma pendência. Tudo certo com os pedidos do canal.** Não há nada para fazer agora. Use **Ver pedidos do canal** para acompanhar os pedidos.

**Apareceu "Não foi possível carregar as pendências".** Use **Tentar de novo**; se continuar, veja a Saúde da integração.
