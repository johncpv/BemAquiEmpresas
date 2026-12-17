# ITG-02 — Central de integrações: página de entrada com cartões e situação (M)

- Situação: implementada (15/12/2026), aguardando revisão, merge e deploy.
- Decisões provisórias do PO (registradas no pedido da story): só o que existe, regra única do ADR 0046; "aviso sem chegar" em 3 dias úteis; certificado
  "vencendo" em 30 dias; item na pauta para `settings.edit`; sem anotação de passos de fora (ITG-03); Inter agregado com expansor por conta; empresa de
  teste com "Simulado". Parecer de UX seguido (cartão, ordem, faixa lateral, 400 px, estados, falha parcial).

## História
Como Proprietário, quero ver num lugar só quais integrações tenho, o que falta e o que está parado.

## Critérios de aceite
1. Configurações → Integrações abre na Central; as abas atuais continuam. Um cartão por integração dos módulos visíveis ao usuário (ADR 0046).
2. Chip de situação e próximo passo calculados do dado (sem estado digitado).
3. Catálogo de integrações declarado em código (como o `ModuleCatalog`): chave, módulo dono, passos, de onde vem a situação de cada passo, chave da ajuda. Sem tabela.
4. O texto de cada passo vem da ajuda (`Ajuda/*.md`), com os termos do `BusinessVocabulary` onde couber.
5. Estados de carregando, vazio ("Nenhuma integração disponível no seu plano", com o que existe) e erro; 400 px; tema claro e escuro; nenhuma cor literal.
6. Quem só vê Configurações enxerga a situação; ações só do Proprietário.
7. Item na pauta do Proprietário quando uma integração está parada (certificado vencendo, pedido recusado, aviso sem chegar).

## Como ficou
- **Contrato (BuildingBlocks, `Integration/Overview`):** `IIntegrationStatusSource` no padrão do `IAgendaSource` (chaves estáticas, uma fonte por
  integração, `TryAddEnumerable` no módulo dono); `IntegrationOverviewService` agrega na leitura, sem tabela (cache curto, ver "Revisão de segurança"): módulo oculto some, módulo no perfil e
  fora do plano vira cartão com cadeado (`Locked`), liberado só com uma das leituras do cartão; fontes em sequência, cada uma com tempo limite
  (`IntegrationOverview:SourceTimeoutMs`, 1,5 s); a que falha vira cartão `Failed` ("Não foi possível carregar a situação de …") e os outros aparecem.
  Ordem: crítico, alerta (e a falha), informativo, ok, não começou, cadeado; no empate, a do catálogo.
- **Catálogo (CA 3):** `IntegrationCatalog` com Banco Inter, Emissor fiscal e A1, Conecta, WhatsApp, Aplicativos parceiros, Canais de venda e Eventos
  recebidos: chave, módulo dono, nome, tela de detalhe, chave da ajuda, leituras que veem o cartão, passos (`Data` ou `Outside`) e se pode parar (Inter e fiscal).
- **Texto dos passos (CA 4):** cada ajuda de integração ganhou a seção **Passos na Central**, um item por passo, na ordem do catálogo; o front lê a ajuda já
  com os termos do perfil resolvidos (`useListHelp`). `IntegrationCatalogRulesTests` confere item por passo, módulo e leitura do catálogo e uma fonte por chave.
- **Fontes (só leitura, sem segredo):**
  - Financeiro (`InterIntegrationStatusSource`): um cartão para todas as contas 077 ("2 contas · 1 vencendo") e uma linha por conta no expansor. Não
    conectada → certificado vencido/vencendo (30 dias) → teste → Sandbox → liberação da cobrança real (recusada/suspensa/pedida/não pedida) → aviso de
    pagamento desligado → aviso sem chegar → funcionando.
  - Fiscal (`FiscalIntegrationStatusSource`): chave do Emissor → teste → A1 guardado (nunca o "atualizar", que chama o Emissor) → liberação → ligar a produção.
  - Identity (`ConnectedAppsIntegrationStatusSource`): Conecta e aplicativos parceiros pela mesma lista da pílula Aplicativos (filtrada por quem pede).
  - BuildingBlocks: WhatsApp (o retrato da tela do WhatsApp) e Eventos recebidos (parados e com falha em 30 dias).
  - Canais de venda (`ChannelsIntegrationStatusSource`): acesso vencido é crítico, pausada é alerta.
- **Liberação:** `IProductionReleaseSnapshots` (BuildingBlocks) implementado pela Plataforma (`ProductionReleaseSnapshots`), com a mesma regra da LIB-01 e só
  leitura (não derruba pedido nem audita). Os códigos de situação passaram a vir de `ProductionReleaseStateCodes` (a Plataforma aponta para eles).
- **Ações (CA 6):** o botão do cartão leva à tela da ação (nunca ação inline com 2FA); só sai para quem tem `settings.edit`; pedir liberação só para o
  Proprietário e nunca na empresa de teste.
- **Pauta (CA 7):** `IntegrationsAgendaSource` (Plataforma), categoria `settings.integrations_stalled` (`settings.edit`, nível "destrava"): uma linha por motivo
  (certificado do Inter vencendo ou vencido, liberação recusada ou suspensa, aviso sem chegar), cada uma com o link da tela que resolve. Calcula só as
  integrações que podem parar. O A1 vencendo não repete: já é `fiscal.certificate_expiring`.
