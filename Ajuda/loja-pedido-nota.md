---
titulo: Pedido: nota
rota: /app/loja/pedidos/$id
aba: nota
padrao: false
modulo: sales
---

## Para que serve
Acompanhar a NF-e da venda do pedido: o rascunho que nasce quando o pedido é pago, a emissão, a situação na SEFAZ, o DANFE e o XML. Com a nota autorizada, o pedido fica **Faturado** e segue para o envio.

## Como usar
- Quando o pedido é pago (e o Fiscal está liberado), o sistema cria o **rascunho da nota** com os itens, as quantidades, os preços e os descontos da venda. Ninguém precisa digitar de novo. A nota **nunca é emitida sozinha**: quem emite notas recebe o aviso "Nota do pedido pronta para emitir".
- Separe o pedido antes. Com o pedido **Separado**, toque em **Emitir nota**: a tela da nota abre com a conferência (cliente, regras fiscais, certificado) e o botão de emitir. Pedido ainda não separado recebe "Separe o pedido antes de emitir a nota.".
- Na nota da venda, quantidade, preço e desconto ficam **iguais aos da venda**, e a soma da nota é igual ao total da venda. Pode ajustar o transporte (modalidade do frete, volumes) e as informações adicionais.
- A **modalidade do frete** vem da forma de envio do pedido: entrega própria = transporte próprio do emitente; correio e transportadora = por conta do emitente; retirada no balcão = sem frete. Confira antes de emitir.
- Enquanto a SEFAZ responde, a faixa mostra **Nota em processamento**. Autorizada, o pedido passa a **Faturado** e aparecem o número, a chave, **Baixar DANFE** e **Baixar XML** (o DANFE traz CPF e endereço: só quem vê o Fiscal baixa).
- **Nota rejeitada**: a faixa mostra o motivo da SEFAZ. Toque em **Corrigir nota**, ajuste o que a SEFAZ apontou (em geral o cadastro do cliente) e emita de novo.
- **Nota denegada**: a SEFAZ recusou o destinatário. O pedido pode ser cancelado e a venda estornada. A nota denegada não impede "Enviar sem nota", se ele estiver ligado.
- **Nota de teste**: nota autorizada em **homologação** não vale como nota fiscal. A faixa "Nota de teste" aparece e o pedido continua **Separado**; emita a nota em produção para faturar.
- **Variação da grade** (tamanho, cor) entra na nota como qualquer item. Linha da venda sem item cadastrado impede a nota: a mensagem diz qual linha.
- A nota **não emite** se o total dela ficar diferente do total da venda: a mensagem diz o imposto que soma por fora (por exemplo, IPI). Ajuste a regra fiscal do item e confira de novo.
- **Nota cancelada** antes do envio: o pedido volta a **Separado** e aparece **Nova nota**, que cria a tentativa seguinte. Cancelada **depois do envio**: o pedido não volta; a faixa "Nota cancelada depois do envio" avisa quem cuida do Fiscal para decidir (nova nota ou devolução).
- **Nota informada por fora**: a nota já foi emitida em outro sistema (ou pelo marketplace). Só quem **aprova no Fiscal** informa. Informe a série, o número, a chave de acesso (44 caracteres) e a data. O sistema confere a chave por inteiro: dígito verificador, modelo 55, CNPJ da empresa, série, número e mês da data. O pedido fica **Faturado**, a nota fica registrada sem passar pelo Emissor e os Proprietários recebem um aviso.
- **Pedido de marketplace** ainda não emite a nota por aqui (falta informar o intermediador): use **Nota informada por fora** com a nota que o marketplace emitiu.
- Nota informada por fora **não se cancela nem se corrige aqui**: faça isso no sistema que a emitiu. Se o registro aqui está errado, quem aprova no Fiscal usa **Desfazer registro** na tela da nota, com o motivo. O pedido volta a **Separado**.
- O número, a chave e os arquivos da nota só aparecem para quem vê o Fiscal.

## Exemplo
O pedido PV-2026-0012 (2 peças de R$ 80,00) foi pago no Pix às 9h. Às 9h01 o rascunho da nota já existe, com as 2 peças e R$ 160,00. Às 10h a equipe separa o pedido. Às 10h05 a Ana, do Fiscal, toca em **Emitir nota**, confere e emite. Às 10h06 a SEFAZ autoriza a NF-e 1/42 e o pedido fica **Faturado**. Às 14h a transportadora busca: **Informar envio**.

```
Pago ──Separar──> Separado ──Emitir nota (autorizada)──> Faturado ──Informar envio──> Enviado ──> Entregue
                     │  ▲                                   │
                     │  └────────NF-e cancelada─────────────┘
                     └──Nota informada por fora──> Faturado
```

## Perguntas frequentes
**"Sem nota ainda. A nota nasce quando o pedido é pago."** O pedido ainda não foi pago, ou o Fiscal não está liberado. Sem Fiscal, quem aprova em Vendas pode ligar "Enviar sem nota" em Configurações → Parâmetros → Pedidos de venda.

**Por que não consigo mudar o preço na nota?** Porque a nota da venda tem de bater com a venda: o valor que o cliente pagou é o da nota. Para mudar o preço, cancele o pedido e faça outro.

**Quero cancelar o pedido faturado.** Cancele antes a NF-e (Fiscal → nota → Cancelar NF-e). Com a nota cancelada, o pedido volta a Separado e pode ser cancelado com o estorno da venda.

**A nota da venda entra no faturamento por nota do DRE?** Não. A receita da venda já vem da própria venda; a nota não soma de novo.
