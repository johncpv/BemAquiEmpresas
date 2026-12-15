---
titulo: Cargos
rota: /app/rh/cargos
aba: cargos
padrao: true
modulo: hr
recurso: hr.people_registry
---

## Para que serve
Cadastrar os cargos da empresa e saber quanto custa cada hora trabalhada, já com os encargos. Esse custo-hora entra no custo das ordens de serviço e dos orçamentos.

## Como usar
- Clique em **Novo cargo**, informe o nome, o CBO, o centro de trabalho padrão e a jornada. As horas mensais vêm da jornada (horas semanais × 5) e podem ser trocadas.
- Clique em **Salvar cargo**.
- Em **Faixa salarial**, informe o salário mínimo e o máximo. O salário de referência vem como a média da faixa, e a prévia mostra o custo-hora. Clique em **Salvar faixa salarial**.
- Para usar um custo-hora diferente, informe o valor e clique em **Ajustar custo-hora**. **Voltar ao calculado** retoma a fórmula.

## Para empresas de serviço sem folha
Sem o RH completo no plano, a empresa de serviço tem só Cargos e Funcionários, para as horas da equipe virarem custo no projeto. A jornada não aparece: informe as horas mensais no cargo.
- O custo-hora nasce de um dos dois jeitos: pela **Faixa salarial** (o salário de referência × (1 + % de encargos) ÷ horas mensais, para quem pode ver dados sensíveis) ou em **Ajustar custo-hora**, com o valor da hora digitado (quem edita o RH).
- O % de encargos fica em **Configurações → Parâmetros**, seção Encargos.
- Cargo sem salário de referência e sem valor ajustado aparece com o selo **Sem custo-hora** na lista. Defina o custo antes de lançar horas nesse cargo.

## Imprimir e exportar
- **Exportar → Excel (.xlsx)**, na barra da lista, baixa os cargos com a busca e o filtro de inativos da tela: nome, CBO, centro padrão, jornada, horas no mês, salário base, custo-hora, funcionários e situação.
- Salário base e custo-hora saem completos só com a permissão Ver dados sensíveis; sem ela, saem como ***.

## Perguntas frequentes
**Como o custo-hora é calculado?** Salário de referência × (1 + % de encargos) ÷ horas mensais. Exemplo: R$ 3.300,00 com 80% de encargos e 220 horas dá R$ 27,00 por hora.

**Por que aparece "Dados protegidos"?** A faixa salarial é dado pessoal protegido pela LGPD. Só quem tem a permissão de ver dados sensíveis do RH consulta e altera.

**Quando o % de encargos muda, o que acontece?** Os cargos com custo-hora calculado são recalculados sozinhos. Os ajustados à mão não mudam. Os apontamentos já fechados mantêm o custo-hora do dia do fechamento.

**O que é "apontamentos deste cargo estão sem custo"?** Funcionários deste cargo apontaram horas enquanto o cargo estava sem custo-hora. Defina o custo-hora e clique em **Recalcular apontamentos sem custo** (quem aprova na produção): só esses apontamentos recebem o custo-hora atual.

**O centro de trabalho padrão ainda não existe.** Use **+ Novo centro** ao lado do campo, no painel do cargo: o cadastro abre num painel ao lado, com o mesmo formulário da tela de cadastro. Ao salvar, o painel fecha e o novo já fica escolhido; o que você já digitou continua aqui. Enter num campo do painel também salva. O botão só aparece para quem pode cadastrar naquele módulo.
