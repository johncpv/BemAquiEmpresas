# UX-02b — Cadastro rápido: unidade, conta, centro de custo, conta bancária, cargo, local e centro de trabalho

| Campo | Valor |
|---|---|
| ID | UX-02b (continuação da UX-02a, em `UX-02-cadastro-rapido.md`) |
| Título | "+ Nova …" ao lado do campo também para os 7 cadastros que já têm painel próprio |
| Tamanho | P |
| Status | **Done (30/11/2026)** |
| Requisitos | Backlog "Pós-go-live: melhorias" (UX-02, primeira leva) · UX-02a (componente, registro e padrão) · FND-09d CA 2, 7 e 21 · ADR 0003 |
| Dependências | UX-02a (Done, em produção), CAD-02a, CAD-03, CAD-04a, CAD-05a, CAD-05b (Done) |
| Decisão do PO | Painel lateral sobre a tela, componente único (a mesma da UX-02a) |

## User story
Como **quem lança um título, cadastra um item, um funcionário, um bem ou registra um recebimento**, quero **criar a unidade, a conta, o centro de custo, a conta bancária, o cargo, o local ou o centro de trabalho que falta sem sair da tela**, para **não perder o que já digitei**.

## Critérios de aceite
1. **Botão ao lado do campo.** **Dado** um campo de escolha de um dos 7 cadastros, numa das telas da tabela "Telas", **quando** a tela abre, **então** aparece "+ Nova unidade", "+ Nova conta", "+ Novo centro de custo", "+ Nova conta bancária", "+ Novo cargo", "+ Novo local" ou "+ Novo centro" à direita do rótulo.
2. **Painel lateral, mesmo formulário.** **Quando** clico, **então** abre o mesmo painel da tela de cadastro (mesmos campos, mesma validação local e do servidor, mesma sugestão de código), sem as ações de registro existente (inativar, excluir, histórico). O foco vai para o primeiro campo.
3. **Seleciona e volta.** **Quando** salvo, **então** o painel fecha, a lista do campo é atualizada, o novo fica selecionado e o resto do formulário de baixo continua como estava. O que a escolha puxa é aplicado como numa escolha manual (cargo → jornada e salário de referência; centro do bem → local sugerido).
4. **Escolha que não serve ao campo.** **Dado** que o registro criado não serve ao campo (ex.: conta de despesa criada em "Conta de receita", conta sintética, caixa numa forma que não é Dinheiro), **então** ele fica cadastrado, não é selecionado e aparece o aviso dizendo o motivo, sem fechar o formulário de baixo. O painel já vem com o tipo certo (conta de receita no título a receber, de despesa no título a pagar, caixa quando a forma é Dinheiro).
5. **Permissão (camadas 1 a 3).** Sem `inventory.create` (unidade, local), `finance.create` (conta, centro de custo, conta bancária), `hr.create` (cargo) ou `production.create` (centro de trabalho), ou com o módulo não liberado, o botão não aparece. **[Segurança]** O `POST` de cada cadastro continua exigindo a mesma permissão; 403 aparece no painel, sem fechar.
6. **Teclado.** Enter num campo de texto do painel salva (pendência da UX-02a), sem disparar o formulário de baixo; "Voltar", Esc e clique fora passam pela guarda de alteração ("Há alterações não salvas").
7. **Estados.** Carregando enquanto o painel busca o que precisa (lista de contas, de centros, a sugestão de código), erro com "Tentar de novo" e o erro do servidor no topo do painel.
8. **Nada muda para quem não usa.** Nas telas de cadastro (Unidades, Plano de contas, Centros de custo, Contas e caixas, Cargos, Locais, Centros de trabalho), os painéis continuam com o mesmo comportamento depois de salvar (o cargo novo continua aberto para a faixa salarial; os outros fecham e a lista atualiza). Nos formulários ligados, quem não clica no botão escolhe e salva exatamente como antes.
9. **Ajuda** das telas onde o botão aparece atualizada.

## Telas
| Cadastro | Permissão | Onde aparece |
|---|---|---|
| Unidade | `inventory.create` | Novo item e aba Dados do item ("Unidade de estoque"), inclusive no painel de item novo da UX-02a |
| Conta do plano de contas | `finance.create` | Novo título a receber ("Conta de receita", tipo Receita); Novo título a pagar ("Conta", tipo Despesa) |
| Centro de custo | `finance.create` | Novo título a receber; Novo título a pagar |
| Conta bancária | `finance.create` | Forma de pagamento → "Conta de destino" (Formas de pagamento e o painel de forma nova da UX-02a) |
| Cargo | `hr.create` | Novo funcionário |
| Local de estoque | `inventory.create` | Registrar recebimento (o "Local" de cada linha) |
| Centro de trabalho | `production.create` | Painel do cargo ("Centro de trabalho padrão"); Novo bem e aba Dados do bem (Patrimônio, enquanto o lugar não está travado pela movimentação) |

