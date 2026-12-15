# Configurador de produto: telas

Parte do [plano do configurador](00-plano.md), já com as decisões da [revisão independente](05-revisao.md) (§4, §7 e §8). Referência visual: `docs/prototipo/prototipo-erp-konebras.html`. Todas as telas seguem o padrão do produto: estados de carregando, vazio (com a ação para começar) e erro (o que houve e como resolver), cor só por token, números com `tabular-nums`, ajuda em `Ajuda/<chave>.md` no mesmo commit e `<Dica>` nos termos novos.

As telas descrevem o plano completo. O que é da **Entrega 2** (plano, seção 9.2) e não aparece na Entrega 1: casos de teste que travam a liberação, o editor avançado da fórmula livre, a visão completa de "Usado em", comparar revisões, a fila na Minha pauta e os avisos de "Pedir validação", a revisão pós-visita com aviso de aditivo, o checklist de Qualidade, "Como é suprido" e o roteiro pela configuração. Os campos "Muda o que foi vendido" e "Conferir na Qualidade" das perguntas ficam ocultos até as histórias que os usam.

## 0. Vocabulário de tela

O sistema já tem a área "Configurações" e os "Parâmetros". Por isso:

| Diz-se | Não se diz |
|---|---|
| **Memorial de cálculo** (aba "Memoriais") | Configuração |
| **Constante técnica** | Parâmetro técnico |
| Aba **Dados técnicos** (constantes e tabelas) | Abas separadas de parâmetros e de tabelas |
| Aba **Regras de material** | "Lista de materiais" para a aba do editor (o nome fica só para o resultado) |
| Coluna **Procurar por** | Chave (da tabela) |
| **Casas decimais** | Casas |
| Vendedor: **"Depende da Engenharia"**, com o motivo | Consultar, A definir |
| Engenheiro: **"Fora das regras"** e **"Valor não cadastrado"** | Consultar a Engenharia |
| Vendedor: **"Não pode seguir"**, com o que mudar | Bloqueio |

## 1. Mapa

| Tela | Rota | Quem usa | História |
|---|---|---|---|
| Configuradores (lista) | `/app/configurador/modelos` | Engenharia | CFG-01b, 02e |
| Configurador (editor, com abas) | `/app/configurador/modelos/$id` | Engenharia | CFG-01b, 02a, 02b |
| Memoriais (lista "A validar" e busca) | `/app/configurador/memoriais` | Engenharia | CFG-03a |
| Memorial de cálculo (resultado, validação) | `/app/configurador/memoriais/$id` | Engenharia | CFG-03a |
| "Configurar" no item do orçamento | painel lateral em `/app/orcamentos/$id` | Comercial | CFG-03b |
| Bloco "Especificação técnica" no PDF do orçamento e do contrato | PDF | Cliente | CFG-03d |
| Aba BOM da OS: "Criar pelo memorial" | tela da OS, aba BOM | Engenharia | CFG-04a |
| Projeto 360: especificação e revisão pós-visita | tela do projeto | Engenharia, PCP | CFG-04a, 04b |
| Item: "Como é suprido" | tela do item | Estoque | CFG-05a |

O módulo **Configurador de produto** (`configurator`) é um item próprio do menu, na área Fábrica, com duas abas: **Configuradores** e **Memoriais**. Só aparece em tenant com o módulo liberado e para grupo que o habilita; desligado, fica oculto (menu, busca e ajuda) e nenhuma das ações deste documento aparece no orçamento, na OS ou no projeto. Sem configurador cadastrado, a aba Memoriais não aparece.

**Celular e tablet.** O editor do configurador é **só leitura abaixo de tablet**; a edição é a partir do tablet. No celular funcionam o painel do vendedor no orçamento e a validação do memorial, com as tabelas em cartões a 400 px.

## 2. Configuradores (lista)

- Colunas: código, nome, situação (chip: "Rascunho", "Liberado rev. N", "Rascunho da rev. N+1"), quantidade de perguntas e de regras de material, cenários, liberado em.
- Busca por código ou nome.
- **Vazio:** "Nenhum configurador ainda. Um configurador transforma as respostas de uma obra em lista de materiais." com três ações (`configurator.create`): **"Começar por um exemplo"** (importa o exemplo genérico "Portão sob medida", para explorar e adaptar), "Novo configurador" e "Importar configurador".
- Ação por linha: abrir. Ações da tela: "Novo configurador", "Importar".

