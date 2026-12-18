# ITG-04 — Checklist guiado do fiscal: Emissor, certificado A1 e contadora (M)

- Situação: implementada (18/12/2026), aguardando revisão, merge e deploy.
- Decisões provisórias do PO (registradas no pedido da story):
  1. Passos de fora anotados com a data, como na ITG-03, mas **sem prazo de espera**: nenhum deles depende de aprovação de terceiro com prazo.
  2. Anotação em tabela própria do módulo Fiscal, no mesmo formato da ITG-03, **sem conta** (uma integração fiscal por empresa). As regras comuns (passo de
     fora do catálogo, data) foram extraídas para o BuildingBlocks, sem mudar a ITG-03.
  3. "Quantos campos faltam conferir" vem da conferência que já existe em Configurações → Fiscal; o passo fica feito quando não falta nenhum.
  4. Passo "chave do Emissor": "Quem faz: o suporte do BemAqui", com a situação derivada da integração.
  5. NFS-e e prefeitura: só apareceria se a empresa emitisse serviço, mas o código não tem sinal confiável disso (ver Lacunas). O passo aparece sempre, com
     "só se a empresa emite NFS-e" no texto.

## História
Como Proprietário, quero um checklist do fiscal que diga o que fazer fora e dentro do sistema, na ordem, para ligar a emissão com valor fiscal sem travar
no meio.

## Critérios de aceite
1. Passos de fora (A1, respostas da contadora, dados da prefeitura para NFS-e, CNAE) e de dentro (integração ativa, campos conferidos, A1 enviado, regras
   ativas, liberação, ligar a emissão, primeira nota).
2. O passo da contadora oferece "Baixar para a contadora" e mostra quantos campos faltam conferir.
3. O passo "chave do Emissor" diz quem faz (o BemAqui) e a situação.
4. O passo "Liberação" usa a LIB-02.

## Como ficou
- **Catálogo (CA 1):** o fiscal passou a ter 12 passos, na ordem do roteiro: `certificate_a1`, `accountant`, `city_hall`, `cnae` (de fora), `emitter_key`,
  `connection`, `settings_confirmed`, `certificate`, `tax_rules`, `release`, `production_on`, `first_invoice`. A seção **Passos na Central** da ajuda do
  Emissor fiscal tem um item por passo (`IntegrationCatalogRulesTests` confere).
- **Contrato da Central (BuildingBlocks):** `IntegrationStepDefinition` ganhou `Who` (quem faz, declarado no catálogo) e `IntegrationStepState` ganhou `Who`,
  `Pending` (quantos itens faltam) e `Note` (a situação do passo dita pela fonte). Todos opcionais e sem segredo; as outras fontes não mudaram.
- **Regras comuns:** `IntegrationOutsideStepRules` (BuildingBlocks) tem a regra do passo (só passo de fora do catálogo da integração), da data (obrigatória,
  não futura, até 366 dias atrás, hoje em America/Sao_Paulo) e a mensagem do 409. O `InterOutsideStepService` passou a usá-la, com as mesmas constantes
  públicas de antes.
- **Tabela (Fiscal):** `fiscal.fiscal_outside_steps` (id Guid v7, `integration_key`, `step_key`, `done_on` `date`, quem criou e quando, quem alterou e
  quando), `IAuditable`, registrada no `AuditableEntityRegistry` (módulo `settings`, como a `FiscalIntegrationSettings`). Índice único em (integração,
  passo). Migration aditiva `FiscalOutsideStepsItg04`, escrita à mão (migration, Designer e snapshot coerentes), como a da ITG-03.
- **Endpoints** (módulos `settings` e `fiscal` liberados):
  - `PUT /api/v1/settings/integrations/fiscal/outside-steps/{stepKey}` com `{ doneOn }` (`settings.edit`): grava ou corrige a data.
  - `DELETE /api/v1/settings/integrations/fiscal/outside-steps/{stepKey}` (`settings.edit`): desfaz; sem anotação, 404.
  - 422 para passo que não é de fora do catálogo do fiscal (`integration_step_not_outside`) e para data ausente, futura ou de mais de um ano
    (`integration_step_date_invalid`). Concorrência no índice único ou na linha já apagada: 409 `integration_step_concurrent`, sem gravar nada. Uma única
    gravação por requisição. Sem 2FA de novo (só anotação, sem efeito no Emissor).
  - Anotar e desfazer invalidam o cache da Central do tenant.
