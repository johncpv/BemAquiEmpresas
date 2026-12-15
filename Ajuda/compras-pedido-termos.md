---
titulo: Pedido de compra — termos
rota: /app/compras/pedidos/$id
aba: termos
padrao: false
modulo: purchasing
---

## Para que serve
Define as **condições gerais de compra** do pedido: saem no PDF enviado ao fornecedor, depois das observações.

## Como usar
- O pedido novo já nasce com o modelo padrão de Configurações → Termos e condições. Sem modelo padrão, nasce sem texto e sai como antes.
- Escolha outro modelo na lista e clique em **Trocar modelo**. O texto é substituído depois da confirmação.
- Ajuste o texto no editor e clique em **Salvar texto**. A **prévia** mostra o texto com os dados reais deste pedido.
- Campo sem valor aparece como "—", e a prévia avisa.
- Campos: fornecedor, CNPJ/CPF do fornecedor, sua empresa, número do pedido, valor total, condição de pagamento e entrega prevista.
- **Remover texto** tira a seção do documento.

## Regras
- Só dá para mudar o texto no rascunho que ainda não foi aprovado. Depois, a aba fica só para consulta (a reaprovação de uma correção não muda o texto).
- Na primeira aprovação: o texto é montado com os dados daquele momento e **congelado**. Mudar o modelo ou o cadastro depois não muda nada.
- O campo `{valor}` fica com o total da primeira aprovação. Se uma correção de preço mudar o total e o pedido for reaprovado, o texto continua com o valor antigo; o total certo está no pedido. Se o valor no texto importa, cite o total do pedido em vez de usar o campo.
- Pedido cancelado também guarda o texto daquele momento.
- Mudar o texto pede **Compras: editar**. Cadastrar modelo pede **Configurações: editar**.

## Perguntas frequentes
**A prévia mostra "—" num campo. Por quê?** O pedido não tem esse dado. Complete o pedido ou tire o campo do texto.

**Trocar o modelo apaga meus ajustes?** Sim, o texto é substituído pelo do modelo. Por isso a troca pede confirmação.
