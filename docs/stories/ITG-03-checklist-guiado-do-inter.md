# ITG-03 — Checklist guiado do Banco Inter (M)

- Situação: implementada (18/12/2026), aguardando revisão, merge e deploy.
- Decisões provisórias do PO (registradas no pedido da story):
  1. A anotação do passo de fora é por conta 077. Antes de existir conta do Inter, fica "sem conta" (`bank_account_id` nulo) e é adotada pela primeira conta do
     Inter cadastrada.
  2. Quem anota e desfaz: `settings.edit` (a mesma regra das ações da Central), com auditoria. A data não pode ser futura nem de mais de um ano atrás (366 dias).
     Desfazer é permitido e auditado.
  3. Prazo em dias úteis de segunda a sexta, sem feriado (a mesma lacuna da ITG-02). Com 15 dias úteis (como no roteiro), a tela sugere o texto pronto para
     cobrar o gerente (só copiar; o sistema não envia nada). Passados 30, vira alerta.
  4. Os textos ("Marque" e "Não marque", o texto de cobrança e o link do Internet Banking) vêm da ajuda (`Ajuda/*.md`), sem tabela de conteúdo.
  5. O prazo de 30 dias úteis vencido entra na pauta `settings.integrations_stalled` como mais um motivo, sem categoria nova.

## História
Como Proprietário, quero um checklist do Banco Inter que diga o que fazer fora e dentro do sistema, na ordem, e acompanhe o prazo do banco, para não travar
no meio.

## Critérios de aceite
1. Passos de fora (pedir a integração, aguardar a aprovação, baixar certificado e chaves) e de dentro (conta 077, credencial, teste, liberação, aviso de
   pagamento, cobrança conferida, primeiro boleto), na ordem.
2. Passo de dentro marca sozinho; passo de fora é marcado pelo Proprietário com a data ("Pedi ao Inter em…"), só anotação, com auditoria.
3. Com o pedido anotado, a tela mostra "há N dias úteis; o Inter informa até 30" e, passado o prazo, sugere o texto pronto para cobrar o banco.
4. Lista "Marque" e "**Não marque**" com os nomes da tela do Inter; link do Internet Banking; texto pronto para copiar.
5. O passo "Liberação" usa a LIB-01.
6. Uma conta por checklist (a integração é por conta, ADR 0032).
7. Depois de funcionando, mostra validade do certificado, último aviso e última conferência.

## Como ficou
- **Catálogo (CA 1):** o Inter passou a ter 10 passos, na ordem do CA: `bank_request`, `bank_approval`, `bank_files` (de fora), `account`, `credentials`,
  `test`, `release`, `payment_notice`, `billing_reviewed`, `first_slip`. A seção **Passos na Central** da ajuda do Inter tem um item por passo
  (`IntegrationCatalogRulesTests` confere). `IntegrationCatalog.IsOutside` diz o que pode ser anotado.
- **Contrato da Central (BuildingBlocks):** `IntegrationStepState` ganhou `DoneOn` (data anotada) e `Wait` (`IntegrationStepWait`: dias úteis, prazo, cobrar,
  vencido); `IntegrationItem` ganhou `SubjectId` (a conta da linha, CA 6) e `Facts` (`IntegrationFact`, CA 7). Os campos novos são opcionais: as outras fontes
  não mudaram. O passo de fora sem valor continua nulo ("Fora do sistema", como no fiscal e no Conecta); no Inter, ele vem `false` (a anotar) ou `true`.
  `IntegrationOverviewRules.BusinessDaysBetween` e `Wait` são a regra pura dos dias úteis e dos limiares (15 e 30).
- **Tabela (Finance, dono do Inter):** `finance.integration_outside_steps` (id Guid v7, `integration_key`, `step_key`, `bank_account_id` nulo com FK restrita,
  `done_on` `date`, quem criou e quando, quem alterou e quando), `IAuditable`. Índice único em (integração, passo, conta) com `NULLS NOT DISTINCT`, para a
  "sem conta" também ser única. Migration aditiva `InterOutsideStepsItg03`.
