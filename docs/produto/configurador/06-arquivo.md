# Arquivo do configurador (formato portátil)

Esquema do arquivo que a CFG-02e exporta e importa. É o documento jsonb da revisão (CFG-01b, A-1) em forma portátil: **item pelo código** (nunca pelo id), referências internas pelos ids do próprio arquivo, sem custo, usuário, tenant nem histórico. Código: `src/Modules/Configurator/BemAqui.Configurator.Domain/Portable/`.

## Cabeçalho e versões
| Campo | Regra |
|---|---|
| `formatVersion` | Versão deste formato. Hoje **1**. Mais nova que a do servidor: recusa ("Este arquivo é de uma versão mais nova do sistema"). Mais antiga: aceita e convertida passo a passo (`FileUpgrader`, N para N + 1) antes de virar objeto. |
| `engineVersion` | Versão do motor de cálculo que gerou o arquivo. Mais nova que a do ambiente: recusa. |
| `configurator` | `code`, `name`, `description`, `responsibilityNotice`. Na importação, código e nome podem ser trocados na prévia. |
| `items` | Dicas informativas (`code`, `name`, `type`, `unit`) dos itens usados. Não casam item: quem casa é o código dentro das regras, tabelas e cenários. Até 200. |

## Corpo
`questions`, `constants` (sem o estado "validado": entram "a validar"), `tables` (colunas e linhas; célula de item leva o **código**), `variables` (cálculos), `productRule`, `lines` (regras de material; unidade pelo código, ex. `M2`), `checks` e `scenarios` (respostas e lista esperada por código de item).

Regra pronta sai com `ruleKind`, `ruleKindVersion` e `ruleParams`. Dentro de `ruleParams`: `ref` é o id de pergunta, constante ou cálculo **do arquivo**; `table` é o id de tabela do arquivo; `item` é o **código** do item. Fórmula livre sai com `formula` (pode usar `ITEM("codigo")`).

## O que nunca sai
Fórmula e frase de regra pronta (o servidor gera de novo pelo gerador da versão do tipo), problemas e resultado de tipo calculados, ids de item e de unidade, custo, preço, saldo, usuários, tenant e histórico de alterações.

## Leitura (entrada hostil)
- Até **2 MB**; só objeto JSON (primeira marca `{`; planilha, ZIP e XML caem em `not_json` qualquer que seja a extensão); profundidade até **32**; **chave repetida** recusada; campo desconhecido recusado, com o caminho; BOM aceito.
- Códigos de recusa: `file_too_large`, `not_json`, `too_deep`, `duplicate_key`, `invalid_json`, `format_version`, `newer_version`, `engine_version`, `invalid_file`. A recusa traz a causa e, quando há, a posição (caminho ou linha e coluna).
- Texto e opção com aspas ou caractere de controle: recusados pela mesma validação do "Salvar rascunho". Até 5.000 códigos de item distintos.
- O envelope da importação (`file`, `sampleKey`, `code`, `name`, `mappings`) tem até 6 MB; acima disso a resposta é 413, recusada pelo `Content-Length` antes de ligar o binding, a chave de idempotência ou a desserialização. Arquivo acima de 2 MB dentro do envelope: 422 `file_too_large`, também antes da chave de idempotência.
- Contagens acima dos limites do motor (cálculos, regras de material, verificações, tabelas, colunas e linhas por tabela, cenários e linhas esperadas) são recusadas com 422 **antes** de traduzir o arquivo; a tradução e a busca de itens só percorrem o que cabe nos limites.
- Código de item com mais de 100 caracteres, aspas ou caractere de controle ou de formatação (bidi, etiquetas) é recusado com erro no caminho `itemCodes`, nunca vai ao Estoque nem volta cru na prévia.

## Importação
1. **Ids:** configurador novo recebe ids novos e as referências são refeitas; nova revisão do **mesmo** configurador preserva os ids que casam (memoriais e cenários seguem apontando para as mesmas regras). Id repetido no arquivo é recusado.
2. **Itens:** cada código é casado com o item ativo de mesmo código do tenant. Situações: Encontrado, Usando item seu (mapeamento da prévia), Não encontrado, Inativo, Tipo incompatível. A referência sem par fica vazia e a regra "Com erro" (a liberação a recusa); lista esperada incompleta de um cenário é descartada, e o cenário fica só com as respostas.
3. **Mesma validação do "Salvar rascunho"** (`DefinitionValidator`), conferência do motor e hash recalculados; chaves travadas da revisão liberada valem (`key_locked`).
4. Nada é gravado na prévia. A importação grava tudo numa transação, com auditoria `Imported` (hash do arquivo e contagens) e cota `configurator-import`: 10 por minuto por usuário e 60 por minuto por tenant, e **uma conferência por vez por tenant** (429 `import_busy` quando ocupado). A prévia não devolve a lista de itens quando o arquivo tem erro, e devolve no máximo 5.000 itens e 1.000 usos.
5. **Permissões:** prévia, importação e exemplo exigem `configurator.create` **e** `configurator.edit` (a prévia confere códigos no Estoque, como a busca do editor, e não pode ser oráculo do Estoque para quem só cria); importar como nova revisão exige `configurator.edit`. A **exportação** exige `configurator.approve` e 2FA recente, com cota de 20 por hora por usuário (429).
6. **Mensagens de verificação:** o arquivo importado é conferido como conteúdo novo (nome entre chaves que não existe no configurador é recusado, como num salvar de conteúdo novo).
