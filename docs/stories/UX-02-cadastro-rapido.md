# UX-02 — Cadastro rápido no próprio formulário

| Campo | Valor |
|---|---|
| ID | UX-02 (dividida em UX-02a e UX-02b) |
| Título | "+ Novo …" ao lado do campo de escolha abre o cadastro num painel lateral; ao salvar, o item novo já fica selecionado e nada do formulário de baixo se perde |
| Tamanho | M (UX-02a) + P (UX-02b) |
| Status | **UX-02a: Done (29/11/2026)** · UX-02b: Draft |
| Requisitos | Backlog "Pós-go-live: melhorias" (UX-02) · FND-09d CA 2, 7 e 21 (SidePanel, Combobox com "Criar", guarda de alteração) · ADR 0044 (FormGrid) · ADR 0003 (permissões `modulo.acao`) |
| Dependências | FND-09d, CAD-01a, CAD-02a, CAD-05b, PAG-01, PRC-00 (Done) |
| Decisão do PO | Painel lateral sobre a tela, componente único |

## User story
Como **quem preenche um orçamento, um pedido de compra ou um título**, quero **cadastrar o cliente, o fornecedor, o item ou a condição que falta sem sair da tela**, para **não perder o que já digitei nem abrir outra aba só para voltar e procurar de novo**.

## Divisão (registrada na revisão)
A primeira leva do backlog tem 12 cadastros e cada um aparece em várias telas. Inteira, passa de M. Divisão:
- **UX-02a (esta entrega):** o componente único, o padrão documentado e os 5 cadastros mais usados — **cliente/fornecedor, item, condição de pagamento, forma de pagamento e categoria de item** —, ligados nas telas onde eles são escolhidos (lista em "Telas").
- **UX-02b (próxima):** unidade, conta do plano de contas, centro de custo, conta bancária, cargo, local de estoque e centro de trabalho. Todos já têm painel de cadastro (`UnitsPage`, `AccountPanel`, `CostCenterPanel`, `BankAccountPanel`, `PositionPanel`, `LocationPanel`, `WorkCenterPanel`): basta o `onSaved(criado)` e uma entrada no registro (ver Dev Notes, "Como ligar um cadastro novo").

## Critérios de aceite (UX-02a)
1. **Botão ao lado do campo.** **Dado** um campo de escolha de um cadastro da leva, **quando** a tela abre, **então** aparece "+ Novo cliente", "+ Novo fornecedor", "+ Novo item", "+ Nova condição", "+ Nova forma" ou "+ Nova categoria" à direita do rótulo do campo. Nos seletores com busca (Combobox), o fim da lista também oferece "Cadastrar … '{termo}'" com o termo digitado.
2. **Painel lateral.** **Quando** clico, **então** o cadastro abre num painel à direita (tela cheia a 400 px), com o mesmo formulário e a mesma validação da tela de cadastro; o termo digitado na busca vem como nome (propositivo).
3. **Seleciona e volta.** **Quando** salvo, **então** o painel fecha, a lista do campo é atualizada, o item novo fica selecionado e todo o resto do formulário de baixo continua como estava (nada é recarregado nem navegado).
4. **Permissão (camadas 1 a 3).** **Dado** um usuário sem a ação de criar do módulo do cadastro (`parties.create`, `inventory.create`, `finance.create`) ou com o módulo não liberado, **então** o botão e a opção "Cadastrar" não aparecem. **[Segurança]** O servidor continua conferindo: o `POST` de criação de cada cadastro exige a mesma permissão (403 se faltar), e o erro aparece no painel sem fechar.
5. **Teclado e foco.** **Quando** o painel abre, **então** o foco vai para o primeiro campo, fica preso no painel (`role="dialog"`, `aria-modal`), Tab circula só dentro dele e, ao fechar, volta para o botão de origem. Enter no formulário salva.
6. **Esc com alteração.** **Dado** algo digitado no painel, **quando** aperto Esc, clico fora ou em "Voltar", **então** pergunta "Há alterações não salvas" com "Voltar", "Descartar" e "Salvar"; sem alteração, fecha direto.
7. **Estados.** O painel mostra carregando (enquanto o formulário busca o que precisa), erro com "Tentar de novo" e o erro do servidor no topo do formulário, sem fechar.
8. **Duplicidade do terceiro.** **Dado** um CPF/CNPJ já cadastrado, **quando** saio do campo, **então** o aviso de duplicidade oferece "Usar este cadastro" (seleciona o existente e fecha), "Adicionar papel …" (adiciona e seleciona) ou "Restaurar cadastro", em vez de criar um segundo.
9. **Padrão documentado** para as próximas telas (Dev Notes e `docs/02-arquitetura.md` não mudam: o padrão fica na story e no comentário do componente).
10. **Ajuda** das telas onde o botão aparece atualizada.