## Tarefas
- [x] Os 7 painéis aceitam `onCreated?(criado)` e `defaultName?` (o padrão da UX-02a). Com `onCreated`, a criação chama só ele (o painel de origem fecha); sem ele, tudo igual (CA 8).
- [x] `saveOnEnter` (Enter salva) nos 7 painéis e no da categoria; "Voltar" pela guarda (`Dialog.Close`); foco no primeiro campo.
- [x] Registro: 7 entradas em `QUICK_KINDS` e os corpos em `pages/quick-create/bodies/`.
- [x] Ligar nas telas da tabela, com a checagem do CA 4.
- [x] Vitest: abrir, salvar e selecionar; tipo que não serve; Enter salva sem submeter o formulário de baixo; regressão do CA 8.
- [x] Ajuda das telas tocadas.

## Dev Notes
- Segue o "Como ligar um cadastro novo" da UX-02a. Estes 7 já são `SidePanel` próprios: basta o `onCreated` e o nome sugerido.
- **Sem back novo.** `CreateUnit` e `CreateLocation` (`inventory.create`), `CreateAccount`, `CreateCostCenter` e `CreateBankAccount` (`finance.create`), `CreatePosition` (`hr.create`) e `CreateWorkCenter` (`production.create`) já existem, devolvem o registro criado e passam pela varredura `EndpointAuthorizationTests`.
- Listas a atualizar: `/api/v1/inventory/units`, `/api/v1/finance/chart-of-accounts`, `/api/v1/finance/cost-centers`, `/api/v1/finance/bank-accounts`, `/api/v1/hr/positions`, `/api/v1/inventory/locations` (e o `goods-receipts/defaults` do recebimento pelo `refresh`), `/api/v1/production/work-centers`, `/api/v1/hr/positions/work-centers`, `/api/v1/assets/choices/work-centers`.

## Revisão (antes de codar, 30/11/2026)

### Arquitetura
- Sem rota, migration ou permissão nova; só front. Reaproveita o registro e o `useQuickCreate` da UX-02a.
- Os painéis ganham `onCreated` em vez de mudar a assinatura do `onSaved`: as telas de cadastro não mudam (CA 8) e o painel do cargo, que fica aberto depois de criar na tela de Cargos, fecha no cadastro rápido.
- `saveOnEnter` em arquivo próprio (`components/form/save-on-enter.ts`), aplicado no `fieldset` dos campos e não no painel inteiro: campos de outras seções (faixa salarial do cargo, turnos) não disparam o salvar errado. Ele chama `stopPropagation`, porque o painel fica num portal dentro do formulário de baixo e o evento do React sobe pela árvore de componentes.
- Listas que vêm de outro endpoint (o recebimento traz os locais nos `defaults`) atualizam pelo `refresh` do `useQuickCreate`, sem remontar o formulário (a `key` é a versão do pedido, que não muda).

### Segurança
- O botão é só apresentação (`useCan`). A permissão é conferida no `POST` de cada cadastro (camadas 1 a 3); 403 aparece no painel.
- **Criar dentro do fluxo de outro módulo:** o cargo dentro do RH, o centro de trabalho dentro do cargo e do Patrimônio, a conta bancária dentro de Formas de pagamento. Em todos, a permissão exigida é a do módulo dono do cadastro (`production.create` para o centro, mesmo aberto do Patrimônio), nunca a da tela de origem.
- **IDOR:** o registro criado volta da API do tenant resolvido pelo host; o campo só recebe o `id` que a própria API devolveu, e o `POST` do formulário de baixo confere o vínculo no servidor como antes (conta inexistente ou de outro tenant: 400/404).
- **Validação igual:** o painel é o mesmo componente da tela de cadastro, não uma cópia; a validação local e a do servidor são as mesmas. A conta bancária mostra saldo inicial e dados bancários só para quem tem `finance.create` (o botão não aparece sem ela).
- **Efeito financeiro, fiscal ou de estoque:** nenhum dos cadastros movimenta nada sozinho. O saldo inicial da conta bancária é o mesmo da tela de Contas e caixas. Não há cadastro rápido em diálogo de confirmação com efeito (baixa, pagamento, ajuste de estoque, devolução), como decidido na UX-02a.

### UX
- Estados: o corpo carrega o que o painel precisa (contas, centros, encargos do cargo) com Skeleton e erro com "Tentar de novo" (padrão do `QuickCategory`).
- Celular: `SidePanel` em tela cheia abaixo de `sm`; botões do rodapé quebram linha; o "+ Novo …" fica no rótulo, sem empurrar o campo.
- Próximo passo: o criado já fica escolhido e puxa o que a escolha manual puxaria; o painel já vem com o tipo certo (conta de receita/despesa, caixa para Dinheiro) e o termo vira o nome.
- Ajuda: um parágrafo em cada tela tocada, no mesmo texto da UX-02a.

