---
titulo: Configurador de produto — Importar arquivo e exemplo
rota: /app/configurador/modelos
aba: importar
padrao: false
modulo: configurator
---

## Para que serve
Criar um configurador a partir de um arquivo exportado pelo BemAqui, ou começar por um exemplo pronto para aprender mexendo. Nada é gravado até você confirmar, e o resultado entra sempre como rascunho.

## Como usar
- **Importar arquivo:** escolha o arquivo em JSON (até 2 MB). A prévia mostra, em três partes, o que vem no arquivo (perguntas, constantes, tabelas, cálculos, regras, verificações e cenários), os itens do Estoque que ele usa e as regras que ficam "Com erro".
- **Itens:** o arquivo traz o código do item, não o cadastro. O sistema acha o item pelo mesmo código no seu Estoque. Quem não tem par aparece como **Não encontrado**, **Inativo no Estoque** ou **Tipo incompatível**, com o lugar onde é usado.
- **Usar itens meus:** em cada item sem par, escolha um item do seu Estoque no lugar dele. A prévia se atualiza na hora.
- **Importar assim mesmo:** cria o rascunho com as regras desses itens marcadas "Com erro". Elas não calculam e **bloqueiam a liberação** até você escolher um item. O sistema nunca cria item no Estoque; se precisar, cadastre o item e importe de novo.
- **Código e nome:** vêm preenchidos pelo arquivo. Se o código já existe, o sistema sugere outro livre.
- Dentro de um configurador liberado, **Mais ações > Importar arquivo como nova revisão** cria o rascunho da próxima revisão com o conteúdo do arquivo. As chaves das perguntas e cálculos já liberados não podem mudar.

## Começar por um exemplo
O exemplo é um configurador completo de "Portão sob medida": perguntas, tabelas, cálculos, regras prontas, verificações e cenários com lista esperada. Os itens dele não existem no seu Estoque: use **Usar itens meus** ou importe assim mesmo e escolha os itens depois. O configurador criado leva a marca **Exemplo** até alguém salvar o rascunho.

## Perguntas frequentes
**Por que a importação foi recusada com "contagem acima do limite"?** O arquivo passa dos limites do configurador (por exemplo, mais de 300 cálculos, 500 regras de material, 50 tabelas, 30 colunas ou 2.000 linhas por tabela). Nada é lido além disso: reduza o arquivo e tente de novo.

**Apareceu "Muitas importações" ou "importação em andamento".** A conferência do arquivo é feita uma por vez em cada ambiente, com um limite por minuto. Aguarde alguns segundos e tente de novo.

**O arquivo não foi aceito. Por quê?** O arquivo precisa ser JSON exportado pelo BemAqui, ter até 2 MB e ser da versão atual ou mais antiga do sistema. Planilha, ZIP e arquivo de versão mais nova são recusados, com o motivo e o lugar do problema.

**Alguém consegue alterar o resultado editando o arquivo?** Não. O sistema ignora textos e fórmulas prontas do arquivo e recalcula tudo pelas regras, como se fossem digitadas na tela.

**Quem pode importar?** Importar e começar por um exemplo exigem as permissões de criar **e** de editar (a prévia confere os códigos de item no Estoque, como a busca do editor); importar como nova revisão exige a de editar. Quem só pode criar não vê os botões "Importar arquivo" e "Começar por um exemplo".