## Telas (UX-02a)
| Cadastro | Permissão | Onde aparece |
|---|---|---|
| Cliente | `parties.create` | Novo título a receber; Novo orçamento (diálogo) |
| Fornecedor | `parties.create` | Novo título a pagar; Pedido de compra |
| Item | `inventory.create` | Pedido de compra (linha, "Cadastrar item '…'"); Orçamento → Itens ("Item cadastrado") |
| Condição de pagamento | `finance.create` | Novo título a receber; Novo título a pagar; Pedido de compra |
| Forma de pagamento | `finance.create` | Configurações → Parâmetros → Pedidos de venda (forma do boleto, já com o tipo "Boleto com Pix") |
| Categoria de item | `inventory.create` | Novo item e aba Dados do item (inclusive dentro do painel de item novo) |

## Tarefas
- [x] `SidePanel`: foco inicial no primeiro campo (`initialFocus="first-field"`).
- [x] `Field`: espaço `action` à direita do rótulo.
- [x] `components/form/quick-create.tsx` (`QuickCreateButton`, `QuickFormPanel`: o painel com o formulário embutido) e `components/form/use-embedded-form.ts` (o contrato `EmbeddedForm` e `useEmbeddedForm`).
- [x] `pages/quick-create/`: registro dos cadastros (`registry.ts`, `QUICK_KINDS`), `use-quick-create.tsx` (`useQuickCreate`), `QuickCreate.tsx` (`<QuickCreate>`) e os corpos em `bodies/`.
- [x] Refatorar para reaproveitar sem duplicar: `NewPartyForm` (sai do `NewPartyPage`), `NewItemForm` exportado, `PaymentTermForm` e `PaymentMethodForm` com `embedded`, `CategoryPanel` com `onSaved(criada)` e nome sugerido.
- [x] Ligar nas telas da tabela.
- [x] Vitest do componente: abrir, salvar e selecionar, permissão, Esc com alteração.
- [x] Ajuda das telas tocadas.

## Dev Notes

### Como ligar um cadastro novo (o padrão para as próximas telas)
1. **O formulário de cadastro é um só.** Ele aceita `embedded?: EmbeddedForm` (`components/form/use-embedded-form.ts`). Com `embedded`, o formulário: não monta o `UnsavedChangesGuard` (quem guarda é o painel), não mostra as próprias ações, usa `embedded.formId` como `id` do `<form>` e chama `useEmbeddedForm(embedded, dirty, save)`, que informa ao painel se há alteração e qual é o `save` (para o "Salvar" da guarda). A página de cadastro continua usando o mesmo componente sem `embedded`.
   - Cadastro que já é um `SidePanel` próprio (categoria, e na UX-02b unidade, conta, centro de custo, conta bancária, cargo, local, centro de trabalho): basta o `onSaved(criado)` devolver o registro criado e aceitar o nome sugerido.
2. **Registre o cadastro** em `pages/quick-create/registry.ts` (`QUICK_KINDS`), com o corpo em `pages/quick-create/bodies/`: permissão de criar (`modulo.create`), rótulos ("+ Novo …", "Cadastrar … '{termo}'"), as listas a invalidar e o corpo (carregado com `lazy`, para não pesar no pacote da tela que usa).
3. **Na tela que escolhe**, use:
   - botão ao lado do rótulo: `<Field label="Fornecedor" action={<QuickCreate kind="supplier" onCreated={(o) => …} />}>`;
   - na busca do Combobox (ou botão e busca juntos, com um painel só): `const quick = useQuickCreate('item', onCreated)` (`use-quick-create.tsx`), `action={quick.button}` no Field e `onCreate={quick.onCreate} createLabel={quick.createLabel}`, com `{quick.panel}` em algum lugar da tela.
   - `onCreated` recebe `{ id, label, hint?, raw }` depois que as listas foram atualizadas: preencha o campo como se o usuário tivesse escolhido (inclusive o que a escolha puxa, como a condição padrão).
4. O botão some sozinho sem a permissão (`useCan`). Não escreva teste de acesso por tela: o servidor já confere no `POST` (varredura `EndpointAuthorizationTests`).

### Decisões técnicas
- **Sem back novo.** Todos os `POST` de criação já existem e exigem a ação de criar do módulo (`CreateParty` `parties.create`; `CreateItem` e `CreateItemCategory` `inventory.create`; `CreatePaymentTerm` e `CreatePaymentMethod` `finance.create`).
- **Painel sobre painel/diálogo.** O cadastro rápido pode abrir de dentro de um diálogo (Novo orçamento) ou de outro painel (categoria dentro do item novo): é outro `Dialog` do Radix, que empilha, prende o foco no de cima e o Esc fecha só ele.
- **Nada navega.** O formulário embutido nunca chama `navigate`; o formulário de baixo continua montado com o estado dele.

## Revisão (antes de codar)

