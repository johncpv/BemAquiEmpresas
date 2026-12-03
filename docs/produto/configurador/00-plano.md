# Configurador de produto: da especificação da obra à lista de materiais, sem planilha

| Campo | Valor |
|---|---|
| Situação | **Aprovado pelo PO em 02/12/2026** (escopo, duas entregas, decisões de `duvidas.md` e ADR 0059). Pronto para desenvolver a Entrega 1; a implantação no piloto depende das pendências P-34 e P-35. Escopo completo confirmado pelo PO em 02/12/2026, com duas condições: **uso intuitivo (regras prontas, sem escrever fórmula no dia a dia)** e **módulo próprio, desligado por padrão** (a fábrica funciona sem ele). Nada codado. **Revisão independente de segurança, UX e arquitetura feita em 02/12/2026** e aplicada neste documento ([05-revisao.md](05-revisao.md)). Aguarda a confirmação do PO (John) nas decisões marcadas na revisão e a validação da área técnica do tenant piloto (Rick) |
| Data | 02/12/2026 |
| Pedido | PO, 02/12/2026: eliminar a planilha de cálculo da Konebras. O sistema recebe os dados da obra e entrega a mesma lista de materiais que a planilha entrega hoje, como **sugestão a validar pelo engenheiro responsável**, com responsável registrado e auditoria. Genérico para qualquer fábrica sob encomenda; nada "Konebras" fixo no código; regra de terceiro é configuração |
| Documentos deste plano | [01-benchmark](01-benchmark.md) · [02-modelo-de-dados](02-modelo-de-dados.md) · [03-linguagem-de-formulas](03-linguagem-de-formulas.md) · [04-telas](04-telas.md) · [05-revisao](05-revisao.md) · [gabarito](gabarito.md) · [duvidas](duvidas.md) · [ADR 0059](../../adr/0059-configurador-de-produto-motor-declarativo.md) (Proposta) |
| Fontes lidas | `CLAUDE.md` · `docs/02-arquitetura.md` · `docs/06-pendencias-riscos.md` · `docs/03-modelo-dados.md` (Engenharia, Comercial) · stories ENG-01, ENG-02, ENG-03, COM-01a, COM-10a · ADR 0003, 0006, 0008, 0023, 0055 · planilha `Konebras-configuracao-ERP.xlsx` v4 (abas Leia-me, Tabela técnica, Regras por obra, Itens, Estruturas padrão, Orçamento e contrato, Dúvidas) · "A Konebras no ERP, do orçamento à entrega" (plano de implantação de 01/12/2026, com os requisitos RF-01 a RF-06 da área técnica) · código: `Engineering.Domain` (`Bom`, `StandardBom`, `RoutingTemplate`), `BomService`, `StandardBomService`, `EngineeringEndpoints`, `Commercial.Domain/Quote.cs`, `QuoteApprovalService`, `Production` (`FabricationOrderService.Generate`, `BomGate`), `Purchasing` (`ShortageRecomposer`), `Inventory.Domain/Item.cs`, `Pricing` (`CostSheetEvaluator`, `IItemPricing`), `ModuleCatalog`, `RecentTwoFactorEndpoints`, `TermsMarkup` |

---

## 1. Diagnóstico

### 1.1 Como a lista de materiais de uma obra nasce hoje

1. O vendedor monta o orçamento com um item por motorização ("Elevador 7,5 HP", "10 HP", "15 HP") e escreve a especificação (paradas, passageiros, porta, acabamento) em texto, no modelo de termos "Especificação técnica".
2. A Engenharia abre a planilha, na aba **Regras por obra**, e preenche cerca de 15 entradas: paradas, pé-direito, passageiros, poço, última altura, margem, tipo de máquina, tiragem, velocidade, tipo e vão da porta, acabamentos, uso, guia e peso da cabine.
3. A planilha calcula cerca de 45 valores intermediários (percurso, carga, potência, motor, cabos, guias, suportes, fiação, contrapeso) usando a aba **Tabela técnica** (parâmetros, faixas de velocidade, motores, portas, guias).
4. Sai uma lista de cerca de 45 itens com quantidade. A Engenharia **copia à mão** essa lista para a BOM da OS no ERP, ajusta e libera.
5. O PCP copia à mão a especificação do contrato para o checklist da etapa de Qualidade.

Os três pontos de digitação dupla (especificação, lista de materiais, checklist) são onde o erro entra e onde o tempo se perde.

### 1.2 O que o ERP já tem e deve ficar

| Peça | Onde | Situação |
|---|---|---|
| Estrutura padrão do produto acabado | `engineering.standard_boms` (ENG-03) | Quantidade fixa, um nível, com revisão e liberação (`Draft`/`Released`/`Superseded`) |
| BOM da OS | `engineering.boms` (ENG-02) | Rascunho, liberação com `engineering.approve`, revisão; nasce vazia, copiada de outra OS ou da estrutura padrão. **Nunca nasce sozinha** |
| Trava de fabricação | `EngineeringBomGate` | A OS não passa da primeira etapa sem BOM liberada |
| Roteiro com checklist | `engineering.routing_templates` (ENG-01) | Checklist por etapa em jsonb, copiado para a OS |
| Orçamento com composição de custo | `commercial.quote_items` e `quote_item_costs` | Custo pela ficha (`IItemPricing`), preço pela política (ADR 0055) |
| Termos com campos | `TermsMarkup` (COM-10a) | Texto com `{campo}` de lista fechada, congelado na aprovação |
| Ficha de custo multinível | `pricing.cost_sheets` | Até 5 níveis, lê a estrutura padrão sem copiar |
| Falta de material vira compra | `ShortageRecomposer` | Solicitação de compra automática com origem `BomShortage` |

