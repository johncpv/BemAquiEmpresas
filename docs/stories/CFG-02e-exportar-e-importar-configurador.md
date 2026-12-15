# CFG-02e — Exportar e importar o configurador, e "Começar por um exemplo"

| Campo | Valor |
|---|---|
| ID | CFG-02e |
| Título | Exportar uma revisão do configurador em arquivo JSON e importar como rascunho, com esquema validado, limites, itens casados por código e relatório do que não casou; e o exemplo genérico "Portão sob medida", embarcado no produto como arquivo importável e oferecido no vazio da lista |
| Tamanho | M |
| Entrega | 1 (passou da Entrega 2 na revisão, E-2) |
| Status | Done (em produção no SaaS e na Konebras em 04/12/2026, 69970c17) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §4.2, §7 e §9 · [Revisão](../produto/configurador/05-revisao.md) §2 (E-2), §5 (A-1, A-2), §6 (M-1, M-4) e §7 (S-9; exportar com `approve` e 2FA) · [ADR 0059](../adr/0059-configurador-de-produto-motor-declarativo.md) §7 · [Linguagem](../produto/configurador/03-linguagem-de-formulas.md) §9 · [Modelo de dados](../produto/configurador/02-modelo-de-dados.md) §6 |
| Dependências | CFG-02a (documento completo: cálculos, regras e verificações). Os cenários da CFG-02b entram no arquivo; se a CFG-02b ainda não estiver feita, o arquivo sai sem eles |
| Bloqueia | CFG-E1 (a carga do tenant piloto é por importação) |
| Repositórios | ERP |
| Ordem | 5 da Entrega 1, em paralelo com a CFG-02b e a CFG-03a |

## User story
Como **responsável pela Engenharia**, quero **começar por um exemplo pronto, levar um configurador de um ambiente para outro e guardar uma cópia dele em arquivo**, para **não cadastrar dezenas de regras à mão, aprender olhando um caso que funciona e não depender de script no banco**.

## Contexto (conferido no código em 02/12/2026)
- A revisão independente (UX 2) mostrou que cadastrar à mão o configurador do tenant piloto (15 perguntas, 22 constantes, cerca de 47 cálculos e 43 regras de três blocos) não é "um dia de trabalho", e que "regras prontas que atendem o negócio" pedia mais do que os tipos de regra com a máquina vazia. Por isso esta história passou para a Entrega 1 e ganhou o exemplo.
- A definição da revisão é um documento jsonb com `schema_version` (CFG-01b, A-1), com ids estáveis (A-2). O arquivo de exportação é esse documento em forma portátil: itens pelo código, referências internas pelos ids do próprio arquivo.
- O contrato `Inventory.Contracts.IItems.FindByCodesAsync` já acha itens pelo código exato (ativos e inativos, não excluídos); foi criado para a importação de produtos do Catálogo e serve aqui.
- `RequireRecentTwoFactor` já existe (`RecentTwoFactorEndpoints.cs:39`) e o front tem o diálogo padrão.
- O servidor não lê planilha em nenhum fluxo do configurador (ADR 0059 §7), e a regra continua.
- O exemplo "Portão sob medida" é o produto fictício dos testes da CFG-01a e da CFG-01c (cobre todos os tipos de regra pronta sem fórmula livre). Não é dado de cliente.

## Glossário
- **Arquivo do configurador:** JSON com `formatVersion`, a versão do motor, o cabeçalho, a definição (perguntas, constantes técnicas, cálculos, produto, regras de material, verificações, cenários) e as tabelas técnicas.
- **Exemplo embarcado:** um arquivo do configurador que vem dentro do produto (recurso do assembly), genérico e fictício.
- **Itens do exemplo:** os poucos itens do Estoque que o exemplo usa. O exemplo traz a lista deles (código, nome, tipo, unidade), mas **não os cria sozinho**.

## Critérios de aceite

### Exportar
1. **[S-9; Segurança 14]** **Dado** uma revisão (rascunho ou liberada), **quando** clico "Exportar", **então** a rota exige `configurator.approve` **e 2FA recente** (403 `two_factor_required` com o diálogo padrão); baixo um arquivo JSON com a versão do formato, a versão do motor, o cabeçalho do configurador, perguntas, constantes técnicas, tabelas, cálculos, produto, regras de material, verificações e cenários (com a lista esperada). Regra pronta sai com o tipo, a **versão do tipo** e os campos; fórmula livre com o texto; **item sai pelo código**, nunca pelo id (teste: integração, com conferência do esquema).
2. **[Segurança]** **Dado** uma exportação, **quando** ela acontece, **então** fica na auditoria (quem, quando, configurador, revisão e o hash do arquivo), o arquivo não leva custo, usuário, tenant, id interno do banco nem histórico, e a resposta vai com `Content-Disposition: attachment` e `X-Content-Type-Options: nosniff`. A confirmação antes de baixar diz: "Este arquivo contém todas as regras de cálculo da empresa. Guarde em lugar seguro." (teste: integração).

