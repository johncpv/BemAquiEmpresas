---
titulo: Orçamento — termos
rota: /app/orcamentos/$id
aba: termos
padrao: false
modulo: quotes
---

## Para que serve
Define os dois textos do orçamento:
- **Termos do orçamento**: saem no PDF do orçamento, na seção **Termos e condições**.
- **Cláusulas do contrato**: viram as cláusulas do contrato quando o orçamento for aprovado.

O orçamento novo já nasce com os modelos padrão de Configurações → Termos e condições. Sem modelo padrão, nasce sem texto e o PDF sai como antes.

## Como usar
- Escolha outro modelo na lista e clique em **Trocar modelo**. O texto da seção é substituído depois da confirmação.
- Ajuste o texto no editor e clique em **Salvar texto**. A **prévia** mostra o texto com os dados reais deste orçamento (cliente, valor, marcos, mensalidade).
- Campo sem valor neste orçamento (por exemplo, `{mensalidade}` sem plano de assinatura) aparece como "—", e a prévia avisa.
- **Remover texto** tira a seção do documento.

## Regras
- Só dá para mudar o texto no rascunho. Depois de enviado, a aba fica só para consulta; para mudar, crie uma nova revisão (ela leva os textos).
- Na aprovação, os dois textos são montados com os dados daquele dia e **congelados**. Mudar o modelo ou o cadastro do cliente depois não muda nada. Mudança no contrato só por aditivo.
- Editar pede **Orçamentos: editar**.

## Perguntas frequentes
**A prévia mostra "—" num campo. Por quê?** O orçamento não tem esse dado (por exemplo, sem plano de assinatura não há mensalidade). Complete o orçamento ou tire o campo do texto.

**Posso mudar as cláusulas depois de aprovado?** Não. O texto fica congelado no contrato; mudança só por aditivo.

**Trocar o modelo apaga meus ajustes?** Sim, o texto da seção é substituído pelo do modelo. Por isso a troca pede confirmação.
