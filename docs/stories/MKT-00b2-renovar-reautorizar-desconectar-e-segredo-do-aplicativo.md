# MKT-00b2 — Renovar, reautorizar, desconectar e trocar o segredo do aplicativo

| Campo | Valor |
|---|---|
| ID | MKT-00b2 |
| Título | O acesso à conta é renovado de forma atômica, com trava com dono; erro do aplicativo nunca derruba conta; a conta pode ser reautorizada e desconectada; o segredo do aplicativo é trocado com o novo e o antigo valendo juntos; conta copiada para outro ambiente nasce pausada; e a empresa que sai tem o acesso revogado e o token apagado no prazo |
| Tamanho | M |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 05/12/2026; aguarda revisão) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.2, §3 (S-1, S-5, S-6, S-12), §6 e §7 · [Plano](../integracoes/marketplaces/00-plano.md) §5 (Autorização) e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.1, §3, §5.1 (autorização) e §8 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §3 e §15.1 · [telas](../integracoes/marketplaces/04-telas.md) §3.2 e §4 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §3 · ADR 0007 · ADR 0008 (recebe adendo) · ADR 0006 (jobs por tenant) |
| Dependências | MKT-00b1 |
| Bloqueia | MKT-01a |
| Repositórios | ERP |
| Ordem | 3 do marco M1 (em paralelo com a MKT-00c1 e a MKT-00d1) |

> **Texto de tela.** A situação é **"Acesso vencido"** e a ação é **"Reautorizar"**; o aviso é "O acesso à conta vence em 3 dias". A pessoa vê também **"Desconectar"**. Nunca "token", "refresh", "OAuth" nem resposta bruta do canal (revisão §6).

## User story
Como **dono da empresa**, quero **que o acesso à minha conta do canal se renove sozinho, que eu possa reautorizar ou encerrar esse acesso quando quiser e que uma falha do sistema nunca derrube a minha conta**, para **a conexão não cair sem motivo e ninguém desconectar a minha conta sem eu saber**.

## Contexto (conferido no código em 03/12/2026)
- **Nada renova token de terceiro hoje.** A MKT-00b1 entrega `channel_account_tokens`, o serviço de tokens (`ChannelTokenStore`), o índice de vendedores, `marketplace_apps` e o fluxo de conexão com 2FA, PKCE e cookie de início.
- **Jobs.** `TenantJob<TArgs>.ExecuteAsync(tenantId, …)` não roda sem `tenantId` nem para tenant não ativo (`src/BuildingBlocks/BemAqui.BuildingBlocks/Jobs/TenantJob.cs:13-34`); `GlobalRecurringJob.ShouldEnqueueAsync` filtra por módulo liberado (`Jobs/GlobalRecurringJob.cs:21-24`). Um processo só, com dois trabalhadores para todas as filas (`Jobs/JobsServiceCollectionExtensions.cs:17` e `:54-55`).
- **2FA no ato.** `RequireRecentTwoFactor()` (`src/BuildingBlocks/BemAqui.BuildingBlocks/Web/RecentTwoFactorEndpoints.cs:39-50`).
- **Segredo por item e recifragem.** `Protect(scope, kind, itemId, secret)` (`Security/SecretProtector.cs:43-52`); coluna `_cipher` nova precisa entrar no `ReencryptSecretsCommand` (`src/Host/BemAqui.Host/Cli/Reencryption/ReencryptSecretsCommand.cs:124`).
- **O que a revisão achou (segurança 1 e 5).** No desenho anterior, qualquer `Unauthorized` na renovação punha a conta em "Reautorizar": um segredo de aplicativo errado ou vencido derrubaria **todas** as contas de **todas** as empresas de uma vez. E a trava sem dono permitia que uma chamada lenta gravasse por cima de outra.
- **Pelo levantamento, a renovação do Mercado Livre é de uso único** (a MKT-000 confirma): quem perde a resposta perde a conta.
- **Restauração.** O roteiro de restauração de backup está em `docs/infra/`; não cita token de terceiro.

