# Configurador de produto: linguagem de fórmulas

Parte do [plano do configurador](00-plano.md). Decisão registrada na [ADR 0059](../../adr/0059-configurador-de-produto-motor-declarativo.md) (Proposta). Já traz as decisões do motor da [revisão independente](05-revisao.md) §6 (M-1 a M-8).

## 0. Quem vê esta linguagem

Quase ninguém, no dia a dia. A pessoa monta o configurador escolhendo **regras prontas** (plano, seção 4.1): "Uma por…", "Conta simples", "Escolher pela faixa". Cada regra pronta é um formulário que **gera** uma fórmula desta linguagem. A fórmula aparece em "Ver a fórmula" e só é digitada no modo "Fórmula livre", que é o avançado.

A linguagem é, portanto, a camada de dentro: uma só forma de calcular, testar e explicar, seja a regra pronta ou livre.

| Regra pronta | Fórmula gerada |
|---|---|
| Quantidade fixa (4) | `4` |
| Uma por… (`paradas`, multiplicador 1) | `paradas * 1` |
| Conta simples | `(a - 1) * b` (até 3 valores, com um par de parênteses opcional) |
| Comprimento com folga | `(medida + folga) * multiplicador * (1 + margem / 100)` |
| Peças por comprimento | `ARREDONDAR_PARA_CIMA(comprimento / tamanho; 0) * linhas + extras` |
| Área | `largura * altura * quantidade * (1 + perda / 100)` |
| Fixo mais proporcional | `base + fator * medida` |
| O maior / o menor entre | `MAXIMO(a; b)` ou `MINIMO(a; b)` |
| Escolher pela faixa | `BUSCAR_FAIXA(tabela; coluna; valor)` |
| Escolher pela combinação | `BUSCAR(tabela; coluna; chave1; chave2)` |
| Valor conforme a condição | `SE(E(a = "x"; b <= 8); 2; 1)` (até 3 condições, com "senão") |
| Item conforme a condição (bloco "Qual item") | `SE(v > 1; ITEM("…"); ITEM("…"))` |
| Usar o informado ou o sugerido | `PADRAO(pergunta; sugestão)` |
| Bloco "Quando entra" | `E(pergunta = "opção"; …)` ou `OU(…)` (até 3 condições) |
| Verificação "A é pelo menos N vezes B" | `a >= n * b` |
| Verificação "Valor dentro da faixa" | `E(a >= minimo; a <= maximo)` |
| Verificação "Combinação não permitida" | `NAO(E(a = "x"; b = "y"))` |

Margem e perda são sempre digitadas em % e entram na fórmula como `/ 100`.

**Como o gerador trabalha.** Ele **monta a árvore** a partir dos campos do formulário e depois **imprime** o texto a partir dela; nunca concatena texto. Valor de opção, texto e código de item recusam aspas e caracteres de controle; números saem em formato invariável. Assim, nenhum conteúdo digitado num campo muda a forma da fórmula. Cada regra pronta guarda `rule_kind_version`: se um gerador mudar numa versão futura do produto, as regras já gravadas continuam com a versão em que nasceram, e revisão liberada nunca é regerada.

Tipo de regra novo entra no produto como formulário mais gerador, sem mudar o motor.

## 1. Objetivo e limites de projeto

A linguagem existe para calcular, sem programador, o que hoje se calcula na planilha: conta, condição, arredondamento e busca em tabela. Ela **não é uma linguagem de programação**:

- não tem laço, recursão, função definida pelo usuário, atribuição nem efeito colateral;
- não lê banco, arquivo, rede, relógio, variável de ambiente nem tipo do .NET;
- não gera nem executa código (nada de `eval`, compilação dinâmica, reflexão ou árvore de expressão compilada);
- sempre termina, com custo limitado e conhecido antes de rodar;
- dá o mesmo resultado para as mesmas entradas, em qualquer servidor e data.

O texto da fórmula é analisado ao salvar e ao carregar a revisão, e vira uma **árvore em memória**. A árvore não é persistida nem aceita do cliente ou de arquivo; a revisão liberada analisada fica em cache, pela chave `definition_hash`. O cálculo percorre a árvore com um interpretador que só conhece os nós desta página.

