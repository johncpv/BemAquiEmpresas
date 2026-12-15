---
titulo: Terceiro — Dados
rota: /app/cadastros/terceiros/$id
aba: dados
padrao: true
modulo: parties
---

## Para que serve
Mostra e altera os dados do terceiro: documento, nomes, papéis, dados fiscais, e-mail, telefone e observações. Na barra de cima ficam as ações de inativar, excluir e salvar.

## Como usar
- Altere o que precisar e clique em **Salvar terceiro**.
- Para tirar o terceiro dos seletores sem perder o histórico, use **Inativar terceiro**. **Reativar** desfaz.
- **Excluir terceiro** só funciona quando ele não está em uso. Se estiver, o sistema oferece **Inativar**.
- Sem a permissão de editar, os campos ficam só para leitura.
- **Comprador do canal:** o cliente criado por um pedido de canal de venda aparece com a marca **Comprador do canal**. Para quem não tem **Ver dados do comprador**, o nome, o documento e o endereço aparecem como **Dado protegido** (cidade e UF ficam), também na lista, na busca e na exportação, e o cadastro fica só para leitura. Essa pessoa também não acha o comprador buscando pelo nome ou pelo CPF: a busca não confirma quem ele é, e na conferência do documento aparece só **Este documento já está cadastrado.** Na lista em ordem de nome, os compradores protegidos ficam no fim. Contatos e endereços do comprador também aparecem protegidos nas telas de orçamento, termo de aceite e cobrança (o e-mail aparece como •••), mas o PDF, o e-mail ao cliente, o boleto, a nota e o romaneio saem sempre com o dado inteiro, mesmo quando é você quem gera: são documentos para o cliente. Com o módulo Canais de venda desligado, o Proprietário vê e corrige o cadastro inteiro, e cada abertura fica registrada. O cliente que você cadastrou não muda.

## Logo
- Opcional. Clique em **Enviar logo** e escolha um arquivo PNG, JPG, WebP ou SVG, de qualquer tamanho (o SVG é convertido em imagem na própria tela). O sistema corta a margem vazia, reduz e comprime, e mostra a **Prévia do logo** no tema claro e no escuro antes de salvar.
- O logo aparece na ficha, na lista de terceiros e no cabeçalho dos documentos feitos para ele, ao lado do logo da sua empresa: **orçamento**, **contrato** e **aditivo** (cliente); **pedido de compra** e **pedido de cotação** (fornecedor).
- Nota fiscal e boleto seguem o padrão oficial e não levam o logo do terceiro.
- No documento **aprovado**, o logo fica o que valia na aprovação: trocar ou remover o logo depois não muda o PDF dele.
- **Remover logo** tira o logo do cadastro e dos próximos documentos. O arquivo do logo removido ou trocado é apagado, a menos que algum documento aprovado o use. A troca fica no **Histórico de alterações**.
- Na anonimização do terceiro (LGPD), os arquivos dos logos dele são apagados, e os documentos aprovados passam a sair sem o logo.

## Condição de pagamento padrão
- Escolha a condição que costuma valer para este terceiro. Ela vem preenchida nos orçamentos, pedidos e títulos dele, e dá para trocar em cada documento.
- Só aparecem condições ativas. Se a condição escolhida for inativada depois, ela continua no terceiro, com o chip **Inativa**.

## Atualizar pela Receita
- Em terceiro com CNPJ, clique em **Atualizar pela Receita** para comparar o cadastro com a base pública, campo a campo.
- Marque o que quer trazer e clique em **Aplicar selecionados**. O resto não muda.

## Contato informado pelo Conecta
Quando o Conecta cadastra ou completa o e-mail ou o telefone do cliente, o cadastro mostra o aviso **"O telefone foi informado pelo Conecta"**. Confira com o cliente e clique em **Confirmar contato**. Até lá, esse contato não serve para mandar o código de verificação que prova quem é o cliente no atendimento. Se você mesmo digitar outro e-mail ou telefone e salvar, o aviso some para o campo trocado. A confirmação fica no **Histórico de alterações**.

## Perguntas frequentes
**Qual é a diferença entre inativar e excluir?** Inativar esconde o terceiro dos seletores, mas ele continua nos documentos antigos e pode voltar com Reativar. Excluir é para cadastro feito por engano, que nunca foi usado.

**O que é o regime tributário?** É a forma como o terceiro paga impostos (Simples Nacional, Lucro Presumido etc.). Ele influencia notas e custos; na dúvida, confira com a contadora.

**Quem vê as alterações?** Toda alteração fica na aba **Histórico de alterações**, com quem fez e quando. Documento, e-mail e telefone aparecem mascarados no histórico.

**O que é "Importado do Dolibarr"?** O terceiro veio da importação. Ao lado aparece a referência de origem (ex.: llx_societe:42), para conferir no Dolibarr enquanto ele estiver no ar.

**Por que a consulta não achou meu CNPJ?** A base pública pode não ter o CNPJ ou estar fora do ar. O cadastro continua valendo; tente de novo mais tarde.