- **Fonte do cartão (`FiscalIntegrationStatusSource`):**
  - Passos de fora: anotados, ou provados pelo dado (o A1 enviado prova o A1 comprado; nenhum campo a conferir prova as respostas da contadora; a seção NFS-e
    conferida prova os dados da prefeitura; o CNAE principal conferido prova o CNAE).
  - `accountant` e `settings_confirmed` levam `Pending` = campos a conferir, contados como a tela de Configurações → Fiscal conta ("N de M campos
    conferidos": todos os campos, valor conferido pelo hash). `settings_confirmed` fica feito com zero (CA 2, decisão 3).
  - `emitter_key` leva `Who` = "o suporte do BemAqui" e a situação: "Aguardando a chave do suporte do BemAqui…" ou "Chave recebida do suporte do BemAqui e
    salva." (CA 3).
  - `tax_rules`: pelo menos uma regra ativa e todas as ativas conferidas (a mesma regra da pré-condição da LIB-02), com quantas faltam.
  - `release` vem da LIB-02 (`fiscal_environment_allowed`) e diz o pedido em curso: pedido, recusado com o motivo ou suspenso (CA 4).
  - `production_on`: o ambiente de Configurações → Fiscal em Produção (o diálogo "Ligar a emissão com valor fiscal"). `first_invoice`: alguma nota
    autorizada em produção.
  - Próximo passo propositivo: em homologação com campos a conferir, o cartão diz "Faltam N campos a conferir com a contadora…" com **Conferir campos**
    (Configurações → Fiscal) em vez de **Pedir liberação**; liberada, **Ligar a emissão** leva a Configurações → Fiscal; ligada sem nota, sugere emitir a
    primeira nota real.
- **Tela (expansor Passos da Central):** o `OutsideStep.tsx` da ITG-03 passou a servir os dois checklists (`integration`: `inter` ou `fiscal`); no fiscal,
  anota só com a data (sem conta). Cada passo mostra "Quem faz: …" e a situação dita pelo backend. O passo da contadora mostra "Faltam N campos a conferir com a
  contadora." e **Baixar para a contadora** (o mesmo PDF de Configurações → Fiscal; só para quem edita as Configurações, como lá). Quem só vê enxerga as
  anotações e a contagem, sem botões. Estados de carregando, vazio e erro continuam os da Central; o erro da anotação e do PDF aparece na linha. Coluna única a
  400 px, botões de 44 px, só tokens de cor.
- **Ajuda:** `configuracoes-integracoes-emissor-fiscal.md` ganhou os 12 itens de **Passos na Central** e a seção **Checklist na Central**;
  `configuracoes-integracoes.md` explica o checklist do fiscal.

## Lacunas
- **NFS-e só para quem emite serviço (decisão 5):** não há sinal confiável. O perfil de negócio não serve (a fábrica emite NFS-e da instalação, venda mista);
  o escopo `nfse:emitir` da chave só existe depois da chave; a venda mista tem uma opção só. O passo `city_hall` aparece sempre, com "só se a empresa emite
  NFS-e" no texto da ajuda. Quando existir um "emite serviço" na configuração fiscal, o passo pode virar "não se aplica".
- **Contagem dos campos:** segue a tela ("N de M campos conferidos", todos os campos). Mudar um valor conferido (inclusive o ambiente ao ligar a produção)
  volta o campo para "A confirmar com a contadora", e o passo volta a contar.
- **Primeira nota:** vale qualquer nota autorizada em produção (NF-e ou NFS-e).
- **409 no teste de integração:** o teste dispara anotações simultâneas e confere que nenhuma vira 500 e que fica uma linha só; o 409 em si depende da
  corrida acontecer.
- **E2E:** fica para a ITG-99, como no backlog.

## Revisão de segurança
- **M1 (corrigido): produção pelos dois ambientes.** O cartão calculava "emissão ligada em produção" só por Configurações → Fiscal, ignorando o ambiente do
  emitente no Emissor (o real na SEFAZ, gravado no teste da conexão). `FiscalIntegrationFacts` leva os dois (`IssuerEnvironment` e `CompanyEnvironment`);
  o passo `production_on` só fica feito com a liberação e os dois em produção. Emitente em produção e empresa em homologação (nota com valor fiscal sem
  financeiro nem estoque): **crítico** "Ambientes divergentes", antes do A1 vencendo e da liberação, com a ação para Configurações → Fiscal e o motivo
  `fiscal_environment_mismatch` na pauta `settings.integrations_stalled` (sem categoria nova). Empresa em produção e emitente em homologação: **alerta**
  "Emitente em homologação", com "Quem faz: o suporte do BemAqui".
- **B1 (corrigido): cache da Central.** `FiscalSettingsService` (salvar, conferir e desfazer conferência) e `TaxRuleService` (criar, editar, ativar,
  desativar e conferir) invalidam o cache da Central, como o `FiscalIntegrationService`. O envio do certificado A1 continua dependendo dos 30 s do cache.
- **B2 (corrigido): ação pelos críticos.** "Conferir campos" no lugar de "Pedir liberação" só quando falta algum campo crítico de NF-e (os mesmos da LIB-02,
  `FiscalProductionEvidence`); o total segue no texto ("Faltam N campos…").
- **B3 (não corrigido, cosmético):** registrado aqui, sem mudança de código.

## Testes
- Unidade: `IntegrationStatusRulesTests` (ordem dos 12 passos; contadora e campos conferidos com a contagem; regras a conferir; A1 enviado prova o A1
  comprado; chave do Emissor com quem faz e a situação; pedido de liberação da LIB-02 no passo; próximo passo "Conferir campos" e "primeira nota real"; as duas divergências de ambiente; "Pedir liberação" sem crítico pendente).
- Integração (Testcontainers): `Settings.FiscalChecklistTests` (anotar, corrigir e desfazer com auditoria, histórico e reflexo na Central; passo de dentro,
  desconhecido e data futura, antiga ou ausente 422; anotações simultâneas sem 500 e sem duplicar; quantos campos faltam antes e depois de conferir).
- Front (Vitest): `outside-step.test.tsx` (contadora com a contagem e "Baixar para a contadora"; anotar só com a data; desfazer sem conta; quem só vê).
