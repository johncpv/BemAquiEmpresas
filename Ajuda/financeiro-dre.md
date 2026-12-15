---
titulo: DRE gerencial
rota: /app/financeiro/dre
aba:
padrao: true
modulo: finance
---

## Para que serve
Ver, mês a mês, quanto a empresa vendeu, quanto custou produzir, quanto gastou para funcionar e quanto sobrou. É o resultado gerencial, por competência, para fechar o mês sem esperar a contadora. Não substitui a contabilidade.

## Como usar
- Escolha o **período** (3, 6, 12 ou 24 meses) e **até o mês**. O padrão são os 12 meses até o mês corrente.
- As linhas seguem a ordem do DRE: **Receita bruta**, **(−) Deduções**, **= Receita líquida**, **(−) Custos**, **= Lucro bruto** (com a margem bruta), **(−) Despesas operacionais**, **= Resultado operacional**, **(±) Resultado financeiro**, **(±) Outros resultados** e **= Resultado do período**. Cada grupo se abre nas contas do plano de contas.
- O **sinal fica no rótulo**: "(−) Custos" mostra o valor positivo. Só os resultados (Lucro bruto, Resultado operacional e Resultado do período) ficam em vermelho quando negativos.
- **Δ mês anterior** é o último mês do período menos o mês anterior, em valor e em percentual. **% da receita líquida** mostra quanto cada linha pesa sobre a receita líquida do período.
- **Clique numa célula** de conta ou de grupo para ver os documentos que somam o valor: títulos, lançamentos bancários, baixas e o sinal reconhecido, cada um com o link para o documento. O total do painel é igual ao da célula.
- **Pelo teclado:** as setas movem a célula ativa; **Home** e **End** vão ao início e ao fim da linha; na coluna de nomes, a seta para a direita abre o grupo e a seta para a esquerda fecha; **Enter** abre os documentos da célula.
- **No celular**, escolha o mês no seletor: a tabela mostra o mês, o Δ e o %. Os grupos começam fechados.
- **Centro de custo:** quando a empresa usa centros de custo, o filtro **Centro de custo** aparece ao lado do período. Escolha um ou mais centros, ou **Sem centro de custo**: os valores passam a ser só deles. Cada centro leva os centros filhos. Sem nenhum escolhido, vale a empresa inteira. Empresa sem centro de custo não vê o filtro.
- **Comparar centros de custo:** marque a opção para ver uma coluna por centro, com o resultado do período inteiro, e o **Total**. Sem centro escolhido, a comparação mostra os centros principais e **Sem centro de custo**. Com o centro pai e o filho escolhidos, o Total conta cada documento uma vez. Até 12 colunas: sem escolha, a tela mostra os 11 primeiros centros principais (na ordem do plano) e **Sem centro de custo**, e avisa quantos centros existem; um centro excluído com movimento no período também entra. Escolha os centros para ver os demais. O gráfico mostra a receita líquida e o resultado de cada centro.
- O **clique na célula** respeita o filtro: mostra só os documentos dos centros escolhidos. Na comparação, a célula de um centro mostra os documentos daquele centro.

