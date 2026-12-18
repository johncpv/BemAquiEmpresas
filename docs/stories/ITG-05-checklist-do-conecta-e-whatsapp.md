# ITG-05 — Checklist do Conecta e do WhatsApp (P)

- Situação: implementada (18/12/2026), aguardando revisão, merge e deploy.
- Decisões provisórias do PO (registradas no pedido da story):
  1. Só passos de dentro, derivados do dado, sem anotação manual e sem tabela nova. Portanto, sem migration.
  2. "Vence em N dias" usa o limiar de 30 dias da ITG-02. Suspensa é crítico e entra na pauta `settings.integrations_stalled` **se o cartão puder parar**;
     segue-se o "pode parar" da ITG-02 (só Inter e fiscal), justificado abaixo.
  3. Visível só com o módulo `conecta` visível ao usuário: ADR 0046 mais a camada 2 que a ITG-02 já aplica.

## História
Como Proprietário, quero ver na Central os passos para ligar o Conecta e os avisos pelo WhatsApp, com a situação da conexão, para saber o que falta e
quando autorizar de novo.

## Critérios de aceite
1. Passos: código de pareamento, conectar, autorizar, ativar o número no Conecta, ligar os avisos; com a situação da conexão (Suspensa, vence em N dias).
2. Só aparece com o módulo `conecta` visível.

## Como ficou
- **Catálogo (CA 1, decisão 1):** todos os passos são `Data`, sem anotação e sem tabela (sem migration):
  - Conecta: `pairing_code` (quem faz: "o administrador do Conecta"), `connected`, `authorized`. O `pairing_code` era `Outside` sem anotação na ITG-02 e
    passou a ser derivado: só a conexão prova que o código foi usado.
  - WhatsApp: `conecta_ready`, `number_active` (quem faz: "a empresa, no Conecta"), `enabled`.
  - A seção **Passos na Central** das duas ajudas tem um item por passo, na ordem (`IntegrationCatalogRulesTests` confere).
- **Fonte do Conecta (`ConnectedAppsIntegrationStatusSource`, Identity, `UserScoped` mantido):**
  - Código de pareamento e conectar ficam feitos com a conexão não revogada (ativa ou suspensa); autorizar, só com a ativa. Desconectada (inclusive por
    segurança), os três voltam a pendentes: o caminho recomeça com um código novo.
  - O passo `authorized` leva a situação em `Note`: "Suspensa: <motivo>", "A autorização vence em N dias. Autorize de novo para não parar." (30 dias ou
    menos, o limiar da ITG-02) ou "Autorizada até dd/mm/aaaa.".
  - O motivo só entra na suspensa: é texto fixo da plataforma (`AppConnectService.Texts`: "Quem autorizou perdeu o acesso" ou "Autorização vencida…").
    O motivo da conexão ativa tem o nome de quem autorizou e a conta do Conecta e **não** entra.
  - Suspensa passou de alerta a **crítico** no cartão do Conecta (decisão 2). Os aplicativos parceiros seguem como na ITG-02 (alerta), fora do escopo.
- **Fonte do WhatsApp (`WhatsAppIntegrationStatusSource`, BuildingBlocks, por tenant):**
  - `WhatsAppSettingsService.CentralAsync` dá o retrato da tela sem a lista de mensagens, mais `NumberConfirmed` e o vencimento da autorização do Conecta.
  - `number_active`: feito quando alguma mensagem já foi confirmada pelo Conecta (enviada, entregue ou lida; só o aviso do Conecta move a mensagem para
    esses estados). Até lá, "O BemAqui confirma quando a primeira mensagem sair pelo Conecta.", e o cartão ligado diz para conferir o número no Conecta.
  - `conecta_ready` leva a situação da conexão: "Conexão do Conecta suspensa…", "Autorize de novo para o Conecta mandar WhatsApp." (sem o escopo ou o
    aviso) ou "A autorização do Conecta vence em N dias." (30 dias ou menos).
  - Cartão: Conecta suspenso com os avisos ligados é **crítico** (as mensagens não saem); desligado, alerta. Ligado com a autorização vencendo em 30 dias:
    alerta "Autorizar de novo: vence em N dias", com **Autorizar de novo** levando à página do Conecta.
  - `ConectaConnectionInfo` (contrato do BuildingBlocks, implementado pelo Identity) ganhou `ReconsentDueAt` opcional: só a data.
