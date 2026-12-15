# LIB-02 — Pedido de liberação da emissão com valor fiscal (P)

- Situação: implementada (15/12/2026), aguardando revisão, merge e deploy.
- Decisão: [ADR 0064](../adr/0064-liberacao-da-cobranca-real-e-da-emissao-fiscal-pela-tela.md); depende da [LIB-01](LIB-01-liberacao-da-cobranca-real.md).

## História
Como Proprietário, quero pedir pela tela a liberação da emissão com valor fiscal e, aprovada, ligar a produção no mesmo lugar, sem depender de um SQL do BemAqui.

## Critérios de aceite
1. Mesmo fluxo da LIB-01 para `fiscal_environment_allowed = 'Production'`, com as pré-condições fiscais: integração ativa; emitente em produção no Emissor
   com o CNPJ da empresa; certificado A1 com mais de 30 dias; nenhum campo crítico "A confirmar com a contadora"; regras fiscais ativas.
2. Aprovado, o próximo passo é o diálogo que já existe, "Ligar a emissão com valor fiscal".
3. O pedido mostra à plataforma o PDF "Baixar para a contadora" daquele momento.
4. `go-live.md` §2.1 F9 aponta a tela.

## Como ficou
- **Evidência:** `FiscalProductionEvidence` (Fiscal.Application) implementa o `IProductionReleaseEvidenceSource` da LIB-01, no banco do tenant, sem decifrar a
  chave. Pré-condições em `FiscalReleaseChecks` (regra pura): `active`, `emitter_production`, `issuer_cnpj`, `certificate_validity` (mais de 30 dias; vale a
  data do certificado de Configurações → Fiscal e, sem ele, a do `GET /me` do Emissor), `settings_confirmed` (os campos críticos da NF-e, os mesmos que o
  diálogo de produção cobra) e `tax_rules` (pelo menos uma regra ativa e todas as ativas conferidas). A impressão digital junta a integração (id, situação,
  ambiente, emitente, CNPJ, data da chave), a impressão digital do certificado A1, os valores críticos conferidos (valor atual e `ValueHash` da conferência) e
  as regras ativas (id, `ConfirmedAt`, alteração): mudou depois do pedido, o pedido cai, e o PDF guardado corresponde ao que se aprova.
- **PDF da contadora (CA 3):** contrato novo `IProductionReleaseDocumentSource` (BuildingBlocks); o Fiscal implementa com o `FiscalSettingsExport`. O PDF é
  gerado no pedido, na requisição do Proprietário, e gravado em `catalog.production_release_documents` (migration aditiva `ProductionReleaseDocumentsLib02`,
  um por pedido, até 2 MiB, FK `Restrict`: o documento nunca é apagado com o pedido). A fila e o histórico só levam `hasDocument`; o arquivo sai em
  `GET /api/v1/platform/releases/{id}/document` (sessão do super admin), e cada download entra na auditoria do catálogo.
- **Endpoints (tenant):** `GET /api/v1/settings/integrations/releases/fiscal` (`settings.view` ou `fiscal.view`, módulos `settings` e `fiscal`); `POST` no
  mesmo caminho (`settings.edit` + 2FA recente; no serviço: Proprietário, ciência e nada de token de aplicativo). Sem conta: vale para o tenant inteiro.
- **Aviso:** aprovado, o sino e o e-mail levam a `/app/configuracoes/fiscal` com o próximo passo "Ligar a emissão com valor fiscal em Configurações → Fiscal
  (ambiente Produção)".
- **Telas:** bloco "Emissão com valor fiscal" no topo de Configurações → Fiscal (o mesmo componente do bloco "Cobrança real", agora `ReleaseBlock`). Liberada e
  ainda em homologação, o bloco mostra **Ligar a emissão com valor fiscal**, que troca o ambiente para Produção e abre o diálogo de sempre (cancelar volta o
  campo). Na plataforma, a evidência do pedido fiscal ganha **Baixar o PDF para a contadora (do momento do pedido)**.

## Decisões tomadas na story
- **PDF em tabela própria**, não numa coluna do pedido, para a fila e o histórico não carregarem arquivos.
- **Campos críticos só da NF-e:** a NFS-e tem campos críticos próprios que só bloqueiam a NFS-e (FIS-02a); a liberação segue o diálogo de produção.
- **Regras fiscais:** "ativas" do CA 1 vira "pelo menos uma ativa e todas as ativas conferidas", porque em produção a emissão usa só regra conferida (FIS-02b CA 4).
- **Suspender** volta ao valor anterior à aprovação (`Homologation`), como já fazia a LIB-01; a liberação feita por SQL, sem valor anterior, volta para `None`.

## Testes
- Unidade: `FiscalReleaseUnitTests` (as seis pré-condições uma a uma, o que fazer em cada falta, o link e o próximo passo do aviso).
- Integração: `FiscalTests.Liberacao_fiscal_...` (campo crítico barra o pedido; pedido grava o PDF; a fila marca o PDF e o download devolve o mesmo arquivo,
  só com a sessão do super admin; aprovar libera Produção e o aviso leva a Configurações → Fiscal; suspender volta à homologação).
- Front (Vitest): `fiscal-release.test.tsx` (bloco liberado e em homologação oferece "Ligar a emissão com valor fiscal"; em produção, não).