### Benchmark (piso de mercado)
Fonte: ajuda pública e uso conhecido dos produtos até 2026; não conferido numa conta ativa nesta revisão.
- **Omie:** "+" ao lado de categoria (plano de contas), departamento (centro de custo) e conta corrente nos lançamentos; unidade e local de estoque só pelo cadastro.
- **Conta Azul:** "+ Nova categoria" e "+ Novo centro de custo" no lançamento, em gaveta lateral; conta financeira só pelo cadastro.
- **Bling:** unidade e depósito pelo cadastro do produto e das configurações; não cria no recebimento.
- **Piso adotado:** conta, centro de custo e conta bancária criados no lançamento, selecionados ao salvar. **Acima do piso:** unidade, local, cargo e centro de trabalho também sem sair da tela, com o mesmo formulário (código sugerido, guarda de alteração) e o aviso quando o criado não serve ao campo.

## Fora de escopo
- Cadastro rápido em diálogos com efeito (baixa, pagamento da OP, ajuste e devolução de estoque, emissão de boleto) e no PDV.
- Edição de título existente (aba Dados), despesa recorrente, regras de aprovação e conciliação: entram quando houver pedido (o padrão está pronto).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 30/11/2026 | 0.1 | Story escrita a partir da divisão da UX-02 (Draft) | Claude (dev) |
| 30/11/2026 | 0.2 | Revisão de arquitetura, segurança (permissão do módulo dono, IDOR, validação igual), UX (estados, ajuda, celular, próximo passo) e benchmark; telas definidas; Ready | Claude (dev) |
| 30/11/2026 | 1.0 | UX-02b implementada. Verificações: Vitest de quick-create, finance, hr, inventory, purchasing, assets, production e components/form (61 arquivos, 308 testes; o novo `quick-create-ux02b.test.tsx` com 5: unidade com Enter salvando sem submeter o formulário de baixo, conta já com o tipo Receita pelo mesmo painel do Plano de contas, nenhum dos 7 botões sem a ação de criar, e a regressão do CA 8 nas telas Locais e Cargos); `rtk proxy pnpm lint`, `tsc -b` e `pnpm build` limpos. Sem back, sem migration, sem permissão nova, sem mudança de contrato (OpenAPI não regenerado); sem E2E (por feature) | Claude (dev) |

### Desvios e decisões (registrados na implementação, sem o PO)
- **Story criada nesta entrega:** não havia `UX-02b-*.md`; a UX-02b estava descrita só na divisão da `UX-02-cadastro-rapido.md`. O arquivo foi criado com a revisão e as telas.
- **Telas escolhidas (opção mais segura):** só formulários de cadastro ou de documento ainda não gravado; nenhum diálogo com efeito financeiro ou de estoque (baixa, pagamento, ajuste, devolução, boleto) e nada no PDV, como na UX-02a. Edição de título existente, despesa recorrente, regras de aprovação e conciliação ficam para quando houver pedido.
- **`onCreated` em vez de mudar o `onSaved`:** as telas de cadastro ficam iguais. Na tela Cargos, o cargo novo continua aberto depois de salvar; no cadastro rápido ele fecha e fica escolhido (a faixa salarial fica para a tela de Cargos).
- **Para todos os usuários dos 8 painéis (não só no cadastro rápido):** Enter num campo de texto salva, "Voltar" passa pela guarda de alteração e o foco vai para o primeiro campo. É a pendência registrada na UX-02a (painel da categoria) e o comportamento da FND-09d CA 21; quem não altera nada fecha direto, como antes (coberto no teste de regressão).
- **Conta que não serve ao campo (CA 4):** fica cadastrada e não é escolhida; o aviso usa a faixa de erro (`notifyError`), que não some sozinha, porque não há tom de alerta nas mensagens (ADR 0021).
- **Recebimento:** um botão "+ Novo local" por linha, com nome acessível "Novo local para {código do item}"; o local novo vai só para a linha que pediu.
- **Novo funcionário sem nenhum cargo:** o aviso vazio também oferece "+ Novo cargo"; o criado volta escolhido pelo `?cargo=` (o mesmo caminho do atalho do painel do cargo).
- **Centro de trabalho no Patrimônio:** exige `production.create` (permissão do módulo dono), mesmo aberto do Novo bem; some quando o lugar do bem está travado pela movimentação.
- **Testes:** os corpos lazy são importados num `beforeAll` (também no teste da UX-02a): com a máquina carregada, a primeira importação do cliente gerado passava dos 5 s do teste.
