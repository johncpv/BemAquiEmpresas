# CFG-02d — Editor avançado da fórmula livre, visão de dependências e comparar revisões

| Campo | Valor |
|---|---|
| ID | CFG-02d |
| Título | Fórmula livre com autocompletar e erro sublinhado na posição, a visão completa de dependências ("Usado em", em árvore, com renomear) e a comparação entre revisões do configurador |
| Tamanho | M |
| Entrega | 2 |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [Plano](../produto/configurador/00-plano.md) §4, §4.1, §9.2 e §9.3 · [Linguagem](../produto/configurador/03-linguagem-de-formulas.md) §7 · [Telas](../produto/configurador/04-telas.md) §3 · [Revisão](../produto/configurador/05-revisao.md) §2 (E-4), §4, §5 (A-1, A-2), §6 (M-4) e §8 |
| Dependências | Entrega 1 |
| Bloqueia | CFG-E2 |
| Repositórios | ERP |
| Ordem | Entrega 2, independente das demais |

## User story
Como **engenheiro que mantém o configurador**, quero **escrever uma fórmula livre com ajuda da tela, enxergar o conjunto de quem usa cada valor e ver o que mudou entre duas revisões**, para **manter as regras sem errar e sem depender de memória**.

## Contexto (conferido no código em 02/12/2026)
- Na Entrega 1 a fórmula livre é um campo de texto com a mensagem de erro do servidor, com código e posição (CFG-02a, CA 30). O contrato de erro já traz início e fim.
- **Já estão na Entrega 1** e saem desta história: "Marcar como validado" de constante técnica e o chip "A validar" (CFG-01b, E-4); o chip "Usa valor a validar" no memorial (CFG-03a); os chips **"usa:"** em cada cálculo e a lista "usa / usado por" na leitura da revisão (CFG-02a, §8.2); o aviso "Usado em N regras" antes de excluir.
- A definição é um documento jsonb por revisão, com ids estáveis preservados em "Revisar" (A-1, A-2). Isso torna a comparação entre revisões uma comparação de dois documentos, casando os elementos pelo id.
- O front não tem editor de expressão em nenhuma tela. A comparação entre revisões já existe para a BOM da OS (`GET /engineering/boms/compare`), que serve de referência de forma.

## Critérios de aceite

### Editor da fórmula livre
1. **Dado** uma regra em "Fórmula livre", **quando** digito, **então** o editor sugere nomes de perguntas, constantes técnicas, cálculos, funções e, dentro de `BUSCAR` e `BUSCAR_FAIXA`, tabelas e colunas, cada sugestão com rótulo, tipo e unidade (teste: Vitest do provedor de sugestões).
2. **Dado** um erro estático, **quando** o servidor devolve a posição, **então** o trecho fica sublinhado e a mensagem aparece junto dele, em português, dizendo o que corrigir; o erro também é anunciado para leitor de tela (não só o sublinhado). Sem erro, o editor mostra o tipo do resultado ("Resulta em número, em m") (teste: Vitest; integração do contrato de análise).
3. **Dado** uma função, **quando** paro o cursor nela, **então** vejo a assinatura e um exemplo, tirados da mesma referência da ajuda (uma fonte só) (teste: Vitest que confere a lista de funções contra a do motor exposta pela API).
4. **Dado** uma regra pronta, **quando** clico "Trocar para fórmula livre", **então** o editor abre com a fórmula gerada e avisa que a regra deixa de ter o formulário; "Voltar para a regra pronta" só é oferecido enquanto a fórmula não foi alterada (teste: unidade do gerador ida e volta, por tipo e versão do tipo).
5. **Dado** uma tela abaixo de tablet, **então** vale a regra da Entrega 1: o editor do configurador é só leitura, a fórmula livre inclusive, com "Edite em um tablet ou computador".
6. **Dado** o editor, **então** ele é operável por teclado (setas na lista de sugestões, Enter aceita, Esc fecha, Tab segue o foco) e a lista de sugestões tem os papéis de acessibilidade de uma caixa de combinação.

