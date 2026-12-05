---
titulo: Contratos
rota: /app/contratos
aba:
padrao: true
modulo: projects
---

## Para que serve
Ver os contratos da empresa. Cada contrato nasce quando um orçamento enviado é aprovado, com a cópia congelada do orçamento, o projeto e as parcelas a receber.

## Como usar
- A lista mostra o número, o cliente, o projeto, a data de assinatura, a situação e o valor.
- Filtre por situação (ativo, concluído ou cancelado) e busque pelo número ou pelo cliente.
- Clique no número para abrir o contrato.

## Imprimir e exportar
- Clique em **Exportar** → **Excel (.xlsx)** para baixar a lista com a busca e a situação atuais, com todas as páginas: número, cliente, projeto, assinatura, situação e valor.
- A lista não tem PDF; o PDF de cada contrato está no cabeçalho dele. O limite é de 10.000 linhas. Com a lista vazia, **Exportar** fica desabilitado.
- Toda exportação fica registrada na auditoria.

## Perguntas frequentes
**Como crio um contrato?** Abra um orçamento enviado e clique em **Aprovar e gerar contrato**. Não existe contrato digitado à mão.

**Posso mudar um contrato?** Não. O contrato é a proposta firmada. Mudança de valor ou de prazo entra por **aditivo**, aberto no contrato e aprovado antes de valer.

## Contrato externo (de aplicativo parceiro)
- Alguns contratos não vêm de orçamento: um aplicativo parceiro conectado à sua empresa os envia pela API. Eles aparecem na lista com a etiqueta **Contrato externo**, o nome do aplicativo como origem e um projeto de serviço, sem orçamento, sem custo orçado e sem marcos.
- O aplicativo é quem manda: **título, vigência e cliente ficam só para leitura** aqui. Para mudar, o aplicativo reenvia o contrato. Contrato externo não recebe aditivo.
- O acordo comercial vigente muda no aplicativo sem criar contrato novo; o ERP guarda o histórico dos acordos.
- A aba **Resultado** mostra receita, custo e margem do contrato com os títulos e os fechamentos que o aplicativo enviar. Os relatórios que partem do orçamento não contam o contrato externo.
- Quando a relação acaba, o aplicativo marca o contrato como encerrado. Se ainda há título em aberto, o encerramento é recusado até o título ser pago ou cancelado.

**Por que não consigo editar o título deste contrato?** Ele vem do aplicativo parceiro. Mude lá; o ERP só lê.
