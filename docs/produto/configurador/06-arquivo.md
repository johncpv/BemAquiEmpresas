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
- O envelope da importação (`file`, `sampleKey`, `code`, `name`, `mappings`) tem até 6 MB; acima disso a resposta é 413.

## Importação
1. **Ids:** configurador novo recebe ids novos e as referências são refeitas; nova revisão do **mesmo** configurador preserva os ids que casam (memoriais e cenários seguem apontando para as mesmas regras). Id repetido no arquivo é recusado.
2. **Itens:** cada código é casado com o item ativo de mesmo código do tenant. Situações: Encontrado, Usando item seu (mapeamento da prévia), Não encontrado, Inativo, Tipo incompatível. A referência sem par fica vazia e a regra "Com erro" (a liberação a recusa); lista esperada incompleta de um cenário é descartada, e o cenário fica só com as respostas.
3. **Mesma validação do "Salvar rascunho"** (`DefinitionValidator`), conferência do motor e hash recalculados; chaves travadas da revisão liberada valem (`key_locked`).
4. Nada é gravado na prévia. A importação grava tudo numa transação, com auditoria `Imported` (hash do arquivo e contagens) e cota `configurator-import`.
