---
titulo: Liberações
rota: /plataforma/liberacoes
aba:
padrao: true
modulo: plataforma
---

## Para que serve
A fila de pedidos de **cobrança real** e de **emissão com valor fiscal** de todas as empresas. Cada pedido novo também gera um alerta para os super admins.

## Como usar
- Os pedidos **pendentes** mostram as pré-condições e a evidência do momento do pedido, sem nenhum segredo.
- **Aprovar** e **Recusar** pedem o código do autenticador; recusar pede também o motivo, que a empresa vê.
- Só se aprova empresa real e ativa. Se outra pessoa decidiu o pedido antes, aparece "Este pedido não está mais aguardando o BemAqui" e a decisão dela vale.
- A liberação vale para a empresa inteira: outra conta do Inter do mesmo CNPJ herda a cobrança real, sem pedido novo.
- No pedido da **emissão com valor fiscal**, **Baixar o PDF para a contadora** traz o PDF gravado no momento do pedido (não o de agora). Aprovar libera o ambiente Produção; a empresa ainda liga a emissão em Configurações → Fiscal. Suspender volta ao ambiente de antes da aprovação.
- Clique no nome da empresa para abrir a aba **Liberações** dela, com o histórico e o botão **Suspender**.

## Perguntas frequentes
**O pedido sumiu da fila?** Ele caiu porque a credencial, o certificado ou a configuração mudou depois dele, ou já foi decidido. O histórico fica na aba Liberações da empresa.
