---
titulo: Configurador de produto — Cálculos
rota: /app/configurador/modelos/$id
aba: calculos
padrao: false
modulo: configurator
---

## Para que serve
Guardar valores intermediários, como a área de uma porta ou o peso do conjunto, para as regras de material e as verificações usarem sem repetir a conta.

## Como usar
- **Novo cálculo**: informe o rótulo (por exemplo "Área"), a unidade e as casas decimais, e escolha o **tipo de regra** (conta simples, área, o maior entre, escolher pela tabela e outros). Cada tipo tem o seu formulário, em frases. Veja todos em "Regras prontas".
- A lista mostra a frase de cada cálculo, o tipo e os valores que ele usa (**usa:** percurso, folga). Clique num desses valores para ir até ele.
- **Ver a fórmula** mostra o texto gerado, só para leitura. Para escrever à mão, escolha o tipo **Fórmula livre**.
- Um cálculo pode usar outro. Se dois cálculos se usarem em volta (A depende de B e B de A), o sistema avisa e recusa.
- **Usado em** (e **Depende de**) abre a árvore do valor: qual cálculo usa este, até a regra de material ou a verificação. Cada linha leva direto ao item.
- **Ordem de cálculo** mostra os cálculos na ordem em que o motor os faz, com o nível de cada um (nível 0 não depende de outro cálculo).
- **Excluir** um cálculo que outras regras usam pede confirmação: elas ficam **Com erro** até você escolher outro valor.
- **Aparece na especificação** coloca o valor na especificação técnica da obra.
- **Conferir na Qualidade** faz do valor calculado um item do checklist da etapa de qualidade das obras, sob **Conforme contrato**. Só entra se **Aparece na especificação** também estiver marcado e se o valor estiver calculado (nunca com pendência).

## Perguntas frequentes
**O que é "Com erro"?** A regra foi gravada, mas algo que ela usa mudou ou sumiu. Abra a regra e escolha outro valor. Uma revisão com regra "Com erro" não pode ser liberada.

**Preciso criar a pergunta antes?** Não. Dentro da regra, use **+ Criar…** para criar a pergunta, a constante técnica ou o cálculo na hora. O rascunho é salvo ao criar.