### 1.3 Lacunas (conferidas no código em 02/12/2026)

1. **Não há quantidade por fórmula nem linha condicional.** A estrutura padrão só guarda número fixo.
2. **Não há tabela técnica no sistema.** Motor, polia, cabo, guia e porta são escolhidos na planilha.
3. **Não há avaliador de expressões** em nenhum módulo. Toda fórmula do código é C# fixo.
4. **O orçamento não tem dado técnico estruturado.** A especificação é texto livre do orçamento inteiro, não do item; nada dela é lido por outro módulo.
5. **Não há atributo técnico nem campo personalizado no item.**
6. **Não há marcação fabricado × comprado no item.** A origem vive só na categoria, e a falta de um fabricado vira solicitação de compra.
7. **A estrutura padrão só existe para Produto acabado** e a BOM da OS é de um nível: o conjunto fabricado (estrutura da cabine, suportes de guia) não tem estrutura própria nem OS gerada.
8. **O contrato não gera checklist.**
9. **O produto vendido é escolhido antes do cálculo.** Na planilha, a motorização é resultado (potência necessária → menor motor que atende). No ERP, o vendedor precisa escolher "Elevador 10 HP" antes de saber.

### 1.4 O que a planilha faz que o plano precisa preservar

- **Entradas opcionais com sugestão.** Velocidade, tiragem, guia e peso da cabine vazios usam o valor sugerido; preenchidos, vencem.
- **"Mínimo" e "com margem".** Pé-direito, poço e última altura só ficam certos na visita técnica. A planilha aplica uma margem de variação (10%) em cabos, guias e fiação.
- **Três respostas que não são número:** "Consultar" (fora da linha, por exemplo acima de 30 paradas), "Definir" (célula da tabela ainda sem valor, como a polia de 20 HP) e "Fora da linha padrão".
- **Verificação técnica:** polia ≥ 40 × diâmetro do cabo mostra "OK" ou "Revisar".
- **Valores marcados "a definir"** pela área técnica (freio e amortecedor por velocidade, peso da cabine, polia montada na máquina). São constantes editáveis, não regras fixas.
- **O aviso de responsabilidade:** "referência de mercado e normas, para validação do engenheiro responsável. Não substitui projeto nem ART."

---

## 2. Conceito recomendado

### 2.1 Em uma frase

A Engenharia cadastra uma vez um **configurador** (perguntas, dados técnicos, cálculos e regras de material, montados com regras prontas), revisa e libera; a cada obra, alguém responde às perguntas e o sistema calcula o **memorial de cálculo** (produto, especificação e lista de materiais) como sugestão, que o responsável técnico valida e que alimenta, sem redigitar, o orçamento, o contrato, a BOM da OS e o checklist de Qualidade.

### 2.2 Princípios

1. **Sugestão, nunca decisão.** O resultado do motor é sempre "Sugestão a validar". Só vira base da BOM depois de validado por uma pessoa com `configurator.approve`, e a BOM continua precisando da liberação que já existe (ENG-02). O motor nunca libera BOM, nunca reserva estoque e nunca gera compra.
2. **Responsável registrado.** Toda validação grava quem, quando, a revisão do configurador usada, as entradas, o resultado e o hash do que foi validado. A validação pede 2FA no ato.
3. **Configuração, não código.** Regras, tabelas, limites e textos vêm do configurador cadastrado pelo tenant. O produto entrega os tipos de regra e um exemplo genérico fictício. Nenhum nome de produto, norma ou valor de um cliente entra no código nem no seed.
4. **Sem execução de código.** As fórmulas são uma linguagem declarativa fechada: lista fixa de funções, sem laço, sem acesso a dados fora do configurador, com limites de tamanho e de custo, e sempre terminam (ADR 0059 e `03-linguagem-de-formulas.md`).
5. **Determinístico e explicável.** As mesmas entradas na mesma revisão do configurador dão sempre o mesmo resultado, e cada linha mostra de onde veio (fórmula, valores e tabela consultada).
6. **Ajuste manual é permitido e fica marcado.** O engenheiro pode trocar, incluir ou excluir linha da sugestão, com motivo. O sistema sugere; quem decide é ele.
7. **Módulo próprio, desligado por padrão.** O configurador é o módulo `configurator` ("Configurador de produto"), fora de todos os perfis de negócio e liberado por tenant, por exceção manual, quando o produto do cliente varia a ponto de precisar dele. Fábrica de produto padronizado segue com a estrutura padrão e a BOM de hoje, sem ver o configurador no menu, na busca nem na ajuda. Com o módulo desligado, a Engenharia, o orçamento e a BOM são exatamente os de hoje (teste de regressão do perfil `factory`).
8. **Regra pronta antes de fórmula.** A pessoa escolhe um tipo de regra em português claro e preenche os campos. A fórmula livre existe, mas é o modo avançado, para a exceção.
9. **O que foi aplicado é o que vale.** O orçamento guarda a revisão e o hash do memorial que aplicou; a trava de envio e de aprovação exige que sejam os do memorial validado vigente.

### 2.3 Nomes na interface

Vocabulário fechado na revisão independente (`05-revisao.md` §4), para não colidir com a área "Configurações" e com os "Parâmetros" que o sistema já tem. No código, nos contratos e nas tabelas os nomes em inglês não mudam (`configuration`, `constants`).