- **Desfazer apaga a linha** em vez de soft delete: é uma anotação, não um cadastro nem um documento com movimento; o antes (quem, quando e a data) fica na
  auditoria (`IAuditable`), e o índice único fica simples.
- **Endpoints** (no grupo do Inter, módulos `settings` e `finance` liberados, como as outras rotas do Inter):
  - `PUT /api/v1/settings/integrations/inter/outside-steps/{stepKey}` com `{ bankAccountId, doneOn }` (`settings.edit`): grava ou corrige a data.
  - `DELETE /api/v1/settings/integrations/inter/outside-steps/{stepKey}?bankAccountId=` (`settings.edit`): desfaz; sem anotação, 404.
  - 422 para passo que não é de fora do catálogo (`integration_step_not_outside`), data futura, de mais de um ano ou ausente (`integration_step_date_invalid`)
    e anotação "sem conta" com conta do Inter já cadastrada (`bank_account_required`). Conta que não é 077 ativa do tenant: 404 (IDOR; o banco é do tenant).
  - Sem 2FA de novo: é só anotação, sem efeito no banco (decisão 2: a mesma regra das ações da Central).
- **Adoção da "sem conta" (decisão 1):** a leitura da Central já põe a anotação "sem conta" na primeira conta do Inter (a mais antiga ativa) quando ela não tem a
  sua (`InterOutsideSteps.Resolve`); a primeira gravação por conta grava a adoção (move a linha, ou apaga a "sem conta" se a conta já tem a dela).
- **Fonte do cartão (`InterIntegrationStatusSource`):** lê as anotações e preenche os passos de fora por conta. A credencial salva prova os três passos de fora
  (aparecem feitos, sem data); o arquivo baixado prova a aprovação, e a aprovação, o pedido. Conta sem conexão:
  - aprovação anotada: "Aprovada no Inter", com "Baixe o certificado e as chaves… e salve a credencial";
  - pedido anotado: "Aguardando o Inter" (informativo), "Pedido ao Inter há N dias úteis; o Inter informa até 30." e, com 15, "Já vale cobrar o gerente";
  - passados 30: "Inter sem resposta" (alerta) e o motivo `inter_bank_request_overdue` na pauta `settings.integrations_stalled`, levando à Central (decisão 5).
  - Sem conta do Inter: o cartão mostra o checklist com as anotações "sem conta" e, com o pedido anotado, "Enquanto espera, cadastre a conta…" (como o roteiro).
  - `billing_reviewed`: multa, juros e a regra do vencido conferidos em Configurações → Cobrança (a mesma regra da pré-condição da LIB-01).
  - `first_slip`: algum boleto emitido pela conta, com a conta em Produção.
  - `release` continua vindo da LIB-01 (`IProductionReleaseSnapshots`, CA 5).
  - CA 7: com a conta ligada em Produção, a linha traz "Certificado válido até", "Último aviso de pagamento" e "Última conferência do extrato" (o último
    extrato buscado pela API no banco, não desfeito). O que ainda não aconteceu não aparece.
- **Cache:** anotar e desfazer invalidam o cache da Central do tenant (geração), como as ações do Inter da ITG-02.
- **Tela (expansor Passos da Central):** um checklist por conta (o do cartão quando há uma conta; um por linha em **Ver contas** quando há mais; o do cartão "sem
  conta" antes de existir conta). No passo de fora anotável, quem tem `settings.edit` vê **Marcar como feito** com o seletor de data (hoje por padrão, sem
  data futura) e **Salvar anotação**; anotado, "Pedi ao Inter em 02/12/2026" e **Desfazer**. O passo do pedido abre **Como pedir no Inter** (Marque, Não
  marque e o link do Internet Banking, da ajuda). O passo da aprovação mostra a espera; com 15 dias úteis, o texto pronto (data do pedido já preenchida) com
  **Copiar texto**; vencido, em alerta. Quem só vê enxerga as anotações, sem botões. Estados de carregando, vazio e erro continuam os da Central; o erro da
  anotação aparece na linha. Coluna única a 400 px, botões de 44 px, só tokens de cor.