Um teste de arquitetura novo (não existe hoje; segue o padrão de `CompositionRules`) varre o domínio do motor e reprova o uso de reflexão, compilação dinâmica, E/S, relógio e rede.

## 2. Tipos

| Tipo | Literal | Observação |
|---|---|---|
| Número | `12`, `0,65`, `0.65` | `decimal` do .NET. Vírgula ou ponto como separador decimal; separador de milhar não é aceito |
| Texto | `"Redutor"` | Aspas duplas. Só para comparar e para "Procurar por" em tabela. Não há concatenação nem escape: texto não contém aspas |
| Lógico | `VERDADEIRO`, `FALSO` | Resultado de comparação |
| Item | `ITEM("TRA-COM-0001")` | Conferido no Estoque ao salvar e guardado pelo id; o código é só o que a pessoa digita |

Dois **estados especiais** substituem um valor e se propagam por qualquer conta, como o erro de uma célula de planilha:

| Estado | Quando nasce | Efeito no memorial | Como aparece na tela |
|---|---|---|---|
| **Consultar** (com motivo) | `CONSULTAR("motivo")`, busca sem linha correspondente, faixa estourada | Pendência: a linha entra na lista sem valor e precisa de ajuste manual antes da validação | Engenheiro: "Fora das regras". Vendedor: "Depende da Engenharia" |
| **A definir** (com origem) | Célula vazia de tabela técnica, constante técnica sem valor | Pendência, com o nome da tabela, da linha e da coluna | Engenheiro: "Valor não cadastrado". Vendedor: "Depende da Engenharia" |

`SE` com condição em estado especial devolve o mesmo estado. `PADRAO` e `INFORMADO` são as únicas funções que tratam ausência sem propagar.

## 3. Nomes

Perguntas, constantes técnicas e cálculos dividem um único espaço de nomes por configurador: chave em minúsculas, `[a-z][a-z0-9_]{0,39}`, única. Tabela e coluna têm o mesmo formato e só aparecem como argumento de `BUSCAR` e `BUSCAR_FAIXA`. Na tela, a chave só aparece na fórmula livre; nas regras prontas a pessoa escolhe pelo rótulo.

## 4. Operadores

| Grupo | Operadores | Regra |
|---|---|---|
| Aritmética | `+` `-` `*` `/` e `-` unário | Só entre números. Divisão por zero é erro de cálculo. Não há potência |
| Comparação | `=` `<>` `<` `<=` `>` `>=` | Número com número; texto com texto só `=` e `<>` (sem diferenciar maiúsculas, com acento) |
| Agrupamento | `(` `)` | |

Precedência: unário, depois `*` `/`, depois `+` `-`, depois comparação. Lógica só por função (`E`, `OU`, `NAO`), como na planilha.

**Normalização numérica (semântica da versão 1, congelada).** Antes de `ARREDONDAR_PARA_CIMA`, de `ARREDONDAR_PARA_BAIXO` e de toda comparação, o valor é arredondado a **12 casas** (meio para longe do zero). Sem isso, uma divisão que "deveria" ser exata (55 ÷ 5) poderia subir ou descer um inteiro por causa do último dígito. Mudar esta regra muda resultados: só com `engine_version` nova.

## 5. Funções (lista fechada)

Separador de argumentos: `;`.