## Regras
- **Competência:** a receita entra no mês da venda e a despesa no mês do documento, ou na competência da conta recorrente. Não importa quando o dinheiro entrou ou saiu.
- **Provisório:** até a emissão de notas no sistema, a receita é a data de emissão dos títulos a receber. Com as notas, passa a ser a data da nota, e só os meses de antes continuam com o chip **Provisório**.
- **Sinal como adiantamento:** o sinal do contrato não entra na receita na assinatura. Ele fica na linha **Adiantamentos de clientes (sinal ainda sem nota)**, fora do resultado, e entra na receita na expedição do projeto ou, sem expedição, junto com o marco seguinte. O painel mostra "Sinal reconhecido na expedição de {data}" ou "Sinal reconhecido com o marco {nome}".
- **Compra para estoque:** entra em Custos (2.1 Materiais) no mês da nota do fornecedor, mesmo antes do material ser usado. No resultado por projeto, o material entra quando é baixado para a OS, por isso os dois não fecham.
- **Juros, multas e descontos** das baixas entram nas contas de Configurações → Parâmetros → Financeiro: contas do DRE, no mês da baixa. Baixa estornada não entra.
- **Não entram:** títulos cancelados, títulos previstos, títulos da implantação financeira, lançamentos estornados e transferências entre contas.
- **Centro de custo de cada valor:** o do título ou do lançamento bancário. Juros, multas e descontos de uma baixa vão para o centro do título baixado. A receita pela nota fica no centro mais usado nos títulos do projeto. Venda do PDV e mensalidade sem centro entram em **Sem centro de custo**. O sistema não reparte um valor entre centros (sem rateio).
- **Mudanças retroativas:** o DRE é recalculado a cada abertura, sem fechamento de mês. Se, desde a sua última consulta, alguém lançou, cancelou ou estornou um documento com data já passada, ou aceitou um fechamento de aplicativo de um mês já passado, aparece "Mudou desde a sua última consulta". Clique em **Ver o que mudou**. O mês afetado ganha o ícone de histórico. Com filtro de centro de custo, o aviso continua sendo da empresa inteira (não só dos centros escolhidos).
- **A classificar:** valores nas contas 1.9 e 3.9 aparecem num aviso, com o link para os títulos. Abra o título e troque a conta.
- **Fechamento do aplicativo parceiro:** quando o Financeiro aceita o fechamento mensal de um aplicativo, o resultado de cada contrato entra **na competência do fechamento**, nas contas do mapa de contas do aplicativo e com o centro de custo de cada linha. No clique na célula, aparece como **Fechamento do aplicativo** ("Fechamento 11/2026 · CTR-0001 · Receita"), com o link para o fechamento. Ajuste de mês anterior entra no mês do fechamento, com "ajuste de 10/2026" na descrição. O lote de liquidação diário do aplicativo não entra no resultado (vai para contas fora do DRE): o resultado vem só do fechamento aceito, sem contar duas vezes.
- **Adiantamentos do aplicativo:** a linha **Adiantamentos de clientes** soma também o crédito pré-pago dos aplicativos: saldo de abertura informado + recargas dos lotes − consumo dos fechamentos aceitos. O consumo baixa o saldo; a receita dele já está nas linhas do fechamento. Com filtro por centro de custo, o saldo de abertura acompanha o centro do consumo do contrato (ou, antes do primeiro consumo, o da recarga mais recente); contrato sem recarga nem consumo fica em **Sem centro de custo**.

  Exemplo (contrato CTR-0001, 11/2026): recarga de R$ 150,00 em 10/2026 e fechamento de 11/2026 aceito com receita R$ 1.000,00, taxa R$ 50,00 e consumo R$ 30,00.

  ```
  Lote 10/2026 (adiantamento_cliente 150,00) ── Adiantamentos de clientes 10/2026: 150,00
  Fechamento 11/2026 aceito
     ├─ Receita (conta do mapa) .......... + 1.000,00
     ├─ Taxa (conta do mapa) ............. −    50,00   → Resultado 11/2026: + 950,00
     └─ Consumo do adiantamento .......... −    30,00   → Adiantamentos 11/2026: 120,00
  ```

## Imprimir e exportar
- Clique em **Exportar**, ao lado do período, e escolha **Excel (.xlsx)** ou **PDF do DRE**. Vale o período da tela (até 24 meses).
- A planilha mantém a hierarquia: coluna **Código**, coluna **Linha** com recuo por nível, subtotais e resultados em negrito, um mês por coluna (os provisórios com "(provisório)" no cabeçalho), **Total do período**, **% da receita líquida** e **Δ mês anterior** (valor e %). A aba **Avisos** lista as contas a classificar.
- O PDF sai em paisagem, com resultado negativo em vermelho, a faixa **Provisório** quando houver e a nota "Gerencial, por competência; não substitui a contabilidade."
- Com o filtro de centro de custo, a planilha e o PDF levam o filtro **Centro de custo** com o nome dos centros. Na comparação, **Exportar** gera a planilha ou o PDF com uma coluna por centro (com o nome dele) e o Total.
- O drill-down (os documentos de cada célula) e o gráfico não vão para o arquivo.
- A folha sai como na tela: sem a permissão de ver dado sensível do RH, nunca aparece nome nem valor por funcionário.
- O limite é de 10.000 linhas no Excel e 2.000 no PDF. Acima disso, o sistema avisa e pede para refinar os filtros (período, situação ou busca).
- Toda exportação fica registrada na auditoria (quem, quando, formato, quantas linhas e os filtros). Com a lista vazia, **Exportar** fica desabilitado.

## Perguntas frequentes
**Por que o DRE é diferente do fluxo de caixa?** O fluxo mostra quando o dinheiro entra e sai. O DRE mostra a que mês a venda e o gasto pertencem.

**Por que aparece "A confirmar com a contadora"?** As contas de juros e descontos e a regra do sinal vêm com a proposta enviada à contadora. Depois de conferir, quem edita as configurações clica em **Marcar como conferido**.

**Por que a folha aparece como uma linha só?** Os nomes e os valores de cada funcionário são dados protegidos. Só quem vê dados sensíveis do RH vê o detalhe.

**O DRE fecha com o resultado por projeto?** Não. O projeto soma o material pelo consumo; o DRE, pela data do documento.

**Por que o centro de custo soma diferente do total da empresa?** Valores sem centro ficam em **Sem centro de custo**. Inclua essa opção para fechar com o total.
