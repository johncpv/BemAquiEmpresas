---
titulo: Configurador de produto — Dados técnicos
rota: /app/configurador/modelos/$id
aba: dados-tecnicos
padrao: false
modulo: configurator
---

## Para que serve
Guardar os números da empresa que as regras usam (constantes técnicas) e as tabelas de seleção, como a escolha de um perfil pela medida.

## Como usar
- **Constante técnica**: valor numérico usado nas regras, como rendimento, folga ou perda. Pode ficar sem valor ("Valor não cadastrado") até alguém informar.
- Uma constante nova ou alterada fica **A validar**. Quem tem a permissão de aprovar usa **Marcar como validado**; se o valor mudar depois, ela volta a "A validar".
- **Tabela exata**: escolhe a linha pelas colunas "Procurar por". A combinação não pode se repetir.
- **Tabela por faixa**: escolhe a primeira linha cujo "Até" é maior ou igual ao valor. Os valores de "Até" devem crescer de uma linha para a próxima.
- Na grade, use as setas, Tab e Enter para andar entre as células. **Colar da planilha** preenche várias linhas de uma vez.
- Colunas de item de estoque aceitam só itens que existem e estão ativos.

## Perguntas frequentes
**O que significa "A validar"?** Que o valor foi digitado mas ninguém responsável conferiu ainda. Liberar com constante a validar é permitido, mas o aviso fica registrado.

**Por que a tabela recusou a linha?** A mensagem aponta a linha e a coluna: combinação repetida, número inválido ou faixa fora de ordem.
