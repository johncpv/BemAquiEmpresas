---
titulo: Mapa de contas do aplicativo
rota: /app/configuracoes/integracoes/aplicativos/$clientId
aba: mapa-de-contas
padrao: false
modulo: partner_apps
---

## Para que serve
O aplicativo parceiro manda linhas por **tipo** (por exemplo, receita, taxa, repasse) e, se quiser, por **categoria**. Aqui você diz para qual **conta do plano de contas** e para qual **centro de custo** cada linha vai. O aplicativo nunca conhece o seu plano de contas.

## Como usar
1. Em **Centro de custo padrão do aplicativo**, escolha o centro que recebe a linha sem contrato (por exemplo, o repasse de um bônus de campanha). Ele é obrigatório.
2. Em cada caminho, escolha a **conta** de cada tipo. A linha da categoria vale antes da linha do tipo; sem categoria própria, vale a do tipo.
3. Em **Contas financeiras**, ligue cada **chave de conta** que o aplicativo usa à conta do ERP (banco, caixa). Sem essa ligação, o lote ou o título liquidado é recusado.
4. **Usar sugestão** preenche o Fechamento com o plano de contas padrão. As contas ficam como **A confirmar com a contadora** até você usar **Marcar como conferido**.

## Quais contas cada caminho aceita
- **Título**: qualquer conta que receba lançamento.
- **Liquidação** (entrada e saída de dinheiro): só contas do grupo **Fora da DRE**, que são transitórias.
- **Fechamento** (resultado do mês): só contas de resultado (receita, dedução, custo, despesa).

Não existe conta transitória no plano padrão. Se a lista da Liquidação estiver vazia, crie a conta em Financeiro → Plano de contas, no grupo Fora da DRE.

## Risco de contar duas vezes
Se a mesma categoria vai para conta de resultado no Título e no Fechamento, a receita entra duas vezes no resultado. A tela avisa e pede confirmação. O jeito certo é apontar o Título para uma conta Fora da DRE quando o Fechamento já traz a receita.

## Pendente
Quando o aplicativo envia uma linha sem mapa, o ERP recusa o envio e a chave aparece como **Pendente: o aplicativo enviou em dd/mm**. Escolha a conta e ela sai da lista.

## Perguntas frequentes
**Mudei o mapa. O que já entrou muda?** Não. A mudança vale para o que chegar depois. Lançamentos antigos não são reclassificados.

**O aplicativo pode criar conta no meu plano?** Não. Só você cria e escolhe as contas.

**Quem pode mexer?** Quem tem permissão de editar aplicativos parceiros e de editar o Financeiro. Quem só pode ver, vê o mapa sem alterar.