| Conceito | Nome na tela | Observação |
|---|---|---|
| Modelo de cálculo de uma família de produto | **Configurador** | Módulo "Configurador de produto", aba "Configuradores" |
| Pergunta ao usuário | **Pergunta** | Número, opção de lista ou sim/não |
| Valor técnico editável (rendimento, folga, perda) | **Constante técnica** | Tem selo "A validar" até alguém conferir |
| Tabela de seleção | **Tabela técnica** | Exata (colunas "Procurar por") ou por faixa. Constantes e tabelas ficam na aba **Dados técnicos** |
| Valor calculado | **Cálculo** | Percurso, carga, potência |
| Linha da lista com item, quantidade e condição | **Regra de material** | "Qual item", "Quanto" e "Quando entra" |
| Regra que bloqueia ou alerta | **Verificação** | "Polia ≥ 40 × cabo" |
| Respostas salvas para conferir | **Cenário** (Entrega 1) e **Caso de teste** (Entrega 2) | O cenário só compara; o caso de teste trava a liberação |
| Resultado para uma obra | **Memorial de cálculo** | Aba "Memoriais". Sugestão a validar, depois validado |
| Linha ou produto que o motor não resolve, para o vendedor | **"Depende da Engenharia"**, com o motivo | |
| O mesmo, para o engenheiro | **"Fora das regras"** e **"Valor não cadastrado"** | Na linguagem, os estados Consultar e A definir |
| Verificação que bloqueia, para o vendedor | **"Não pode seguir"**, com o que mudar | |

### 2.4 A cadeia

```
Configurador (revisão liberada)
   │  perguntas + dados técnicos + cálculos + regras de material + verificações + cenários
   ▼
Orçamento ─ "Configurar" ─► cálculo em memória ─ "Aplicar ao item" ─► Memorial de cálculo (sugestão)
   │   produto recomendado · especificação · lista de materiais · custo e preço sugeridos
   ▼
Engenharia valida (2FA no ato) ─► Memorial validado (quem, quando, ajustes com motivo, hash)
   ▼
Orçamento enviado e aprovado (revisão e hash aplicados = os do validado)
   ▼
Contrato (especificação e memorial vendido congelados) ─► Projeto ─► OS
   ▼
Visita técnica: medidas reais ─► nova revisão do memorial (o do contrato não muda)
   ▼
BOM da OS "Criar pelo memorial" (rascunho) ─► liberação (ENG-02, como hoje)
   ▼
Checklist de Qualidade "conforme contrato" · faltas: comprado → compra, fabricado → OS do conjunto
```

---

## 3. Benchmark (resumo; detalhe e fontes em `01-benchmark.md`)

O piso de mercado para configurador de produto em ERP industrial é: características com valores permitidos, tabela de variantes, lista de materiais "máxima" com condição por linha, quantidade por fórmula, regra de incompatibilidade, simulação antes de usar, validade por revisão e BOM do pedido ajustável depois da configuração. O melhor de mercado acrescenta explicação do resultado, teste de regressão do modelo e venda guiada.

O plano fica no piso em todos os pontos e adota do melhor de mercado três coisas que são baratas e importam para a responsabilidade técnica: **explicação por linha**, **cenários e casos de teste dentro do configurador** (a trava na liberação vem na Entrega 2) e **validação nominal do resultado**. Fica de fora, por decisão: resolvedor de restrições (constraint solver), desenho automático e venda guiada com imagem.

O benchmark achou uma lacuna no esboço original: SAP, Dynamics 365 e Datasul variam também o **roteiro** com a configuração. Entrou a história CFG-06 para o produto não nascer abaixo do piso, mesmo com o roteiro do piloto sendo fixo.

---

## 4. O configurador (o que a Engenharia cadastra)

Um configurador tem nome, código, descrição, o **aviso de responsabilidade** (texto editável, com padrão sugerido) e revisões no mesmo padrão da estrutura padrão: `Draft` → `Released` → `Superseded`, uma liberada e um rascunho por configurador, liberada nunca editada, "Revisar" cria o rascunho da próxima.

| Parte | Conteúdo | Exemplo do piloto (dado de configuração, não de código) |
|---|---|---|
| **Perguntas** | Rótulo, tipo (inteiro, decimal, opção, sim/não), unidade, obrigatória ou opcional, mínimo e máximo, opções, valor inicial, grupo, **quem responde** (Comercial ou Engenharia) e, a partir da Entrega 2, "Muda o que foi vendido" e "Conferir na Qualidade" | `paradas` inteiro ≥ 2, Comercial; `poco_m` decimal, Engenharia; `velocidade` opcional |
| **Constantes técnicas** | Rótulo, valor, unidade, observação, situação (**A validar** / **Validado** por quem e quando) | `rendimento_redutor` 0,65; `folga_cabo_m` 8; `perda_cabo_pct` 5 |
| **Tabelas técnicas** | Colunas tipadas (número, texto, item), tipo **Exata** (colunas "Procurar por") ou **Faixa** (coluna "até", ordenada); célula pode ficar vazia ("Valor não cadastrado") | Motores (faixa por potência), Portas (tipo × vão), Guias (faixa por carga), Velocidade (faixa por paradas) |
| **Cálculos** | Rótulo, tipo de regra, unidade, casas decimais, se aparece na especificação | Percurso: (paradas − 1) × pé-direito |
| **Produto** | Regra que resulta no item acabado do memorial | Item do elevador pela linha do motor |
| **Regras de material** | Grupo, "Qual item", "Quanto", "Quando entra", unidade, perda %, observação | Portas de pavimento: item pela tabela Portas, 1 por parada |
| **Verificações** | Regra lógica, gravidade (**Bloqueia** / **Alerta**), mensagem | Bloqueia: a polia é pelo menos 40 vezes o cabo |
| **Cenários** (Entrega 1) e **casos de teste** (Entrega 2) | Nome, respostas e, opcionalmente, a lista esperada | As combinações do gabarito |

