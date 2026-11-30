---
titulo: Política de preço
rota: /app/precificacao/politica
aba: politica
padrao: true
modulo: pricing
---

## Para que serve
Dizer uma vez como a empresa forma o preço sugerido a partir do custo: base de custo, markup ou margem, os impostos, a comissão e as despesas que saem do preço, o arredondamento e a margem mínima. É uma regra só para o orçamento, o catálogo e, depois, a ficha de custo de cada item.

## Como usar
- Enquanto a política não foi configurada, a Precificação não aparece no menu. A entrada fica em **Configurações → Parâmetros**, na seção Precificação, para quem pode editá-la. A tela abre com os valores de hoje (o modo e o % padrão de Parâmetros, despesas em 0%), e nada muda até alguém clicar em **Configurar política**.
- **Base de custo:** de onde vem o custo de cada item. **Custo médio do estoque** é o padrão; **Última compra** usa o pedido de compra mais recente; **Manual** usa o valor digitado na ficha do item.
- **Modo e % padrão:** markup sobre o custo ou margem sobre o preço, como no orçamento.
- **Despesas no preço (por dentro):** impostos sobre a venda, comissão e despesas variáveis (cartão, frete grátis) são percentuais sobre o **preço**. O sistema divide o custo pelo que sobra (markup divisor), para o preço pagar essas despesas e ainda deixar a margem. Com tudo em 0%, o preço é o mesmo de hoje. O imposto daqui é uma estimativa (ex.: a alíquota efetiva do Simples, a confirmar com a contadora); o imposto real continua no Fiscal.
- **Arredondamento:** centavo (sem arredondar), para cima em R$ 0,10, R$ 0,50 ou R$ 1,00, ou terminar em ,90 ou ,99. Nunca fica abaixo do preço calculado e nunca mexe em preço digitado.
- **Margem mínima:** a margem de contribuição abaixo da qual o preço é considerado baixo demais. Vazio = sem preço mínimo. Abaixo do mínimo, orçamento, pedido e caixa pedem a aprovação de outra pessoa (veja a pergunta no fim).
- **Aviso de custo:** quando o custo de um item mudar e o preço sugerido variar mais que este percentual (padrão 5%), o item vai para "Preços a revisar" (quando essa lista chegar). O preço de tabela nunca muda sozinho.
- O **Exemplo** ao lado (embaixo, no celular) mostra, para um custo de R$ 100,00, o preço sugerido, a margem de contribuição e o preço mínimo, recalculados enquanto você digita.
- Clique em **Configurar política** (na primeira vez) ou **Salvar política**. Na primeira vez, a Precificação passa a aparecer no menu, o modo e o % padrão do orçamento passam a vir daqui e a margem por categoria do Catálogo vira exceção da categoria do Estoque com o mesmo nome. Orçamentos e documentos já feitos não mudam.

## Exceções por categoria do Estoque
- Clique em **Adicionar exceção**, escolha a categoria e preencha só o que for diferente da política (base de custo, %, margem mínima, impostos, comissão, despesas). Campo vazio segue a política.
- Cada cartão mostra o % efetivo, a soma das despesas e o preço de um custo de R$ 100,00 nessa categoria.
- **Copiada do Catálogo** marca a exceção que veio da margem por categoria do Catálogo. Editada à mão, a marca sai.
- **Remover** faz a categoria voltar a seguir a política; a exceção fica no histórico.

## Perguntas frequentes
**Por que "Não existe preço com essa soma de percentuais"?** Na margem, as despesas mais a margem chegam a 100% ou mais: não sobra nada do preço para pagar o custo. Diminua a margem ou as despesas.

**Qual a diferença entre margem de contribuição e margem?** A margem de contribuição desconta também as despesas sobre o preço. Com custo de R$ 100,00, despesas de 10% e margem de 40%, o preço é R$ 200,00: sobram R$ 80,00 depois do custo e das despesas, 40% do preço.

**Uma categoria do Catálogo não virou exceção.** A cópia procura a categoria do Estoque com o mesmo nome (sem diferença de maiúscula ou acento). Sem par, a tela lista o nome; crie a exceção à mão.

**Quem vê esta tela?** Quem tem Precificação → Ver, que inclui ver custo e margem. Só o Proprietário tem no começo; ele concede em Usuários e acessos → Grupos.

**O que o preço mínimo trava?** Abaixo dele (já com os descontos), o orçamento só é enviado ou aprovado e o pedido só é confirmado com a aprovação de outra pessoa que aprova (orçamentos ou Vendas); no caixa, só com o supervisor; e o aplicativo conectado nunca confirma. Sem margem mínima e sem mínimo fixo, nada é travado. Baixar a margem mínima aqui vale na hora para os documentos novos. Toda redução da margem mínima ou do mínimo fixo (na política, numa exceção de categoria ou na ficha do item) avisa o Proprietário, com o valor de antes e o de depois, e fica no histórico.
