# MKT-01a — Conectar a conta do Mercado Livre

| Campo | Valor |
|---|---|
| ID | MKT-01a |
| Título | O primeiro conector real: o módulo `marketplace_mercadolivre`, com `view` e `edit`, e a parte de autorização do conector do Mercado Livre, para a pessoa conectar, reautorizar e desconectar a conta dela pelo fluxo da base, com PKCE e com os erros do aplicativo separados dos erros da conta |
| Tamanho | P |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §3 (S-1, S-5), §4 (A-3, A-11) e §6 · [Plano](../integracoes/marketplaces/00-plano.md) §4, §6 e §7 (item 4) · [benchmark](../integracoes/marketplaces/01-benchmark.md) §4 (Token, Renovação, PKCE, Testes) · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §1, §5.1 (autorização), §8 e §10 (ponto 15) · [fluxos](../integracoes/marketplaces/03-fluxos.md) §2 e §3 · [telas](../integracoes/marketplaces/04-telas.md) §4 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §1 a §3 · ADR 0046 · documento de achados da MKT-000 |
| Dependências | MKT-000, MKT-00b1, MKT-00b2, MKT-00c1 |
| Bloqueia | MKT-01c |
| Repositórios | ERP |
| Ordem | 7 do marco M1 (em paralelo com a MKT-01b) |

> **Texto de tela.** O canal aparece como **"Mercado Livre"**; a conta, como **"Mercado Livre — {apelido}"**. Os números do canal (validade do acesso, da renovação) não aparecem em tela, e nenhuma mensagem usa "token" (revisão §6).

## User story
Como **dono de uma empresa que vende no Mercado Livre**, quero **conectar a minha conta de vendedor ao sistema**, para **começar a ver os meus anúncios ligados aos produtos sem passar senha nem chave para ninguém**.

## Contexto (conferido no código em 03/12/2026)
- **A base faz o fluxo; o conector só traduz.** A MKT-00b1 entrega o `state`, o PKCE, o cookie de início, a troca do código, o token cifrado e o e-mail aos Proprietários; a MKT-00b2, a renovação atômica, reautorizar, desconectar e a regra "erro do aplicativo não é erro da conta"; a MKT-00c1, a volta pelo domínio central. Aqui entram as chamadas do Mercado Livre por trás do contrato.
- **Módulo de canal com `view` e `edit`.** O precedente é o `conecta` (`src/BuildingBlocks/BemAqui.BuildingBlocks/Modules/ModuleCatalog.cs:167-172`), fora de todos os perfis e com as duas ações. O registro de provedores de aviso exige as duas no módulo dono (`Webhooks/WebhookProviders.cs:92-128`); a MKT-00a já fixou a regra no registro de conectores (A-11).
- **Listas fixas.** `PermissionRulesTests` trava os códigos do catálogo (`tests/BemAqui.Architecture.Tests/PermissionRulesTests.cs:35-38`); os testes que fixam os ocultos foram corrigidos na MKT-00a para contar módulos fora de perfil.
- **Literal vigiado.** `AppDefinitionRulesTests` (`tests/BemAqui.Architecture.Tests/AppDefinitionRulesTests.cs:14-37`) é o molde da varredura da MKT-00a: `mercadolivre` só na pasta do conector e no `ModuleCatalog`.
- **Chamada externa segura.** O padrão do `HttpClient` de integração (hosts fixos, sem redirecionamento, sem credencial em log) está descrito para os avisos de saída (ADR 0031, adendo de 27/11/2026); o tipo `Secret` impede que o valor vá a log ou JSON (`SecretExposureTests`).
- **O que se sabe do canal vem da MKT-000**, e não mais de trecho de busca: a tabela de configuração do conector (validades, uso único da renovação, escopos, PKCE), a tabela de códigos de erro classificados como do aplicativo ou da conta e as respostas saneadas de troca, renovação e leitura do vendedor.