A "chave" de cada pergunta, constante e cálculo (o nome usado nas fórmulas) é sugerida do rótulo e só aparece na fórmula livre.

### 4.1 Regras prontas

Toda regra de material e todo cálculo nascem de um **tipo de regra** escolhido numa lista. Cada tipo é um formulário curto; por baixo, ele gera uma fórmula da linguagem (que a pessoa pode ver em "Ver a fórmula", e só edita se trocar para "Fórmula livre"). Os tipos vêm com o produto e servem a qualquer fábrica; o conteúdo técnico (itens, medidas, tabelas) é sempre do tenant.

| Regra pronta | O que a pessoa preenche | Exemplo |
|---|---|---|
| **Quantidade fixa** | Quantidade | 1 quadro de comando por produto |
| **Uma por…** (multiplicar por) | A pergunta ou o cálculo e o multiplicador | 1 porta de pavimento por parada; 2 tirantes por cabo |
| **Conta simples** | Somar, subtrair, multiplicar ou dividir até 3 valores, com um par de parênteses opcional | Percurso: (paradas − 1) × pé-direito |
| **Comprimento com folga** | Medida, folga, multiplicador e margem (em %) | Cabo: (percurso + 8 m) × nº de cabos, com 10% de margem |
| **Peças por comprimento** | Comprimento, tamanho da peça, quantas linhas e peças extras | Barras de guia de 5 m em 2 linhas |
| **Área** | Largura, altura, quantidade e perda (em %) | Chapa, vidro, MDF, lona |
| **Fixo mais proporcional** | Valor fixo, fator e a medida | Lastro: peso da cabine + 0,5 × carga |
| **O maior / o menor entre** | Dois ou mais valores | Polia: a do motor ou a mínima do cabo |
| **Escolher pela faixa** | A tabela e o valor comparado | Motor pela potência; guia pela carga |
| **Escolher pela combinação** | A tabela e as perguntas que formam o "Procurar por" | Porta por tipo × vão × acabamento |
| **Valor conforme a condição** | Até 3 condições, cada uma com o seu valor, e o "senão" | Tiragem 2 se gearless e até 8 paradas; senão 1 |
| **Usar o informado ou o sugerido** | A pergunta opcional e o valor sugerido | Velocidade digitada ou a da faixa de paradas |
| **Fórmula livre** (avançado) | A expressão | Potência necessária |

A regra de material é montada em três blocos, cada um com as suas opções prontas:

- **Qual item:** um item fixo, "Escolher pela faixa", "Escolher pela combinação" ou **"Item conforme a condição"** (um item ou outro).
- **Quanto:** qualquer tipo numérico da tabela acima.
- **Quando entra:** sempre, ou até 3 condições com "e" ou "ou" (barreira eletrônica só com porta automática).

As verificações têm os seus tipos prontos: **"A é pelo menos N vezes B"**, **"Valor dentro da faixa"** e **"Combinação não permitida"**.

**Cobertura no piloto**, conferida fórmula a fórmula na planilha (`05-revisao.md` §3.2):

| Tipo | Cálculos do piloto |
|---|---|
| Conta simples | Percurso; velocidade do cabo na polia; linha de guia; clipes; cabos de comando |
| Uma por… | Carga nominal; total de cabo; guias de cabine e de contrapeso; suportes; itens por parada; cabo do regulador |
| Escolher pela faixa | Faixa de paradas; velocidade sugerida; motor; guia pela carga |
| Escolher pela combinação | Nº de cabos, bitola e polia pelo motor; códigos de máquina, quadro, polia e cabo; portas; código da guia |
| Usar o informado ou o sugerido | Velocidade, tiragem, peso da cabine e guia adotados; margem |
| Valor conforme a condição | Rendimento; tiragem sugerida; elevador pesado; bitola e polia do pesado; quantidade de amortecedores; operador e barreira |
| Item conforme a condição | Freio; amortecedor; operador de porta; cabine pelo acabamento |
| Comprimento com folga | Cada cabo de tração; chicote de poço |
| Peças por comprimento | Barras de guia; suportes por linha |
| Fixo mais proporcional | Peso estimado da cabine; pedras do contrapeso |
| **Fórmula livre** | **Potência necessária; guia sugerida do elevador pesado** |

Das 43 linhas de material, todas se montam com os blocos prontos. Meta registrada na CFG-01c: **no máximo 3 fórmulas livres no configurador do piloto**; se o cadastro real passar disso, falta um tipo.

### 4.2 Liberar, simular e levar de um ambiente a outro

**Liberar** uma revisão exige, na Entrega 1: nenhuma regra com erro, nenhum ciclo entre cálculos, todo item referido ativo no Estoque, a regra do Produto e ao menos uma regra de material, e o **2FA no ato**. Na Entrega 2 entra a trava: **todos os casos de teste passando**. O rascunho pode ser salvo com regra em erro (fica marcada "Com erro"). Constante técnica "A validar" não impede a liberação, mas a tela avisa e todo memorial calculado com ela carrega o selo "Usa valor a validar"; "Marcar como validado" já existe na Entrega 1.

**Simular** roda o rascunho salvo (ou a liberada) com respostas digitadas, sem gravar memorial, e mostra cálculos, lista, verificações e o "Por quê?" de cada linha. Na Entrega 1 já dá para **salvar as respostas como cenário** e **colar a lista esperada** para ver a diferença linha a linha.