## 3. Configurador (editor)

Cabeçalho: código, nome, chip da situação, revisão, "Salvar rascunho", "Simular", "Liberar revisão" (ou "Revisar", quando só há liberada), "Exportar" (`configurator.approve`, com 2FA no ato), menu com "Descartar rascunho" e "Histórico de alterações".

**Roteiro de montagem.** A faixa fixa do topo é um roteiro numerado, e cada passo mostra a situação e leva à aba certa: **1 Perguntas → 2 Dados técnicos → 3 Regras de material → 4 Simular → 5 Liberar**. Ao lado do passo: "3 regras com erro", "2 constantes a validar", "4 cenários, 1 com diferença".

Liberada é só leitura. O rascunho é salvo inteiro, com a versão aberta. Sair com alterações não salvas avisa. No conflito de gravação (409 `concurrency_conflict`), o conteúdo local é mantido e a tela oferece "Ver o que mudou", em vez de só recarregar. O rascunho pode ser salvo com regra em erro; ela fica marcada "Com erro".

| Aba | Conteúdo |
|---|---|
| **Perguntas** | Lista ordenável por arraste, agrupada. Cada pergunta: rótulo, tipo, unidade, obrigatória, mínimo e máximo, opções, valor inicial, "Quem responde" (Comercial / Engenharia), "Aparece na especificação", texto de ajuda. "Muda o que foi vendido" e "Conferir na Qualidade" só aparecem a partir da Entrega 2 |
| **Dados técnicos** | **Constantes técnicas:** tabela editável com rótulo, valor, unidade, observação e o chip **A validar** / **Validado por {nome} em {data}**; "Marcar como validado" com `configurator.approve`, auditado; valor vazio = "Valor não cadastrado". **Tabelas técnicas:** lista de tabelas à esquerda, grade à direita; colunas com tipo e papel (**Procurar por**, Até, Valor); célula de item com busca por código ou nome; "Colar da planilha" aceita texto tabulado, mostra a prévia e os erros por célula antes de gravar; célula vazia em âmbar, com o texto "Valor não cadastrado" |
| **Cálculos** | Uma linha por cálculo: rótulo, **tipo de regra** e a frase que resume a regra ("(percurso + 8 m) × nº de cabos, com 10% de margem"), unidade, casas decimais, "Aparece na especificação" e os chips **"usa: percurso, folga do cabo"**. "Novo cálculo" abre a lista de regras prontas, com exemplo em cada uma, e depois o formulário curto do tipo escolhido. "Ver a fórmula" mostra o que foi gerado; "Fórmula livre" troca para o campo de texto, com a mensagem de erro (o editor com autocompletar é da Entrega 2) |
| **Regras de material** | Regras agrupadas (por subsistema, por exemplo). Cada regra é lida como uma frase: "**Porta de pavimento** (pela tabela Portas) · **1 por parada** · **só com porta automática**". Editar abre três blocos, cada um com as suas regras prontas: **Qual item** (um item fixo, pela faixa, pela combinação, conforme a condição), **Quanto** (fixa, uma por…, conta simples, comprimento com folga, peças por comprimento, área, fixo mais proporcional, o maior ou o menor entre, valor conforme a condição) e **Quando entra** (sempre, ou até 3 condições). Unidade, perda % e observação. Em cima, a regra do **Produto** do memorial |
| **Verificações** | Regra pronta ("A é pelo menos N vezes B", "Valor dentro da faixa", "Combinação não permitida") ou fórmula livre; "Bloqueia" ou "Alerta"; mensagem |
| **Revisões** | Revisões com quem liberou e quando. "Comparar com a anterior" é da Entrega 2 |

Os **cenários** ficam dentro do Simular (seção 4), e não numa aba.

