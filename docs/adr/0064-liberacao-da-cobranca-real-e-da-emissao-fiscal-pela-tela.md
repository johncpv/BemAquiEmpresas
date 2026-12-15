# ADR 0064: Liberação da cobrança real e da emissão fiscal pela tela

- Status: Aceita (14/12/2026). Decisões do PO (John): aprovação **sempre humana** (super admin da plataforma) nas duas liberações, sem aprovação automática; quem pede é só membro do Proprietário do tenant, com o 2FA de novo e a ciência marcada; quem aprova é o super admin, com o 2FA de novo; token de aplicativo nunca pede nem aprova.
- Contexto: proposta "Integrações: como o cliente liga uma integração, do começo ao fim" (14/12/2026), seções 6.2 e 7 (LIB-01 e LIB-02). Até aqui `catalog.tenants.bank_production_allowed` e `catalog.tenants.fiscal_environment_allowed` eram ligados pelo super admin por SQL (`docs/operacao/go-live.md` §2.2 B4 e §2.1 F9), sem pedido, sem registro e sem aviso. Em 14/12/2026 o tenant `bemaqui` do SaaS teve `bank_production_allowed = true` ligado assim, sem pedido registrado.
- Revisa: o "ligada só pelo super admin, na virada" da [ADR 0032](0032-banco-inter.md) §8 e da [ADR 0034](0034-promocao-a-producao.md) (adendo de 02/11/2026). A marca continua sendo ligada só pela plataforma; muda o caminho (pedido do tenant e aprovação na tela) e o SQL vira contingência. Não muda a [ADR 0027](0027-integracao-emissorfiscal.md) §6 (valores de `fiscal_environment_allowed`) nem a [ADR 0046](0046-perfis-de-negocio-e-modulo-oculto.md) (liberação de módulo).

## Decisão

### 1. Pedido no catálogo
- Tabela nova `catalog.production_release_requests` (migration só aditiva): tenant, tipo (`bank` ou `fiscal`), número legível sequencial (nº do pedido), situação (`Pending`, `Approved`, `Refused`, `Invalidated`, `Suspended`), conta ou integração de origem, **evidência fotografada** (JSON) e a **impressão digital** da credencial e do certificado no momento do pedido, quem pediu (id e nome do usuário do tenant), quem decidiu (super admin), quando e o motivo.
- **Um pedido pendente por tipo e por tenant**, garantido por índice único parcial (`status = 'Pending'`). Pedir de novo com um pendente devolve o pendente (sem erro). Teto de **5 pedidos por tipo e tenant em 24 horas**.
- Nenhum tenant percebe mudança até pedir: a marca no `catalog.tenants` continua a única coisa que as barreiras de efeito leem (`BankEffectGuard`, `FiscalEmitterAccess`).

### 2. Pré-condições calculadas pelo sistema
- Cada tipo declara as pré-condições num código do módulo dono (Financeiro para o banco, Fiscal para a nota), atrás do contrato `IProductionReleaseEvidenceSource` (BuildingBlocks, como o `IPartnerEvidenceSource` da INT-17): a plataforma não lê tabela de tenant. A lista aparece na tela, uma a uma, com "sim" ou "não" e o que fazer; o botão só habilita com todas atendidas.
- **Banco:** credencial salva em Produção; "Testar conexão" aprovado nas últimas 24 horas; escopos necessários concedidos e nenhum escopo de pagamento; certificado com mais de 30 dias de validade; CNPJ do titular do certificado igual ao da empresa (certificado sem CNPJ no titular passa, com o aviso, porque a gravação já recusa CNPJ diferente e o super admin vê o titular na evidência); multa, juros e a regra do vencido conferidos em Configurações → Cobrança.
- **Fiscal:** as pré-condições da seção 6.2 da proposta, detalhadas na story LIB-02.

### 3. Evidência sem segredo e impressão digital
- A evidência guarda só situação, datas, escopos, validade, titular e impressão digital SHA-256 do certificado, o fim do client id ("•••• 1a2b") e quem pediu. **Nunca** client secret, certificado, chave, senha, token, chave do Emissor ou segredo de aviso. O mesmo vale para log, alerta e auditoria.
- A **impressão digital do pedido** é o SHA-256 de (integração, ambiente, fim do client id, data da configuração, data da troca, impressão digital do certificado). Trocar a credencial ou o certificado, religar ou desligar a integração muda a impressão digital.
- **Documento do pedido (LIB-02):** no fiscal, o PDF "Baixar para a contadora" é gerado no pedido e gravado em `catalog.production_release_documents` (contrato `IProductionReleaseDocumentSource`), fora da tabela do pedido. Teto de 2 MiB (acima disso o pedido é recusado) e FK `Restrict` (o documento nunca some com o pedido). Na impressão digital fiscal entram, além da integração e do certificado, os valores críticos conferidos e as regras ativas (id, conferência e alteração): mudou a configuração depois do pedido, o pedido cai, e o PDF guardado corresponde sempre ao que se aprova. O super admin baixa o PDF daquele momento, e cada download entra na auditoria do catálogo. O `GET /platform/releases/{id}/document` grava auditoria, mas fica sem o filtro de mesma origem do POST (que pediria o cabeçalho CSRF e quebraria o link de download): o cookie de sessão da plataforma é `SameSite=Strict`, então outro site não consegue disparar o download com a sessão do super admin.
- **O pedido cai** (`Invalidated`, com o motivo) quando a impressão digital de agora difere da do pedido: na tela do tenant, ao abrir, e na aprovação, que relê a evidência no escopo do tenant antes de ligar a marca. Sem conseguir ler a evidência, a aprovação não segue (falha fechada).

