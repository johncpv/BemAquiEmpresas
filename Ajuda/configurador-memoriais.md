---
titulo: Configurador de produto — Memoriais
rota: /app/configurador/memoriais
aba:
padrao: true
modulo: configurator
---

## Para que serve
O memorial de cálculo guarda o resultado de um configurador para uma obra: as respostas, o produto, a especificação e a lista de materiais. Ele nasce como **sugestão** e só vale para a fábrica depois que a Engenharia o **valida**.

## Como usar
- A aba **A validar** abre primeiro e mostra os memoriais em sugestão, com os pedidos de validação no topo. **Validados** mostra os aprovados e **Todos** mostra também os substituídos e cancelados.
- Marque **Só as pedidas** para ver apenas os memoriais em que alguém pediu validação.
- Quem valida também vê a fila na **Minha pauta**: "N memoriais a validar", com o pedido mais antigo primeiro. O atalho leva a esta lista já com **Só as pedidas** marcado. Memorial em sugestão sem pedido de validação não entra na pauta. Pedir validação avisa quem aprova no sino, e a validação avisa de volta quem pediu.
- Busque pelo número (ex.: CFG-2026-0001).
- Os selos mostram o que pede atenção: **Com pendência** (algo ficou "Fora das regras" ou "Valor não cadastrado"), **Usa valor a validar** (usou uma constante técnica ainda não conferida), **Regras desatualizadas** (o configurador ganhou nova revisão depois do cálculo) e **Não pode seguir** (uma verificação de bloqueio falhou).
- **Novo memorial** abre as perguntas de um configurador liberado, calcula sem gravar nada e oferece **Salvar memorial**. Só ao salvar o memorial recebe número.

## Exemplo: a fila da Engenharia
A vendedora calcula o portão no orçamento ORC-2026-0001 e pede validação. A engenheira vê o pedido na Minha pauta e valida.

```
10:30  Vendedora: Pedir validação (item 1 do ORC-2026-0001)
         └── sino de quem valida: "Memorial CFG-2026-0001 (Portão sob medida) espera a sua validação."
10:31  Minha pauta da engenheira: "1 memorial a validar" (pedido por Bia Vendedora)
11:00  Engenheira: abre CFG-2026-0001 → Validar memorial → código 2FA → Validado
         └── a pauta esvazia
11:00  Sino da vendedora: "Memorial CFG-2026-0001 validado." → abre o orçamento → Atualizar o item
```

O aviso e a pauta mostram só o número, o produto e quem pediu: nada de custo nem da explicação do cálculo.

## Perguntas frequentes
**Calcular já grava alguma coisa?** Não. Calcular só mostra o resultado. O memorial só existe depois de "Salvar memorial".

**Por que não vejo os memoriais dos colegas?** Quem só calcula vê apenas os memoriais que salvou. Quem tem a ação "Ver" do configurador vê todos.

**De onde vêm os memoriais dos orçamentos?** Os memoriais feitos dentro de um orçamento também aparecem aqui, com a origem "Orçamento".
