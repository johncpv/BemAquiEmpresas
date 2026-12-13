---
titulo: Canais de venda — Contas
rota: /app/canais/contas
aba:
padrao: true
modulo: marketplaces
---

## Para que serve
Lista as contas que a empresa tem nos canais de venda. A conta do canal é a conta de vendedor que você já tem no marketplace; o sistema só a acompanha.

## Como usar
- Cada linha mostra a conta no formato "Canal — apelido", a situação (sempre com ícone e texto) e a data em que foi conectada.
- **Conectada**: tudo certo. **Acesso vencido**: a permissão dada ao sistema acabou e a conta precisa ser reautorizada (abra a conta e clique em **Reautorizar**). **Pausada**: uma pessoa pausou. **Desconectada**: a conta foi desligada e fica só no histórico. **Canal não liberado**: o canal ainda não foi liberado para a sua empresa; a conta aparece só para consulta.
- Clique no nome da conta para abrir o detalhe.
- **Conectar conta** (para quem tem a permissão) abre o painel: escolha o canal, leia o "Antes de ir" e autorize no próprio canal.
- No celular, as contas viram cartões, com a situação no topo.
- Conectada a conta, o próximo passo oferecido é **Ligar a importação de pedidos**: a partir daí, cada pedido pago no canal entra em **Pedidos do canal** e segura o estoque.
- Cada conta tem três chaves, na aba **Parâmetros**: **Importar pedidos**, **Enviar estoque** e **Enviar preço**. Contas novas nascem com as três desligadas. **Enviar estoque** só liga com **Importar pedidos** ligada e mostra antes a prévia do **Estoque publicado** de cada anúncio: o disponível do local menos a **Reserva de segurança**.
- **Enviar preço** não depende das outras duas, mas precisa da **Tabela de preço** da conta (a padrão ou uma tabela do canal Marketplace). O preço publicado vem dessa tabela, nunca abaixo do mínimo e nunca sem mínimo cadastrado. Para ligar, confira a prévia agrupada ("12 caem · 30 sobem · 5 abaixo do mínimo, não serão atualizados · 140 ficam iguais") e confirme com **Ligar envio de preço**. Se os preços mudarem enquanto você confere, o sistema pede para conferir de novo.
- **Limite de queda do preço** (padrão 20%): uma queda maior que isso, em relação ao publicado, fica **Retida** até alguém aprovar. Com 20%, R$ 100,00 para R$ 79,00 fica retido; para R$ 85,00, sai na hora. Só quem aprova muda o limite, de 1% ao teto, e ele nunca desliga.
- Se a tabela da conta for desativada no Catálogo, **Enviar preço** desliga sozinha, os preços no canal ficam como estão e a Saúde avisa "A tabela de preço desta conta foi desativada ou saiu da vigência: escolha outra."
- **Trocar a tabela com Enviar preço ligada** publica os preços da tabela nova. Por isso o sistema mostra antes a prévia da tabela nova e você confirma com **Trocar tabela**. Quem não tem a permissão de aprovar pode trocar, mas as quedas dessa troca ficam **Retidas** até alguém aprovar. Exemplo: trocar de "Balcão + 10%" para "Balcão + 5%" faz um anúncio de R$ 110,00 cair para R$ 105,00; sem a permissão, fica retido.
- Na prévia, a queda de cada anúncio é medida como no envio: contra o maior preço publicado antes das quedas recentes. Quando ele passa do que está no canal, a linha diz "Medida contra o maior preço publicado nas últimas 24 h: R$ 100,00."
- Desligar **Enviar preço** apaga as aprovações feitas: ao ligar de novo, a prévia pede nova conferência.
- O limite de queda vai de 1% a 90%, nunca mais que isso.
- A tabela da conta precisa estar ativa e dentro da vigência. Se for desativada ou sair da vigência (por exemplo, uma tabela válida até 30/11), **Enviar preço** desliga sozinha, nada é enviado e a Saúde avisa. O sistema nunca usa a Balcão no lugar da tabela da conta.

## Perguntas frequentes
**Por que minha conta aparece como "Canal não liberado" e não "Pausada"?** "Pausada" é sempre uma decisão de pessoa. Quando o canal não está liberado para a empresa, a situação gravada da conta não muda; ela só fica em leitura até a liberação.

**Não vejo nenhuma conta.** Ainda não há conta conectada. Conecte a conta que você já tem no marketplace para receber os pedidos e manter o estoque certo.

**Apareceu um erro ao carregar.** Tente de novo; se continuar, veja a Saúde da integração.

**O que o canal vê de estoque?** O **Estoque publicado**: o disponível do local da conta menos a reserva de segurança. Todas as contas partem do mesmo disponível; cada uma aplica a sua reserva. Veja a conta feita em cada anúncio, no bloco "O que o canal enxerga".