### 4. Duas pessoas, dois sistemas de login
- **Pedir:** rota do tenant (`/api/v1/settings/integrations/releases/{tipo}`), com `RequireModule` do módulo dono e de `settings`, `settings.edit`, a prova recente do 2FA (`RequireRecentTwoFactor`, ADR 0008 adendo de 21/10/2026) e, no serviço, membro do grupo Proprietário e ciência marcada ("A partir da liberação, os boletos são cobrança de verdade."). Token de aplicativo não alcança a rota (o esquema `App` só vale em `/api/v1/integration/*`, ADR 0053) e o serviço recusa de novo se houver conexão de aplicativo no request.
- **Aprovar, recusar e suspender:** rotas da plataforma (`/api/v1/platform/...`, sessão do super admin, filtro de origem), com o 2FA no ato (`VerifyStepUpAsync`, código no corpo). Recusar e suspender exigem motivo (10 a 300 caracteres). Ninguém aprova o próprio pedido por construção: quem pede é usuário do tenant e quem aprova é super admin, de outro sistema de login.
- Empresa de teste nunca pede nem é aprovada (o `CHECK` do catálogo da INT-12a já proíbe a marca nela).

### 5. Aprovado, recusado, suspenso
- **Aprovar** liga a marca na mesma transação que fecha o pedido, com trava da linha do tenant. Vale sem deploy pelo mesmo caminho da liberação de módulo: `ITenantResolver.Invalidate()` na instância que aprovou e o gatilho `tenants_changed` (NOTIFY) nas outras, que recarregam em segundos.
- **Suspender** (freio de emergência) desliga a marca a qualquer hora, com motivo. O fiscal volta ao valor anterior à aprovação (`Homologation` ou `None`). Liberação feita por SQL, sem pedido, aparece como **"Liberada (sem pedido registrado)"** e também pode ser suspensa: a suspensão grava uma linha marcada como manual, para o histórico ficar completo.
- **Toda decisão fecha o pedido uma vez só**: aprovar, recusar e "caiu" (na tela do tenant ou na aprovação) são `UPDATE ... WHERE id = @id AND status = 'Pending'`; quem chega depois afeta 0 linhas e recebe 409 `production_release_not_pending`. Aprovar e recusar pegam a mesma trava da linha do tenant. Só se aprova empresa real e ativa (`status = Active`); recusar vale sempre. O histórico não some com o tenant (chave estrangeira `Restrict`).
- **A liberação vale para o tenant inteiro**: a marca é do tenant, não da conta. Uma segunda conta do Inter do mesmo CNPJ herda a liberação, sem pedido novo.
- Depois de recusado ou suspenso, o tenant pode pedir de novo (pedido novo, número novo).
- Boleto, aviso de pagamento e extrato voltam a responder 409 `bank_production_not_allowed` com a marca desligada (regra de sempre); a tela do tenant mostra "Suspensa pelo BemAqui: {motivo}".

### 6. Avisos e auditoria
- **Pedido novo:** alerta aos super admins pelo `IAlertSink` (tipo `production_release`, com o link da fila), sem segredo.
- **Decisão:** os Proprietários do tenant recebem o aviso no sino e por e-mail (template `production-release-decided`), com o próximo passo: "Ativar aviso de pagamento" no banco; "Ligar a emissão com valor fiscal" no fiscal; na recusa, o motivo e "pedir de novo".
- **Auditoria dos dois lados:** no tenant (`ProductionRelease`, "pedido nº N por Fulano"; aprovação, recusa e suspensão com a origem "Plataforma BemAqui") e no catálogo (`ProductionReleaseRequested`, `…Approved`, `…Refused`, `…Invalidated`, `…Suspended`, mais o `Updated` do `Tenant` pelo interceptor).

### 7. Ponto sem retorno e contingência
- O ponto sem retorno continua explícito: a primeira NF-e ou o primeiro boleto real. A ciência do pedido e a ajuda dizem isso.
- O SQL do runbook fica **só como contingência** (tela fora do ar), com registro manual no `go-live.md` (quem, quando, por quê) e, depois, a suspensão pela tela se for preciso desfazer.

## Consequências
- LIB-01 implementa as seções 1 a 7 para o banco; LIB-02 reaproveita a estrutura para o fiscal (`fiscal_environment_allowed = 'Production'`) e mostra à plataforma o PDF "Baixar para a contadora" do momento.
- `docs/operacao/go-live.md` §2.2 B4 e §2.1 F9 e `docs/operacao/banco-inter.md` passam a apontar a tela.
- Tempo de propagação: o mesmo da liberação de módulo (imediato na instância que aprova; segundos nas outras, pelo NOTIFY).

## Alternativas consideradas
- **Aprovação automática** do banco para tenant novo do SaaS quando as pré-condições batem: recusada pelo PO por ora (pergunta 2 da proposta); pode voltar com dados de tempo de aprovação.
- **Manter só o SQL** com um registro manual: recusada; não avisa ninguém, não guarda evidência e não impede ligar sem estar pronto.
- **Pedido no banco do tenant**: recusada; a plataforma teria de abrir todos os bancos para montar a fila, e a decisão é da plataforma.
- **Invalidar o pedido por evento na troca da credencial**: não necessário; a comparação da impressão digital na leitura e na aprovação dá a mesma garantia sem acoplar o Financeiro ao catálogo.