## Glossário
- **Conector do Mercado Livre:** a pasta `Marketplaces.Infrastructure/Connectors/MercadoLivre/`, única parte do código que conhece o canal.
- **Respostas saneadas:** respostas reais do canal, gravadas com usuário de teste e sem dado pessoal pela MKT-000; são a base dos testes de contrato.
- **Tabela de configuração:** os números do conector com valor, fonte e data, do documento de achados da MKT-000.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant com `marketplaces` liberado e **sem** `marketplace_mercadolivre`, **quando** abro "Conectar conta", **então** o Mercado Livre aparece com cadeado e "Funcionalidade não liberada nessa versão do sistema.", e a chamada direta responde 403 `module_not_released`; se o módulo do canal é desligado depois, as contas dele mostram **"Canal não liberado"** (e não "Pausada"), somente leitura, sem renovar o acesso; tenant sem `marketplaces` não percebe nada (teste: casos acrescentados a `MarketplacesDisabledSweepTests`, ligando e desligando o módulo do canal).
2. **Dado** o `ModuleCatalog`, **quando** a aplicação sobe, **então** existe `marketplace_mercadolivre` ("Mercado Livre"), fora de todos os perfis e de `plan_modules`, **com `view` e `edit`** e nenhuma outra ação; ele não tem item de menu, aparece na matriz de grupos como as duas ações do canal e só é liberado por exceção manual no painel de plataforma; as rotas de negócio continuam exigindo as ações do `marketplaces`, e **conectar e reautorizar exigem também `marketplace_mercadolivre.edit`** (a segunda camada do módulo do canal; sem ela, 403 `forbidden`; revisão de segurança B3) (teste: `BusinessProfileCatalogTests`; lista fixa de `PermissionRulesTests`; seed de grupos com o módulo novo; A-11).

### Autorização
3. **Dado** o cadastro do aplicativo no catálogo, **quando** a base pede a URL de autorização, **então** o conector devolve a URL do host de autorização do canal, com o `client_id` e a URL de retorno do cadastro, o `state` da base, o **desafio do PKCE** (`S256`) e os escopos mínimos de `Limits`; o conector declara a capacidade `Pkce`, e nenhum valor vem da requisição do usuário (teste: unidade; S-5).
4. **Dado** as respostas saneadas de troca e de renovação, **quando** o conector as lê, **então** devolve os tokens, as validades, os escopos e o id do vendedor nos tipos neutros, envia o verificador do PKCE na troca e declara `RefreshRotates` conforme a tabela de configuração; toda chamada autenticada usa o `IChannelAuthenticator` que a base entrega, nunca o token como texto (teste: contrato com servidor HTTP falso servindo as respostas saneadas; A-3).
5. **[Segurança]** **Dado** uma resposta do canal com campo ausente, tipo errado, id de vendedor não numérico, validade nula ou negativa, ou sem token de renovação, **quando** o conector a lê, **então** devolve `Rejected` com código neutro e mensagem segura; o corpo da resposta nunca vai para a mensagem, o log ou a tela, e a base não grava nada (teste: unidade com respostas inválidas derivadas das saneadas).
6. **[Segurança]** **Dado** os erros de credencial do canal, **quando** acontecem, **então** o conector os traduz pela **tabela de códigos da MKT-000**: segredo ou `client_id` recusado → `AppUnauthorized` (erro **do aplicativo**: pausa o aplicativo, nenhuma conta muda); só `invalid_client` e `unauthorized_application` são do aplicativo; `invalid_grant`, `unauthorized_client`, `forbidden` e código desconhecido são **ambíguos** (recusa corroborada por empresas distintas, com teto por conta; nunca levam a conta a "Acesso vencido"); `invalid_token` → `Unauthorized` (erro **da conta**: leva a "Acesso vencido" depois da releitura); nas **APIs de recurso**, 401 é da conta e 403 é recusa do recurso, nunca do aplicativo; "muitas chamadas" → `RateLimited` com o escopo; erro do servidor ou tempo esgotado → `Transient` (teste: unidade com uma resposta saneada por código da tabela e um código inventado; S-1).
7. **[Segurança]** **Dado** o `HttpClient` do conector, **quando** faz qualquer chamada, **então** só aceita `https` nos hosts fixos do canal, não segue redirecionamento, tem tempo limite menor que a trava de renovação e não registra o cabeçalho de autorização; token, `code`, verificador do PKCE e o segredo do aplicativo não aparecem no log da aplicação nem no log do nginx (teste: canário; unidade com resposta de redirecionamento e com host fora da lista).
8. **Dado** os números do Mercado Livre (validade do acesso, validade e uso único da renovação, margem para renovar, aviso de vencimento), **quando** procuro por eles, **então** estão só em `Limits` do conector, **cada um com a fonte e a data da tabela de configuração da MKT-000**, e podem ser sobrescritos em `marketplace_apps.connector_limits`; número que a MKT-000 marcou "não documentado" leva essa marca; nenhum número nem o nome do canal aparece fora da pasta do conector e do `ModuleCatalog` (teste: varredura da MKT-00a com o conector real; conferência de que todo campo de `Limits` tem fonte).