**Criar no lugar.** Em qualquer campo de regra que pede um valor, a lista oferece o que já existe e "+ Criar cálculo", "+ Criar constante" e "+ Criar pergunta", que abrem o formulário curto sem sair da regra em edição.

**A "chave"** (o nome usado nas fórmulas) é sugerida do rótulo e só aparece na fórmula livre e em "Ver a fórmula". Depois da revisão 0 ela fica travada.

**Liberar revisão** abre a confirmação com o resumo (regras com erro, constantes a validar, itens inativos, cenários com diferença), o **aviso de responsabilidade completo**, pede o **2FA no ato** e confirma com o mesmo verbo: "Revisão 3 liberada". Próximos passos oferecidos: "Simular uma obra", "Ver memoriais que usam a revisão anterior". Na Entrega 2, caso de teste que falha impede a liberação.

## 4. Simular

Painel de duas colunas, aberto do editor. Roda o **rascunho salvo** ou a liberada; nenhum memorial é gravado.

- **Esquerda:** as perguntas, na ordem e nos grupos, com os valores iniciais preenchidos. Pergunta opcional mostra a sugestão ("Sugerido: 1,0 m/s") com contraste suficiente, não só em cinza claro.
- **Direita:** "Calcular" (ou recálculo ao mudar, com o resultado anunciado em `aria-live`). Seções: Produto, Especificação, Verificações (bloqueio e alerta com ícone e rótulo, além da cor), Lista de materiais por grupo, Pendências ("Fora das regras", "Valor não cadastrado") e "Regras que não entraram", com o motivo.
- Cada linha tem **"Por quê?"**: abre a explicação com a fórmula, os valores usados e a linha da tabela consultada.
- **Cenários:** "Salvar estas respostas" grava um cenário nomeado; a lista de cenários recarrega as respostas com um clique. **"Colar a lista esperada"** (código e quantidade, texto tabulado) mostra a diferença linha a linha: esperado, calculado, diferença. É assim que o gabarito é conferido na Entrega 1. Na Entrega 2, "Promover a caso de teste" faz o cenário travar a liberação.
- "Copiar a lista" leva código, item, quantidade e unidade para a área de transferência, neutralizando célula que começa com `=`, `+`, `-` ou `@`.
- O Simular não repete o aviso de responsabilidade: só o chip "Sugestão a validar".

## 5. "Configurar" no orçamento

No item do orçamento (ou em "Novo item"), quando existe configurador liberado: botão **"Configurar"** (`configurator.configure` e `quotes.edit`). Abre um painel lateral em três passos, com o progresso visível e o foco levado ao título a cada troca de passo. Os passos 1 e 2 **calculam sem gravar**; o memorial só nasce no passo 3.

1. **Dados da obra.** Só as perguntas de "Quem responde: Comercial", com os valores iniciais. As de Engenharia aparecem recolhidas em "Dados da visita técnica (opcional agora)", com o aviso "Sem esses dados, o cálculo usa os valores iniciais, que ficam marcados como estimados".
2. **Resultado.** Chip **"Sugestão a validar"** e uma linha: "Calculado pelas regras da empresa, para validação da Engenharia. Saiba mais" (abre o aviso completo). O vendedor vê:
   - **Produto recomendado.** Trocar o produto pede confirmação e diz a consequência: "A lista e o custo continuam os do produto recomendado".
   - **Especificação**, com o chip **"Estimado"** nas respostas que ficaram no valor inicial.
   - **Problemas**, em dois estados: **"Não pode seguir"** (verificação que bloqueia, com o que mudar) e **"Depende da Engenharia"** (com o motivo). O primeiro impede aplicar; o segundo permite, com o item marcado.
   - **Preço sugerido.**
   - **"Ver lista de materiais (43 itens)"**, recolhida, **só com `quotes.view_cost`**. Sem a permissão, nem itens nem quantidades aparecem.
   - O vendedor **não** vê "Por quê?", cálculos intermediários nem constantes; isso é de quem tem `configurator.view`.
3. **Aplicar ao item.** Mostra o antes e o depois do item: produto, descrição, composição de material e preço sugerido pela política; preço digitado à mão é preservado, com a opção de trocar. Confirmação com o verbo "Aplicar ao item". Efeito de preço sempre confirmado, nunca automático. Aqui o memorial é gravado e numerado.