## Glossário
- **Geração:** contador de renovações do token (`refresh_generation`); só grava quem leu a geração vigente.
- **Trava com dono:** `refreshing_until` mais `refreshing_by` (um valor aleatório por tentativa); só quem tem o valor grava ou solta.
- **Erro do aplicativo:** o canal recusou a credencial **do aplicativo** (`AppUnauthorized`: segredo ou `client_id`). Não diz nada sobre a conta.
- **Erro da conta:** o canal recusou a credencial **da conta** (`Unauthorized`: acesso revogado, renovação inválida).
- **Disjuntor:** a regra que para as renovações de um canal quando muitas contas diferentes falham em pouco tempo.
- **Ambiente de origem:** o identificador do ambiente (produção, homologação) em que a conta foi conectada, gravado pela MKT-00b1.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplaces`, **quando** a varredura única roda, **então** os casos desta história passam: o recorrente de renovação não enfileira nada para ele; um job já enfileirado confere de novo e sai **sem decifrar token**; reautorizar e desconectar respondem 403 `module_not_released` (teste: casos acrescentados a `MarketplacesDisabledSweepTests`).
2. **Dado** todos os tenants e o catálogo, **quando** as migrations rodam, **então** só entram colunas aditivas: `refreshing_by` em `channel_account_tokens` e, em `catalog.marketplace_apps`, o segredo anterior cifrado com o prazo dele e a pausa do aplicativo com o motivo; a coluna `_cipher` nova está registrada na recifragem (teste: migration sobre cópia; recifragem).

### Renovação atômica
3. **Dado** uma chamada que precisa do acesso, **quando** a validade está dentro da margem configurada, **então** o serviço de tokens toma a **trava com dono** (`refreshing_until` e `refreshing_by`, condicionados à geração lida), chama o canal **fora** de transação de banco e grava os dois tokens, as validades, a geração + 1 e a trava nula num único `UPDATE` condicionado à geração **e ao dono**; quem não é mais o dono não grava nada (teste: integração, inclusive com a trava tomada por outro no meio).
4. **[Segurança]** **Dado** a configuração da renovação, **quando** a aplicação sobe, **então** o tempo limite da chamada de renovação é **menor que a duração da trava**, com folga mínima configurada; configuração em que a chamada pode durar mais que a trava **derruba a subida** com o motivo (teste: unidade da validação de configuração; S-6).
5. **Dado** várias renovações simultâneas da mesma conta, **quando** o conector de teste gira o token de renovação a cada uso, **então** o canal recebe **uma** chamada de renovação, todas as execuções saem com o acesso novo e a conta continua `Connected` (teste: integração de corrida com N execuções paralelas).
6. **Dado** uma falha **transitória** na renovação, **quando** ela acontece, **então** a trava é solta pelo dono, a nova tentativa usa espera crescente e o acesso atual segue em uso enquanto valer (teste: integração).
7. **[Segurança]** **Dado** um **erro da conta** na renovação (`Unauthorized`), **quando** ele acontece, **então** o serviço **relê a linha do token antes de marcar**: se a geração avançou (outra execução renovou), usa o token novo e nada muda; só se a geração é a mesma a conta vai a `AccessExpired` ("Acesso vencido"), publica `ChannelAccountStatusChanged` e avisa quem tem `marketplaces.create`, com a ação "Reautorizar" (teste: integração nos dois casos; S-6).
8. **Dado** o processo morto depois de o canal girar o token e antes da gravação, **quando** a trava vence, **então** a tentativa seguinte recebe erro da conta, relê, e a conta vai a "Acesso vencido" (risco residual aceito, ADR 0060 §3.4); a trava nunca fica presa (teste: integração simulando a queda).
9. **Dado** o job recorrente global de renovação, **quando** dispara, **então** enfileira um `TenantJob` por tenant com o módulo liberado, sempre com `tenantId`; o job renova o que vence na próxima janela, inclusive de conta **pausada por pessoa** (a pausa longa não derruba a conexão), e registra o aviso "O acesso à conta vence em {N} dias" quando falta menos que o prazo configurado para o fim da validade da renovação (teste: integração; `JobRulesTests`).

### Erro do aplicativo não é erro da conta
10. **[Segurança]** **Dado** um **erro do aplicativo** (`AppUnauthorized`) em qualquer renovação ou troca de código, **quando** ele acontece, **então** o aplicativo do canal é **pausado** no catálogo com o motivo, a plataforma recebe um alerta e **nenhuma conta muda de situação**: as contas seguem `Connected`, as renovações daquele canal param até a plataforma agir, e a tela da empresa diz "O {canal} está temporariamente indisponível no BemAqui. Não é um problema da sua conta e você não precisa fazer nada."; código de erro que a MKT-000 classificou como ambíguo é tratado como do aplicativo (teste: integração com dois tenants e o conector de teste devolvendo erro do aplicativo; S-1).
11. **[Segurança]** **Dado** o **disjuntor**, **quando** erros da conta acontecem em mais de N contas **diferentes** de um canal dentro da janela configurada, **então** as renovações daquele canal **param**, o aplicativo fica pausado com o motivo "muitas contas com erro", a plataforma recebe o alerta com a contagem e a lista de contas afetadas na janela, e nenhuma outra conta é marcada como "Acesso vencido" até um super admin retomar; N e a janela são configuração (teste: integração com N + 1 contas em tenants diferentes; S-1).
12. **[Segurança]** **Dado** a troca do segredo do aplicativo, **quando** o super admin informa o segredo novo (2FA no ato), **então** **o novo e o antigo valem juntos** até o prazo configurado: as chamadas usam o novo e, diante de erro do aplicativo, repetem **uma** vez com o antigo, sem pausar o aplicativo; "Concluir a troca" apaga o antigo, e o prazo vencido o apaga sozinho; nenhum dos dois volta em resposta, e a troca é auditada no catálogo (teste: integração com o conector de teste aceitando só o antigo, só o novo e os dois; S-1).
13. **[Segurança]** **Dado** o segredo do aplicativo, **quando** a varredura de arquitetura roda, **então** só o serviço de tokens o lê (`IMarketplaceDirectory.AppSecretAsync` tem um único chamador), e ele nunca chega ao conector como texto: vai dentro do autenticador (teste: arquitetura; S-12).

### Ambiente de origem e restauração
14. **[Segurança]** **Dado** uma conta cujo `origin_environment` é diferente do ambiente em que a aplicação roda (cópia do banco de produção em homologação, por exemplo), **quando** a aplicação sobe ou qualquer job do módulo a encontra, **então** a conta é posta em **"Pausada"** com o motivo "Conta copiada de outro ambiente. Reautorize para usar aqui.", **antes de qualquer chamada ao canal**: nada é renovado nem enviado com o token copiado, e só "Reautorizar" a traz de volta (teste: integração trocando o identificador de ambiente; S-6).
15. **Dado** o roteiro de restauração de backup em `docs/infra/`, **quando** esta história fecha, **então** ele ganha o item "contas de canal": o token de renovação restaurado pode já ter sido usado depois do backup; o que conferir (contas em "Acesso vencido" depois da restauração), o aviso aos lojistas para reautorizar e a regra do ambiente de origem (verificação: revisão do documento; S-6).

### Reautorizar
16. **[Segurança]** **Dado** uma conta em `AccessExpired`, `Connected` ou pausada por cópia de ambiente, **quando** aciono "Reautorizar" com `marketplaces.create` e 2FA no ato, **então** o fluxo é o da MKT-00b1 (PKCE, cookie de início, `state` com a conta); se o vendedor devolvido é o da conta, os tokens são trocados, o ambiente de origem passa a ser o atual e ela volta a `Connected`; se é outro, o token é revogado e a tela diz "Esta é outra conta do canal. Reautorize com a conta {apelido}."; os Proprietários recebem o e-mail de conta reautorizada (teste: integração; S-5).
17. **[Segurança]** **Dado** duas contas e dois tenants, **quando** tento reautorizar ou desconectar uma conta pelo id de outra empresa, **então** recebo 404; e o `state` de reautorização da conta A não conclui a conta B (teste: integração de IDOR entre contas e entre empresas).

### Desconectar e saída da empresa
18. **[Segurança]** **Dado** `marketplaces.delete`, **quando** aciono "Desconectar", **então** a tela pede o 2FA no ato e o nome da conta digitado e diz o efeito ("Os pedidos novos não serão importados e os anúncios deixam de receber estoque e preço. Pedidos e vínculos ficam guardados."); confirmado, a conta vai a `Disconnected`, a linha de tokens é **apagada**, o vendedor é liberado no índice, a revogação no canal é tentada sem bloquear se falhar, os Proprietários são avisados por e-mail e tudo é auditado; a conta nunca é apagada (teste: integração, inclusive com a revogação falhando).
19. **[Segurança]** **Dado** uma empresa **suspensa** ou com o módulo `marketplaces` **desligado**, **quando** passa o prazo configurado, **então** a rotina de saída tenta revogar o acesso no canal, **apaga o token** e **libera o vendedor no índice**, com registro no catálogo; antes do prazo, nada é renovado e o token fica cifrado e parado; religado o módulo depois do prazo, a conta aparece em "Acesso vencido" (teste: integração com o relógio controlado, nos dois motivos; S-12).

### Telas
20. **Dado** o detalhe da conta, **quando** abro, **então** vejo "Reautorizar" no cabeçalho quando a situação é "Acesso vencido" (ou no menu, quando conectada), "Desconectar" no menu com a confirmação do mesmo verbo, e o aviso "O acesso à conta vence em {N} dias" com o botão "Reautorizar"; no painel de plataforma, o aplicativo do canal mostra a situação (inclusive "pausado: {motivo}"), "Retomar", "Trocar segredo" e "Concluir a troca", sem nunca exibir segredo (teste: Vitest).
21. **Dado** as telas desta história, **então** têm carregando, vazio e erro; nenhuma usa a palavra "token"; a 400 px as confirmações ocupam a tela inteira; `Ajuda/canais-contas.md` ganha, no mesmo commit, "Acesso vencido", reautorizar, desconectar e "O canal está temporariamente indisponível" (teste: cobertura de ajuda; Vitest).

## Regras de negócio e técnicas
- **Erro do aplicativo não é erro da conta (S-1).** Só erro da conta, relido, leva a "Acesso vencido". Na dúvida, o erro é do aplicativo.
- **Classificar 401/403 como do aplicativo × da conta, com teste por código.** A fila (MKT-00d1) só pausa o aplicativo para todas as empresas com a recusa **corroborada** (empresas distintas na janela, pausa escalonada), mas quem decide se uma resposta 401/403 é "do aplicativo" ou "da conta" é o conector, e o erro errado derruba todo mundo (ou esconde um problema do aplicativo atrás de uma conta). Cada código de erro de credencial do canal precisa de uma linha na **tabela de códigos do CA 8 da MKT-000b** (segredo errado, `client_id` errado, renovação inválida, renovação já usada, acesso revogado) e de **um teste por código** que prove a classe devolvida (`AppUnauthorized` ou `Unauthorized`); o que a tabela não cobre é tratado como do aplicativo. Para o Mercado Livre, partir de `docs/integracoes/marketplaces/07-achados-mercado-livre.md` (ex.: `invalid_grant` mistura causas da conta e do aplicativo; `invalid_client`, `unauthorized_application` e `unauthorized_client` não são da conta).
- **Renovação fora de transação.** A chamada ao canal nunca segura transação de banco; a atomicidade vem da trava com dono, do tempo limite menor que a trava e da geração.
- **O segredo do aplicativo só é lido pelo serviço de tokens** (S-12).
- **Conta pausada por pessoa renova; conta com o módulo ou o canal desligado não renova.**
- **Token copiado não é usado.** A conta guarda o ambiente em que nasceu (S-6).
- **Todo número é configuração:** margem de renovação, duração da trava, tempo limite, aviso de vencimento, N e janela do disjuntor, prazo dos dois segredos, prazo da saída.
- **Transições auditadas.** Reautorizar e desconectar são de pessoa; a ida a "Acesso vencido" e a pausa por cópia de ambiente são automáticas e registradas como do sistema.
- **Jobs sempre com `tenantId`**, conferindo o módulo no início.
- **Nenhum dado real** em código, seed ou teste.

## O que muda
- **Colunas aditivas:** `channel_account_tokens.refreshing_by`; em `catalog.marketplace_apps`, segredo anterior cifrado, prazo dele, pausa e motivo.
- **Serviço de tokens:** renovação com trava com dono, releitura, classificação de erro e disjuntor.
- **Conector:** grupo de autorização, parte 2 (`RefreshAsync`) e a capacidade `RefreshRotates`; uso de `AppUnauthorized`.
- **Contrato** (`Platform.Contracts`): `IMarketplaceDirectory.AppSecretAsync` (atual e anterior), `PauseAppAsync`, `ResumeAppAsync`.
- **Endpoints:** reautorizar, desconectar; no painel de plataforma, trocar segredo, concluir a troca e retomar o aplicativo.
- **Jobs:** recorrente global de renovação e o `TenantJob` dele; rotina de saída (empresa suspensa ou módulo desligado); compensação do índice.
- **E-mail:** conta reautorizada e conta desconectada, aos Proprietários.
- **Front:** "Reautorizar", "Desconectar" e o aviso de vencimento no detalhe da conta; ações do aplicativo na plataforma; OpenAPI e cliente gerado.
- **Documentação:** item no roteiro de restauração; adendo à ADR 0008 (2FA para reautorizar e desconectar).

## Telas e estados
- **Conta do canal:** chip "Acesso vencido", "Reautorizar", "Desconectar" e o aviso de vencimento, conforme [telas](../integracoes/marketplaces/04-telas.md) §3.2.
- **Plataforma → aplicativo do canal:** situação, pausa com motivo, troca do segredo em dois passos.

## Plano de testes
- **Unidade:** regra da margem de renovação; validação "tempo limite menor que a trava"; classificação de erro (aplicativo, conta, ambíguo); contagem do disjuntor.
- **Integração (Testcontainers):** `ChannelTokenRenewalTests` com o conector de teste: renovação, trava com dono, corrida, falha transitória, erro da conta com e sem releitura, queda entre o canal e a gravação, erro do aplicativo (dois tenants), disjuntor, troca do segredo nos três casos, ambiente de origem, reautorizar com o mesmo vendedor e com outro, IDOR, desconectar com a revogação falhando, saída por suspensão e por módulo desligado.
- **Segurança:** canário de token e de segredo (o da MKT-00b1, repetido nos fluxos novos).
- **Regressão:** casos na varredura única; `ReencryptSecretsTests`; `JobRulesTests`; `OpenApiDocumentTests`.
- **Arquitetura:** um único leitor do segredo do aplicativo.
- **Vitest:** ações da conta, aviso de vencimento, tela do aplicativo.
- Sem teste de padrão repetido e sem E2E (MKT-01z).

## Fora do escopo
- Conectar a conta e guardar o token: **MKT-00b1**.
- Registro de saúde (`health_events`) e o chip de saúde: **MKT-00d2** (aqui a falha vira aviso e mudança de situação).
- A fila de chamadas que pede a renovação diante de `Unauthorized`: **MKT-00d1** (ela usa a porta `IChannelTokens`, implementada aqui).
- O conector do Mercado Livre e os códigos de erro reais: **MKT-01a**, com a tabela da MKT-000.
- Copiar os vínculos de uma conta desconectada para a conta nova.
- E2E: **MKT-01z**.

## Pontos em aberto
- **Saída com o módulo desligado × regra dos jobs (S-12 e revisão §7).** A revisão §7 diz que a eliminação de dado pessoal é a **única** rotina do módulo que roda com ele desligado; a S-12 pede revogar e apagar o token no prazo. Premissa: a saída é tratada como parte da mesma exceção (apagar credencial é eliminação), roda pela plataforma com `tenantId` e fica registrada na ADR 0060. A confirmar.
- **Prazo da saída (S-12, [PO]).** Premissa: 30 dias, configurável.
- **Retomar depois do disjuntor.** Premissa: é ação de super admin; as contas marcadas "Acesso vencido" dentro da janela ficam listadas no alerta e são conferidas uma a uma, sem volta automática.
- **Fechado (S-6) — conta pausada renova?** Pausada por pessoa renova; módulo ou canal desligado não renova; conta de outro ambiente não renova.
- **Fechado (S-1) — falha definitiva na renovação.** Deixou de ser "qualquer `Unauthorized`": só erro da conta, depois da releitura.
- **Fechado — `SecretsStartupCheck`.** Não lista tipos; nada muda nele (ver MKT-00b1).
- **Fechado — tamanho.** A MKT-00b foi dividida em 00b1 e 00b2 (revisão §2.2).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), como MKT-00b, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a MKT-00b foi dividida, e esta parte fica com renovar, reautorizar e desconectar; erro do aplicativo × da conta, disjuntor e troca do segredo com novo e antigo juntos (S-1); trava com dono, tempo menor que a trava, releitura, ambiente de origem e roteiro de restauração (S-6); saída da empresa e leitor único do segredo (S-12); e-mail aos Proprietários na reautorização e na desconexão (S-5); "Acesso vencido" e "token" fora da tela (§6); casos na varredura única (A-13). 21 critérios. | Claude |
| 04/12/2026 | 0.3 | Achado I-2 da revisão de segurança da MKT-00d1: exigência de classificar 401/403 como do aplicativo × da conta, com teste por código, citando a tabela do CA 8 da MKT-000b e o documento 07 (a fila só pausa o aplicativo com corroboração). | Claude |

## Pendências da revisão de segurança (PR #364, 05/12/2026)
- Os itens 1 a 6, 8 e 11 da revisão foram corrigidos no próprio PR (disjuntor por empresas e vendedores com pausa temporária, pausa indeterminada só em degrau alto, desconexão sem chamar o canal em conta de outro ambiente, `Marketplaces__EnvironmentId` obrigatório, prazo único da renovação, fila sem esperar a trava, conflito de versão como 409 e transação na troca do segredo e na retomada).
- **Itens 7, 9, 10 e 12 da revisão** ficam como pendência, a tratar em história própria antes do primeiro conector real:
  - **7.** Quando o canal gira o token e devolve validade acima do teto ou escopo grande demais, o `CheckTokens` descarta o par novo, mas o token de renovação antigo já foi gasto, e a conta vai a "Acesso vencido". Avaliar limitar a validade ao teto em vez de descartar, ou ao menos registrar no log "par descartado".
  - **9.** Se alguém desconecta enquanto uma renovação está em voo, a revogação acontece antes e o par novo não é gravado, porque a linha sumiu. Esse token fica válido no canal, só em memória. Risco residual aceito.
  - **10.** A liberação do vendedor no índice, na desconexão, é feita depois do commit e por melhor esforço. Se falhar, o vendedor fica preso até a plataforma usar "Liberar vendedor". Criar um job de repetição ou um alerta.
  - **12.** Se o banco do tenant não existe mais (empresa encerrada), o `MarketplaceSellerExitJob` falha todo dia e a entrada do índice nunca é liberada. Liberar a entrada no catálogo mesmo assim.
