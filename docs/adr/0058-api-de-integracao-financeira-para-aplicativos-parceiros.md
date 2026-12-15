# ADR 0058 — API de integração financeira para aplicativos parceiros

- **Status:** Aceita (02/12/2026). Proposta em 01/12/2026; as quatro decisões (módulo `partner_apps`, `projects.register_external`, um caminho por efeito, aceite do fechamento por uma pessoa) confirmadas pelo PO em 02/12/2026; §22 acrescentado pela [revisão da INT-06a](../revisoes/2026-12-02-revisao-int-06a.md)
- **Plano:** [docs/integracoes/api-financeira/00-plano.md](../integracoes/api-financeira/00-plano.md)
- **Stories:** INT-06a a INT-17, INT-99, BNK-04, FIN-11, FIS-07, REC-01g, SQD-00a e SQD-00b ([backlog](../05-backlog.md#pós-go-live-api-de-integração-financeira-para-aplicativos-parceiros))
- **Relaciona:** ADR 0052 (integrações e hub de soluções), 0053 (aplicativos conectados; adendos abaixo), 0056 (assinaturas; revisa o §2), 0032 (Banco Inter, **inalterada**), 0046 (perfis e exceção manual), 0003 (ações), 0007 (segredos), 0008 (delegação), 0009 (rotas anônimas), 0028 (painel e relatórios), 0031 (webhooks de entrada)

## Contexto

O ERP já tem a base de aplicativos conectados (ADR 0053): OAuth 2.0 com PKCE, escopos `modulo.acao`, avisos de saída assinados e a API `/api/v1/integration/*`. Ela foi feita para **um** aplicativo, o Conecta, que é primeira parte:

- a configuração é única (`Integrations:Conecta`, `ConnectedAppOptions`), com uma lista de escopos fixa (`ConnectedAppScopes.Conecta`);
- o esquema `App` exige o módulo `conecta` em toda rota (`ConnectedAppEndpoints.ModuleCode`);
- a API lê e cria pedido, cliente e pedido de orçamento. **No financeiro, só lê cobranças.**

O PO decidiu (30/11 e 01/12/2026) que o ERP vai administrar empresas cuja operação roda em outro sistema. O primeiro caso é a Squad (marketplace de trade marketing, sistema Squad Services). A decisão de produto é a **integração leve**: o dinheiro da operação fica no sistema do parceiro; a administração da empresa (DRE, caixa, conciliação, cobrança B2B, assinatura, NFS-e, despesas, resultado por contrato) fica no ERP, alimentada por **resumos de mão única**.

Requisito novo do PO (01/12/2026): do lado do ERP isso é **produto**. Outros integradores virão. Nada do primeiro integrador pode aparecer em código, módulo, permissão ou rota.

## Decisão

1. **Produto genérico.** A capacidade se chama **API de integração financeira**. O integrador é um **aplicativo parceiro**. O nome de um parceiro só aparece em dado (cadastro do aplicativo) e em documentação. Um teste de varredura falha se o nome de um parceiro aparecer em `src/`.

2. **Nível de abertura desta versão: parceiro homologado.**
   - O aplicativo é cadastrado pela **plataforma** (super admin, com 2FA), no banco de catálogo. Não há autocadastro.
   - Ciclo: `Rascunho → Em teste (sandbox) → Em homologação → Homologado → Suspenso`.
   - O parceiro recebe: credencial de teste, tenant de teste (sandbox), OpenAPI pública, guia do integrador e checklist de homologação.
   - Credencial de produção só depois do checklist aprovado.
   - **Portal self-service** (o Proprietário ou o parceiro cadastra o próprio aplicativo) fica para depois (API-01).

3. **Vários aplicativos.** A base da ADR 0053 passa a ler o aplicativo de um **registro**, e não de uma configuração fixa.
   - Cadastro em `catalog.partner_apps`: `client_id`, nome, descrição, logo, contato técnico, URIs de retorno exatas, URL de avisos, escopos permitidos, tipos de aviso, situação.
   - **Segredo por aplicativo e por ambiente** (teste e produção), gerado na tela, mostrado uma vez. O ERP guarda só o SHA-256. Troca com sobreposição de 24 h.
   - O Conecta continua primeira parte, com a configuração e o registro de ambiente que já tem (INT-05). Ele vira "um aplicativo da lista", sem mudar contrato, token nem tela.
   - Quais tenants enxergam um aplicativo: `catalog.tenant_partner_apps` (liberação por empresa, feita pela plataforma).

4. **Módulo `partner_apps`** ("Aplicativos parceiros"), área Sistema, ações `view` e `edit`, **fora de todos os perfis**, liberado por exceção manual (ADR 0046), como o `conecta`.
   - Toda rota `/api/v1/integration/*` passa a exigir **o módulo do aplicativo que chama** (`conecta` para o Conecta; `partner_apps` para parceiro), além do escopo da rota.
   - As três camadas de acesso continuam valendo para quem autoriza e para a chamada.

5. **Autorização:** igual à ADR 0053. *Authorization code* com PKCE S256, consentimento do Proprietário com 2FA de novo, token opaco, uma conexão ativa por aplicativo e tenant, nova autorização a cada 12 meses, revogação dos dois lados. **Sem *client credentials*.**

6. **Escopos por aplicativo.** Cada aplicativo tem a sua lista de escopos permitidos, sempre um subconjunto do `ModuleCatalog`. A concessão segue a ADR 0008: pedidos ∩ permitidos do aplicativo ∩ permissões de quem autoriza.
   - Escopos do contrato financeiro v1: `parties.view`, `parties.create`, `parties.edit`, `projects.view`, `projects.register_external`, `finance.view`, `finance.create`, `finance.edit`, `fiscal.view`, `subscriptions.view`, `subscriptions.edit`.
   - **`projects.register_external`** é ação específica nova (ADR 0003): registrar contrato e projeto vindos de aplicativo. Existe porque o contrato hoje nasce de `quotes.approve`, e `*.approve` nunca é concedida a aplicativo.
   - **Nunca concedidas** (inalterado): `*.approve`, `finance.pay`, as reservadas da ADR 0008 e as que pedem 2FA de novo. O cadastro de aplicativo recusa esses escopos.

7. **Contrato financeiro v1.** Rotas novas em `/api/v1/integration`:

   | Rota | Escopo | O que faz |
   |---|---|---|
   | `PUT /parties/{externalId}` | `parties.create`, `parties.edit` | Cliente **pagador**, PJ ou PF |
   | `PUT /contracts/{externalId}` | `projects.register_external` | Contrato externo + projeto, sem orçamento. O `externalId` é estável **pelo pagador**; o acordo comercial vigente é atributo e pode mudar. Bloco opcional de assinatura |
   | `PUT /receivables/{externalId}` · `POST …/cancel` | `finance.create` · `finance.edit` | Título a receber: aberto (o ERP cobra) ou já liquidado, com composição por natureza (`receita_propria`, `repasse_terceiros`) |
   | `POST /settlement-batches` | `finance.create` | Lote de liquidação diário por conta financeira e data |
   | `POST /period-closings` | `finance.create` | Fechamento de competência por contrato |
   | `POST /subscriptions/{externalId}/usage` | `subscriptions.edit` | Quantidade do mês, por item da assinatura |
   | `GET /events?since=<cursor>` | o do tipo de cada aviso | Reler avisos, para recuperar aviso perdido |
   | `GET` de cada recurso acima | `*.view` do dono | Consulta, para o parceiro conferir e para o `resource` dos avisos |

   O detalhe (campos, erros, exemplos) está no plano, seção 4, e vira o documento OpenAPI `partner-finance-v1`.

8. **Idempotência e `externalId`.** Toda escrita exige `Idempotency-Key`. Todo recurso tem `externalId` único por **aplicativo + tenant** (sobrevive a reconectar).
   - Rotas `PUT`: *upsert*. O mesmo `externalId` com corpo diferente **atualiza**, dentro do que a situação do recurso permite.
   - **Lote de liquidação:** reenviar com o mesmo `externalId` **substitui** o anterior, até a competência da data do lote ser travada. Depois, 409 `period_closed`.
   - **Uso da assinatura:** reenviar substitui, até o título da competência ser gerado.
   - **Fechamento:** um `externalId` por tentativa; o mesmo `externalId` com corpo diferente responde 409 `external_id_conflict` (ADR 0053 §13).
   - Origem, aplicativo e autor vêm do token, nunca do corpo.

9. **Mapa de contas do aplicativo.** O parceiro manda **tipos de linha** e, se quiser, uma **categoria**. O ERP traduz para conta do plano de contas e centro de custo por um mapa **configurado em tela, por tenant e por aplicativo**. O parceiro nunca manda id de conta do ERP. Linha sem mapa é recusada com 422 `account_mapping_missing`, e a chave que faltou aparece na tela do mapa como pendente.

10. **Um caminho só para cada efeito.** É a regra que impede contar duas vezes:

    | Efeito | Entra por | Onde aparece |
    |---|---|---|
    | **Caixa** (o que entrou e saiu da conta) | Lote de liquidação | Saldo da conta, fluxo de caixa, conciliação |
    | **Resultado** (receita, deduções, custo, taxa) | Fechamento de competência | DRE e resultado do contrato |
    | **Cobrança** de um cliente | Título a receber | Contas a receber, boleto com Pix, régua, inadimplência |

    As linhas do lote entram em contas do grupo **Fora da DRE** (transitórias). A receita de um título que o fechamento também traz fica só no fechamento: o mapa aponta esse título para conta Fora da DRE. O mapa avisa quando a mesma categoria está em dois caminhos de resultado.

11. **Lote de liquidação.** Um lote por conta financeira e data, com linhas tipadas: `recebimento`, `adiantamento_cliente`, `repasse_terceiros`, `taxa_gateway`, `transferencia`, `ajuste`. Cada linha vira **um lançamento resumido** na conta, pendente de conciliação. A conciliação liga **várias linhas do extrato a um lançamento** (ex.: 38 Pix de repasse ↔ 1 linha `repasse_terceiros`). A conta é identificada por uma **chave de conta** que o tenant liga a uma conta financeira no mapa.
    - **`adiantamento_cliente`** é a recarga pré-paga: entra como passivo (Fora da DRE), nunca como receita. É tipo próprio, separado de `recebimento`.
    - **`recebimento`** usa a **data em que o dinheiro fica disponível na conta** (ex.: cartão parcelado), não a de confirmação.
    - **`repasse_terceiros`** aceita contrato vazio (ex.: bônus de campanha). Nesse caso vai para o **centro de custo padrão** do mapa do aplicativo.
    - **`ajuste`** aceita valor negativo. É o único tipo com sinal.
    - O lote pode ser reenviado e substitui o anterior até a trava da competência (item 8).

12. **Fechamento de competência.** Linhas por contrato e tipo (`receita`, `deducao_imposto`, `custo_repasse`, `taxa`, `ajuste`) e totais de conferência.
    - Os totais levam o **saldo de adiantamentos de clientes** (carteiras): inicial, recargas, consumo e final. O **consumo do mês baixa o adiantamento contra a receita**: o passivo diminui e a receita do fechamento o explica. O ERP confere o saldo final com o que acumulou dos lotes.
    - O ERP valida tudo de uma vez: contratos, mapa, soma por contrato e totais. **Aceito inteiro ou recusado inteiro**, com o motivo por contrato.
    - **O aceite é de uma pessoa** com `finance.approve` (padrão). O tenant pode ligar "aceitar sozinho quando não há divergência". É a regra do produto: o sistema sugere, a pessoa confirma o efeito financeiro.
    - Aceito, **trava a competência daquele aplicativo**. A trava não fecha o financeiro manual do tenant.
    - Correção posterior é linha `ajuste` (valor com sinal) no fechamento da competência seguinte, com a competência de origem informada.
    - Travada a competência, lote e título com data nela são recusados.
    - O custo de repasse entra como custo do projeto do contrato, somado, sem título a pagar por trás.

13. **Assinatura com quantidade variável.** Revisa a ADR 0056 §2: a assinatura deixa de ter quantidade sempre 1. Passa a ter **um ou mais itens**, cada um com quantidade e preço unitário (ex.: usuário administrativo e usuário operacional). O aplicativo informa a quantidade do mês **por item** (`itemCode` + `quantity`) antes da geração do título. Sem uso informado, vale a última quantidade. **A assinatura é por mês calendário**: não há aniversário por cliente nesta versão; o integrador se adapta.

14. **Avisos de saída novos** (catálogo da INT-02, contrato 1, aditivos): `receivable.issued`, `receivable.settled`, `receivable.overdue`, `receivable.cancelled`, `period_closing.accepted`, `period_closing.rejected`. Continuam: `invoice.authorized` e `app.disconnected`. O corpo segue a regra atual: só ids, `external_id`, número, situação, valor e datas.
    - **Aviso perdido não pode deixar cliente bloqueado.** Todo aviso fica relível por `GET /events?since=<cursor>` (90 dias), e a situação de um título está sempre em `GET /receivables/{externalId}` (situação, boleto e Pix, nota). O guia exige que o parceiro confira por leitura antes de bloquear alguém.

15. **Dado pessoal mínimo.**
    - Cliente é o **pagador**, PJ ou PF. Pessoa física só entra quando é **cliente que paga** (base legal: execução de contrato e obrigação fiscal), com o mínimo para cobrar e emitir nota.
    - **Pessoa física terceira é proibida** (prestador, promotor, entregador): nenhuma rota tem campo para nome, CPF, chave Pix ou dado bancário dela. O repasse entra só somado. Enviar prestador como cliente viola o termo de parceiro e suspende o aplicativo.
    - CPF de cliente PF sai mascarado nas leituras da API e nunca vai em aviso.
    - Campo de texto livre é curto (até 80 caracteres) e passa por um detector de CPF, telefone, e-mail e chave Pix. Achou, recusa com 422 `personal_data_not_allowed`.

16. **O ERP fora do caminho da operação.** Nenhuma rota é desenhada para chamada síncrona dentro de uma operação do parceiro. O guia do integrador exige fila de envio com nova tentativa. O ERP parado não para o parceiro; o parceiro parado não para o ERP.

17. **O ERP não movimenta dinheiro do parceiro.** A ADR 0032 §4 continua valendo: a credencial do Inter do tenant não paga nem envia Pix. O ERP só lê o extrato e emite cobrança.

18. **Sandbox.** Tenant marcado como teste no catálogo, com dados de exemplo, banco e emissor fiscal **simulados**, e rotas `/api/v1/integration/sandbox/*` que só existem nele (simular pagamento, vencimento, nota). Credencial de teste só conecta em tenant de teste; a de produção, só em tenant real.

19. **Versão e compatibilidade.** `v1` só recebe mudança aditiva (campo, rota, tipo de linha, tipo de aviso, código de erro). Quebra exige `v2`, com pelo menos 6 meses de convivência e aviso aos parceiros. O OpenAPI público tem teste de contrato e *changelog*.

20. **Fiscal (premissa, não decisão).** A receita de um integrador do tipo marketplace é a **intermediação** (`receita_propria`), e a NFS-e sai **mensal, consolidada por cliente e só sobre a `receita_propria`**; a parte `repasse_terceiros` do título não entra na base da nota. A contadora ainda não confirmou (P-31 e P-32). Por isso:
    - o que é receita, dedução ou repasse é **configuração** do mapa de contas, não código;
    - a story fiscal (FIS-07) fica **bloqueada** até a resposta.

21. **Primeiro integrador.** O Squad Services é o primeiro aplicativo parceiro. Mapeamento, configuração do tenant e roteiro de virada estão no plano, seção 13.

22. **Contrato por rota** (revisão de 02/12/2026). Escopo sozinho não separa aplicativos: o Conecta e um parceiro podem ter o mesmo `parties.view`, mas não as mesmas rotas.
    - Toda rota de aplicativo declara o **contrato** a que pertence (`integration-v1`, do Conecta; `partner-finance-v1`, dos parceiros). A definição do aplicativo lista os contratos dele, e a autorização recusa (403 `insufficient_scope`) a chamada fora deles.
    - Rotas que só fazem sentido para a primeira parte (opt-out de WhatsApp, código de identidade, busca de cliente por documento ou telefone) exigem também **aplicativo primeira parte**.
    - Escopos dos módulos `conecta`, `partner_apps`, `identity`, `settings`, `kiosk`, `shopfloor` e `pos` são **proibidos** a parceiro, além das ações nunca concedidas.
    - A resolução do aplicativo dá prioridade ao Conecta: o `client_id` dele é reservado e vem da configuração, e o catálogo fora do ar não o afeta.
    - Token de aplicativo suspenso ou não liberado responde 401 `invalid_token` na API (ADR 0053 §7), sem código novo no `integration-v1`.
    - A implementação é dividida em INT-06a-1 (o Conecta passa a vir de uma definição, sem mudar comportamento) e INT-06a-2 (parceiros).

## Adendos a outras ADRs

- **INT-06b (03/12/2026) — §3:** o `client_id` do aplicativo é imutável e o aplicativo nunca é apagado (gatilhos no catálogo: `client_id` não muda; só um Rascunho nunca promovido pode ser excluído; o resto se suspende). **§4:** conectar e desconectar um aplicativo parceiro exige `settings.edit` **e** `partner_apps.edit`; a lista e a página exigem `partner_apps.view`.
- **INT-11 (03/12/2026, decisão do PO) — §2:** até o checklist guiado da INT-17 existir, a homologação é a confirmação do super admin com 2FA e observação obrigatória, e a credencial de produção pode ser gerada depois dela. Quando a INT-17 entrar, homologações novas passam pelo checklist; as já feitas não mudam. Retirar a liberação de uma empresa revoga as conexões dela; trocar a URL de avisos retém as entregas até a empresa autorizar de novo.
- **INT-11 (03/12/2026, implementação) — §2:** mudanças de situação permitidas: Rascunho → Em teste (cadastro válido) → Em homologação (credencial de teste viva) → Homologado (2FA e observação); Em homologação → Em teste (motivo); Em teste ou Em homologação → Rascunho (2FA e motivo); Homologado ↔ Suspenso (2FA e motivo). Voltar para Rascunho não devolve o direito de excluir nem o de alterar sem 2FA. **§3:** segredo de 256 bits com prefixo `bqa_test_`/`bqa_live_`, só o SHA-256 no catálogo, mostrado uma vez; no máximo dois segredos vivos por ambiente (trocar dá 24 h ao anterior; trocar de novo para o mais antigo na hora); revogar para na hora e não derruba os tokens já emitidos. Retirar a liberação revoga, no próprio pedido, as conexões da empresa (motivo `ReleaseWithdrawn`) e expira códigos e intenções pendentes; o job com `tenantId` é a segunda tentativa, e a retirada fica pendente (`catalog.partner_app_withdrawals`) até a revogação ser confirmada. A entrega de avisos de parceiro confere o host atual do endereço de avisos (mudou: retida), o escopo e o tipo atuais (retirados: pulada). **§4:** o gate de pessoa do `/oauth/connect` e do consentimento decide o módulo pelo tipo do id (ausente ou o do Conecta → `conecta`; qualquer outro → `partner_apps`), e não pela existência da definição. **§18:** a liberação por empresa desta story cuida de quem enxerga o aplicativo; "teste só em tenant de teste" é regra de autenticação e fica com a INT-12.
- **INT-12a (03/12/2026, implementação, decisões do PO P5, P7b, P9, P14 e P15) — §18:** a marca de empresa de teste (`catalog.tenants.is_sandbox`) só vem do catálogo e é imutável: gatilho impede mudar `is_sandbox`, `key` e `db_name` de qualquer tenant; `CHECK` amarra a marca à chave `sbx-`, o nome do banco à chave e, na empresa de teste, desliga cobrança real, ambiente fiscal e chave de webhook. O host é fixo (`{chave}.{Platform:Sandbox:HostSuffix}`, um domínio só) e o sufixo é recusado para empresa real. O sandbox fica **desligado por padrão** (`Platform:Sandbox:Enabled`): desligado, o provisionamento recusa e as rotas `/integration/sandbox/*` respondem 404. Credencial: em empresa de teste valem só os segredos `bqa_test_`, em empresa real só os `bqa_live_`, sem tenant nenhum; o `/oauth/token` e o `/oauth/revoke` respondem 401 `invalid_client` com `code` `sandbox_only`/`live_only` **só pelo prefixo**, antes do hash e sem olhar o `client_id`. Saídas barradas (banco, emissor, e-mail de negócio, WhatsApp, IA, webhooks da empresa, importação fiscal) falham fechadas na empresa de teste e sem tenant, até os simuladores da INT-12b; o alerta de plataforma tem transporte próprio. Uma empresa de teste aceita **um aplicativo só**. A simulação de nota citada no §18 não vira rota (INT-12b CA 12). **§2:** aplicativo Em teste e Em homologação autentica só em empresa de teste; a fonte única das situações aceitas é `PartnerAppRules.AcceptedStatuses(tenant)`, e o aplicativo de primeira parte é recusado na empresa de teste.
- **INT-12a (03/12/2026, revisão de segurança) — §18:** os tetos diários em memória da empresa de teste (consultas de CNPJ/CEP e escritas na API de integração) são **por processo**: reiniciar a API zera o dia e, com mais de uma réplica, cada uma conta o seu. Aceito porque é teto de abuso, não de cobrança; se o SaaS passar a ter várias réplicas, o contador vai para o banco. Cota por empresa de teste: total de arquivos (`MaxStorageMb`, 200 MB, 409 `sandbox_quota_exceeded`) e escritas na API de integração por dia (`IntegrationWritesPerDay`, 5.000, 429 `sandbox_quota_exceeded`). O e-mail de empresa de teste usa só uma lista fechada de chaves do modelo (link e datas), nenhum texto digitado, e o transporte SMTP só envia com a prova selada da guarda (HMAC de chave do processo, presa a tenant, destinatário e modelo). O convite parte do endereço exato (Proprietário, aprovado); o domínio inteiro só o do contato técnico cadastrado pela plataforma, nunca webmail; o teto de 10 por dia conta envios. O sufixo reservado do host fica também no catálogo (`catalog.sandbox_settings`, gravado pelo provisionamento) e o gatilho de domínio recusa: domínio que muda de empresa, host do sufixo em empresa real e host da empresa de teste fora de `{chave}.{sufixo}`. O plano fixo das empresas de teste nasce na migration com id fixo (`Plan.SandboxId`). Exceção de módulo numa empresa de teste só dentro do plano do ambiente de teste e do `partner_apps`. O ambiente do aviso se deduz pela conexão e pelo segredo; o corpo assinado do aviso de empresa de teste leva `"environment": "test"` (aditivo; empresa real não muda).
- **INT-07a (05/12/2026, implementação) — §7 e §8:** `PUT/GET /parties/{externalId}` é a primeira rota do contrato `partner-finance-v1`. A ligação `externalId` ↔ terceiro fica em `parties.party_external_refs`, única por **aplicativo** (`connected_apps.id`) + `externalId`, sem guardar nome, documento nem contato. Escopo por operação: `parties.create` cria; `parties.edit` liga a cadastro existente e completa contato (a rota aceita qualquer um dos dois). "Liga ao cadastro existente" gasta uma consulta do limite das buscas de cliente (INT-03/INT-06a-2), só liga cadastro ativo, não anonimizado e com papel cliente (pessoa física só se for só cliente), nunca sobrescreve nem devolve o contato do cadastro e responde 409 `party_exists` sem id nem motivo nos outros casos. A resposta nunca leva o id do ERP; CPF mascarado e pessoa física abreviada. Código novo `party_unavailable` (409, cadastro ligado inativado, excluído ou anonimizado no ERP).
- **INT-07a (05/12/2026, revisão de segurança) — §7 e §8:** decisão de 05/12/2026 (revisão de segurança): no `matched` o contato e a inscrição municipal enviados são **ignorados, sem erro**; só no `created` o contato é gravado, para o parceiro não plantar e-mail ou endereço de cobrança num cliente que já existe. Criação ou ligação e vínculo ficam numa transação só, serializada por aplicativo + `externalId`. O **`externalId` não pode ser dado pessoal**: CPF ou CNPJ válido é recusado (422 `validation`) e o guia do parceiro registra a regra; a anonimização da pessoa física apaga as ligações. "Ligável" (ativo, não excluído, não anonimizado, papel cliente, pessoa física só cliente) vale também no `GET` (404) e no `PUT` repetido (409 `party_unavailable`).
- **ADR 0053 §2 (cliente):** além do Conecta, passam a existir aplicativos parceiros, com **segredo por aplicativo e por ambiente**, vindos do catálogo.
- **ADR 0053 §4 e §12 (módulo):** o esquema `App` deixa de exigir `conecta` fixo e passa a exigir o módulo do aplicativo.
- **ADR 0053 §5 (escopos):** a lista deixa de ser única; cada aplicativo tem a sua. `ConnectedAppScopes.Conecta` continua sendo a do Conecta.
- **ADR 0053 §13 (idempotência):** rota `PUT` com `externalId` na URL é *upsert*; lote de liquidação e uso da assinatura são substituíveis até a trava; a regra do 409 vale para o fechamento.
- **ADR 0056 §2:** quantidade da assinatura deixa de ser sempre 1.
- **ADR 0009:** entra a rota pública do documento OpenAPI e do guia (`/developers/*` no host da plataforma), só leitura, sem dado de tenant.

## Consequências

- Mexe em autenticação em produção (INT-06a). O Conecta precisa de regressão completa e o contrato dele não pode mudar.
- O contrato passa a ter um caminho de criação sem orçamento. Relatórios que partem do orçamento precisam ignorá-lo ou mostrá-lo como "Contrato externo".
- O Finance ganha três conceitos: mapa de contas do aplicativo, lote de liquidação e fechamento de competência. A DRE e o resultado do contrato ganham uma fonte nova (lançamento de fechamento).
- O resultado do contrato passa a mostrar custo sem título a pagar por trás. A tela precisa dizer de onde veio e apontar o fechamento.
- A conciliação ganha o par "várias linhas do extrato ↔ um lançamento".
- A plataforma ganha um cadastro novo, com segredo e ciclo de homologação.
- O volume é pequeno: dezenas de contratos e um lote por conta por dia. Não há título por operação.
- Quem depende da contadora: só a FIS-07 e os rótulos padrão do mapa. O desenho não muda com a resposta.

## Alternativas consideradas

- **Integração feita só para o primeiro integrador** (módulo e rotas com o nome dele): rejeitada pelo PO. Não vira produto e teria de ser refeita no segundo integrador.
- **API aberta com autocadastro já nesta versão:** adiada. Exige portal, termos de uso, limites por plano e suporte. O parceiro homologado entrega o mesmo contrato com menos risco.
- **Chave de API fixa por tenant** (padrão de parte do mercado): rejeitada. Não tem consentimento, escopo nem revogação por pessoa, e a base OAuth já existe.
- ***Client credentials*:** rejeitada (ADR 0053). Sem autorizador, não há delegação nem auditoria de quem concedeu.
- **Um título por operação do parceiro:** rejeitada. Milhares de títulos, dado pessoal de terceiros no ERP e dependência operacional.
- **O ERP paga os repasses** (Pix pelo Inter do ERP): rejeitada. Põe o ERP no caminho da operação e exige revisar a ADR 0032.
- **Fechamento aceito sempre de forma automática:** rejeitada como padrão. Efeito financeiro pede confirmação; fica como opção do tenant.
- **Lançamento contábil livre** (partidas dobradas pela API, como em ERPs de grande porte): rejeitada. O ERP é gerencial; tipos de linha com mapa de contas dão o mesmo resultado sem expor o plano de contas.
