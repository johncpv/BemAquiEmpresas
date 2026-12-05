---
titulo: Configurador de produto — Roteiro
rota: /app/configurador/modelos/$id
aba: roteiro
padrao: false
modulo: configurator
---

## Para que serve
Ajustar as etapas e as horas da OS pelas respostas da obra. Quando a OS nasce de um item com memorial de cálculo validado, cada etapa entra ou sai e ganha as horas calculadas por estas regras.

## Como usar
- **Roteiro de referência**: escolha um roteiro da Engenharia. Ele serve só para listar as etapas nesta aba. A OS usa o roteiro que ela recebeu, e as regras valem para qualquer roteiro que tenha a mesma letra de etapa.
- Em cada etapa, clique em **Criar regra** e defina:
  - **Quando entra**: a condição para a etapa ficar na OS. **Sempre** mantém a etapa.
  - **Calcular as horas desta etapa** (opcional): as horas pelas respostas, com as mesmas regras prontas da quantidade (fixa, uma por…, fixo mais proporcional, conta simples ou fórmula livre). Sem regra de horas, valem as do roteiro.
- Etapa sem regra segue o roteiro como ele é.
- Se o roteiro de referência não tiver a letra de uma regra, a aba avisa. A regra fica guardada e só vale em roteiro que tenha a mesma letra. Na geração da OS, quem edita o configurador recebe um aviso.
- Salve o rascunho e use **Simular**: a seção **Roteiro** mostra se cada etapa entra, as horas e o **Por quê?**.

## Regras que protegem a OS
- Etapa de qualidade ou que exige aprovação nunca sai, mesmo com a condição falsa.
- "Quando entra" sem valor (**Fora das regras** ou **Valor não cadastrado**) mantém a etapa.
- Horas sem valor, negativas ou acima de 9.999 voltam às horas do roteiro, com aviso na OS.
- Se nenhuma etapa entrar, a OS segue o roteiro inteiro.
- A liberação da revisão recusa um cenário em que alguma etapa dê horas negativas.

## Perguntas frequentes
**O roteiro da Engenharia muda?** Não. As regras só ajustam as etapas de cada OS.

**E a OS que já existe?** Não muda sozinha. Na aba Etapas da OS aberta e ainda não iniciada aparece **Aplicar o roteiro do memorial**.