**Exportar e importar** o configurador em um arquivo (JSON com esquema validado) está na Entrega 1: serve para a carga inicial pela tela, sem script no banco, e para levar o configurador de um ambiente a outro. O produto traz **um exemplo genérico importável** ("Portão sob medida", fictício), oferecido no vazio da lista como "Começar por um exemplo". Exportar exige `configurator.approve` e 2FA recente, porque o arquivo é segredo industrial do tenant.

---

## 5. O memorial de cálculo (o resultado para uma obra)

### 5.1 Ciclo de vida

**Calcular não grava.** Os passos de responder e ver o resultado, no orçamento e no Simular, calculam em memória. O memorial é gravado e numerado em "Aplicar ao item" (ou em "Salvar memorial", na tela do módulo).

| Estado | Significado | Quem muda |
|---|---|---|
| `Suggested` | Gravado. Sempre com o selo "Sugestão a validar" | Quem aplica ou salva |
| `Validated` | Conferido pelo responsável técnico; guarda quem, quando, os ajustes e o hash do que foi validado | `configurator.approve`, com 2FA no ato |
| `Superseded` | Substituído por uma revisão mais nova do mesmo memorial | Sistema |
| `Cancelled` | Descartado (orçamento perdido, item removido) | Sistema ou usuário |

- **Raiz estável.** O memorial tem uma raiz (`root_id`) e o número `CFG-AAAA-NNNN`, que valem para todas as revisões. Orçamento e projeto apontam para a raiz.
- **Recalcular** (mudou uma resposta) volta a "Sugestão a validar" e apaga a validação anterior, que fica no histórico. Recalcular usa sempre a revisão liberada vigente do configurador.
- **Validado nunca é editado:** "Revisar memorial" cria a revisão seguinte, com as respostas copiadas.
- **Regras desatualizadas.** Memorial em sugestão calculado com uma revisão do configurador já substituída mostra o chip "Regras desatualizadas" e pede recálculo antes de validar.
- **Revisão do orçamento herda o memorial:** a nova revisão do orçamento aponta para a mesma raiz, e memorial validado continua validado se as respostas não mudaram. Só "Copiar orçamento" clona o memorial como novo, em sugestão.
- **Memorial de origem orçamento só muda com o orçamento em rascunho.**

### 5.2 O que o resultado traz

- **Produto recomendado** (o item acabado) ou "Depende da Engenharia".
- **Especificação**: perguntas e cálculos marcados para aparecer, com rótulo, valor e unidade. Resposta de Engenharia que ficou no valor inicial ganha o chip **"Estimado"**.
- **Lista de materiais**: item, quantidade, unidade, perda %, grupo e o **"Por quê?"** (fórmula, valores usados, linha da tabela), que só sai do servidor para quem tem `configurator.view`.
- **Verificações**: aprovadas, alertas e bloqueios.
- **Pendências**: linhas "Fora das regras" ou com "Valor não cadastrado", que o engenheiro resolve com ajuste manual antes de validar.
- **Rastro**: revisão do configurador, versão do motor, entradas, hash do resultado e, depois da validação, hash do que foi validado.

### 5.3 Validar e ajustar

Na validação, o engenheiro pode trocar o item, mudar a quantidade, incluir ou excluir linha, e **definir o produto** quando o motor não resolveu. Cada ajuste pede motivo (até 200 caracteres) e fica marcado "Ajuste manual" no memorial, na BOM e na auditoria. Recalcular descarta os ajustes, com aviso antes.

- **Bloqueio continua bloqueando:** verificação que bloqueia e pendência impedem validar; alerta não. Não há "validar mesmo assim": quem decide a exceção muda a regra ou ajusta a linha, com motivo (D-29).
- **À prova de corrida:** todo ajuste de linha sobe a versão do memorial; validar envia a versão lida; grava-se o `validated_hash` (entradas, linhas finais, ajustes e hash da definição), também na auditoria.
- **Estimativas à vista:** a confirmação de validar e o PDF dizem "3 medidas ainda são estimativas: …".
- **Registro profissional** vem do cadastro do usuário, gravado por quem administra usuários, e é copiado na validação; não é digitado no ato (D-13).
- **Declaração:** "Declaro que conferi este memorial. Ele não substitui o projeto nem a ART."
- O teto de 200 linhas da BOM é avisado já na validação.

### 5.4 Depois do contrato: a visita técnica

O snapshot do contrato guarda a raiz, a revisão e o hash do memorial vendido. Quando a visita técnica traz as medidas reais, a Engenharia cria uma **revisão do memorial** do projeto. Já na Entrega 1, a aba BOM compara o memorial validado vigente com o vendido e avisa quando diferem, e mudar resposta marcada "muda o que foi vendido" depois da aprovação exige `configurator.approve` e fica marcado. Na Entrega 2 (CFG-04b) entra o aviso de que a mudança pede aditivo (COM-07); o contrato nunca é alterado sozinho. Mudança só em pergunta de Engenharia (poço, última altura) segue sem aditivo, e a diferença de custo aparece no orçado × realizado do projeto.

### 5.5 Quando a validação é exigida

Regra do tenant, parâmetro do Comercial `quotes.configuration_gate`: **antes de enviar o orçamento** (padrão), **antes de aprovar** ou **só antes da BOM**. O padrão evita que o cliente receba preço calculado sobre sugestão. Tenant que afrouxar ganha o aviso no diálogo de envio e a linha "Preço sujeito à validação técnica" junto ao preço no PDF (D-05).