| Função | Resultado | Exemplo |
|---|---|---|
| `SE(condição; então; senão)` | O ramo escolhido; os dois ramos têm o mesmo tipo | `SE(velocidade > 1; ITEM("CAB-COM-0002"); ITEM("CAB-COM-0001"))` |
| `E(a; b; …)`, `OU(a; b; …)`, `NAO(a)` | Lógico; 2 a 8 argumentos | `OU(carga > limite_pesado; uso = "Carga")` |
| `ARREDONDAR(x; casas)` | Meio para longe do zero, como a planilha | `ARREDONDAR(potencia; 2)` |
| `ARREDONDAR_PARA_CIMA(x; casas)` | Sempre para longe do zero | `ARREDONDAR_PARA_CIMA(linha_guia / barra_m; 0)` |
| `ARREDONDAR_PARA_BAIXO(x; casas)` | Sempre para perto do zero | |
| `MINIMO(a; b; …)`, `MAXIMO(a; b; …)` | 2 a 8 números | `MAXIMO(polia_motor; polia_minima)` |
| `ABS(x)` | Valor absoluto | |
| `INFORMADO(pergunta)` | Lógico: a pergunta opcional foi respondida | `INFORMADO(velocidade)` |
| `PADRAO(pergunta; sugestão)` | A resposta, se houver; senão a sugestão | `PADRAO(velocidade; velocidade_sugerida)` |
| `BUSCAR(tabela; coluna; chave1; …)` | Valor da coluna na linha cujas colunas "Procurar por" são iguais às chaves, na ordem declarada | `BUSCAR(portas; porta_cabine; tipo_porta; vao_mm)` |
| `BUSCAR_FAIXA(tabela; coluna; valor)` | Valor da coluna na primeira linha cujo limite "até" é maior ou igual ao valor | `BUSCAR_FAIXA(motores; hp; potencia_cv)` |
| `ITEM("código")` | Referência a um item do Estoque | |
| `CONSULTAR("motivo")` | Estado Consultar | `SE(paradas > 30; CONSULTAR("Acima de 30 paradas"); …)` |

`casas` é literal inteiro de 0 a 6. Sem linha correspondente, `BUSCAR` e `BUSCAR_FAIXA` devolvem **Consultar** com o nome da tabela e as chaves; com a célula vazia, **A definir**.

Fora da lista, por decisão: texto (concatenar, cortar, procurar), data e hora, aleatório, potência, logaritmo e trigonometria, agregação sobre tabela, referência a outro memorial ou a outro configurador. Função nova só entra com versão nova do motor e teste na suíte da linguagem.

## 6. Gramática

```
fórmula      = comparação ;
comparação   = soma [ ("=" | "<>" | "<" | "<=" | ">" | ">=") soma ] ;
soma         = produto { ("+" | "-") produto } ;
produto      = unário { ("*" | "/") unário } ;
unário       = [ "-" ] primário ;
primário     = número | texto | "VERDADEIRO" | "FALSO"
             | nome
             | função "(" [ fórmula { ";" fórmula } ] ")"
             | "(" fórmula ")" ;
nome         = letra-minúscula { letra-minúscula | dígito | "_" } ;
função       = letra-maiúscula { letra-maiúscula | "_" } ;
número       = dígito { dígito } [ ("," | ".") dígito { dígito } ] ;
texto        = '"' { qualquer caractere exceto '"', quebra de linha e caractere de controle } '"' ;
```

Uma comparação não se encadeia (`a < b < c` é erro). Nome de função é sempre em maiúsculas e nome de valor sempre em minúsculas, o que tira a ambiguidade sem palavra reservada.

**Árvore n-ária.** Uma sequência de somas (ou de produtos) vira **um nó** com vários operandos, e não uma árvore inclinada: `a + b + c + d` tem profundidade 1. A profundidade tem uma só definição (níveis de nó da raiz à folha mais distante), usada no limite da seção 9 e na serialização. O analisador léxico não usa expressão regular com retrocesso.

## 7. Checagem ao salvar (estática)

O rascunho pode ser salvo com regra em erro: ela fica marcada "Com erro", com a regra e a posição no texto, e aparece no roteiro de montagem do rascunho. **Liberar a revisão exige zero erro.** O que a checagem aponta:

1. erro de sintaxe;
2. nome, tabela, coluna ou função que não existe;
3. número errado de argumentos ou tipo incompatível (somar texto, comparar número com texto, ramos do `SE` de tipos diferentes);
4. **ciclo** entre cálculos (a ordem de cálculo é a ordenação topológica das dependências);
5. `BUSCAR` com quantidade de chaves diferente das colunas "Procurar por" da tabela, ou tipo de chave diferente; `BUSCAR_FAIXA` em tabela que não é de faixa;
6. `ITEM` com código inexistente (item inativo salva com aviso e impede a liberação);
7. tipo do resultado diferente do esperado: quantidade e cálculo numérico dão número; condição e verificação dão lógico; item e produto dão item;
8. divisão por literal zero;
9. **duas regras de material com o mesmo item fixo e perda diferente** (ver 8.3);
10. qualquer limite da seção 9 ultrapassado.

