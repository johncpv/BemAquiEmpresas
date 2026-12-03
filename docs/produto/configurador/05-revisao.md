# Configurador de produto: revisão independente antes de codar

Parte do [plano do configurador](00-plano.md). Revisão de 02/12/2026, feita por três revisores independentes (segurança de aplicação, UX e arquitetura), que leram os documentos e as 18 histórias e conferiram no código, sem acesso às conclusões de quem escreveu o plano. Este documento consolida os achados e registra **o que foi decidido para cada um**. Onde ele e um documento anterior divergirem, vale este; os documentos e as histórias foram ajustados em seguida (Change Log de cada história, versão 0.2).

O PO autorizou seguir sem consulta a cada passo (02/12/2026). As decisões abaixo marcadas **[PO]** mudam escopo, nome de tela ou regra de negócio e foram tomadas pela opção mais segura; estão listadas em `duvidas.md` para ele confirmar ou desfazer.

## 1. Resumo

| Revisão | Achados altos | Médios | Baixos |
|---|---|---|---|
| Segurança | 3 | 9 | 4 |
| UX | 7 | 8 | 2 |
| Arquitetura | 4 | 11 | 2 |

Nenhum achado derruba o desenho. Os três revisores confirmaram o que sustenta o plano: motor próprio e fechado, módulo próprio fora dos perfis com dependência de mão única, custo calculado fora do Configurador e BOM sempre em rascunho. O que muda de verdade:

1. **A Entrega 1 fica maior e mais segura.** Voltam para ela o 2FA no ato, a importação com um exemplo pronto, os cenários salvos no Simular e "Pedir validação". A estimativa passa de 3 a 4 semanas para **6 a 8**.
2. **Mais regras prontas.** Entram quatro tipos, e com eles só 2 dos cerca de 47 cálculos do piloto precisam de fórmula livre.
3. **A definição do configurador vira um documento** (jsonb por revisão), e não doze tabelas.
4. **A configuração ganha identidade estável**, e o orçamento passa a guardar exatamente o que foi aplicado e validado.
5. **O gabarito sai do repositório**, que hoje é público.

## 2. Decisões que mudam o escopo das entregas

| # | Decisão | Origem | Onde entra |
|---|---|---|---|
| E-1 | **2FA recente no ato** (`RequireRecentTwoFactor`) em liberar revisão e em validar passa para a **Entrega 1**. O "2FA do login" não é garantia: a regra só roda no login, e quem recebe a permissão com a sessão aberta valida sem nunca ter feito 2FA | Segurança 2 | CFG-01b (liberar), CFG-03a (validar). A CFG-03c fica com a fila na Minha pauta e os avisos |
| E-2 | **Importar e exportar** passa para a **Entrega 1**, e o produto traz **um exemplo genérico importável** ("Portão sob medida", fictício, o mesmo dos testes), oferecido no vazio da lista como "Começar por um exemplo". Cadastrar o piloto à mão (15 perguntas, 22 constantes, cerca de 47 cálculos e 43 regras) não é "um dia de trabalho" **[PO]** | UX 2 | CFG-02e vai para a Entrega 1. Exportar exige `configurator.approve` e 2FA recente (Segurança 14) |
| E-3 | **Cenários no Simular** na Entrega 1: "Salvar estas respostas" (cenário nomeado) e "Colar a lista esperada" para ver a diferença linha a linha. A **trava** de liberação por caso de teste continua na Entrega 2 | UX 4 | CFG-02b. A CFG-02c passa a "promover cenário a caso de teste e travar a liberação" |
| E-4 | **"Marcar como validado"** de constante técnica na Entrega 1, para o selo "Usa valor a validar" não virar aviso permanente | UX 5 | CFG-01b |
| E-5 | **"Pedir validação"** na Entrega 1 como marcação com filtro "Pedidas" na lista. Notificação e Minha pauta ficam na Entrega 2 | UX 6 | CFG-03a, CFG-03b |
| E-6 | **"Definir produto"** na tela de validação, com motivo, para a saída do "Depende da Engenharia" no produto | UX 6 | CFG-03a |
| E-7 | Campos sem efeito na Entrega 1 ("Conferir na Qualidade", "Muda o que foi vendido") ficam **ocultos na tela** até as histórias que os usam; o modelo de dados continua completo | UX 14 | CFG-01b |
| E-8 | **Trava padrão: antes de enviar o orçamento** (era "antes de aprovar"), para o cliente não receber preço calculado sobre sugestão. Tenant que afrouxar ganha o aviso no diálogo de envio e a linha "Preço sujeito à validação técnica" junto ao preço no PDF **[PO]** | UX 3 | CFG-03b, D-05 |
| E-9 | **Estimativa:** Entrega 1 em 6 a 8 semanas; Entrega 2 em 3 a 4. A cadeia da Entrega 1 é quase linear, então paralelismo ajuda pouco. Duas histórias são divididas: **CFG-01a** (módulo e motor, G) + **CFG-01c** (geradores das regras prontas, M); **CFG-03b** (aplicar ao item, custo, preço e trava, G) + **CFG-03d** (especificação no PDF e no contrato, M) | Arquitetura 15 | Plano §9 |