### Conectar, reautorizar e desconectar
9. **[Segurança]** **Dado** `marketplaces.create` e o canal liberado, **quando** conecto com o servidor falso do canal, **então** o caminho inteiro da base funciona com o conector real: 2FA no ato, PKCE, cookie de início, ida, volta pelo roteador com o `state` de uso único, conta "Mercado Livre — {apelido}" em `Connected`, token cifrado e e-mail aos Proprietários; **sem** a prova do 2FA, sem o cookie de início ou com o verificador errado, conectar e reautorizar são recusados também com este conector (teste: integração ponta a ponta com as respostas saneadas; S-5).
10. **Dado** "Reautorizar" com a pessoa logada em **outra** conta do Mercado Livre, **quando** volta, **então** o token novo é revogado e a tela diz "Esta é outra conta do canal. Reautorize com a conta {apelido}."; **dado** os erros de conexão próprios do canal (usuário que não é o titular, aplicativo ainda não liberado para a conta), **então** a tela mostra o texto e a ação das telas §4, a partir dos códigos que a MKT-000 registrou; código que ela não achou é tratado como erro genérico de autorização (teste: integração; Vitest).
11. **Dado** a leitura do vendedor (`GetSellerAsync`), **quando** a conta é criada, **então** o apelido do vendedor vira a sugestão de apelido no ERP e fica marcado como dado pessoal quando a conta é de pessoa física; conta de vendedor de **outro país** é recusada na conexão, com "Por enquanto o BemAqui conecta só contas do Mercado Livre Brasil."; **dado** "Desconectar", **então** o conector tenta revogar o acesso no canal e a falha dessa tentativa não bloqueia (teste: integração).
12. **[Segurança]** **Dado** o repositório, **quando** a varredura de dado real da MKT-000 roda, **então** não há credencial, token, `client_id`, id de vendedor real nem resposta bruta do Mercado Livre em código, seed ou teste: os exemplos são os saneados da MKT-000, listados no índice dela (teste: varredura que reprova formato de token real e arquivo de exemplo fora do índice).

### Tela e ajuda
13. **Dado** "Conectar conta" e o Primeiros passos, **quando** o canal está liberado, **então** o cartão "Mercado Livre" aparece com "Você será levado ao Mercado Livre para autorizar. Nada é alterado nos seus anúncios." e o botão "Ir para o Mercado Livre"; os estados de carregando, vazio e erro são os da base; a 400 px o painel ocupa a tela inteira; `Ajuda/canais-conectar.md` ganha a parte do Mercado Livre (usar o usuário principal da conta de vendedor; o que o sistema lê e escreve com os escopos pedidos) no mesmo commit; concluída a conexão, o próximo passo oferecido é "Importar anúncios" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Nada do Mercado Livre fora do conector.** O núcleo não tem `if` de canal; o que muda de canal para canal vem de `Capabilities` e `Limits`.
- **O conector não lê token do banco, não grava e não decide.** Recebe o autenticador e devolve tipos neutros (A-3).
- **Erro do aplicativo não é erro da conta (S-1).** A classificação é a tabela da MKT-000; na dúvida, é do aplicativo.
- **PKCE sempre (S-5).**
- **Todo número é configuração com fonte.** O que a MKT-000 confirmou entra em `Limits` com a página oficial e a data.
- **Escopo mínimo.** Pedir só o que os conectores do marco usam.
- **Só Brasil.**
- **Sem job novo.** A renovação é o job da MKT-00b2, com `tenantId`. **Sem migration** (só o módulo no catálogo).
- **Testes de contrato sobre respostas saneadas** (MKT-000); a homologação com o aplicativo e os usuários de teste é da MKT-01z.