Depois de aplicado, o item mostra o chip do memorial (**Sugestão a validar** / **Validado por {nome}** / **Depende da Engenharia** / **Regras desatualizadas**), o número (`CFG-2026-0012 rev. 0`) e as ações "Ver memorial", "Reconfigurar" (só com o orçamento em rascunho) e **"Pedir validação"**, que marca o memorial como pedido e o põe no filtro "Pedidas" da Engenharia (a notificação é da Entrega 2).

Se a Engenharia ajustou o memorial depois de aplicado, o item mostra **"O memorial mudou depois de aplicado"** com "Atualizar o item" (confirmação de custo e preço). Em orçamento já enviado, a ação é "Criar revisão do orçamento", e a revisão herda o memorial validado.

A trava do tenant (padrão: antes de enviar) aparece onde o usuário esbarra nela: em "Enviar" ou em "Aprovar", o diálogo diz "O item 1 tem memorial ainda não validado pela Engenharia" e oferece "Pedir validação". Se o tenant afrouxou a trava, o diálogo de envio avisa "Preço calculado sobre sugestão ainda não validada".

**PDF.** O orçamento e o contrato ganham o bloco "Especificação técnica" por item, montado do memorial (não é campo dos termos), com o chip de situação, a linha das estimativas ("3 medidas ainda são estimativas: …") e o **aviso de responsabilidade completo** no rodapé do bloco. Com a trava afrouxada e memorial não validado, o preço leva a linha "Preço sujeito à validação técnica".

## 6. Memoriais (lista da Engenharia)

- Filtros de situação: **A validar** (padrão), **Pedidas**, Validados, Todos. Colunas: número, produto, cliente e orçamento ou projeto, pedido por, há quanto tempo, chips "Com pendência", "Usa valor a validar", "Não pode seguir", "Regras desatualizadas".
- A lista só mostra memoriais **aplicados a item de orçamento ou salvos de propósito**; cálculo que o vendedor abandonou não gera memorial.
- Na Entrega 2, entra na "Minha pauta" (DSH-04) de quem tem `configurator.approve`.
- **Vazio:** "Nada a validar. Os memoriais aplicados nos orçamentos aparecem aqui."

## 7. Memorial de cálculo (resultado e validação)

Cabeçalho: número e revisão, chip da situação, configurador e revisão usados, origem (link para o orçamento ou projeto, composto no front), quem calculou e quando.

- **Respostas:** todas as perguntas, com "Estimado" nas que ficaram no valor inicial; a Engenharia completa as dela e recalcula. Recalcular usa a revisão liberada vigente do configurador e descarta os ajustes, com aviso antes.
- **Produto.** Quando o motor não resolveu ("Fora das regras"), **"Definir produto"**, com motivo.
- **Especificação e cálculos**, com "Por quê?".
- **Verificações.** Bloqueio e alerta com ícone e rótulo, além da cor.
- **Lista de materiais:** por grupo, com "Por quê?" e "Ajustar" em cada linha (trocar item, mudar quantidade, excluir) e "Incluir linha". Todo ajuste pede motivo. Linha ajustada mostra o texto **"Calculado 12 → Ajustado 14"**, e não só o valor riscado.
- **Pendências:** o que impede a validação ("Fora das regras", "Valor não cadastrado", "Não pode seguir"), cada uma com o atalho para resolver. O aviso do teto de 200 linhas da BOM aparece aqui.
- **Histórico:** revisões, validações anteriores e auditoria.

**"Validar memorial"** (`configurator.approve`, **2FA no ato**): a confirmação mostra o resumo dos ajustes manuais, a linha "3 medidas ainda são estimativas: …", o registro profissional de quem valida (vem do cadastro do usuário; não é digitado aqui), o campo de observação, o aviso de responsabilidade completo e a declaração **"Declaro que conferi este memorial. Ele não substitui o projeto nem a ART."** Confirma com "Memorial validado". Próximos passos: "Voltar ao orçamento", "Criar a BOM da OS" (quando já há OS).