## 8. Cálculo

1. **Entradas.** Só chaves de perguntas do configurador; chave desconhecida é recusada (422). Tipo, mínimo, máximo e opção conferidos. Pergunta opcional ausente fica "não informada". Pergunta de Engenharia que ficou no valor inicial é marcada **estimada**.
2. **Ordem.** Cálculos na ordem das dependências; depois o produto, as regras de material e as verificações.
3. **Regra de material.** Avalia a condição; falsa, a linha não entra. Verdadeira, avalia o item e a quantidade. Quantidade zero ou negativa: a linha não entra e a explicação diz por quê. A quantidade é arredondada a 4 casas no fim (meio para longe do zero).
   **Soma de regras do mesmo item:** quando duas regras resultam no mesmo item, as quantidades são convertidas para a **unidade de estoque** do item e somadas numa linha só, que guarda as regras de origem (`rule_ids`) e as explicações de cada uma. **Perda diferente** entre regras do mesmo item é erro na liberação quando o item é fixo (item 9 da seção 7) e **pendência no cálculo** quando o item sai de fórmula.
4. **Explicação.** Cada cálculo e cada linha guarda a fórmula, os valores dos nomes usados e, em busca, a tabela e a linha escolhida. A explicação nunca leva custo e só sai do servidor para quem tem `configurator.view`.
5. **Erro de cálculo** (divisão por zero, estouro do `decimal`): o cálculo falha naquele ponto, vira pendência com a mensagem e a posição, e o memorial não pode ser validado sem ajuste.
6. **Versão do motor.** Cada memorial guarda `engine_version`. A semântica da versão 1 fica congelada. Mudança de semântica sobe a versão; memorial gravado nunca é recalculado por isso. Os casos de teste dos tenants **não rodam no CI** (não há dado de tenant lá): na CFG-02c entra um **job por tenant** (com `tenantId`, disparado no deploy que sobe a versão) que roda os casos de teste dos configuradores liberados e relata as diferenças. Na Entrega 1, sem casos gravados, a garantia é a suíte da linguagem e a versão 1 congelada.

## 9. Limites

| Limite | Valor |
|---|---|
| Tamanho do texto de uma fórmula | 1.000 caracteres |
| Profundidade da árvore (n-ária) | 32 |
| Nós por fórmula | 300 |
| Perguntas, constantes técnicas e cálculos por configurador | 100, 200 e 300 |
| Regras de material | 500 |
| Verificações | 100 |
| Tabelas por configurador | 50, cada uma com até 30 colunas e 2.000 linhas |
| Cenários e casos de teste | 100 |
| Passos de interpretação por cálculo completo | 200.000 (acima disso o cálculo é abortado com erro) |
| Tempo de um cálculo completo | 500 ms |
| Cálculos simultâneos | Semáforo por tenant e semáforo global, com fila curta e recusa (429) quando cheia |
| Corpo de gravação do rascunho e arquivo de importação | 2 MB |

- **Custo da busca.** `BUSCAR` e `BUSCAR_FAIXA` cobram passos por linha lida, ou usam um índice montado uma vez por revisão (junto do cache da revisão liberada). Em qualquer das duas formas, tabela grande não é busca "de graça".
- **Prazo cooperativo.** O domínio não lê relógio. O teto de tempo chega por `CancellationToken` vindo da aplicação e é conferido junto do contador de passos.
- **Limite de taxa** por usuário e por tenant em simular, calcular e salvar. Simular roda só rascunho **salvo** (o rascunho não vai no corpo da chamada).
- Os limites são constantes do motor, conferidos ao salvar e ao calcular.

## 10. Exemplo (conteúdo de configuração do piloto, não do produto)

Constantes de margem e de perda em %, como são digitadas (`margem_pct = 10`).

