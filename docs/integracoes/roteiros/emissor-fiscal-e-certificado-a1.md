# Como ligar o Emissor fiscal e o certificado A1 ao BemAqui

Roteiro de integração. Versão de 14/12/2026. Serve a qualquer empresa cliente.

## O que você ganha

NF-e (e NFS-e, quando a prefeitura estiver habilitada) emitida pelo BemAqui, assinada com o certificado da empresa e transmitida à SEFAZ pelo **Emissor Fiscal**. O sistema calcula os impostos; o Emissor guarda o certificado, numera, transmite e avisa quando a SEFAZ responde.

## Quem faz o quê

| Parte | Quem |
|---|---|
| Comprar o certificado e responder à contadora | **A empresa** (e a contadora) |
| Criar a empresa e o emitente no Emissor, gerar a chave de acesso e cadastrar o aviso | **O suporte do BemAqui** |
| Salvar a chave, testar, enviar o certificado e ligar a emissão | **O Proprietário** da empresa, com a verificação em duas etapas |
| Liberar a emissão com valor fiscal (produção) | **O BemAqui**, depois de tudo conferido. Hoje o canal é o suporte do BemAqui |

## O que a empresa precisa trazer

1. **Certificado digital e-CNPJ A1** (arquivo `.pfx` com senha, válido por 1 ano), comprado numa certificadora. Tem de ser do **CNPJ da própria empresa**: o de outro CNPJ (filial, sócio) é recusado. Prazo da certificadora: **a confirmar** (varia; costuma ser de poucos dias).
2. **Respostas da contadora** para os campos fiscais: regime tributário e CRT, série exclusiva da NF-e, CFOP de cada tipo de venda, CST, alíquotas, IBS/CBS e prazo de cancelamento. O sistema gera o PDF **Baixar para a contadora** (Configurações → Fiscal), com todos os campos, os valores propostos e espaço para a resposta. Costuma ser a etapa mais demorada.
3. **Para NFS-e:** usuário e códigos de contribuinte da prefeitura, e o item da LC 116 e o código municipal do serviço. A confirmar com a contadora quais se aplicam ao município.
4. **CNAE** de fabricação do cartão CNPJ, se a empresa emite nota de produção própria.
5. Endereço, inscrição estadual, inscrição municipal e código IBGE preenchidos em **Configurações → Empresa**. Sem a inscrição estadual, o código IBGE ou a série, a emissão fica bloqueada e a tela diz o que falta.

## Passos

### 1. O suporte do BemAqui prepara o Emissor
Cria a empresa e o emitente (CNPJ da empresa) no Emissor, gera uma chave de acesso **sem o escopo admin** (emitir NF-e, cancelar e corrigir, consultar; NFS-e quando houver) e cadastra o aviso. Entrega a chave e o segredo do aviso ao Proprietário por canal seguro. **A confirmar:** o canal exato de entrega.

### 2. Conectar o Emissor (Configurações → Integrações → Emissor fiscal)
1. Clique em **Configurar**, informe a chave e o segredo do aviso e clique em **Salvar integração fiscal**. Digite o código do autenticador. O endereço do Emissor já vem definido pelo sistema.
2. Clique em **Testar conexão**. Aprovado, aparece "Conexão testada" e a integração fica **Ativa**, com o emitente, o ambiente e os escopos.
3. A tela mostra o **Endereço do aviso**. É ele que o suporte cadastra no Emissor, se ainda não estiver cadastrado.

### 3. Conferir os dados fiscais (Configurações → Fiscal)
1. **Baixar para a contadora**, levar o PDF, voltar com as respostas.
2. Ajustar o que ela pedir e **Salvar configuração fiscal**.
3. Para cada valor confirmado: **Marcar como conferido**. Mudar um valor já conferido volta o selo para "A confirmar com a contadora".

### 4. Enviar o certificado A1 (Configurações → Fiscal → Certificado digital)
1. Com a conexão do Emissor testada, clique em **Enviar certificado**, escolha o `.pfx` (até 50 KB), digite a senha e o código do autenticador.
2. O sistema confere se tem chave privada, se é A1, se está na validade e se o CNPJ é o da empresa. O arquivo e a senha vão direto ao cofre do Emissor e não ficam no BemAqui.
3. Aceito, aparece **Válido** (ou "Vence em N dias").

### 5. Regras fiscais
Em **Fiscal → Regras fiscais**, confira as regras ativas para os tipos de venda da empresa. **A confirmar** o passo a passo detalhado da tela.

### 6. Ligar a emissão com valor fiscal
Em homologação (padrão) a nota sai, mas **não tem valor fiscal**. Para a produção, peça a liberação ao suporte do BemAqui, com todos os campos críticos conferidos. Liberada, use o diálogo **Ligar a emissão com valor fiscal** e digite o código do autenticador. A primeira nota real é o ponto sem retorno: combine a data com o suporte.

## Se algo der errado

| O que aparece | O que fazer |
|---|---|
| "Use uma chave sem o escopo admin." | A chave tem poder de administrador. Peça uma nova ao suporte do BemAqui |
| "Faltam os escopos ... nesta chave." | Peça ao suporte do BemAqui que inclua os escopos listados |
| "O emitente do Emissor Fiscal não é o CNPJ desta empresa." | A chave é de outra empresa. Fale com o suporte |
| "A emissão com valor fiscal desta empresa ainda não foi liberada pelo BemAqui." | Falta a liberação do ambiente de produção. Peça ao suporte |
| Certificado recusado | Confira se é e-CNPJ A1, se está na validade, se a senha está certa e se o CNPJ é o da empresa |
| Nota "esperando a SEFAZ" | Não emita de novo. O sistema confere sozinho a cada 10 minutos; passando de 2 horas, quem edita o Fiscal recebe aviso |

## Renovação

- O certificado A1 vale 1 ano. O Proprietário recebe aviso 30, 15 e 7 dias antes, e o item "Certificado digital vencendo" entra na pauta. Vencido, **nenhuma nota sai** até enviar o novo. Compre o novo com antecedência.
- A chave de acesso e o segredo do aviso podem ser trocados sem parar a emissão: a nova é testada antes de substituir a atual, e o segredo anterior vale por mais 24 horas.

## Desligar

Para parar de emitir, o suporte troca ou desativa a chave no Emissor. Nota já emitida nunca é apagada.

## Lista para acompanhar

| # | Passo | Feito em | Por quem |
|---|---|---|---|
| 1 | Certificado e-CNPJ A1 comprado | | |
| 2 | Dados da empresa completos (IE, IM, IBGE) | | |
| 3 | Chave e segredo do aviso recebidos do suporte | | |
| 4 | Integração do Emissor salva e **Conexão testada** | | |
| 5 | PDF "Baixar para a contadora" respondido e campos conferidos | | |
| 6 | Certificado A1 enviado (Válido) | | |
| 7 | Regras fiscais conferidas | | |
| 8 | Emissão com valor fiscal liberada e ligada | | |
| 9 | Primeira nota real emitida, com acompanhamento | | |
| 10 | Lembrete da renovação do A1 marcado | | |