## 3. Regras prontas

### 3.1 Quatro tipos novos e três nomes ajustados

| Tipo | Para quê | Fórmula gerada |
|---|---|---|
| **Conta simples** | Somar, subtrair, multiplicar ou dividir até 3 valores, com um par de parênteses opcional | `(a - 1) * b` |
| **Valor conforme a condição** | Escolher um valor (número, texto ou sim/não) por até 3 condições, com "senão" | `SE(E(a = "x"; b <= 8); 2; 1)` |
| **Item conforme a condição** | No bloco "Qual item": um item ou outro, por condição | `SE(v > 1; ITEM("…"); ITEM("…"))` |
| **O maior / o menor entre** | Valor mínimo garantido | `MAXIMO(a; b)` |

Nomes: "Base mais proporção" passa a **"Fixo mais proporcional"**; "Uma por…" continua, com o subtítulo "multiplicar por"; "Só entra quando" sai da lista geral e fica só como o bloco **Quando entra**. "Item fixo" é a opção trivial do bloco "Qual item" e não conta como tipo.

### 3.2 Cobertura no piloto (conferida fórmula a fórmula na planilha)

| Tipo | Cálculos do piloto |
|---|---|
| Conta simples | Percurso; velocidade do cabo na polia; linha de guia; clipes; cabos de comando |
| Uma por… | Carga nominal; total de cabo; guias de cabine e de contrapeso; suportes; itens por parada; cabo do regulador |
| Escolher pela faixa | Faixa de paradas; velocidade sugerida; motor; guia pela carga |
| Escolher pela combinação | Nº de cabos, bitola e polia pelo motor; códigos de máquina, quadro, polia e cabo; porta de cabine e de pavimento; código da guia |
| Usar o informado ou o sugerido | Velocidade, tiragem, peso da cabine e guia adotados; margem |
| Valor conforme a condição | Rendimento; tiragem sugerida; elevador pesado; bitola e polia do pesado; quantidade de amortecedores; operador e barreira |
| Item conforme a condição | Freio; amortecedor; operador de porta; cabine pelo acabamento |
| Comprimento com folga | Cada cabo de tração; chicote de poço |
| Peças por comprimento | Barras de guia; suportes por linha |
| Fixo mais proporcional | Peso estimado da cabine; pedras do contrapeso |
| **Fórmula livre** | **Potência necessária; guia sugerida do elevador pesado** |

Das 43 linhas de material, todas se montam com os blocos prontos. A meta registrada na CFG-01c é: **no máximo 3 fórmulas livres no configurador do piloto**; se o cadastro real passar disso, falta um tipo.

## 4. Vocabulário de tela **[PO]**

O sistema já tem a área "Configurações" (`/app/configuracoes`) e os "Parâmetros". O plano criava "Configurador → Configuradores | Configurações" ao lado dela. Passa a valer:

| Antes | Agora | Por quê |
|---|---|---|
| Configuração (o resultado de uma obra) | **Memorial de cálculo** (aba "Memoriais", rota `/app/configurador/memoriais`) | É o nome que o engenheiro já usa para o documento com o "por quê", assinado |
| Parâmetro técnico | **Constante técnica** | Não colide com "Parâmetros" do sistema; a tabela já é `configurator_constants` |
| Aba "Lista de materiais" do editor | **Regras de material** | O mesmo nome servia à regra e ao resultado |
| Abas "Parâmetros técnicos" e "Tabelas técnicas" | Uma aba **Dados técnicos** | Menos abas |
| Papel de coluna "Chave" | **Procurar por** | "Chave" já é o identificador da pergunta |
| "Casas" | **Casas decimais** | |
| "Consultar" e "A definir" para o vendedor | **"Depende da Engenharia"**, com o motivo | O vendedor não precisa da diferença |
| "Consultar" e "A definir" para o engenheiro | **"Fora das regras"** e **"Valor não cadastrado"** | "Consultar a Engenharia" mandava o engenheiro consultar a si mesmo |
| Bloqueio para o vendedor | **"Não pode seguir"**, com o que mudar | |