### Visão de dependências
7. **Dado** uma pergunta, uma constante técnica, um cálculo ou uma tabela, **quando** abro "Usado em", **então** vejo **em árvore** tudo o que depende dele, direto e indireto (cálculo → cálculo → regra de material → verificação), com atalho para cada um; e, no sentido inverso, "Depende de". É a visão completa dos chips "usa:" da Entrega 1 (teste: unidade do grafo de dependências, o mesmo que ordena os cálculos).
8. **Dado** a aba Cálculos, **quando** escolho "Ver na ordem de cálculo", **então** a lista se reordena pela ordem em que o motor calcula, com o nível de cada um, para a pessoa ler o conjunto de cima para baixo.
9. **Dado** a troca da chave de um valor no rascunho da revisão 0, **quando** confirmo "Renomear", **então** as **fórmulas livres** que usam a chave são reescritas na mesma gravação, com a prévia do antes e do depois de cada uma (na Entrega 1 elas ficavam "Com erro"); as regras prontas não precisam de nada, porque apontam pelo id (teste: unidade, renomear em fórmula com nomes parecidos e dentro de `BUSCAR`).

### Comparar revisões
10. **Dado** duas revisões do mesmo configurador, **quando** abro "Comparar com a anterior" (ou escolho duas na aba Revisões), **então** vejo o que entrou, saiu e mudou em perguntas, constantes técnicas, tabelas (linhas e células), cálculos, regra do Produto, regras de material, verificações e cenários, cada mudança em frase legível ("Folga do cabo: 8 m → 10 m"; "Regra Trilho superior: de 'barras de 6 m' para 'barras de 5 m'"). Os elementos são casados pelo **id estável**, então renomear não aparece como "saiu e entrou" (teste: unidade do comparador; integração do endpoint).
11. **Dado** uma regra pronta nas duas revisões, **então** a comparação é pelos campos do formulário e pela versão do tipo, mostrada pela frase, e não pelo texto gerado; fórmula livre é comparada pelo texto.
12. **[Segurança]** **Dado** ids de revisões de configuradores diferentes ou inexistentes, **quando** peço a comparação, **então** recebo 404 `revision_not_found`; a comparação exige `configurator.view` e nunca traz custo (teste: integração).
13. **Dado** a confirmação de liberar uma revisão N ≥ 1, **então** ela ganha o resumo "O que muda em relação à revisão anterior" (as contagens da comparação, com "Ver tudo"), para quem assina a liberação ver o que está assinando.

### Padrão
14. **[Regressão]** **Dado** configuradores e memoriais da Entrega 1, **quando** esta história sobe, **então** as fórmulas, as regras prontas e os resultados gravados são os mesmos, byte a byte no `definition_hash` e no `result_hash` (teste: integração antes e depois).
15. Ajuda atualizada (`configurador-formula-livre.md`, com a referência das funções; `configurador-modelo.md`, abas calculos e revisoes); `<Dica>` em "fórmula livre", "usado em" e "comparar revisões"; estados de carregando, vazio ("Só há uma revisão. A comparação aparece a partir da segunda.") e erro na comparação; próximo passo depois de comparar um rascunho: "Simular" e "Liberar revisão".

## Regras de negócio e técnicas
- Autocompletar e tipo do resultado vêm de um endpoint de análise (`POST …/analyze`) que roda só o analisador e a conferência estática sobre a revisão **gravada** mais o texto em edição, sem calcular; limite de uso por usuário (política nomeada) e os mesmos limites de tamanho do motor.
- O grafo de dependências é o mesmo que ordena os cálculos (linguagem §7 item 4) e já é devolvido na leitura da revisão desde a CFG-02a; esta história só acrescenta as telas e o renomear.
- O comparador trabalha sobre os dois documentos de definição e as tabelas técnicas; não há tabela nem migration.
- Vocabulário de tela da revisão §4: "constante técnica", "regras de material", "memorial de cálculo".

## O que muda
- Sem tabela nova e sem migration. Endpoints `POST …/analyze` e `GET …/revisions/compare`; o renomear entra no salvar da revisão.
- Componente novo de editor de fórmula no front (sem dependência que execute código; avaliar biblioteca de editor por licença antes de adotar).

## Telas e estados
Abas "Cálculos", "Regras de material", "Verificações" e "Revisões" do editor ([Telas](../produto/configurador/04-telas.md) §3); confirmação de liberar com o resumo da comparação.