### Importar
3. **Dado** `configurator.create` e `configurator.edit` e um arquivo válido, **quando** importo em "Importar configurador", **então** vejo primeiro a **prévia**: o que será criado (quantas perguntas, constantes, tabelas, cálculos, regras, verificações e cenários), os itens casados e os problemas; só depois de confirmar com o verbo "Importar" nasce um configurador novo com a revisão 0 em **rascunho**, nunca liberada (teste: integração). Código de configurador já usado: a prévia pede outro código.
4. **Dado** um configurador existente e `configurator.edit`, **quando** importo "como nova revisão", **então** o conteúdo vira o rascunho da próxima revisão; se já há rascunho, a tela pede para descartá-lo antes (409 `draft_exists`), sem sobrescrever. As chaves travadas da revisão liberada (CFG-01b, CA 16) valem: arquivo que muda chave ou tipo de pergunta existente é recusado na prévia, com a lista (teste: integração).
5. **Dado** códigos de item no arquivo, **quando** a prévia roda, **então** cada código é casado com o item ativo de mesmo código do tenant; código sem item, item inativo e código que casa com item de tipo incompatível (por exemplo, Serviço numa regra de material) entram no relatório "Itens não encontrados", com a regra, a célula de tabela ou o cenário onde aparecem (teste: integração com os três casos).
6. **Dado** itens não casados, **quando** confirmo a importação, **então** o rascunho nasce mesmo assim, com essas referências vazias e as regras marcadas "Com erro" a corrigir; a liberação continua recusando até resolver (teste: integração).
7. **[M-1, M-4]** **Dado** o arquivo, **quando** o servidor o recebe, **então** as fórmulas das regras prontas são **geradas de novo** pelo gerador da versão do tipo indicada (CFG-01c), toda fórmula livre passa pelo analisador e pela conferência estática, texto e opção com aspas ou caractere de controle são recusados, e **nenhuma árvore nem fórmula de regra pronta vinda do arquivo é aceita** (teste: integração com arquivo que traz fórmula adulterada numa regra pronta). Versão de tipo desconhecida: recusa na prévia.
8. **[A-2]** **Dado** os ids do arquivo, **quando** importo como configurador novo, **então** o servidor gera ids novos e refaz as referências internas; importando como nova revisão do **mesmo** configurador (arquivo exportado dele), os ids que casam são preservados, para os memoriais e os cenários continuarem apontando para as mesmas regras.

### Recusas
9. **[Segurança]** **Dado** um arquivo com mais de 2 MB, que não é JSON, com profundidade acima do limite, com campo desconhecido, com chave repetida, com `formatVersion` não suportada ou que estoura qualquer limite do motor (linguagem §9), **quando** importo, **então** recebo 422 com a causa e a posição, e nada é gravado (teste: integração, um caso por recusa; teste de arquivo com aninhamento profundo e chaves repetidas).
10. **[Segurança]** **Dado** a importação, **quando** ela roda, **então** tem limite de uso por tenant e usuário (política nomeada `configurator-import`), é lida em fluxo com teto de tamanho antes de desserializar e nunca interpreta outro tipo de arquivo (planilha, ZIP, XML), mesmo com a extensão trocada (teste: integração).
11. **Dado** um arquivo de versão de motor **mais nova** que a do ambiente, **quando** importo, **então** é recusado com "Este arquivo é de uma versão mais nova do sistema"; de `formatVersion` mais antiga, é aceito e convertido (teste: unidade do conversor).

### "Começar por um exemplo" (E-2)
12. **Dado** a lista de configuradores vazia e `configurator.create` e `configurator.edit`, **então** o vazio oferece três ações: **"Começar por um exemplo"** (principal), "Novo configurador" e "Importar configurador". Com a lista preenchida, "Começar por um exemplo" fica no menu de "Novo configurador".
13. **Dado** "Começar por um exemplo", **quando** escolho "Portão sob medida", **então** vejo a explicação do que ele é ("Um exemplo fictício para aprender: perguntas de largura, altura e abertura; motor escolhido pelo peso; trilho por comprimento. Não é regra de engenharia de ninguém."), a prévia igual à da importação e a lista dos **itens do exemplo** com a situação de cada um no meu Estoque.
14. **Dado** os itens do exemplo, **quando** algum não existe no tenant, **então** a prévia oferece duas saídas, e nunca cria item sozinha: **"Usar itens meus"** (casar cada item do exemplo com um item do tenant, por busca) ou **"Importar assim mesmo"** (as referências ficam vazias e as regras "Com erro", como no CA 6). Criar itens é ato do Estoque, com a permissão e a tela dele; a prévia dá o atalho "Cadastrar no Estoque" e, ao voltar, confere de novo.
15. **Dado** o exemplo importado, **então** nasce um configurador comum, com código sugerido `EXEMPLO-PORTAO` (editável), em **rascunho**, com o chip "Exemplo" até a primeira gravação feita pela pessoa; ele tem cenários prontos, para o Simular mostrar algo de imediato. Nada do exemplo é seed: tenant que não clica não recebe nada.
16. **[Sem dado de cliente]** **Dado** o repositório, **então** o arquivo do exemplo é o mesmo fixture dos testes (`ReadyRulesCoverTheSampleTests`, CFG-01c), fictício e genérico; a varredura de termos de cliente da CFG-E1 cobre também este arquivo. O exemplo usa **só regras prontas**, sem fórmula livre, e cobre todos os tipos ao menos uma vez.

