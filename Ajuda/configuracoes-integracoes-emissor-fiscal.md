---
titulo: Emissor fiscal
rota: /app/configuracoes/integracoes/emissor-fiscal
aba: integracoes-emissor-fiscal
padrao: true
modulo: fiscal
---

## Para que serve
Ligar o BemAqui ao **Emissor Fiscal**, o serviço que monta, assina e transmite as notas à SEFAZ. O BemAqui calcula os impostos e manda a nota pronta; o Emissor guarda o certificado A1, numera, transmite e avisa quando a SEFAZ responde. O Emissor é um serviço na internet, usado por várias empresas, e o BemAqui fala com ele em conexão segura (HTTPS). Cada empresa do BemAqui tem a própria conta no Emissor, com uma chave só dela.

## O que trazer antes de começar
O Emissor é operado pelo BemAqui: a empresa não tem acesso ao painel dele. Para ligar a emissão, traga:
- O **certificado digital e-CNPJ A1** (arquivo `.pfx` com senha, válido por 1 ano), do CNPJ da própria empresa.
- As **respostas da contadora** aos campos fiscais (use **Baixar para a contadora** em Configurações → Fiscal).
- Para NFS-e, os **dados da prefeitura** (usuário e códigos de contribuinte).

## Como usar
1. Peça ao **suporte do BemAqui** uma **chave de API sem o escopo admin**, com os escopos emitir NF-e, cancelar e corrigir NF-e e consultar.
2. Peça também que o suporte cadastre o **aviso (webhook)** no painel do Emissor com o **Endereço do aviso** que esta tela mostra depois de salvar (ele começa com `https://` e termina com o código desta empresa; use o botão de copiar). O Emissor mostra o **segredo do aviso** uma única vez: copie.
3. Clique em **Configurar**, informe a chave e o segredo e clique em **Salvar integração fiscal**. O endereço do Emissor (`https://api.fiscal.bemaquiapp.com.br`) já vem definido pelo sistema. O sistema pede o código do aplicativo autenticador. Aparece "Integração fiscal salva".
4. Clique em **Testar conexão**. O sistema confere a chave no Emissor e mostra o emitente, o ambiente e os escopos. Aprovado, aparece "Conexão testada" e a integração fica **Ativa**. O próximo passo é **Configurar o fiscal da empresa**.

Só o Proprietário salva e testa. Quem só vê as Configurações enxerga a tela sem os botões.

## Segurança
- A chave e o segredo são guardados cifrados e **nunca são mostrados de novo**: a tela diz só a data em que foram configurados. O histórico registra que mudaram, sem o valor.
- O endereço do Emissor é definido pelo sistema e não pode ser trocado nesta tela: assim a chave nunca vai para outro endereço. É o mesmo para homologação e produção; quem decide o ambiente é o cadastro do emitente no Emissor.
- O aviso do Emissor só é aceito com a assinatura certa, feita há no máximo 5 minutos. Aviso repetido é reconhecido e não conta duas vezes.
- Para **trocar a chave**, cole a nova em "Trocar a chave": ela é testada antes de substituir a atual. Recusada, a atual continua valendo. Aceita, a antiga deixa de ser usada na hora, e os membros do Proprietário recebem um aviso.
- Ao **trocar o segredo do aviso**, o anterior continua valendo por 24 horas, o mesmo tempo que o Emissor assina com os dois.

## Situações
- **Não configurada**: falta a chave e o segredo.
- **Aguardando o teste**: salva, mas ainda sem o teste aprovado. Nenhuma nota sai.
- **Recusada no teste**: o motivo aparece em vermelho, com o que fazer.
- **Ativa**: a chave foi conferida e as notas podem ser emitidas.

## Passos na Central
- Certificado digital e-CNPJ A1 comprado numa certificadora, do CNPJ da própria empresa (fora do sistema).
- Respostas da contadora aos campos fiscais: use **Baixar para a contadora** e leve o PDF (fora do sistema).
- Dados da prefeitura para a NFS-e: usuário, códigos de contribuinte, item da LC 116 e código municipal do serviço (fora do sistema; só se a empresa emite NFS-e).
- CNAE de fabricação conferido no cartão CNPJ (fora do sistema).
- Chave do Emissor salva. Quem faz a chave é o suporte do BemAqui.
- Conexão com o Emissor testada e ativa.
- Campos de Configurações → Fiscal conferidos com a contadora (**Marcar como conferido**).
- Certificado digital A1 enviado e dentro da validade.
- Regras fiscais ativas e conferidas em Fiscal → Regras fiscais.
- Emissão com valor fiscal liberada pelo BemAqui (pedido pelo Proprietário).
- Emissão ligada em produção (**Ligar a emissão com valor fiscal**, em Configurações → Fiscal).
- Primeira nota real autorizada em produção, com acompanhamento.