- **Pauta (decisão 2):** o Conecta e o WhatsApp continuam com `CanStall = false`, como a ITG-02 marcou. Motivos: (1) a ITG-02 reservou a pauta "destrava"
  às integrações com efeito no dinheiro e no fiscal (Inter e fiscal); (2) a suspensão já avisa os Proprietários no sino na hora em que acontece
  (`AppConnectionLifecycle.SuspendAsync` → `NotifyOwnersAsync`), e o aviso antes do vencimento já existe (`ConnectedAppJobs`, `NotifyOnceAsync`):
  repetir na pauta seria o mesmo caso do A1 vencendo, que não repete `fiscal.certificate_expiring`; (3) o ERP funciona sem o Conecta. O crítico fica no cartão, no topo da Central.
- **Visibilidade (CA 2, decisão 3):** sem código novo. O agregador da ITG-02 já esconde o cartão com o módulo `conecta` fora de todos os perfis (ADR
  0046), mostra o cadeado no perfil e fora do plano e só entrega o cartão com o módulo habilitado em algum grupo de quem pede (camada 2) e a leitura do
  cartão (camada 3). O teste `Settings.IntegrationOverviewTests.Modulo_oculto_nao_gera_cartao_nenhum` já cobre o Conecta e o WhatsApp.
- **Cache da Central:** invalidado ao ligar e desligar os avisos (`WhatsAppSettingsService.SetAsync`) e quando a conexão do Conecta muda: conexão nova
  (`OAuthTokenService`, depois do commit), revogada ou suspensa (`AppConnectionLifecycle.AfterSave`, chamado pela tela, pelos jobs e pelo `/oauth/revoke`).
- **Tela:** sem mudança. O expansor **Passos** da ITG-04 já mostra o passo `Data` com "Quem faz: …" e a situação (`Note`); estados, 400 px e tokens de cor
  continuam os da Central. O contrato da Central não mudou (só valores); OpenAPI e Orval sem mudança.
- **Ajuda:** `configuracoes-integracoes-conecta.md` e `configuracoes-integracoes-whatsapp.md` ganharam os passos novos e a seção **Checklist na Central**;
  `configuracoes-integracoes.md` explica o checklist dos dois cartões.

## Lacunas
- **Número ativado no Conecta é inferido:** o ERP não tem sinal direto do cadastro do número no Conecta. A prova é a primeira mensagem confirmada pelo
  Conecta; antes de ligar os avisos e de sair a primeira mensagem, o passo fica pendente com o texto explicando. Quando o Conecta avisar o estado do número
  (evento novo), o passo pode usar esse aviso.
- **Mensagem confirmada não invalida o cache:** o aviso do Conecta que muda a mensagem para enviada chega por webhook; o passo `number_active` aparece em
  até 30 s (o tempo do cache), como os canais e os eventos da ITG-02. A suspensão por vencimento roda no job e invalida o cache da instância do job; nas
  outras, os mesmos 30 s.
- **Código de pareamento e conectar andam juntos:** o código é usado no mesmo fluxo que cria a conexão; o ERP não grava o código (nem deve) antes disso.
  Os dois passos ficam feitos ao mesmo tempo.
- **E2E:** fica para a ITG-99, como no backlog.

## Testes
- Unidade: `Settings.ConectaChecklistRulesTests` (ordem e origem dos passos; sem conexão; ativo com "Autorizada até" sem quem autorizou nem a conta; vence
  em 30 dias e amanhã; suspenso crítico com o motivo da plataforma e sem pauta; desconectado volta ao começo; parceiro suspenso continua alerta; WhatsApp
  com o número pendente e confirmado; autorização vencendo em 30 e 31 dias; Conecta suspenso com e sem os avisos ligados; sem Conecta e sem escopo).
- Integração: nenhuma nova. Não há regra de acesso própria; a visibilidade (CA 2) já é coberta por `Settings.IntegrationOverviewTests`.
- Front (Vitest): nenhum novo, a tela não mudou.
