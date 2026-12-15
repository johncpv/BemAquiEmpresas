---
titulo: Pedido — termos
rota: /app/loja/pedidos/$id
aba: termos
padrao: false
modulo: sales
---

## Para que serve
Define os **termos e condições** do pedido de venda. O pedido de venda ainda não tem PDF: o texto fica guardado no pedido, congelado na confirmação.

## Como usar
- O pedido novo já nasce com o modelo padrão de Configurações → Termos e condições. Sem modelo padrão, nasce sem texto e sai como antes.
- Escolha outro modelo na lista e clique em **Trocar modelo**. O texto é substituído depois da confirmação.
- Ajuste o texto no editor e clique em **Salvar texto**. A **prévia** mostra o texto com os dados reais deste pedido.
- Campo sem valor aparece como "—", e a prévia avisa.
- Campos: cliente, CNPJ/CPF, sua empresa, número do pedido, valor total e data do pedido.
- **Remover texto** tira a seção do documento.

## Regras
- Só dá para mudar o texto no rascunho. Depois de confirmado, a aba fica só para consulta.
- Na confirmação do pedido: o texto é montado com os dados daquele momento e **congelado**. Mudar o modelo ou o cadastro depois não muda nada.
- Mudar o texto pede **Vendas: editar**. Cadastrar modelo pede **Configurações: editar**.

## Perguntas frequentes
**A prévia mostra "—" num campo. Por quê?** O pedido não tem esse dado. Complete o pedido ou tire o campo do texto.

**Trocar o modelo apaga meus ajustes?** Sim, o texto é substituído pelo do modelo. Por isso a troca pede confirmação.