## Checklist na Central
Na Central de integrações, o cartão do Emissor fiscal tem o checklist em **Passos**, na ordem do roteiro.
- Os passos de dentro marcam sozinhos, pelo que está gravado no sistema.
- Os quatro passos de fora (certificado A1 comprado, respostas da contadora, dados da prefeitura e CNAE) quem edita as Configurações marca com **Marcar como feito**, informando a data (por exemplo, "Comprei o A1 em 02/12/2026"). É só uma anotação: o sistema não fala com o Emissor nem com a certificadora. A data não pode ser futura nem de mais de um ano atrás, e **Desfazer** apaga a anotação. Tudo fica na auditoria. Não há prazo de espera: nenhum desses passos depende de aprovação de terceiro.
- O passo da contadora tem **Baixar para a contadora** (o mesmo PDF de Configurações → Fiscal) e mostra quantos campos ainda faltam conferir. O passo dos campos conferidos fica feito quando não falta nenhum.
- O passo da chave do Emissor diz quem faz (o suporte do BemAqui) e se a chave já chegou e foi salva.
- O passo da liberação mostra o pedido de liberação da emissão com valor fiscal: pedido, recusado (com o motivo) ou suspenso.
- **Baixar roteiro** gera o PDF do checklist (os passos, quem faz cada um e a situação de hoje com as datas anotadas), para mandar à contadora. Ele não tem a chave do Emissor nem o certificado; a conferência campo a campo continua em **Baixar para a contadora**.
- Alguns passos de fora aparecem feitos sem anotação, quando o sistema já tem a prova: o certificado A1 enviado prova que ele foi comprado; nenhum campo a conferir prova as respostas da contadora; a NFS-e e o CNAE conferidos provam os dados da prefeitura e o CNAE.
- O passo da prefeitura aparece para toda empresa. Se a empresa não emite NFS-e, ignore-o.
- O botão do cartão antes da liberação segue os campos críticos da NF-e: com algum deles a conferir, é **Conferir campos**; sem nenhum crítico pendente, é **Pedir liberação**, mesmo que ainda faltem outros campos (a contagem continua no texto).
- A emissão só fica ligada em produção com os dois ambientes em produção: o do emitente no Emissor (o que vale na SEFAZ) e o de Configurações → Fiscal (o que gera o financeiro e o estoque da nota). Se eles divergem, o cartão avisa:
  - **Ambientes divergentes** (crítico, entra na **Minha pauta**): "O Emissor está em produção, mas Configurações → Fiscal está em homologação: as notas saem com valor fiscal e não geram financeiro." O botão leva a Configurações → Fiscal.
  - **Emitente em homologação** (alerta): "O emitente ainda está em homologação no Emissor: as notas não têm valor fiscal." Quem faz: o suporte do BemAqui.

## Perguntas frequentes
**Apareceu "Use uma chave sem o escopo admin."** A chave tem poder de administrador no Emissor. Peça ao suporte do BemAqui uma chave nova só com emitir, eventos e consultar e troque aqui.

**Apareceu "Faltam os escopos ... nesta chave."** Peça ao suporte do BemAqui que inclua os escopos listados.

**Apareceu "O emitente do Emissor Fiscal não é o CNPJ desta empresa."** A chave é de outra empresa. Fale com o suporte do BemAqui.

**Apareceu "A emissão com valor fiscal desta empresa ainda não foi liberada pelo BemAqui."** O ambiente fiscal desta empresa ainda não foi liberado. A produção é liberada pelo BemAqui depois de tudo conferido: fale com o suporte do BemAqui.

**O que é a faixa "Ambiente de homologação da SEFAZ"?** O emitente está no ambiente de teste da SEFAZ: as notas saem, mas não têm valor fiscal.

**Apareceu "Muitas chamadas ao Emissor Fiscal"?** O Emissor limita quantas chamadas recebe por segundo. O BemAqui já espera a vez sozinho; se a mensagem aparecer, tente de novo em instantes.

**Mudou o endereço do Emissor e a integração voltou para "Aguardando o teste"?** Clique em **Testar conexão**: aprovado, ela volta a ficar **Ativa** no endereço novo.

**Uma nota está "esperando a SEFAZ". Preciso emitir de novo?** Não. O sistema confere a nota sozinho a cada 10 minutos e nunca emite de novo; se a espera passar de 2 horas, quem edita o Fiscal recebe um aviso.

## No ambiente de teste
Numa empresa de teste, esta tela mostra o cartão **Emissor simulado**: a nota é autorizada aqui dentro, na hora, com a série 999 e o CNPJ fictício da empresa de teste. A chave do Emissor e o certificado não são aceitos. A importação de notas de entrada continua desligada.
- A nota simulada não vale para o fisco: a chave de acesso tem o dígito verificador inválido, o XML não tem assinatura e o DANFE e o PDF da NFS-e trazem "SEM VALOR FISCAL — AMBIENTE DE TESTE".
- Para forçar erro: total terminado em **,81** faz a nota ser rejeitada (código 999); **,82** deixa o emissor indisponível.
- Não há rota de simulação para nota: o emissor simulado resolve na hora.
