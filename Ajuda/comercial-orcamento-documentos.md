---
titulo: Orçamento — documentos
rota: /app/orcamentos/$id
aba: documentos
padrao: false
modulo: quotes
---

## Para que serve
Gerar o PDF do orçamento, enviar por e-mail ao cliente e guardar os arquivos do orçamento.

## Como usar
- **Gerar PDF** cria o PDF desta revisão, com os dados da empresa, do cliente, os itens, os marcos e a validade. Ele aparece com a marca **Gerado pelo sistema**.
- **Enviar por e-mail** abre o envio já com o contato do cliente, o assunto e uma mensagem padrão. Dá para colocar até 3 endereços em cópia. O PDF atual vai anexo.
- Em **Envios**, veja para quem foi, quando e a situação do e-mail. Se falhar, envie de novo ou baixe o PDF.
- Em **Anexos**, clique em **Escolher arquivo** ou arraste o arquivo (PDF, imagem, Word, Excel, DWG ou DXF, até 25 MB).

## Especificação técnica dos itens configurados
- Item configurado pelo **Configurar** ganha, logo abaixo da linha dele no PDF, o bloco **Especificação técnica**: as perguntas e os cálculos marcados "Aparece na especificação", na ordem do configurador. É o memorial que está aplicado ao item.
- Medida que ficou no valor inicial sai com **(estimado)**, e o bloco diz que ela será confirmada na visita técnica.
- Enquanto a Engenharia não valida o memorial, o bloco avisa **Especificação sujeita à validação técnica** e o preço do item leva **Preço sujeito à validação técnica**. Validado, os avisos saem e o bloco mostra quem validou, quando e o registro profissional.
- O rodapé do bloco leva o aviso de responsabilidade do configurador (o texto é da sua empresa).
- O PDF nunca mostra a lista de materiais, quantidades de material, custo, explicação do cálculo nem constantes técnicas.
- Com o módulo Configurador desligado, o PDF usa a cópia da especificação guardada no item quando ele foi configurado, sempre com o aviso de validação técnica.
- Orçamento aprovado: o PDF mostra a especificação que foi congelada no contrato.

## Imprimir e exportar
- **Gerar PDF** desta aba grava o PDF no histórico do orçamento (é o que vai por e-mail). O **Baixar PDF** do cabeçalho só baixa, sem guardar.

## Perguntas frequentes
**O PDF mostra o custo?** Nunca. O PDF não mostra custo, composição nem margem, para ninguém.

**Para onde vão as respostas do cliente?** Para o seu e-mail. O e-mail sai em nome da empresa, pela plataforma.

**Por que aparece "Aguardando a verificação do arquivo"?** Todo arquivo passa pelo antivírus. O e-mail espera a verificação terminar.

**Existe limite de envios?** Sim: 50 envios de orçamento por dia. Depois disso, baixe o PDF e envie pelo seu e-mail.
