---
titulo: Configurador de produto — Perguntas
rota: /app/configurador/modelos/$id
aba: perguntas
padrao: true
modulo: configurator
---

## Para que serve
Definir o que precisa ser informado em cada obra para o configurador calcular os materiais: medidas, opções, quem responde e o que aparece na especificação.

## Como usar
- Só o **rascunho** pode ser editado. Numa revisão liberada, use **Revisar** para abrir um novo rascunho com o mesmo conteúdo.
- **Nova pergunta**: informe o rótulo, o tipo (número inteiro, número decimal, opção ou sim/não), a unidade, se é obrigatória e o limite mínimo e máximo.
- No tipo **opção**, cada opção tem um valor e um rótulo. O valor não aceita aspas nem quebra de linha.
- **Quem responde** diz se a resposta vem do Comercial ou da Engenharia.
- **Conferir na Qualidade** faz da pergunta um item do checklist da etapa de qualidade das obras ("Rótulo: valor unidade"), sob **Conforme contrato**. Só entra se **Aparece na especificação** também estiver marcado; vale para as obras criadas depois que o memorial for validado.
- **Muda o que foi vendido** marca a pergunta cuja resposta faz parte do que o cliente comprou (medida, acabamento, opção). Depois do contrato, se essa resposta mudar numa revisão do memorial, o sistema avisa o Comercial para pedir aditivo; o contrato não muda sozinho.
- Salve com **Salvar rascunho**. Se outra pessoa salvou antes, o sistema avisa e mantém o que você digitou.
- **Liberar** confere tudo, pede a confirmação em duas etapas e deixa a revisão em uso. Antes de liberar, o sistema mostra o que mudou desde a revisão anterior.

- O **roteiro de montagem** no alto lista os passos: Perguntas, Dados técnicos, Cálculos, Regras de material, Verificações, Simular e Liberar. Cada passo mostra a situação e leva à aba certa.
- As abas **Cálculos**, **Regras de material** e **Verificações** montam o memorial com regras prontas, em frases. Cada uma tem a sua ajuda.
- **Simular** abre um painel com as perguntas e, ao lado, o resultado: produto, especificação, verificações, lista de materiais, regras que não entraram e pendências. Nada é gravado: a simulação usa só o rascunho salvo (se houver mudança, o sistema pede para salvar antes). O botão **Por quê?** explica cada linha, e **Copiar a lista** leva o resultado para a planilha.
- **Cenários**: depois de responder, use **Salvar estas respostas** e dê um nome. Você pode **colar a lista esperada** (código e quantidade) e ver a diferença linha a linha. **Rodar todos** confere todos os cenários de uma vez. Cenário com diferença não impede a liberação: ele só avisa.
- Na liberação, o sistema exige o Produto e ao menos uma regra de material, e mostra o que corrigir com o botão **Corrigir**.

## Exportar e importar
- **Mais ações > Exportar arquivo** (permissão de aprovar e código de verificação em duas etapas) baixa a revisão em JSON. O arquivo leva as regras, fórmulas e tabelas, que são o segredo industrial da empresa, e não leva custo, preço, usuários nem dados do tenant. A exportação fica na auditoria.
- **Mais ações > Importar arquivo como nova revisão** aparece quando não há rascunho aberto e cria o rascunho da próxima revisão a partir do arquivo.

## Perguntas frequentes
**O que é a chave?** É o nome curto que a pergunta tem dentro das fórmulas. O sistema sugere uma a partir do rótulo; depois de liberada, a chave daquela revisão não muda.

**O que é "Sugerido"?** É a resposta que o próprio sistema calculou (por exemplo, um cálculo nomeado). Você pode trocar por outra.

**O que é "Fora das regras"?** O valor pedido não está coberto pela tabela técnica, então o sistema não inventa um número: aparece como pendência.

**Por que a liberação foi recusada?** A tela lista cada problema com o campo. Corrija e tente de novo.

**Posso editar num tablet?** No tablet e no celular a tela é só de leitura; para editar, use um computador.