## O que muda
- **`ModuleCatalog`:** módulo `marketplace_mercadolivre`, com `view` e `edit`, fora dos perfis.
- **Conector:** `Connectors/MercadoLivre/` com o grupo de autorização (`BuildAuthorizationUrl`, `ExchangeCodeAsync`, `RefreshAsync`, `RevokeAsync`, `GetSellerAsync`), `Capabilities` (`Pkce`, `RefreshRotates`), `Limits` com fonte, o mapa de erros (aplicativo × conta) e o `HttpClient` com hosts fixos.
- **Registro:** o Host passa a registrar o conector `mercadolivre`, com `RequiredModule = marketplace_mercadolivre`.
- **Tabelas, contratos, eventos e permissões de negócio:** nenhum novo (valem os da base).
- **Front:** cartão do canal no painel "Conectar conta" e no passo 1; textos e ajuda.
- **Testes:** contrato sobre a pasta de respostas saneadas da MKT-000; lista fixa de módulos.

## Telas e estados
- **Conectar conta**, passo 1: cartão "Mercado Livre". Passo 2: "Ir para o Mercado Livre".
- **Erros** próprios do canal, com o texto da tabela das [telas](../integracoes/marketplaces/04-telas.md) §4.
- **Painel de plataforma:** o módulo "Mercado Livre" na lista de liberação por empresa.

## Plano de testes
- **Unidade:** URL de autorização com o desafio do PKCE; mapa de erros (aplicativo, conta, ambíguo, desconhecido); `HttpClient` (host fora da lista, redirecionamento, tempo limite).
- **Contrato:** leitura das respostas saneadas da MKT-000 (troca, renovação, vendedor, erros de credencial).
- **Integração (Testcontainers):** `MercadoLivreConnectTests` com servidor HTTP falso: conectar ponta a ponta, sem 2FA, sem cookie de início, reautorizar com outro vendedor, erro do aplicativo sem derrubar conta, erros do canal, conta de outro país, desconectar com a revogação falhando.
- **Segurança:** canário de token, `code`, verificador e segredo; varredura de dado real.
- **Regressão:** casos na varredura única; `PermissionRulesTests`, `BusinessProfileCatalogTests`, varredura do nome de canal.
- **Vitest:** cartão do canal, textos e erros.
- Sem teste de padrão repetido. **Sem E2E**: a homologação com usuários de teste e o E2E são da **MKT-01z**.

## Fora do escopo
- Avisos do Mercado Livre: **MKT-01b**. Anúncios: **MKT-01c**. Estoque e preço: **MKT-01d**.
- Homologação com o aplicativo aprovado e usuários de teste, e E2E: **MKT-01z**.
- Certificação de integrador no canal (benchmark §6, sem fonte).
- Contas de outros países do canal.

## Pontos em aberto
- **Um módulo por canal (D-02, [PO]).** Premissa: sim, `marketplace_mercadolivre`.
- **Escopos.** O levantamento cita `offline_access read write` como um bloco. Premissa: pedir o mínimo que o canal permitir, conforme a MKT-000; se não houver escopo menor, a ajuda registra o que o sistema lê e escreve.
- **País da conta.** Premissa: só a operação brasileira; conta de outro país é recusada na conexão (CA 11).
- **Quem pode autorizar.** Se a MKT-000 não achar como o canal sinaliza quem não é o titular, o caso fica como erro genérico de autorização (CA 10).
- **Fechado (MKT-000) — cadastro do aplicativo e números a confirmar (D-01).** A história depende da MKT-000 e usa a tabela de configuração e as respostas saneadas dela; "respostas montadas a partir de trecho de busca" saiu.
- **Fechado (A-11) — módulo sem ação.** O módulo do canal tem `view` e `edit`; a alternativa do registro próprio no catálogo de plataforma foi descartada.
- **Fechado (S-5) — PKCE.** Obrigatório.
- **Fechado (S-1) — o que é falha definitiva.** Só erro da conta; erro do aplicativo pausa o aplicativo.