- **Ajuda:** `configuracoes-integracoes-inter.md` ganhou os 10 itens de **Passos na Central** e as seções **Marque no Inter**, **Não marque no Inter**,
  **Internet Banking do Inter**, **Texto para cobrar o Inter** e **Checklist na Central**; `configuracoes-integracoes.md` explica o checklist e o motivo novo
  da pauta.

## Lacunas
- **Feriado:** os dias úteis não descontam feriado nacional nem municipal (como na ITG-02). Num mês com feriado, o "há N dias úteis" fica um dia acima.
- **Primeiro boleto:** o boleto não guarda o ambiente; vale qualquer boleto emitido pela conta enquanto ela está em Produção (um boleto do Sandbox, se houver,
  conta depois da troca para Produção).
- **"Última conferência"** foi lida como o último extrato buscado pela API (a conferência diária com o banco). Se o PO quiser a última conciliação, troca-se a
  consulta na fonte.
- **Link do Internet Banking:** `https://contadigital.inter.co/` (página "Banco Inter | Conta digital"); vale confirmar com o Inter se é o mesmo endereço do PJ.
- **Ordem entre os passos de fora:** a data da aprovação não é conferida contra a do pedido (só não futura e até um ano).
- **E2E:** fica para a ITG-99, como no backlog.

## Revisão de segurança (PR #512)
- **M1 (histórico):** `IntegrationOutsideStep` passou a ser registrada no `AuditableEntityRegistry` (módulo `settings`, como a `BankIntegration`); antes o
  histórico (`GET /api/v1/audit/IntegrationOutsideStep/{id}`) respondia 404. O teste de anotar e desfazer confere que o histórico traz as duas entradas.
- **B1 (concorrência):** duas telas anotando o mesmo passo e conta ao mesmo tempo (ou concorrendo com a adoção da "sem conta") batiam no índice único
  `ix_integration_outside_steps_key_step_account` e viravam 500; desfazer a mesma anotação duas vezes dava erro de concorrência. Agora as duas respondem 409
  (`integration_step_concurrent`, "Este passo acabou de ser anotado ou desfeito em outra tela. Atualize a página e tente de novo."), sem gravar nada.
- **B2 (gravação única):** a adoção das anotações "sem conta" deixou de gravar sozinha; ela só marca as mudanças, e a anotação (ou o desfazer) grava tudo
  num único `SaveChanges`. A anotação adotada nesta mesma requisição é achada na lista das adotadas (ainda não gravadas) antes de ir ao banco.
- **B3 (desfazer em conta inativa):** o desfazer aceita conta 077 inativa do próprio tenant (anotar continua exigindo conta ativa; conta de outro banco ou
  de outro tenant segue 404).

## Testes
- Unidade: `IntegrationOverviewTests` (BuildingBlocks: dias úteis desde o pedido, limiares 15 e 30, passo de fora com data e espera) e
  `IntegrationStatusRulesTests` (pedido anotado com 10, 16 e 31 dias úteis; credencial salva prova os passos de fora; dados da conta funcionando; adoção da
  "sem conta"; data futura e de mais de um ano).
- Integração (Testcontainers): `Settings.InterChecklistTests` (anotar e desfazer com auditoria e reflexo na Central; data futura, passo de dentro e passo
  desconhecido 422; conta de outro banco e conta de outro tenant 404 sem gravar; anotação "sem conta" adotada pela primeira conta).
- Front (Vitest): `outside-step.test.tsx` (regras de texto, marcar com a data e a conta, desfazer, espera vencida com o texto para copiar, quem só vê).
