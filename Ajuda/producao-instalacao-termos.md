---
titulo: OS de instalação — termos
rota: /app/producao/instalacoes/$id
aba: termos
padrao: false
modulo: production
---

## Para que serve
Define os **termos da instalação** combinados com o instalador: saem no PDF da OS, antes das assinaturas.

## Como usar
- A OS nova já nasce com o modelo padrão de Configurações → Termos e condições. Sem modelo padrão, nasce sem texto e sai como antes.
- Escolha outro modelo na lista e clique em **Trocar modelo**. O texto é substituído depois da confirmação.
- Ajuste o texto no editor e clique em **Salvar texto**. A **prévia** mostra o texto com os dados reais desta OS.
- Campo sem valor aparece como "—", e a prévia avisa.
- O valor combinado com o instalador não é um campo: o PDF da OS não mostra esse valor.
- **Remover texto** tira a seção do documento.

## Regras
- Só dá para mudar o texto na OS aberta, antes do primeiro PDF da OS. **O texto trava ao gerar o primeiro PDF**: o instalador que recebeu a OS e o sistema ficam com o mesmo texto. Depois, a aba fica só para consulta.
- No primeiro PDF da OS ou no início, o que vier antes: o texto é montado com os dados daquele momento e **congelado**. Mudar o modelo ou o cadastro depois não muda nada.
- OS cancelada também guarda o texto daquele momento.
- Mudar o texto pede **Produção: editar**. Cadastrar modelo pede **Configurações: editar**.

## Perguntas frequentes
**A prévia mostra "—" num campo. Por quê?** A OS não tem esse dado. Complete a OS ou tire o campo do texto.

**Trocar o modelo apaga meus ajustes?** Sim, o texto é substituído pelo do modelo. Por isso a troca pede confirmação.
