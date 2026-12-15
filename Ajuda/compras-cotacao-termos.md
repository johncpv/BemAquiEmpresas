---
titulo: Cotação — termos
rota: /app/compras/cotacoes/$id
aba: termos
padrao: false
modulo: purchasing
---

## Para que serve
Define as **condições da cotação**: saem no pedido de cotação (PDF) de cada fornecedor. O texto é o mesmo para todos os fornecedores, por isso não tem campo de fornecedor.

## Como usar
- A cotação nova já nasce com o modelo padrão de Configurações → Termos e condições. Sem modelo padrão, nasce sem texto e sai como antes.
- Escolha outro modelo na lista e clique em **Trocar modelo**. O texto é substituído depois da confirmação.
- Ajuste o texto no editor e clique em **Salvar texto**. A **prévia** mostra o texto com os dados reais desta cotação.
- Campo sem valor aparece como "—", e a prévia avisa.
- Campos: sua empresa, número e data da cotação.
- **Remover texto** tira a seção do documento.

## Regras
- Só dá para mudar o texto na cotação aberta, antes do primeiro pedido de cotação em PDF e da primeira resposta. **O texto trava ao gerar o primeiro PDF**: o fornecedor que recebeu o pedido e o sistema ficam com o mesmo texto. Quem respondeu cotou sob aquelas condições.
- No primeiro pedido de cotação em PDF ou na primeira resposta de fornecedor, o que vier antes: o texto é montado com os dados daquele momento e **congelado**. Mudar o modelo ou o cadastro depois não muda nada.
- Cotação cancelada também guarda o texto daquele momento.
- Mudar o texto pede **Compras: editar**. Cadastrar modelo pede **Configurações: editar**.

## Perguntas frequentes
**A prévia mostra "—" num campo. Por quê?** A cotação não tem esse dado. Complete a cotação ou tire o campo do texto.

**Trocar o modelo apaga meus ajustes?** Sim, o texto é substituído pelo do modelo. Por isso a troca pede confirmação.