No código, nos contratos e nas tabelas os nomes em inglês não mudam (`configuration`, `constants`). As histórias foram escritas com os termos antigos; a versão 0.2 de cada uma traz esta tabela como regra de texto de tela.

Aviso de responsabilidade (UX 12): chip curto e permanente "Sugestão a validar", que vira "Validado por {nome}". O texto completo aparece em três atos: liberar a revisão, validar e PDF. No painel do vendedor, uma linha com "Saiba mais".

## 5. Decisões de desenho (arquitetura)

| # | Decisão | Origem |
|---|---|---|
| A-1 | **Definição como documento.** `configurator_revisions.definition` (jsonb, com `schema_version`) guarda perguntas, constantes, cálculos, regra do produto, regras de material, verificações e cenários. As **tabelas técnicas** ficam à parte (`configurator_tables`, um jsonb de linhas por tabela). Unicidade e limites conferidos no domínio. A **árvore não é persistida**: deriva-se ao carregar, com cache em memória da revisão liberada pela chave `definition_hash`. As histórias da Entrega 2 deixam de precisar de migration por tabela | Arquitetura 4 |
| A-2 | **Identidade lógica.** Cada pergunta, constante, cálculo, regra e verificação tem um `id` estável dentro do documento, preservado em "Revisar". A linha do memorial guarda a **lista** de regras de origem (`rule_ids`), porque duas regras podem somar numa linha | Arquitetura 5 |
| A-3 | **Auditoria por resumo.** Cada gravação do rascunho grava na auditoria o hash anterior, o novo e o resumo do que mudou (quantas perguntas, regras e linhas de tabela), e não o antes e o depois inteiros. Salvar tem limite de taxa e corpo de até 2 MB | Arquitetura 14, Segurança 11 |
| A-4 | **Memorial com raiz estável.** `configurations.root_id` identifica o memorial em todas as revisões. Orçamento e projeto guardam `configuration_root_id` e, à parte, a **revisão aplicada** e o `result_hash` aplicado. A revisão exata vendida fica no snapshot do contrato. Entra `project_item_id` no memorial, informado pelo Comercial na aprovação, por contrato, na mesma transação | Arquitetura 2 |
| A-5 | **Calcular não grava.** Os passos 1 e 2 do painel do orçamento e o Simular calculam em memória. O memorial é gravado e numerado em "Aplicar ao item" (ou em "Salvar memorial", na tela do módulo). Linha só é auditada em ajuste manual e na validação | Arquitetura 10 |
| A-6 | **Revisão do orçamento herda o memorial.** A nova revisão do orçamento aponta para o mesmo `root_id`; memorial validado continua validado se as respostas não mudaram. Só "Copiar orçamento" clona o memorial como novo, em sugestão | Arquitetura 1 |
| A-7 | **O que foi aplicado é o que vale.** O item do orçamento guarda revisão e `result_hash` aplicados. A trava (enviar ou aprovar) exige que sejam os do memorial **validado vigente**; se a Engenharia ajustou depois, o item mostra "O memorial mudou depois de aplicado" com "Atualizar o item" (confirmação de custo e preço). Na aprovação a comparação é refeita. Memorial de origem orçamento só muda com o orçamento em rascunho | Segurança 1, Arquitetura 3 |
| A-8 | **Módulo desligado fecha, não abre.** Item com memorial e módulo não liberado conta como **não validado** na trava. Os contratos de escrita recusam (`module_not_released`); os de leitura respondem vazio. O Configurador confere a origem (`quoteItemId`) em vez de confiar no id que o chamador passa | Segurança 8 |
| A-9 | **Parâmetro da trava no Comercial**, com armazenamento próprio (texto): `quotes.configuration_gate` = `BeforeSend` (padrão) / `BeforeApprove` / `BeforeBom`. `commercial.parameters` só guarda decimal, então entra a coluna de texto ou uma chave de `tenant_settings`; a história decide conferindo o código | Arquitetura 12 |
| A-10 | **Sem campo de termos.** O valor de campo dos termos é texto de uma linha e a lista de campos é estática por documento. A especificação vira um **bloco próprio do PDF** do orçamento e do contrato, montado do memorial, fora do `TermsMarkup`. Não existe `{especificacao}` | Segurança, lista de divergências |
| A-11 | **`ConfigurationValidated` só avisa.** O consumidor do Comercial marca o item; nada de custo ou preço muda sozinho | Segurança, contradição entre documentos |
| A-12 | **Dependências de mão única.** Commercial e Engineering → `Configurator.Contracts` → `Inventory.Contracts`. A tela do memorial compõe no front o que é do orçamento, do projeto e da BOM. Na CFG-06, quem aplica as regras de roteiro é a Produção, que passa as etapas; o Configurador não referencia a Engenharia. As três listas dos testes de arquitetura (`SolutionArchitectureTests`, `PermissionRulesTests`, `EngineeringRulesTests`) são atualizadas na CFG-01a | Arquitetura 11 |
| A-13 | **CFG-05b pede adendo de ADR e é dividida.** A OS de fabricação tem `CHECK` que exige item de projeto, e o planejamento trata a OS sem ele de forma diferente (conferido depois da revisão: o `ScheduleInputBuilder` não a descarta, ela entra com sequência 0). Não é só aditivo. O mecanismo para não contar o custo duas vezes (OS do conjunto e baixa pelo custo médio) ficou como ponto em aberto bloqueante. Fica na Entrega 2, com ADR própria antes de codar | Arquitetura 13 |

