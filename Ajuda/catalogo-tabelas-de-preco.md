---
titulo: Tabelas de preço
rota: /app/catalogo/tabelas-de-preco
aba: tabelas-de-preco
padrao: true
modulo: catalog
---

## Para que serve
Ter preços diferentes por canal (Venda direta, PDV, loja virtual, delivery, aplicativo conectado e, com Canais de venda liberado, Marketplace), por cliente e em promoção, sem ninguém precisar lembrar de cabeça. O orçamento, o pedido de venda e o aplicativo conectado já trazem o preço certo.

## Qual preço vale
Para cada produto, o sistema procura nesta ordem e usa a primeira tabela que tem preço para ele:
1. **Promoção** vigente do canal (ou de todos os canais). Se houver mais de uma, vale o menor preço. A promoção nunca encarece: se o preço dela for maior que o que valeria sem ela, ela não entra.
2. **Tabela do cliente**.
3. **Tabela do canal** (a do aplicativo vem antes da geral do canal).
4. **Padrão** (Balcão).

Use **Qual preço o cliente paga?**, no fim da tela, para conferir antes de vender.

## Como usar
- Clique em **Nova tabela**, escolha o tipo (**Canal**, **Cliente** ou **Promoção**) e a regra:
  - **Preço próprio por produto**: você informa o preço de cada produto.
  - **Derivada de outra tabela**: "Balcão − 8%" ou "Balcão + R$ 5,00". Ela **acompanha sozinha**: mudou o preço na base, muda aqui também.
  - **Custo de referência com margem**: o preço sai da ficha de custo (Precificação) com a margem que você escolher. Ela **não muda sozinha**: clique em **Gerar preços pelo custo**, confira a prévia e confirme. A prévia mostra até 500 produtos por página; cada confirmação gera a página que você viu. Se a tabela mudar depois da prévia, gere a prévia de novo. Produto com preço fixo (exceção) nunca é trocado pela geração.
- **Promoção** precisa de início e fim (o fim inclui o dia).
- Há uma tabela de canal ativa por canal (e por aplicativo). Um cliente fica em uma tabela só; em outra, use **Mover para esta**.
- Limites: até 30 tabelas ativas, sem contar a Balcão, e até 10 derivadas ativas da mesma base. Desative a que não usa mais para abrir espaço.
- Uma derivada só volta a ficar ativa com a base ativa. Ao voltar, ela já vem com os preços de hoje da base.
- Na lista de produtos da tabela: **Alterar** ou **Preço fixo** grava o preço do produto. Numa tabela derivada ou pelo custo, esse preço vira **exceção** e vence a regra até você clicar em **Voltar à regra**. Numa tabela de preço próprio, **Tirar** remove o produto e ele passa a usar a próxima tabela da ordem.
- O preço da tabela padrão (Balcão) é alterado na ficha de cada produto.

## Tabela do canal Marketplace
- Com o módulo **Canais de venda** liberado, o canal **Marketplace** aparece na lista de canais. A tabela não escolhe conta: quem escolhe é a conta do canal, em **Parâmetros → Tabela de preço**. A mesma tabela pode servir a mais de uma conta.
- Uma boa forma de começar: derivada da Balcão, "Balcão + 10%", para cobrir a tarifa do canal.
- No marketplace, só vale a tabela escolhida na conta (ou a padrão); a tabela de cliente não entra. A promoção do canal Marketplace vale para todas as contas.
- Ao abrir uma tabela do canal Marketplace (ou a Balcão), a linha **Usada por** lista as contas que publicam o preço dela. Criada a tabela, o próximo passo é **Escolher esta tabela na conta**.
- Desativar a tabela de uma conta desliga o envio de preço dessa conta; os preços no canal ficam como estão.
- Várias tabelas do canal Marketplace podem ficar ativas ao mesmo tempo, uma para cada conta. Exemplo: "Loja A + 12%" para uma conta e "Loja B + 8%" para outra.
- A vigência da tabela vale para o canal: fora dela (antes do início ou depois do fim), a conta não publica preço, desliga o envio e avisa. Nunca usa a Balcão no lugar.

## Perguntas frequentes
**Mudei a tabela. O orçamento já enviado muda?** Não. O orçamento e o pedido guardam o preço, a tabela e a versão de quando foram feitos. O pedido ainda em rascunho relê o preço ao confirmar e avisa se mudou.

**O caixa do PDV usa essas tabelas?** O caixa usa só a tabela escolhida na loja (a padrão ou uma tabela de canal PDV, Delivery ou Loja virtual), inclusive derivada. Se essa tabela estiver desativada ou fora da vigência, o caixa vende pelo preço da Balcão. Promoção e tabela de cliente no caixa chegam numa próxima versão.

**Quem pode mexer?** Ver as tabelas exige ver o Catálogo. Criar, mudar preço e vincular cliente exige "Alterar preço". A tabela pelo custo e a margem dela exigem também ver a Precificação. Ver, buscar e vincular os clientes de uma tabela exige também ver os Cadastros (terceiros).

**Tudo fica registrado?** Sim. Cada mudança de preço sobe a versão da tabela e entra no histórico do produto com quem mudou e quando; vínculos e remoções ficam na auditoria.
