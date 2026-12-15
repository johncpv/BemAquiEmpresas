# LIB-01 — Pedido de liberação da cobrança real e aprovação no painel da plataforma (M)

- Situação: implementada (14/12/2026), aguardando revisão, merge e deploy.
- Decisão: [ADR 0064](../adr/0064-liberacao-da-cobranca-real-e-da-emissao-fiscal-pela-tela.md) (revisa a ADR 0032 §8 e o adendo de 02/11 da ADR 0034).

## História
Como Proprietário, quero pedir a liberação da cobrança real pela tela e ver a situação do pedido, para não depender de adivinhar com quem falar.

## Critérios de aceite
1. Pré-condições calculadas e mostradas uma a uma; o botão só habilita com todas atendidas.
2. "Pedir liberação da cobrança real" exige Proprietário, 2FA de novo e a ciência marcada; grava o pedido com a evidência (sem segredo) no catálogo.
3. Um pedido pendente por tipo e por tenant; repetir responde o pedido existente.
4. Plataforma → tenant → aba **Liberações** e fila de pedidos; **Aprovar** e **Recusar** (motivo obrigatório) com 2FA de novo do super admin.
5. Aprovar liga `bank_production_allowed`, vale sem deploy e avisa os Proprietários (sino e e-mail) com o próximo passo.
6. Credencial ou certificado trocado depois do pedido invalida o pedido (impressão digital diferente).
7. A plataforma pode **Suspender** a liberação com motivo; boleto, aviso e extrato voltam a responder 409, com o motivo na tela do cliente.
8. Auditoria no tenant e no catálogo; alerta aos super admins no pedido novo; nenhum segredo em log, pedido ou auditoria.
9. Token de aplicativo não pede nem aprova; `go-live.md` §2.2 B4 aponta a tela, com o SQL como contingência.
10. Ajuda das duas telas (tenant e plataforma) no mesmo commit.

## Como ficou
- **Catálogo:** tabela `catalog.production_release_requests` (migration aditiva `ProductionReleaseRequestsLib01`), número sequencial, índice único parcial
  `(tenant_id, kind) WHERE status = 'Pending'` e teto de 5 pedidos por tipo e tenant em 24 horas.
- **Evidência:** contrato `IProductionReleaseEvidenceSource` (BuildingBlocks); o Financeiro implementa `BankProductionEvidence` no banco do tenant. A
  plataforma chama no escopo do tenant (sem ler tabela de outro módulo). A impressão digital junta integração, situação, ambiente, fim do client id,
  configuração, troca e SHA-256 do certificado; nenhum segredo é decifrado.
- **Pré-condições:** credencial em Produção; "Testar conexão" aprovado; teste nas últimas 24 horas (só no pedido: a aprovação pode vir no dia seguinte);
  escopos de cobrança, extrato e webhook; nenhum escopo de pagamento; certificado com mais de 30 dias; CNPJ do titular igual ao da empresa; multa e juros
  conferidos (o `ReviewState` de Configurações → Cobrança).
- **Endpoints (tenant):** `GET /api/v1/settings/integrations/releases/bank?bankAccountId=` (`settings.view` ou `finance.view`, módulos `settings` e
  `finance`); `POST` no mesmo caminho (`settings.edit` + 2FA recente; no serviço: Proprietário, ciência e nada de token de aplicativo).
- **Endpoints (plataforma, sessão do super admin + origem):** `GET /api/v1/platform/releases`, `GET /api/v1/platform/tenants/{key}/releases`,
  `POST /api/v1/platform/releases/{id}/approve`, `POST /api/v1/platform/releases/{id}/refuse`, `POST /api/v1/platform/tenants/{key}/releases/{kind}/suspend`
  (2FA no ato, código no corpo; recusar e suspender com motivo de 10 a 300 caracteres).
- **Telas:** bloco "Cobrança real" na conta do Inter; aba **Liberações** no detalhe do tenant; fila em `/plataforma/liberacoes` (link no menu da plataforma).

## Decisões tomadas na story
- **CNPJ ausente no titular do certificado** passa com aviso ("o BemAqui confere o titular na evidência"); CNPJ diferente falha. O cadastro já recusa
  certificado de outro CNPJ quando o titular traz um (BNK-01a).
- **Propagação:** a aprovação e a suspensão gravam a marca e chamam `ITenantResolver.Invalidate()` na instância; nas outras, o trigger `tenants_changed`
  (NOTIFY) que já existe. Mesmo tempo da liberação de módulo: imediato na instância e segundos nas outras.
- **Invalidação preguiçosa:** o pedido cai quando a tela do tenant é aberta ou quando o super admin tenta aprovar e a impressão digital de agora difere da do
  pedido. Não há job.
- **Liberação feita por SQL** (o tenant `bemaqui` em 14/12/2026) aparece como "Liberada (sem pedido registrado)"; suspender cria um registro manual
  (`manual = true`) com o motivo.
- O texto do 409 dos efeitos (`bank_production_not_allowed`) não muda nesta story; a outra trilha troca a frase da virada.

## Testes
- Unidade: `ProductionReleaseUnitTests` (pré-condições uma a uma, situação, motivo, evidência).
- Integração: `ProductionReleaseTests` (pedir com ciência, Proprietário e 2FA; pendente único; aprovar com o 2FA e valer sem deploy; avisos e auditoria;
  recusar com motivo; pedido que cai com a troca do certificado na tela e na aprovação; suspender, inclusive a liberação feita por SQL; token de aplicativo
  não pede; canário fora do pedido, da auditoria e do log).
