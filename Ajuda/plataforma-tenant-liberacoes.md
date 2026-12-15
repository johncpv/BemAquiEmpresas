---
titulo: Liberações da empresa
rota: /plataforma/tenants/$key
aba: liberacoes
padrao: false
modulo: plataforma
---

## Para que serve
Ver e decidir a **cobrança real** (boleto de verdade pelo Banco Inter) e a **emissão com valor fiscal** da empresa. Quem pede é o Proprietário da empresa, na conta do Inter ou em Configurações → Fiscal; quem decide é um super admin, aqui. As duas pessoas são diferentes, com logins diferentes.

## Como usar
- **Situação**: Não liberada, Aguardando o BemAqui, Liberada, **Liberada (sem pedido registrado)** (ligada por SQL antes desta tela), Recusada ou Suspensa.
- **Pedido pendente**: mostra as pré-condições e os fatos do momento do pedido (ambiente, último teste, escopos, validade, titular e impressão digital do certificado, fim do client id). Nenhum segredo aparece aqui.
- **Aprovar**: confirme o código do autenticador. O sistema relê a evidência na hora; se a credencial ou o certificado mudou depois do pedido, o pedido **cai** e a empresa pede de novo. Aprovada, vale na hora, sem deploy. Os Proprietários recebem o aviso no sino e por e-mail com o próximo passo.
- **Emissão com valor fiscal**: o pedido traz o emitente, o ambiente no Emissor, o certificado A1, as conferências com a contadora e as regras fiscais, e o link **Baixar o PDF para a contadora** (o PDF do momento do pedido). Aprovar libera o ambiente Produção; a empresa liga a emissão em Configurações → Fiscal. Suspender volta ao ambiente de antes da aprovação.
- **Recusar**: escreva o motivo (o que a empresa deve corrigir) e confirme o código. O motivo aparece para a empresa.
- **Suspender**: com a liberação ligada, escreva o motivo e confirme o código. Emitir, registrar webhook e importar extrato voltam a ser bloqueados na hora. Vale também para a liberação feita por SQL.
- **Histórico**: todos os pedidos, com quem pediu, quem decidiu, quando e o motivo.

## Perguntas frequentes
**Empresa de teste pode ser liberada?** Não. Na empresa de teste o banco e a nota são simulados.

**E se a tela estiver fora do ar?** O caminho de contingência é o SQL do roteiro de go-live, com o registro manual do pedido (veja `docs/operacao/go-live.md`).
