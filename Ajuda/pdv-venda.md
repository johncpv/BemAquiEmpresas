---
titulo: Caixa (PDV) — tela de venda
rota: /pdv
aba: venda
padrao: false
modulo: pos
---

## Para que serve
Lançar os itens da venda tão rápido quanto você bipa ou toca. A tela trabalha só com os dados guardados neste aparelho: com ou sem internet, ela funciona do mesmo jeito; a única diferença é a faixa de estado no topo. Cada ação (item lançado, quantidade, remoção, espera, descarte) fica gravada no aparelho na hora: se a energia cair ou a aba fechar, ao abrir de novo a venda está como estava.

## Como usar
- **Abrir o caixa:** depois de entrar com o seu PIN, toque em **Abrir caixa**. Sem isso a tela mostra "Abra o caixa para começar a vender.".
- **Bipar:** passe o produto no leitor. Ele entra com quantidade 1 e o preço da tabela da loja. O código da caixa fechada (ex.: caixa com 12) já entra com a quantidade da embalagem. O leitor funciona mesmo com o cursor em outro campo.
- **Som do caixa:** cada item que entra na venda toca um bip curto. Se o item não entra (código que não existe, sem preço, sem estoque), o som é outro: dois toques graves. Assim dá para bipar sem olhar a tela. Em **Ajustes do caixa** dá para desligar o som deste aparelho.
- **A etiqueta não lê?** Digite o **código interno** do produto (o código do item na retaguarda, ex.: `MB00611`) ou o **PLU** e dê Enter: o produto entra como se tivesse sido bipado. Maiúscula ou minúscula, tanto faz. Se lembrar só de um pedaço (ex.: `00611`), o caixa mostra os produtos que têm esse pedaço no código ou no nome e você escolhe com as setas e Enter.
- **Produto não encontrado:** o caixa toca o som de erro e mostra "Produto não encontrado: 789…". A venda não muda; confira o código ou busque pelo nome. Um código de barras que não existe nunca lança outro produto parecido.
- **Quantidade antes do código:** digite `3*` e bipe (ou digite o código): entram 3. Em produto pesável, use vírgula: `0,350*código`.
- **Buscar pelo nome:** digite 3 letras do nome (ex.: "arr" acha "Arroz"), do PLU ou do código interno. No modo Teclado, escolha com as setas e Enter; no modo Toque, toque no produto.
- **Produto pesável:** pede a quantidade (até 3 casas, ex.: 1,250). Produto por unidade só aceita número inteiro.
- **Mesmo produto duas vezes:** soma na mesma linha. Em **Ajustes do caixa** dá para trocar para uma linha por lançamento.
- **Remover:** o último item lançado sai direto (bipou errado). Outra linha pede o motivo e a permissão de remover itens no caixa ou o PIN de um supervisor (veja "Chamar supervisor"). Toda remoção fica registrada.
- **Observação:** escolha a linha e use **Observação** (F4): ela sai no cupom.
- **Deixar em espera:** o cliente esqueceu algo? Use **Deixar em espera** (F7) e atenda o próximo. Em **Em espera** aparecem as vendas guardadas, com a hora, os itens e o total; **Retomar** traz a venda de volta.
- **Descartar a venda:** pede o motivo e fica registrado. A venda só com o último item lançado sai direto (bipou errado). Com mais itens (mesmo que você já tenha removido alguns), descartar a venda inteira pede o **PIN de um supervisor** (quem aprova cancelamento de venda): escolha o motivo, toque em **Chamar supervisor** e ele confirma neste caixa. A venda descartada ganha o número dela na hora. Se o supervisor não está por perto, use **Deixar em espera** e atenda o próximo.
- **Cliente:** opcional. Digite o CPF ou o CNPJ na nota; o caixa confere o dígito na hora. Com internet, também dá para buscar o cliente cadastrado pelo nome (o CPF vai no campo de documento da venda, não na busca); sem internet, aparece "Disponível com internet." e o CPF avulso continua funcionando.
- **Fechar o caixa:** se houver venda na tela ou em espera, o caixa pede para retomar ou descartar antes.

## Atalhos do modo Teclado
- **F2:** buscar (volta ao campo de código).
- **F3:** quantidade da linha escolhida. Aumentar é livre; diminuir um item que não é o último lançado pede o motivo e o PIN do supervisor (ou a sua permissão de cancelar item).
- **F4:** observação da linha.
- **F5:** desconto no item ou no total (em % ou R$, com motivo; acima do limite da loja, chama o supervisor).
- **F6:** remover item.
- **F7:** deixar em espera (sem itens na tela: ver as vendas em espera).
- **F8:** cliente (CPF ou CNPJ).
- **F9:** descartar a venda.
- **F10:** pagar (abre a tela de pagamento).
- **F11:** trocar o preço do item (com motivo; pede a permissão ou o supervisor).
- **Setas para cima e para baixo:** escolher a linha (ou o produto na lista da busca).
- **`3*código`:** lançar 3 do código (código de barras, PLU ou código interno).

## Perguntas frequentes
**Como deixo o caixa em tela cheia?** Toque em **Tela cheia**, no alto da tela, ao lado de Ajuda. Para sair, toque no mesmo botão (**Sair da tela cheia**) ou segure a tecla Esc. O aparelho lembra: se estava em tela cheia, volta a ela no primeiro toque ou tecla depois de abrir o caixa (o navegador só entra em tela cheia depois de um gesto seu).

**Dá para abrir o caixa por um ícone, como um programa?** Sim. Em **Ajustes do caixa**, toque em **Instalar como aplicativo** (aparece quando o navegador permite). O caixa ganha um ícone na área de trabalho e abre em janela própria, sem a barra de endereço. Instalado, o navegador também deixa de apagar as vendas guardadas neste aparelho. Não é obrigatório: o caixa funciona igual pelo navegador.

**Não ouço o bip.** Confira o volume do aparelho e, em **Ajustes do caixa**, se o **Som do caixa** está ligado.

**Modo Toque ou Teclado?** O padrão vem do cadastro do caixa (Loja → Lojas e caixas). No caixa, **Ajustes do caixa** troca o modo deste aparelho.

**O CPF do cliente fica guardado?** Só neste aparelho, cifrado, fora do registro da venda, para a nota e para achar a compra numa troca. Ele nunca aparece em log nem no endereço da página e pode ser apagado (**Tirar cliente**).

**Em que ordem o caixa procura o que eu digito?** Primeiro o código de barras exato, depois o PLU exato, depois o código interno exato. Só quando nenhum bate é que ele busca por pedaço do nome ou do código, e aí nada entra na venda sem você escolher.

**Cadastrei o produto agora e o código interno não acha.** O caixa recebe o cadastro na próxima sincronização (com internet, em cerca de um minuto). Veja a hora da última sincronização na faixa do topo.

**Por que o produto aparece "sem preço"?** Ele não tem preço na tabela da loja. Cadastre o preço na retaguarda (Catálogo de produtos); o caixa recebe na próxima sincronização.

**E o pagamento?** Use **Pagar** (F10): abre a tela de pagamento, com dinheiro, Pix, cartão na maquininha e troco. Veja "Caixa (PDV) — pagamento" logo abaixo.