Bloqueio e pendência impedem validar; alerta não. Não existe "validar mesmo assim": a exceção é mudar a regra ou ajustar a linha, com motivo. Memorial com "Regras desatualizadas" pede recálculo antes de validar. Se alguém ajustou uma linha depois de a tela ser aberta, validar recusa e mostra o que mudou.

Validado é só leitura, com **"Revisar memorial"**.

## 8. BOM da OS e projeto

- **Aba BOM da OS, sem BOM:** ação principal "Criar pelo memorial CFG-… (rev. N)" quando o item do projeto tem memorial validado. As outras ações (vazia, copiar de outra OS, estrutura padrão) continuam. Sem memorial validado, a aba é a de hoje.
- **BOM em rascunho:** faixa "Criada do memorial CFG-…, rev. N"; linhas vindas de ajuste manual com o chip "Ajuste manual" e o motivo. Se o memorial ganhou revisão validada mais nova: "Há uma revisão mais nova do memorial" com "Comparar" e "Atualizar o rascunho".
- **Vendido × vigente:** quando o memorial validado vigente difere do que está no contrato, a aba avisa "O memorial mudou depois do contrato" e lista as respostas que mudaram.
- **Projeto 360:** bloco "Especificação" com o memorial vigente e "Revisar depois da visita técnica". Na Entrega 2, revisão que muda o que foi vendido mostra "Esta mudança altera o que foi vendido" com "Criar aditivo".
- **Etapa de Qualidade da OS (Entrega 2):** itens do checklist com a origem "Conforme contrato", gerados da especificação ("Paradas: 6", "Porta de pavimento: automática central, 800 mm, inox").

## 9. Aviso de responsabilidade, ajuda e termos

**Aviso de responsabilidade.** O chip curto e permanente **"Sugestão a validar"** (que vira **"Validado por {nome}"**) aparece em toda tela com resultado do motor. O **texto completo** do aviso do configurador aparece só em três atos: liberar a revisão, validar o memorial e o PDF. No painel do vendedor, uma linha com "Saiba mais".

**Ajuda nova:** `configurador-modelos.md`, `configurador-modelo.md` (uma por aba do editor), `configurador-memoriais.md`, `configurador-memorial.md`; atualização de `comercial-orcamento-itens.md`, `producao-os-bom.md` e, na Entrega 2, da ajuda do item. A ajuda do editor traz as regras prontas com exemplos e, para o modo avançado, a referência da linguagem.

`<Dica>` em: configurador, pergunta, constante técnica, tabela técnica (exata e por faixa), "Procurar por", cálculo, regra de material, "Quando entra", verificação, cenário, memorial de cálculo, "sugestão a validar", "estimado", "Depende da Engenharia", "Fora das regras", "Valor não cadastrado", ajuste manual.

## 10. Acessibilidade (vira critério de aceite nas histórias)

1. Grade das tabelas técnicas com `role="grid"` e teclado: setas, Enter, Tab e colar.
2. Nenhum estado depende só de cor: bloqueio, alerta, pendência, estimado e ajuste manual têm ícone e rótulo.
3. Linha ajustada como texto ("Calculado 12 → Ajustado 14").
4. `aria-live` em "Calculando…" e no resultado do cálculo.
5. Foco no título ao trocar de passo no painel do orçamento e ao abrir a confirmação de validar.
6. Contraste do valor sugerido e do "Estimado" dentro do mínimo.

## 11. O que a revisão de UX decidiu sobre os pontos em aberto

1. **Abas:** não fundir "Cálculos", "Regras de material" e "Verificações". Juntar constantes e tabelas em "Dados técnicos" e levar os cenários para dentro do Simular.
2. **Celular:** editor só leitura abaixo de tablet.
3. **Lista de materiais para o vendedor:** recolhida e só com `quotes.view_cost` (D-09).
4. **Aviso de responsabilidade:** chip permanente e texto completo em três atos.
5. **Estados de atenção:** dois para o vendedor ("Não pode seguir", "Depende da Engenharia") e os nomes próprios para o engenheiro ("Fora das regras", "Valor não cadastrado"), todos com ícone e rótulo.