- **Endpoint:** `GET /api/v1/settings/integrations/overview` (módulo `settings`, `settings.view`, `no-store`).
- **Tela:** `/app/configuracoes/integracoes` deixou de redirecionar para Eventos e virou a Central; `IntegrationsNav` ganhou **Visão geral** como primeiro
  chip. Cartão com ícone, nome, chip (tom + texto), próximo passo, resumo, botão com verbo, **Ver detalhes**, expansores **Ver contas**/**Ver partes** e
  **Passos**; faixa lateral vermelha no crítico e âmbar no alerta; coluna única e botões de largura total a 400 px; chip **Simulado** na empresa de teste;
  cadeado com **Saiba mais** levando à tela padrão. Ajuda nova `Ajuda/configuracoes-integracoes.md` com "Antes de começar (fora do sistema)" apontando as
  seções da ITG-00.

## Revisão de segurança (15/12)
- **Camada 2 por cartão:** além da leitura do catálogo (Inter `settings.view` ou `finance.view`; fiscal `settings.view`, como a tela atual), o cartão só sai
  com o módulo dono liberado no tenant **e** habilitado em algum grupo de quem pede. A regra é `EffectivePermissions.HasModule` (alguma ação do módulo na
  efetiva, que só leva ação de grupo com o módulo habilitado e liberado), a mesma da ajuda (`HelpAccess`, que passou a usá-la); vem do mesmo
  `IPermissionService` com cache versionado do `PermissionHandler`. O cadeado (no perfil e fora do plano) continua só com chave, nome e link.
- **Cache de 30 s (`IntegrationOverview:CacheSeconds`, zero desliga):** o resultado bruto de cada fonte fica no `IMemoryCache` por tenant (`IntegrationOverviewCache`);
  o filtro de módulo e permissão por usuário roda depois, para a Central e para a pauta. A fonte por tenant recebe `UserId` vazio e `EffectivePermissions.None`
  (não tem como depender de quem pede); a que depende (`ConnectedAppsIntegrationStatusSource`, lista filtrada pela permissão) marca `UserScoped` e fica no
  cache por tenant e usuário. Falha da fonte não fica guardada. Invalidação explícita (sobe a geração do tenant) ao salvar, trocar, testar ou desligar a
  credencial do Inter, ao salvar ou testar a integração fiscal, ao pedir liberação (ou o pedido cair) e nas decisões do admin (aprovar, recusar, suspender).
  Vale na instância que gravou; nas outras, e para o A1, os canais, o WhatsApp e os eventos, os 30 s bastam.
- **Log:** a falha da fonte vai ao logger com a exceção (`LogWarning(ex, …)`), o tipo da fonte e as chaves; sem `ex.Message` interpolado.
- **CancellationToken:** a assinatura do contrato (`StatusAsync(IntegrationStatusRequest, CancellationToken)`) já obriga toda fonte a receber o token; sem
  teste de arquitetura extra.
- **Sem rate limit dedicado:** o endpoint exige `settings.view` e o cache de 30 s limita o custo de GETs repetidos às consultas de uma rodada por tenant.
- **`ReasonText` do Conecta é texto da plataforma:** vem de `AppConnectService.Texts` (textos fixos) ou do `RevokedReason` gravado pelo `AppConnectionLifecycle`
  com os modelos de `AppNotificationTexts` (nome do aplicativo do catálogo) e os textos de quem desconectou; nada vem do parceiro.
- **Índice `(Status, ReceivedAt)` nos eventos recebidos:** fica para quando o volume crescer (a fonte de Eventos olha só 30 dias e o cache limita a frequência).

## Para a ITG-03 a 06
- Os passos de fora já estão no catálogo (`Outside`, `Done` sempre nulo); a ITG-03 acrescenta a anotação ("Pedi ao Inter em…") e o prazo.
- A linha por conta do Inter (`IntegrationItem.Steps`) é o checklist por conta da ITG-03 CA 6; o expansor **Passos** é o lugar do checklist.
- A ITG-06 pode gerar o PDF a partir do catálogo + seção **Passos na Central** + a situação de hoje, sem segredo.

## Lacunas
- **Dias úteis sem feriado:** a janela do "aviso sem chegar" conta de segunda a sexta; feriado nacional ou municipal não entra (não há calendário de feriados
  barato para todos os tenants). Num feriado, o alerta pode sair um dia antes.
- **"Aviso sem chegar" é proxy:** o Inter só avisa mudança de situação do boleto; boleto emitido sem pagamento no período também não gera aviso. A regra é a
  da decisão 2 do PO e fica provisória até a primeira semana de operação real.
- Sem "Pedir liberação" de módulo (LIB-03) e sem anotação de passos de fora (ITG-03), como decidido.

## Testes
- Unidade: `IntegrationOverviewTests` (BuildingBlocks: ordem, tom mais grave, janela de 3 dias úteis, passo de fora nunca marcado) e
  `IntegrationStatusRulesTests` (Inter agregado e por conta, 30 dias, aviso sem chegar, liberação recusada; fiscal do não configurado ao emitindo).
- Integração (Testcontainers): `Settings.IntegrationOverviewTests` (Inter vencendo primeiro, sem segredo, ação e pauta; quem só vê sem botão nem pauta;
  módulo fora do plano com cadeado e fonte com falha sem derrubar as outras; `settings.view` sem o Financeiro no grupo não recebe o Inter, com o cache cheio).
- Arquitetura: `IntegrationCatalogRulesTests` e a categoria nova em `AgendaRulesTests`.
- Front (Vitest): `overview.test.tsx` (carregando, erro, vazio, cartão com ação e expansor, falha parcial, cadeado, Simulado).