## 6. Decisões do motor

| # | Decisão | Origem |
|---|---|---|
| M-1 | **Gerador monta a árvore e imprime o texto**, nunca concatena texto. Opção, texto e código de item recusam aspas e caracteres de controle. Número em formato invariável | Segurança 7 |
| M-2 | **Normalização numérica da versão 1:** antes de `ARREDONDAR_PARA_CIMA`, `ARREDONDAR_PARA_BAIXO` e de toda comparação, o valor é arredondado a 12 casas. Evita que uma divisão "exata" suba um inteiro. Semântica da versão 1 congelada; mudar sobe `engine_version` | Arquitetura 7 |
| M-3 | **Soma de regras do mesmo item:** as quantidades são convertidas para a unidade de estoque e somadas. Perda diferente entre regras do mesmo item é erro na liberação quando o item é fixo, e pendência no cálculo quando o item sai de fórmula | Arquitetura 6 |
| M-4 | **`rule_kind_version`** em cada regra pronta. Revisão liberada nunca é regerada. O `definition_hash` cobre a fórmula final, os campos do formulário, as tabelas e as constantes | Arquitetura 8 |
| M-5 | **Árvore n-ária** para somas e produtos, uma só definição de profundidade e número normalizado no hash | Segurança 13 |
| M-6 | **Limites de uso:** semáforo de cálculos simultâneos por tenant e global; `BUSCAR` cobra passos por linha lida, ou usa índice montado uma vez por revisão; prazo cooperativo por `CancellationToken` vindo da aplicação (o domínio continua sem relógio); teto de 500 ms por cálculo; limite de taxa em simular, calcular e salvar. Simular roda só rascunho **salvo** | Segurança 3 e 11 |
| M-7 | **`engine_version`:** os casos de teste dos tenants não rodam no CI (não há dado de tenant lá). Na CFG-02c entra um job por tenant, disparado no deploy, que roda os casos dos configuradores liberados e relata diferenças, sem recalcular memorial gravado | Arquitetura 9 |
| M-8 | **Varredura de APIs proibidas** no domínio do motor é teste de arquitetura novo (não existe hoje), no padrão de `CompositionRules` | Arquitetura, divergências |

## 7. Decisões de segurança e de acesso

| # | Decisão | Origem |
|---|---|---|
| S-1 | **"Por quê?" só com `configurator.view`.** Quem tem só `configure` vê produto, especificação, problemas e preço; a explicação, os cálculos intermediários e as constantes não saem do servidor | Segurança 4 |
| S-2 | **Lista de materiais só com `quotes.view_cost`** no painel do vendedor, recolhida ("Ver lista de materiais (43 itens)"). Sem a permissão, o vendedor não vê itens nem quantidades: variando uma resposta, a diferença de preço isolaria o custo de cada material **[PO]** | Segurança 12, UX 13 |
| S-3 | **Validação à prova de corrida.** Todo ajuste de linha sobe a versão do cabeçalho; validar envia a versão lida; grava-se o `validated_hash` (entradas, linhas finais, ajustes e `definition_hash`), também na auditoria | Segurança 5 |
| S-4 | **Revisão substituída.** Memorial em sugestão calculado com revisão do configurador já substituída mostra o chip "Regras desatualizadas" e pede recálculo antes de validar. Recalcular usa sempre a revisão liberada vigente | Segurança 6 |
| S-5 | **Depois do contrato.** O snapshot guarda raiz, revisão e hash do memorial vendido. A aba BOM compara o memorial validado vigente com o vendido e avisa quando diferem. Mudar resposta marcada "muda o que foi vendido" depois da aprovação exige `configurator.approve` e fica marcado, mesmo antes do aviso de aditivo da Entrega 2 | Segurança 9 |
| S-6 | **Registro profissional vem do cadastro**, não é digitado no ato: fica no perfil do usuário, gravado por quem administra usuários, e é copiado na validação. Base legal: execução de contrato e exercício regular de direito; segue a retenção dos documentos do contrato; na anonimização do usuário o memorial mantém o registro copiado **[PO, com o jurídico do tenant]** | Segurança 10 |
| S-7 | **Estimativa visível.** Resposta de Engenharia que ficou no valor inicial ganha o chip "Estimado" no memorial e na especificação; a confirmação de validar e o PDF dizem "3 medidas ainda são estimativas: …" | UX 10 |
| S-8 | **Bloqueio continua bloqueando.** "Validar mesmo assim" sobre verificação que bloqueia não entra: quem decide a exceção muda a regra ou ajusta a linha, com motivo. Registrado como dúvida para o PO **[PO]** | UX 11 |
| S-9 | Textos que saem do sistema: "Copiar a lista" neutraliza célula que começa com `=`, `+`, `-` ou `@`; rótulos, mensagens e opções escapados em tela e PDF | Segurança 14 |
| S-10 | `configurator` nunca entra em `plan_modules` nem em perfil: teste próprio | Segurança 16 |
| S-11 | CFG-05a: mudar "Como é suprido" em lote avisa o comprador de cada linha que sai da solicitação de compra | Segurança 15 |