### UX
- Foco no primeiro campo ao abrir (o padrão do Radix seria o "Fechar"), preso no painel e devolvido ao botão de origem ao fechar.
- Esc, clique fora e "Voltar" passam pela guarda de alteração do `SidePanel` (Voltar / Descartar / Salvar). O "Salvar" da guarda usa o mesmo `save` do formulário: se a validação falhar, o painel fica aberto com os erros.
- 400 px: o `SidePanel` já é tela cheia abaixo de `sm`; os formulários usam a `FormGrid` por contêiner (ADR 0044), que cai para 1 coluna no painel.
- Acessibilidade: `Dialog` do Radix (`role="dialog"`, `aria-modal="true"`, título ligado). O botão "+ Novo …" tem nome acessível completo ("Novo fornecedor") e fica fora do `<label>`, para não entrar no nome do campo.
- Estados: carregando (Skeleton), erro com "Tentar de novo", erro do servidor no topo, sem fechar.

### Segurança
- O botão é só apresentação. A permissão é conferida no servidor em cada `POST` de criação (camadas 1 a 3 pelo `RequireModule` do grupo e `RequirePermission`). Usuário que force o painel recebe 403 e vê o erro.
- Nenhuma rota nova, nenhum dado novo exposto: o painel usa as mesmas chamadas da tela de cadastro.

### Arquitetura
- Refatoração para reaproveitar: o formulário sai da página (`NewPartyForm`, `NewItemForm`) e a página vira casca (título, navegação depois de salvar). Validação (`newPartySchema`, `draftErrors`, `problem()` das parcelas) continua num lugar só.
- O registro carrega os corpos com `lazy`, o que também evita import circular (o `ItemFields` usa o `QuickCreate` da categoria e o registro usa o `NewItemForm`).

### Benchmark (piso de mercado)
Fonte: ajuda pública e uso conhecido dos produtos até 2026; não conferido numa conta ativa nesta revisão.
- **Omie:** ícone "+" ao lado de cliente, produto, categoria e conta corrente nos pedidos e nas contas; abre o cadastro completo numa janela sobre a tela e devolve o registro selecionado.
- **Conta Azul:** na venda e no lançamento, a lista do cliente/fornecedor e da categoria termina com "+ Cadastrar"; abre uma gaveta lateral com o cadastro rápido (nome, documento, contato) e o link para o completo; ao salvar, seleciona.
- **Bling:** no pedido, contato e produto não encontrados abrem o "cadastro rápido" num modal com o que foi digitado; ao salvar, fica selecionado.
- **Piso adotado:** criar sem sair da tela, termo digitado já vira o nome, seleção automática ao salvar e lista atualizada — os três fazem. **Acima do piso:** é o mesmo formulário do cadastro (não um formulário reduzido que deixa o registro pela metade), com a checagem de duplicidade do documento e a consulta à Receita no terceiro, e a guarda de alteração não salva.

## Fora de escopo
- UX-02b (os 7 cadastros restantes).
- PDV e telas dedicadas (sem cadastro rápido: o operador do caixa não cadastra).
- Cadastro rápido de produto do Catálogo (só item de estoque nesta leva).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 29/11/2026 | 0.1 | Story escrita a partir do backlog; revisão de UX, segurança, arquitetura e benchmark; divisão em UX-02a e UX-02b | Claude (dev) |
| 29/11/2026 | 1.0 | UX-02a implementada. Verificações: Vitest das pastas tocadas (54 arquivos, 228 testes, inclusive o novo `quick-create.test.tsx` com 6: abrir, salvar e selecionar sem mexer no formulário de baixo, validação igual à do cadastro, erro 403 no painel, sem permissão sem botão, Esc com alteração e "Cadastrar '{termo}'" na busca); `rtk proxy pnpm lint`, `tsc -b` e `pnpm build` limpos. Sem back, sem migration, sem permissão nova; sem E2E (por feature) | Claude (dev) |

### Desvios e decisões (registrados na implementação)
- **Divisão (decisão do agente, opção mais segura):** UX-02a com os 5 cadastros indicados no pedido; UX-02b com os outros 7.
- **Forma de pagamento:** fora do PDV, ela só é escolhida em Parâmetros → Pedidos de venda (forma do boleto) e no "Registrar pagamento" do pedido. O botão entrou só em Parâmetros: o "Registrar pagamento" é um diálogo de confirmação com efeito financeiro (ADR do propositivo: o sistema sugere, não decide) e quem registra pagamento não cadastra forma; lá continua a mensagem de configurar.
- **Duplicidade no painel:** "Abrir cadastro" vira "Usar este cadastro" (seleciona o existente). Restaurar e adicionar papel também selecionam ao terminar.
- **Sem cadastro rápido no PDV** nem no Painel da TV (telas dedicadas).
- **Painel de categoria (já existente):** o "Voltar" passou a fechar pela guarda de alteração (antes fechava direto), também na tela Categorias. Enter no nome da categoria não salva (o painel não é um `<form>`, para não submeter o formulário do item por trás); fica para a UX-02b junto com os outros painéis.
- **Item na linha do pedido de compra:** depois de criado, a linha busca a opção de compra do item (unidades com conversão); se o item não aparece nas opções de compra (ex.: serviço), fica a unidade de estoque e o servidor confere ao salvar.
- **Forma criada com outro tipo em Parâmetros:** fica cadastrada, mas não é escolhida no campo do boleto (só "Boleto com Pix" serve ali).