A trava confere o que foi aplicado: a revisão e o hash gravados no item do orçamento têm de ser os do memorial **validado vigente**. Se a Engenharia ajustou depois, o item mostra "O memorial mudou depois de aplicado", com "Atualizar o item" (confirmação de custo e preço). Na aprovação a comparação é refeita. Produto "Depende da Engenharia" impede enviar e aprovar em qualquer opção. Item com memorial e módulo não liberado conta como **não validado**. Em qualquer opção, a BOM da OS só nasce de memorial validado.

---

## 6. Como cada documento consome

| Documento | O que muda | História |
|---|---|---|
| **Orçamento** | Item ganha "Configurar". O memorial preenche o produto, a descrição, a composição de material (custo vivo de cada linha, pela mesma avaliação da ficha) e o preço sugerido pela política, sempre com confirmação. O item guarda a raiz do memorial, a revisão e o hash aplicados | CFG-03b |
| **PDF do orçamento e do contrato** | Bloco próprio "Especificação técnica" por item, montado do memorial, com o aviso de responsabilidade. Não é campo dos termos: o `TermsMarkup` só aceita texto de uma linha e lista fixa de campos | CFG-03d |
| **Contrato** | O snapshot `v1` ganha `configuration` (raiz, revisão, hash e especificação), aditivo e ausente sem memorial | CFG-03d |
| **Projeto e OS** | O item do projeto leva a raiz do memorial; o Comercial informa o projeto e o item ao Configurador na aprovação; o evento `ProjectItemCreated` ganha `ConfigurationId` opcional (padrão nulo, ADR 0023 §7) | CFG-04a |
| **BOM da OS** | Ação principal "Criar pelo memorial" quando há um validado; nasce em rascunho, com "Do memorial CFG-…, rev. N" e as linhas ajustadas marcadas. Liberação igual à de hoje | CFG-04a |
| **Checklist de Qualidade** | A etapa de qualidade da OS ganha os itens "conforme contrato", gerados dos campos da especificação marcados para conferência | CFG-04c |
| **Compras e PCP** | O item ganha "Como é suprido" (Comprado / Fabricado). Falta de comprado segue para a solicitação de compra; falta de fabricado vira sugestão "Gerar OS do conjunto" | CFG-05a, 05b |
| **Ficha de custo** | Sem mudança. O custo do memorial usa a mesma avaliação (`IItemPricing`), sem gravar ficha | CFG-03b |

---

## 7. Permissões e segurança (resumo; detalhe em `05-revisao.md` §6 e §7)

- **Módulo novo `configurator`** no `ModuleCatalog` (área Fábrica), **fora de todos os perfis** (`BusinessProfileCatalog`) e nunca em `plan_modules`, liberado por exceção manual no tenant (ADR 0046), como o `conecta` já é. As três camadas valem: módulo não liberado responde 403 `module_not_released` e fica oculto; grupo sem o módulo não vê nada dele.
- **Ações:** `view` (ver configuradores e memoriais, com o "Por quê?"), `create` e `edit` (rascunho do configurador), `approve` (liberar revisão, **validar memorial**, exportar), `delete` (descartar rascunho) e a específica `configurator.configure` (responder às perguntas e calcular, sem mexer nas regras: é a do vendedor; segregação de função, ADR 0003).
- **2FA no ato, já na Entrega 1** (`RequireRecentTwoFactor`, 15 min) em **liberar revisão** e **validar memorial**, e também em exportar. O 2FA do login não basta: a regra só roda no login, e quem recebe a permissão com a sessão aberta validaria sem nunca ter feito 2FA. Entra no adendo da ADR 0008 pela ADR 0059.
- **"Por quê?" só com `configurator.view`.** Quem tem só `configure` vê produto, especificação, problemas e preço. A explicação, os cálculos intermediários e as constantes não saem do servidor.
- **Lista de materiais só com `quotes.view_cost`** no painel do vendedor, recolhida. Sem a permissão, o vendedor não vê itens nem quantidades: variando uma resposta, a diferença de preço isolaria o custo de cada material (D-09).
- **Módulo desligado fecha, não abre.** O botão "Configurar", a ação "Criar pelo memorial" e o bloco de especificação só existem com o módulo liberado. Os contratos de leitura respondem vazio; os de escrita recusam; item com memorial e módulo desligado conta como não validado.
- **Motor:** sem `eval`, sem reflexão, sem acesso a banco, arquivo, rede, relógio ou tipos .NET; gerador que monta a árvore em vez de concatenar texto; limites de tamanho, profundidade e passos; semáforo de cálculos por tenant e global; teto de 500 ms; decimal em todo cálculo; entradas desconhecidas recusadas.
- **Importação:** só JSON com esquema validado e limites, sem leitura de planilha no servidor. A árvore nunca é aceita do arquivo nem do cliente.
- **IDOR:** memorial só é lido pelo orçamento, projeto ou OS a que pertence, e por quem tem `configurator.view`. O Configurador confere a origem em vez de confiar no id que o chamador passa.
- **Textos que saem do sistema:** "Copiar a lista" neutraliza célula que começa com `=`, `+`, `-` ou `@`; rótulos, mensagens e opções escapados em tela e PDF.

---

## 8. O que muda para o tenant piloto

O módulo `configurator` é liberado no tenant por exceção manual e entra nos grupos que vão usar. Nada acontece até a Engenharia liberar o primeiro configurador. O configurador do piloto entra por **importação de arquivo pela tela**, já na Entrega 1, preparado fora do repositório, e é conferido e completado na tela com as regras prontas.