## Decisões da implementação
| # | Tema | Decisão |
|---|---|---|
| 1 | Respostas de exemplo | Decisão (pendente de confirmação do PO): as respostas saneadas de `tests/.../Samples/mercadolivre` seguem o formato da documentação pública, com valores fictícios (a MKT-000b, que depende da D-01, troca pelas capturadas). O índice marca a origem. |
| 2 | Escopos | Decisão (pendente de confirmação do PO): pede `offline_access read write`: o canal não documenta escopo menor. A ajuda diz o que o sistema lê e escreve. |
| 3 | Erros da conta e do aplicativo | Decisão (pendente de confirmação do PO): `invalid_grant` e `invalid_token` são da conta; `invalid_client`, `unauthorized_application`, `unsupported_grant_type`, `invalid_request`, `invalid_scope` são do aplicativo; `unauthorized_client` e `forbidden` são ambíguos e contam como do aplicativo; código desconhecido vira `AppUnauthorized`; 429 limita o aplicativo. **Revisada na revisão de segurança (seção abaixo):** `invalid_grant` passou a ambíguo e a tabela só vale no ponto de token. |
| 4 | Revogar o token descartado (CA 10) | Decisão (pendente de confirmação do PO): o canal não revoga por token (só tira a autorização do aplicativo inteiro da conta), então o conector não declara `RevokesByToken`: na reautorização com outra conta, o token novo é só descartado, sem revogação, para não desautorizar a conta certa. Expira em 6 horas (achado I-2). |
| 5 | Operador ou colaborador | Decisão (pendente de confirmação do PO): na troca do código, `invalid_operator_user_id` vira `not_account_owner`; quando o canal recusa já na tela dele, a volta chega com erro neutro e a tela mostra a mensagem que pede o usuário principal. |
| 6 | Apelido como dado pessoal (CA 11) | Decisão (pendente de confirmação do PO): o conector informa só o tipo da conta (pessoa ou empresa); a marcação de dado pessoal do apelido não foi persistida, porque pede migration e um provedor de LGPD (a `ChannelAccount` decidiu sem `[PersonalData]`). Fica para a MKT-01z ou story própria. |
| 7 | Limites por aplicativo | Decisão (pendente de confirmação do PO): sem a coluna `marketplace_apps.connector_limits` (a história não prevê migration): os limites ficam na tabela do conector, com fonte e data; só a vida máxima do token tem configuração. |
| 8 | Limites não documentados | Decisão (pendente de confirmação do PO): 60 chamadas por minuto por conta e 600 por aplicativo, valores prudentes até a MKT-000b medir. |
| 9 | Empresa de teste | Decisão (pendente de confirmação do PO): os canais de venda ficam barrados na empresa de teste (`SandboxEffects.SalesChannels`): o canal não tem ambiente de teste e a conta seria a real. |
| 10 | Próximo passo | Decisão (pendente de confirmação do PO): depois de conectar, a tela oferece "Importar anúncios"; ao lado, "Definir o local de estoque" e "Ver os primeiros passos". |

## Revisão de segurança
Achados da revisão de segurança do PR #396 e o que foi feito. Regra geral: na dúvida, o erro é da conta ou do recurso; ele não pausa o aplicativo inteiro, e uma conta não derruba o aplicativo para todas as empresas.