### Padrão
17. **[Regressão]** Exportar e importar no mesmo ambiente gera um rascunho cujo cálculo dá resultado idêntico ao original em um conjunto de entradas de teste, cenários inclusive (teste: integração ida e volta, com comparação do `result_hash`).
18. Diálogo de importação com estados de carregando, erro (o que houve e como resolver) e a prévia; o relatório é lista, não tabela larga; importar funciona a partir do tablet (abaixo disso o editor é só leitura, CFG-01b); ajuda `configurador-modelos-importar.md`, com a parte "Começar por um exemplo"; `<Dica>` em "itens não encontrados" e "exemplo"; próximo passo depois de importar: "Corrigir N itens" ou "Simular".
19. **[Regressão]** **Dado** o módulo não liberado, **então** nada desta história aparece nem atende, e o exemplo embarcado não é lido (coberto pela varredura; sem teste próprio).

## Regras de negócio e técnicas
- O esquema do arquivo é versionado (`formatVersion`) e fica documentado em `docs/produto/configurador/`; o teste de contrato confere o arquivo do exemplo.
- O arquivo é a forma portátil do documento da revisão: muda id de item por código e nada mais de estrutura. Não há segundo modelo a manter.
- Texto livre do arquivo (rótulos, mensagens, observações) passa pelas mesmas validações de tamanho e de caracteres do salvar e é tratado como texto, sem marcação.
- A importação é uma transação só e gera uma entrada de auditoria por resumo (CFG-01b, A-3), com o hash do arquivo.
- **Exportar é ato de responsabilidade:** entrega o segredo industrial do tenant inteiro, por isso `approve` e 2FA recente, e não `edit`.
- A carga do tenant piloto, na CFG-E1, é por importação de um arquivo preparado fora do repositório; nenhum dado dele entra em código, seed ou teste.

## O que muda
- Sem tabela nova. Endpoints `GET …/revisions/{id}/export` (2FA recente), `POST /configurator/configurators/import/preview`, `POST /configurator/configurators/import`, `GET /configurator/samples` (lista dos exemplos embarcados) e `POST /configurator/samples/{key}/preview`.
- Recurso embarcado: o arquivo do exemplo "Portão sob medida".
- Front: "Exportar" no editor; "Importar configurador" e "Começar por um exemplo" na lista; prévia com o relatório de itens.

## Telas e estados
Botões "Exportar" no editor e "Importar configurador" e "Começar por um exemplo" na lista ([Telas](../produto/configurador/04-telas.md) §2 e §3). Prévia em três partes: o que será criado, itens (casados, a casar, não encontrados) e problemas.

## Plano de testes
- **Unidade:** esquema, conversor de versão, limites, remapeamento de ids, recusa de texto com aspas.
- **Integração (Testcontainers):** exportar (permissão, 2FA recente, auditoria, cabeçalhos), prévia, importar como novo e como revisão, itens não casados, chave travada, recusas, fórmula adulterada em regra pronta, limite de uso, ida e volta com cenários; exemplo: prévia com itens faltando, "Usar itens meus", "Importar assim mesmo", nada criado no Estoque.
- **Vitest:** prévia e relatório; casamento de itens do exemplo.
- Arquivo de exemplo genérico e fictício; nada do tenant piloto.

## Fora do escopo
Importar de planilha. Biblioteca de modelos prontos por segmento (mais exemplos além do "Portão sob medida"). Criar itens do Estoque pela importação. Importar direto de outro ambiente pela rede. E2E (CFG-E1). Casos de teste com trava (CFG-02c, Entrega 2): o arquivo já leva os cenários, e a CFG-02c acrescenta a marca de caso de teste de forma aditiva.