| Aba da planilha | Vira |
|---|---|
| Tabela técnica → Parâmetros | Constantes técnicas (22 valores), os "(a definir)" com selo "A validar" |
| Tabela técnica → Faixas de velocidade, Motores, Portas, Guias | 4 tabelas técnicas |
| Tabela técnica → Matrizes de potência e de motor | Não são cadastradas: são o próprio cálculo, vistas no simulador |
| Regras por obra → entradas (azul) | 15 perguntas, com "quem responde" |
| Regras por obra → cálculos | Cerca de 47 cálculos, dos quais 2 em fórmula livre |
| Regras por obra → lista à direita | 43 regras de material |
| "Polia ≥ 40 × cabo?" | Verificação que bloqueia |
| Estruturas padrão dos 3 modelos | Continuam valendo para a ficha de custo; a BOM da obra passa a vir do memorial |
| Orçamento e contrato → especificação | Bloco de especificação do PDF, gerado do memorial |

Critério para aposentar a planilha (já na Entrega 1): as combinações do gabarito conferem como cenários no "Simular" do configurador liberado (na Entrega 2 elas viram casos de teste que travam a liberação), e uma ou duas obras reais rodam com o sistema e a planilha em paralelo dando a mesma lista. Quem decide que bateu é a área técnica do tenant. O gabarito completo fica fora do repositório enquanto ele for público (D-28).

---

## 9. Duas entregas e o fatiamento em histórias

Decisão do PO em 02/12/2026: **duas entregas**. A primeira entrega o uso com regras prontas e já aposenta a planilha; a segunda completa o plano. A primeira é construída sobre a base da segunda, para a segunda só acrescentar. A revisão independente moveu para a Entrega 1 o 2FA no ato, a importação com o exemplo, os cenários no Simular e "Pedir validação" (`05-revisao.md` §2).

Os tamanhos são P (até 2 dias), M (3 a 5) e G (6 a 10). Os critérios de aceite ficam em `docs/stories/CFG-*.md`.

### 9.1 Entrega 1: configurar com regras prontas (aposenta a planilha)

| ID | História | Tam. | Depende de |
|---|---|---|---|
| **CFG-01a** | Módulo `configurator` desligável (catálogo, três camadas, oculto por padrão) e motor: analisador, tipos, funções, limites, normalização numérica e explicação (biblioteca sem tela, com a suíte de testes da linguagem) | G | — |
| **CFG-01c** | Geradores das regras prontas: cada tipo monta a árvore e imprime a fórmula; `rule_kind_version` | M | CFG-01a |
| **CFG-01b** | Configurador: cadastro, perguntas e dados técnicos (constantes, com "Marcar como validado", e tabelas), com revisão e liberação com 2FA no ato | G | CFG-01a |
| **CFG-02a** | Cálculos, produto, regras de material e verificações **por regras prontas**, com criar no lugar e a fórmula livre em campo simples (texto e mensagem de erro) | G | CFG-01b, CFG-01c |
| **CFG-02b** | Simular, com "Por quê?" em cada linha, cenários salvos e "Colar a lista esperada" | M | CFG-02a |
| **CFG-02e** | Exportar e importar o configurador (JSON com esquema validado) e o exemplo genérico "Começar por um exemplo" | M | CFG-02a |
| **CFG-03a** | Memorial de cálculo: gravar, validar com 2FA no ato e responsável registrado, ajuste manual com motivo, "Definir produto"; lista "A validar" com o filtro "Pedidas" | G | CFG-02b |
| **CFG-03b** | "Configurar" no item do orçamento: calcular sem gravar, aplicar ao item, composição de custo, preço, "Pedir validação", herança na revisão do orçamento e a trava de envio e aprovação | G | CFG-03a |
| **CFG-03d** | Especificação no PDF do orçamento e do contrato e memorial vendido no snapshot do contrato | M | CFG-03b |
| **CFG-04a** | BOM da OS em rascunho pelo memorial validado, com a comparação entre o validado vigente e o vendido | M | CFG-03b |
| **CFG-E1** | Fechamento da Entrega 1: E2E do fluxo principal, rodada completa do CI e roteiro de implantação (importação do configurador do piloto e conferência do gabarito nos cenários do Simular) | P | todas acima |

Estimativa: **6 a 8 semanas**. A cadeia é quase linear (01a → 01b e 01c → 02a → 02b → 03a → 03b → 04a), então o paralelismo ajuda pouco; correm em paralelo a 01b com a 01c, a 02e com a 02b e a 03d com a 04a.

### 9.2 Entrega 2: o plano completo

| ID | História | Tam. | Depende de |
|---|---|---|---|
| **CFG-02c** | Promover cenário a caso de teste e travar a liberação; job por tenant que roda os casos quando a versão do motor muda | M | Entrega 1 |
| **CFG-02d** | Editor avançado: fórmula livre com autocompletar e erro na posição, visão completa de "Usado em", comparar revisões | M | Entrega 1 |
| **CFG-03c** | Fila "A validar" na Minha pauta e avisos de "Pedir validação" | P | Entrega 1 |
| **CFG-04b** | Revisão do memorial depois da visita técnica e aviso de aditivo quando muda o que foi vendido | M | Entrega 1 |
| **CFG-04c** | Checklist de Qualidade "conforme contrato" gerado da especificação | P | Entrega 1 |
| **CFG-05a** | "Como é suprido" no item (Comprado / Fabricado) e falta de fabricado fora da solicitação de compra | M | — (independente do módulo) |
| **CFG-05b** | Estrutura padrão para componente fabricado e "Gerar OS dos conjuntos" a partir da BOM liberada. **Pede ADR própria antes de codar e será dividida** (D-30) | G | CFG-05a |
| **CFG-06** | Roteiro pela configuração: etapa com "quando entra" e horas padrão por fórmula (piso de mercado, pelo benchmark) | M | Entrega 1 |
| **CFG-E2** | Fechamento da Entrega 2: E2E dos fluxos novos e rodada completa do CI | P | todas acima |