| Achado | O que foi feito |
|---|---|
| **M1** `invalid_grant` | Classificado como **ambíguo** (mistura causas da conta e do aplicativo: troca do segredo, `redirect_uri` errado; 07-achados §1). A base não tem um caminho "ambíguo" distinto do "aplicativo": `CredentialErrors.Classify` leva o ambíguo a `AppUnauthorized`, que na renovação e na fila vira recusa **corroborada por empresas distintas**, sem mudar nenhuma conta. Assim nenhuma conta vai a "Acesso vencido" em massa, e uma conta só não pausa o aplicativo (ver M2, teto por conta). Na **troca do código** de autorização, `invalid_grant` é "autorização não concluída" (`authorization_failed`, nada é conectado) e não conta como recusa do aplicativo. O procedimento de troca do segredo está em `docs/integracoes/marketplaces/07-achados-mercado-livre.md` (seção 10). Efeito conhecido: o token de renovação realmente vencido também vira ambíguo e a conta segue "Conectada" com espera crescente, sem "Acesso vencido" automático, até a MKT-000b separar as causas. |
| **M2** tabela única | `FromResponse` separado em `FromTokenResponse` (ponto de token) e `FromApiResponse` (APIs de recurso). Nas APIs: 401 é `Unauthorized` (da conta; a renovação resolve) e 403 é `Rejected` do recurso, nunca do aplicativo; códigos do ponto de token não valem ali. No ponto de token só `invalid_client` e `unauthorized_application` são do aplicativo; `unauthorized_client`, `forbidden`, `invalid_grant`, `unsupported_grant_type`, `invalid_request`, `invalid_scope` e desconhecido são ambíguos. Na base (`ChannelTokenRenewal`): uma conta que já recusou `AppRefusalsPerAccount` vezes seguidas (padrão 3, `Marketplaces:Tokens`) deixa de contar para `RecordAppRefusalAsync`; a corroboração por empresas distintas é mantida. Testes: tabela, 401/403 de recurso, descarte da conta repetida (integração). |
| **B1** queda no meio do corpo | `SendAsync` captura `IOException` (inclui `HttpIOException`) e devolve `Transient`. A trava da renovação é solta nesse caminho (`ReleaseWithBackoffAsync`); o `catch` da renovação também cobre `IOException`, para a trava não ficar presa se o conector deixar passar. |
| **B2** sandbox | `ConnectorResolver.IsChannelReleased` passou a ser falso em empresa de teste, o que barra renovação, recorrente, fila, importação e desconexão (antes só `Resolve` barrava). |
| **B3** segunda camada | `ChannelAuthorizationService.StartCoreAsync` (conectar e reautorizar) exige `{módulo do canal}.edit` (`marketplace_mercadolivre.edit`), pelo `RequiredModule` do conector, genérico por canal; sem a ação, 403 `forbidden`. CA 2 ajustado. |
| **B4 e B5** | **Não corrigidos aqui; pendências da MKT-000b.** |

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), com o contexto conferido no código. | Claude |
| 06/12/2026 | 0.3 | Revisão de segurança do PR #396: M1 (`invalid_grant` ambíguo), M2 (tabela do ponto de token separada da das APIs; teto por conta), B1, B2, B3; B4 e B5 para a MKT-000b. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): erros do aplicativo separados dos erros da conta pela tabela da MKT-000 (S-1); PKCE e cookie de início no caminho ponta a ponta (S-5); módulo do canal com `view` e `edit` (A-11); autenticador no lugar do token cru (A-3); depende da MKT-000 e testa contrato sobre respostas saneadas; dependências renomeadas (00b1, 00b2, 00c1); "Canal não liberado" e "Acesso vencido" (§6); casos na varredura única (A-13). 13 critérios. | Claude |
| 06/12/2026 | 1.0 | Implementada: conector do Mercado Livre (PKCE S256, troca, renovação, vendedor, revogação ao desconectar), tabela de erros e de limites com fonte, módulo `marketplace_mercadolivre` (view e edit, só por exceção manual), canais barrados na empresa de teste, cartão e mensagens na tela, ajuda. Decisões acima, pendentes de confirmação do PO. | Claude |