## Plano de testes
- **Unidade:** grafo de dependências (direto e indireto), renomear em fórmula livre, comparador de documentos por id, gerador ida e volta.
- **Integração (Testcontainers):** análise com posição e limite de uso, comparação, 404 entre configuradores, regressão dos hashes.
- **Vitest:** sugestões, sublinhado e anúncio do erro, teclado no editor, árvore de dependências, tela de comparação.

## Fora do escopo
"Marcar como validado" e o chip "A validar" (Entrega 1, CFG-01b). Chips "usa:" e aviso antes de excluir (Entrega 1, CFG-02a). Chip "Usa valor a validar" no memorial (Entrega 1, CFG-03a). Depurador passo a passo. Formatação automática da fórmula. Criar tipo novo de regra pronta pela tela (tipo novo é do produto). Comparar o **resultado** de duas revisões para as mesmas respostas (os casos de teste da CFG-02c cobrem). E2E (CFG-E2).

## Pontos em aberto
- **Biblioteca do editor.** Premissa: componente próprio simples (campo de texto com lista de sugestões e marcação de erro); biblioteca de editor só se o uso real pedir, com checagem de licença.
- **Renomear chave depois da revisão 0** continua travado (CFG-01b, CA 16), porque memoriais antigos e fórmulas livres de revisões liberadas usam a chave. Premissa: mantido.
- **Resumo da comparação na liberação** (CA 13): premissa de que cabe na confirmação sem alongá-la; se ficar longo, vira só o link "Ver o que muda".

## Premissas adotadas na implementação (05/12/2026)
- Editor: componente próprio (campo de texto com lista de sugestões e sublinhado), sem biblioteca. A análise é feita pelo servidor com o verificador real, com pausa de digitação e cota de 120 por minuto por usuário; corpo de até 16 KB.
- Renomear continua travado depois da revisão 0. No rascunho da revisão 0 a prévia mostra as fórmulas livres afetadas e o salvar com a confirmação as reescreve; cancelar a confirmação desiste de salvar.
- Troca cruzada ou em cadeia de chaves (a → b com b → a; a → b com b → c) é recusada com 422 e a mensagem "Troque uma chave por vez: ...", e a prévia mostra o mesmo aviso sem gravar (revisão em lote, 05/12). Antes ela era descartada em silêncio.
- Casos de teste (CFG-02c): conferido na revisão em lote (05/12) que renomear a pergunta **não** reescrevia `Scenarios[].Answers[].Key` (a resposta é guardada pela chave e o validador não confere se a chave ainda é pergunta), então o caso perdia a resposta em silêncio. Agora a gravação reescreve essas chaves sempre que a chave da pergunta muda (com ou sem a confirmação do Renomear); resposta que já existe com a chave nova no mesmo caso fica como está.
- Resumo da comparação na liberação: contagem na confirmação e o link "Ver tudo" abre a aba Revisões; a comparação nunca traz custo.
- A lista de funções do editor e da ajuda vem de uma fonte única (FormulaCatalog) no servidor.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 02/12/2026 | 0.1 | História escrita a partir do plano (§9.2) e das telas (§3). | Claude |
| 02/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): saem desta história, por terem ido para a Entrega 1, "Marcar como validado" e o selo "A validar" por constante técnica (E-4, CFG-01b), o chip "Usa valor a validar" no memorial (CFG-03a) e os chips "usa:" com o aviso antes de excluir (revisão §8.2, CFG-02a). Ficam o editor avançado da fórmula livre, a visão completa de dependências em árvore com renomear em fórmula livre e a comparação entre revisões, agora sobre o documento jsonb e casando pelos ids estáveis (A-1, A-2), com regra pronta comparada por campos e versão do tipo (M-4) e o resumo da comparação na confirmação de liberar. Editor só leitura abaixo de tablet e teclado no editor (§8.5, §8.6). Vocabulário da revisão §4 ("constante técnica", "regras de material", "memorial"). | Claude |
| 05/12/2026 | 0.3 | Implementada: editor da fórmula livre com autocompletar e erro sublinhado, árvore Usado em / Depende de com ordem de cálculo, aba Revisões com comparação, resumo na liberação e renomear com reescrita das fórmulas livres. | Claude |
| 05/12/2026 | 0.4 | Revisão em lote: troca cruzada ou em cadeia de chaves recusada (422 e aviso na prévia); renomear a pergunta leva junto as respostas dos casos de teste. | Claude |