## 8. Decisões de uso (UX) que não mudam escopo

1. **Criar no lugar.** Dentro de um campo de regra, "+ Criar cálculo / constante / pergunta" sem sair do formulário. Aviso de alterações não salvas. No conflito de gravação, o conteúdo local é mantido e a tela oferece "Ver o que mudou".
2. **Roteiro de montagem.** A faixa de saúde vira o roteiro numerado: Perguntas → Dados técnicos → Regras de material → Simular → Liberar. Cada cálculo mostra "usa: percurso, folga". A "chave" só aparece na fórmula livre.
3. **Painel do vendedor** mostra produto, especificação, problemas e preço. A troca do produto recomendado diz a consequência: "A lista e o custo continuam os do produto recomendado".
4. **Lista "A validar"** mostra só memoriais aplicados a item de orçamento ou salvos de propósito.
5. **Acessibilidade vira critério de aceite:** grade das tabelas técnicas com teclado e `role="grid"`; linha ajustada como texto ("Calculado 12 → Ajustado 14"), não só riscado; `aria-live` no resultado do cálculo; foco ao trocar de passo; contraste do valor sugerido.
6. **Celular:** o editor do configurador é só leitura abaixo de tablet. No celular funcionam o painel do vendedor e a validação.
7. O teto de 200 linhas da BOM é avisado na validação do memorial, e não só ao criar a BOM.

## 9. Gabarito fora do repositório **[PO]**

O repositório está público. O gabarito traz a lista de materiais completa do produto do tenant piloto por combinação, que o próprio plano trata como segredo industrial. `gabarito.json` e as tabelas de quantidades saíram do repositório e estão em `D:\LEVAR-PARA-O-OUTRO-PC\3-Konebras\gabarito-configurador\`. No repositório fica `gabarito.md` só com o método, a regra de comparação e a cobertura das combinações. Quando o repositório voltar a privado, o PO decide se o gabarito entra.

## 10. Contradições entre documentos, corrigidas

Carga do piloto (agora por importação, na Entrega 1); casos de teste e 2FA (E-1 e E-3); "Usado em" (na Entrega 1, como chips "usa:"; a visão completa na CFG-02d); margem sempre em %; salvar com erro (grava "Com erro", só a liberação exige zero erro); nome dos arquivos de ajuda (`configurador-*.md`); texto da declaração de validação ("Declaro que conferi este memorial. Ele não substitui o projeto nem a ART."); referências de história trocadas em `duvidas.md` e no benchmark; teste de paridade com as fórmulas do piloto (sai da suíte do produto e fica como conferência do gabarito na implantação).

## 11. O que ficou para o PO confirmar

E-2, E-8, o vocabulário da seção 4, S-2, S-6, S-8 e a seção 9, registradas em `duvidas.md` (D-05, D-09, D-13 e D-26 a D-30). **Todas confirmadas pelo PO em 02/12/2026.** A S-6 ainda pede a leitura do jurídico do tenant.

## 12. Afirmação a conferir antes de aceitar a ADR

O revisor de arquitetura não conseguiu confirmar o CVE-2026-55254 (NCalc) citado no benchmark. A decisão pelo motor próprio não depende dele, mas a referência deve ser conferida na fonte antes de a ADR 0059 sair de Proposta.