## Pontos em aberto
- **Casamento por código quando os ambientes usam códigos diferentes.** Premissa: sem tabela de-para gravada nesta história; a prévia permite casar à mão ("Usar itens meus") e a pessoa corrige o resto no rascunho.
- **Itens do exemplo.** Premissa: o exemplo nunca cria item; se o PO quiser que o exemplo traga os próprios itens, vira ato explícito do Estoque, com `inventory.create`, numa história à parte.
- **Mais exemplos por segmento** (esquadria, móvel planejado, toldo): fora desta entrega; o mecanismo de exemplos embarcados já comporta.
- *Fechado na revisão:* quem exporta é `configurator.approve`, com 2FA recente (era `edit`); a história é da Entrega 1 (E-2).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§4.2, §9.2) e da ADR 0059 §7. | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a história passa para a Entrega 1 e ganha o exemplo genérico "Portão sob medida", embarcado como arquivo importável e oferecido no vazio da lista em "Começar por um exemplo", sem criar item sozinho e sem dado de cliente (E-2); exportar passa a exigir `configurator.approve` e 2FA recente (Segurança 14, E-1); o arquivo é a forma portátil do documento jsonb (A-1), com remapeamento de ids e preservação na reimportação do mesmo configurador (A-2); regra pronta sai com a versão do tipo e é regerada no servidor, sem aceitar fórmula do arquivo, e texto com aspas é recusado (M-1, M-4); os cenários da CFG-02b entram no arquivo (E-3); vocabulário da revisão §4 ("constante técnica"). Dependência passa a CFG-02a; bloqueia a CFG-E1; tamanho passa de P para M. | Claude |
| 03/12/2026 | 1.0 | Implementação. Decisões onde a história deixava margem, sempre pela opção mais segura: (1) o arquivo é o documento da revisão com item por código e só o que o servidor não gera: fórmula e frase de regra pronta nunca saem nem entram (são regeradas), e o esquema está em [Arquivo do configurador](../produto/configurador/06-arquivo.md); (2) a leitura confere tamanho (2 MB), "primeira marca é {", profundidade (32), chave repetida, campo desconhecido e versões antes de montar objeto; (3) `formatVersion` mais antiga passa por `FileUpgrader` (passos N para N + 1 sobre o JSON), hoje sem passos porque só existe a versão 1, provado com um conversor de laboratório; (4) a importação usa o mesmo `DefinitionValidator` do "Salvar rascunho": os ids finais são atribuídos antes e a validação recebe um esqueleto como "existente"; item sem par não recusa, deixa a regra "Com erro" (a liberação a recusa); (5) constante importada volta "a validar" (o estado "validado" é decisão de quem tem `approve`, não do arquivo); (6) lista esperada de cenário com algum item sem par é descartada inteira, para não gerar diferença falsa em todo "Rodar"; (7) o envelope da importação tem teto de 6 MB (413) e o arquivo 2 MB (422); as rotas de importação com chave de idempotência recebem o corpo já tipado (o filtro de idempotência calcula o hash dos argumentos) e as de prévia leem em fluxo com teto; (8) o exemplo é recurso embarcado lido por chave de uma lista fixa (nunca por caminho), passa pelo mesmo caminho da importação e nunca cria item; (9) um método aditivo `IItemUnits.IdsByCodesAsync` no contrato do Estoque resolve a unidade pelo código; (10) "Começar por um exemplo" fica no menu "Mais ações" da lista preenchida (a tela não tem menu em "Novo configurador"); (11) a prévia confere a regra "Com erro" contando só linhas de material com problema. (12) CA 17: o `result_hash` do motor inclui os ids das regras e verificações; por isso a identidade do hash vale na reimportação **no mesmo configurador** (ids preservados, CA 8), e no configurador novo a prova é o mesmo cálculo (mesmos itens e quantidades), com ids novos. Sem migration. Fora do escopo: planilha, mais exemplos, criar item no Estoque, E2E. | Claude |
| 03/12/2026 | 1.1 | Correções da revisão de segurança. (I-1) Contagens acima dos limites do motor recusam com 422 antes de traduzir (prévia/importação percorrem só o que cabe nos limites); a prévia não devolve itens quando há erro e limita a 5.000 itens e 1.000 usos. (I-2) Colunas acima do limite não são varridas; uma conferência por vez por tenant (`ConfiguratorImportGate`, 429 `import_busy`). (I-3) A importação confere as mensagens de verificação como conteúdo novo (`ValidationContext.IsImport`). (I-4) Decisão do orquestrador: prévia, importação e exemplo exigem `configurator.create` e `configurator.edit`; o front esconde "Importar arquivo" e "Começar por um exemplo" sem editar. (M-1) 413 pelo `Content-Length` antes do binding (startup filter) e 422 do arquivo acima de 2 MB antes da chave de idempotência. (M-2) Cota de 60/min por tenant somada à de 10/min por usuário. (M-3) Exportação com cota de 20/hora por usuário (429). (M-4) Código de item acima de 100 caracteres ou com controle/formatação é recusado com caminho. | Claude |