Estimativa: **3 a 4 semanas**. As histórias da Entrega 2 são independentes entre si e podem ser priorizadas uma a uma, conforme o uso real da Entrega 1 mostrar o que faz falta.

### 9.3 O que a Entrega 1 já faz pensando na Entrega 2

1. **O motor é o definitivo.** As regras prontas geram fórmulas da linguagem desde o primeiro dia; a semântica da versão 1 fica congelada, e a Entrega 2 só melhora a edição.
2. **A definição do configurador é um documento** (jsonb por revisão, com `schema_version` e ids estáveis). As histórias da Entrega 2 acrescentam campos ao documento, sem migration por tabela. "Muda o que foi vendido" e "Conferir na Qualidade" já existem no documento e ficam ocultos na tela até as histórias que os usam.
3. **O memorial já tem raiz, revisão, hash do resultado e hash do validado**; o snapshot do contrato já guarda o memorial vendido.
4. **Os contratos entre módulos estão listados por inteiro** em `02-modelo-de-dados.md` §4; a Entrega 2 acrescenta métodos, não muda os existentes.
5. **Os cenários da Entrega 1 viram os casos de teste da Entrega 2**, com as mesmas respostas e listas.
6. **Nada da Entrega 1 é jogado fora:** nenhuma tela provisória. O campo simples da fórmula livre vira o editor avançado no mesmo lugar.

O que a Entrega 1 **não** tem, e como se vive sem: a liberação não trava por caso de teste (a conferência é pelos cenários do Simular, antes de liberar); "Pedir validação" é marcação com filtro, sem notificação nem Minha pauta; a medida real da visita técnica entra por revisão do memorial, sem o aviso automático de aditivo; o checklist de Qualidade segue copiado à mão; falta de fabricado segue o processo atual do PCP.

---

## 10. Riscos

| Risco | Impacto | Mitigação |
|---|---|---|
| O resultado ser lido como projeto de engenharia | Alto (responsabilidade técnica) | Chip permanente "Sugestão a validar", aviso completo em três atos (liberar, validar e PDF), validação nominal com 2FA no ato, BOM sempre liberada por pessoa |
| Preço prometido sobre sugestão não validada | Alto | Trava padrão antes de enviar; o item guarda revisão e hash aplicados; chip "Estimado" e linha "Preço sujeito à validação técnica" quando o tenant afrouxa |
| Regra errada no configurador se espalhar por todas as obras | Alto | Cenários na Entrega 1 e casos de teste que travam a liberação na Entrega 2; liberação com 2FA; revisão liberada imutável; cada memorial guarda a revisão usada |
| Fórmula cara ou uso abusivo derrubar a VPS compartilhada | Médio | Linguagem que sempre termina, limites de nós e de passos, semáforo por tenant e global, teto de 500 ms, limite de taxa em simular, calcular e salvar |
| Diferença de arredondamento entre o motor (decimal) e a planilha (ponto flutuante) | Médio | Normalização a 12 casas antes de teto, piso e comparação; arredondamento meio para longe do zero; gabarito a 4 casas, com casos nas bordas |
| Valores "a definir" entrarem em obra real | Médio | Selo "A validar" na constante e em todo memorial que a usa; "Marcar como validado" já na Entrega 1; pendências na validação |
| Montar o primeiro configurador ser trabalhoso | Médio | Regras prontas cobrindo quase todo o piloto, exemplo importável, importação do configurador do piloto, roteiro de montagem na tela, criar no lugar |
| A motorização virar resultado muda o orçamento ("produto escolhido depois") | Médio | O vendedor pode começar pelo configurador ou pelo item; a troca do produto recomendado é explícita, confirmada e diz a consequência |
| Dado técnico do piloto num repositório público | Médio | Gabarito completo fora do repositório; nada do piloto em código, seed ou teste |
| Escopo maior que a estimativa original | Médio | Duas entregas; a Entrega 1 (6 a 8 semanas) já tira a digitação dupla da lista e aposenta a planilha; as histórias da Entrega 2 são priorizadas uma a uma |

---

## 11. Decisões pedidas ao PO

As perguntas estão em [duvidas.md](duvidas.md), cada uma com a premissa adotada para o plano seguir. As que mudam o desenho:

1. Qual planilha é o alvo e de onde vêm as obras reais do gabarito (D-01, D-02).
2. Validação da Engenharia exigida **antes de enviar o orçamento** como padrão (D-05).
3. Vendedor configura com a ação `configurator.configure` e só vê a lista de materiais com `quotes.view_cost` (D-07, D-09).
4. A motorização como resultado do cálculo, e não escolha do vendedor (D-08).
5. Registro profissional vindo do cadastro do usuário (D-13).
6. A divisão das duas entregas depois da revisão e a estimativa de 6 a 8 mais 3 a 4 semanas (D-18, D-22).
7. O vocabulário de tela: "Memorial de cálculo", "Constante técnica" e os demais (D-26).
8. Importação e exemplo genérico na Entrega 1 (D-27) e o gabarito fora do repositório público (D-28).
9. Bloqueio sem "validar mesmo assim" (D-29) e a CFG-05b com ADR própria (D-30).