```
percurso            = (paradas - 1) * pe_direito                                  [Conta simples]
carga               = passageiros * carga_por_passageiro                          [Uma por…]
velocidade_sugerida = BUSCAR_FAIXA(faixas_paradas; velocidade; paradas)           [Escolher pela faixa]
velocidade_adotada  = PADRAO(velocidade; velocidade_sugerida)                     [Usar o informado ou o sugerido]
rendimento          = SE(tipo_maquina = "Gearless"; rendimento_gearless; rendimento_redutor)   [Valor conforme a condição]
potencia_cv         = carga * balanceamento * velocidade_adotada * gravidade / 1000 / rendimento / cv_em_kw   [Fórmula livre]
motor_hp            = BUSCAR_FAIXA(motores; hp; potencia_cv)                      [Escolher pela faixa]
pesado              = OU(carga > limite_pesado; uso = "Carga")                    [Valor conforme a condição]
tiragem_sugerida    = SE(E(tipo_maquina = "Gearless"; paradas <= paradas_tiragem_2); 2; 1)     [Valor conforme a condição]
tiragem_adotada     = PADRAO(tiragem; tiragem_sugerida)                           [Usar o informado ou o sugerido]
cabo_cada_m         = (percurso + folga_cabo) * tiragem_adotada * (1 + margem_pct / 100)       [Comprimento com folga]
linha_guia_m        = percurso + poco + ultima_altura                             [Conta simples]
linha_guia_margem_m = linha_guia_m * (1 + margem_pct / 100)                       [Comprimento com folga, folga 0]
barras_por_linha    = ARREDONDAR_PARA_CIMA(linha_guia_margem_m / barra_guia_m; 0) * 1 + 0      [Peças por comprimento]
suportes_por_linha  = ARREDONDAR_PARA_CIMA(linha_guia_m / espaco_suporte_m; 0) * 1 + 1         [Peças por comprimento]
```

Regras de material:

| Qual item | Quanto | Quando entra |
|---|---|---|
| Item conforme a condição: `SE(tipo_maquina = "Gearless"; BUSCAR(motores_itens; maquina_gearless; motor_hp); BUSCAR(motores_itens; maquina_redutor; motor_hp))` | Quantidade fixa: `1` | sempre |
| Item conforme a condição: `SE(pesado; ITEM("TRA-COM-0016"); BUSCAR(motores_itens; cabo; motor_hp))` | Uma por…: `cabo_cada_m * n_cabos` | sempre |
| Escolher pela combinação: `BUSCAR(portas; porta_pavimento_inox; tipo_porta; vao_mm)` | Uma por…: `paradas * 1` | `acabamento_pavimento = "Inox"` |
| Item fixo: `ITEM("POR-COM-0028")` | Quantidade fixa: `1` | `tipo_porta <> "Semiautomática"` |

Verificação que bloqueia ("A é pelo menos N vezes B"): `polia_mm >= relacao_polia_cabo * cabo_mm`, com a mensagem "A polia precisa ter pelo menos {relacao_polia_cabo} vezes o diâmetro do cabo."

## 11. Testes da linguagem (CFG-01a e CFG-01c)

- **Unidade:** cada operador e função, precedência, tipos, estados especiais e sua propagação, arredondamento nas bordas (0,5; negativos), a normalização a 12 casas (divisões "exatas" antes de teto, piso e comparação), a soma de regras do mesmo item, cada erro estático com a posição, cada limite.
- **Geradores (CFG-01c):** cada tipo de regra pronta gera a fórmula esperada; campo com aspas ou caractere de controle é recusado; a fórmula impressa, analisada de novo, dá a mesma árvore.
- **Propriedade:** texto aleatório nunca derruba o analisador nem passa do tempo; analisar, imprimir e analisar de novo dá a mesma árvore. Gerador próprio com semente fixa, sem pacote novo, se a suíte não tiver um.
- **Segurança:** entradas montadas para estourar pilha (parênteses aninhados), memória (texto longo, tabelas no limite) e tempo (buscas encadeadas no limite de passos); varredura de APIs proibidas no domínio.
- **Sem dado de cliente.** A suíte do produto usa um configurador fictício ("Portão sob medida"). A paridade com a planilha do tenant piloto **não** é teste do produto: é a conferência do gabarito na implantação, pelos cenários do Simular (CFG-E1), e depois pelos casos de teste do próprio tenant (CFG-02c).
