---
titulo: Canais de venda — Publicar vários
rota: /app/canais/publicar-varios
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
**Publicar vários** coloca muitos produtos num canal de uma vez. Você escolhe os produtos, o sistema cria as fichas já preenchidas, mostra numa grade o que falta em cada uma e publica só as prontas, com limites que evitam publicar errado em massa.

Nada é aceito em silêncio: a categoria que o canal sugeriu pelo título fica marcada **Sugerida: confira** e a ficha só fica pronta depois que alguém aceita ou troca a categoria.

## Como usar
O caminho tem quatro passos: **Escolher produtos → Revisar → Publicar → Resultado**.

1. Em Anúncios, aba **A publicar**, use **Publicar vários**.
2. **Escolher produtos:** filtre por categoria, marca, nome ou código. **Sem anúncio nesta conta** já vem marcado. Também dá para pedir só **com estoque publicado** e **com fotos**. Marque os produtos (até 200 por lote), escolha o tipo de anúncio de todos e use **Criar fichas de N produtos**.
3. As fichas são criadas em segundo plano: a tela mostra "Criando fichas: 80 de 120". Produto que já tem ficha aberta ou anúncio vinculado nesta conta fica de fora, com o motivo. Se a criação ficar mais de 15 minutos sem andar, aparece **Retomar**: ela continua de onde parou, sem criar ficha em dobro.
4. **Revisar:** a grade mostra produto, categoria, pendências, preço, quanto sobra (só para quem vê custo) e situação. Use as abas **Prontas**, **Com pendência**, **Categoria a conferir**, **Publicadas** e **Com erro**.
5. Selecione linhas para mudar várias fichas de uma vez: **Aceitar as categorias sugeridas** (só as selecionadas), o tipo de anúncio ou a condição. O resto se corrige na ficha, pelo nome do produto.
6. **Publicar:** selecione as prontas e confira a prévia agrupada antes de confirmar.
7. **Resultado:** acompanhe "34 publicados · 2 em revisão no canal · 1 reprovado". Use **Corrigir** e **Tentar de novo** na ficha. **Pausar os publicados deste lote** é a saída se algo saiu errado.

Exemplo: a loja escolhe "todos de Ferragens sem anúncio nesta conta":

```
Lote de 120 produtos (Ferragens)
├── Criadas: 118 fichas
│   ├── Prontas: 37
│   ├── Categoria a conferir: 52   (Sugerida: confira)
│   └── Com pendência: 29          (falta foto, falta mínimo...)
└── Fora do lote: 2                (já têm anúncio vinculado)
```

## Tetos e retenção
Cada conta tem dois tetos:

- **Teto por envio** (padrão 50): o máximo de anúncios por confirmação.
- **Teto por dia** (padrão 200): o máximo de anúncios publicados pela conta em 24 horas. Ele soma tudo que saiu nas últimas 24 horas, também o que foi publicado um a um na ficha.

Acima de um teto, o botão diz quantos vão agora e quantos ficam para depois, por exemplo "Publicar 50 agora; 12 ficam para amanhã". As que ficam continuam prontas para o próximo envio.

Os tetos contam **anúncios**, não fichas. A ficha de um produto com grade, quando a conta publica **um anúncio por variação**, conta uma vez para cada variação marcada: uma camiseta com 3 cores pesa 3. Ela nunca vai pela metade: se não couber no que sobra do teto, fica inteira para o próximo envio. "Tentar de novo" e "Tentar de novo só as que faltam" também contam no teto do dia.

Linha do tempo de um dia com teto de 200:

```
09:00  Publicar vários: 50 anúncios     (total do dia: 50)
11:00  3 anúncios um a um, na ficha      (total do dia: 53)
15:00  Publicar vários: 147 anúncios     (total do dia: 200, teto atingido)
16:00  Publicar 10 → "Teto do dia atingido: publique amanhã"
```

Quem tem a ação **Aprovar** ajusta os tetos da conta. O sistema tem um limite máximo para cada teto.

## Retido para conferência
Se o envio, somado ao que saiu nas últimas 24 horas, passar do **limite de lote da conta** (o mesmo do estoque e do preço), e quem confirmou não tiver a ação **Aprovar**, o lote inteiro fica **retido para conferência**. Nada vai ao canal.

Na tela do lote, quem tem **Aprovar** vê a prévia que quem pediu viu e a prévia de agora, refeita com o preço, o mínimo e o estoque atuais. **Aprovar** publica só as fichas que continuam prontas. **Descartar** não envia nada. Quem pediu não aprova o próprio lote. O retido vale por 7 dias; depois expira e é preciso confirmar de novo.

Fatiar o lote não contorna a retenção: a conta soma as últimas 24 horas, e a publicação de uma ficha que passaria do limite pede o caminho de Publicar vários.

## Resumo aos Proprietários
Às 00h05 (horário de Brasília), os Proprietários recebem um e-mail sobre o dia anterior inteiro, de 00h00 a 23h59, como "Ontem foram publicados 37 anúncios no canal — Loja, por Ana e Bruno", com o link para a lista. Uma publicação às 23h55 entra no resumo daquele dia. O resumo sai também se a conta foi desconectada depois de publicar. Sem publicação no dia, nada é enviado. O e-mail não traz preço, custo nem dados de comprador.

## Histórico
Cada lote guarda quem criou, quem confirmou cada envio, quem aprovou ou descartou (quando retido), a prévia agrupada vista e o resultado.

## Permissões
- Ver os lotes e a grade: **Canais de venda → Ver**.
- Criar as fichas e mudar várias de uma vez: **Canais de venda → Editar**.
- Publicar e pausar os publicados do lote: **Canais de venda → Publicar**.
- Aprovar ou descartar o lote retido e ajustar os tetos: **Canais de venda → Aprovar**.
- Quanto sobra aparece só para quem tem **Vendas → Ver custo**.

## Perguntas frequentes
**Publicar tem desfazer?** Não no canal. A saída é **Pausar os publicados deste lote**. Se forem mais anúncios que o limite de lote, a pausa também fica retida para quem tem Aprovar. Cada pedido de pausa leva até 200 anúncios; se o lote tiver mais, o aviso diz quantos ficaram de fora e basta usar de novo depois que os primeiros pausarem.

**Por que uma ficha não fica pronta com a categoria sugerida?** Porque a sugestão do canal pelo título pode errar. Confira e use **Aceitar as categorias sugeridas** nas linhas certas, ou troque a categoria na ficha.

**Um produto não entrou no lote. Por quê?** Ele já tinha ficha aberta ou anúncio vinculado nesta conta. O motivo aparece na lista "Fora do lote".
