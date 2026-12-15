# DEMO-01 — 2FA com modos: "regras de segurança" e "desligado", só pelo super admin

| Campo | Valor |
|---|---|
| ID | DEMO-01 |
| Título | A exigência de verificação em duas etapas passa a ter **modo por empresa**, guardado no catálogo: **"Regras de segurança"** (o de hoje) e **"Desligado"**. Só o super admin da Plataforma troca o modo, com motivo, o próprio 2FA e auditoria; a empresa vê um aviso fixo. Todo ponto que exige 2FA, no login e por ação, passa por uma política única |
| Tamanho | M |
| Entrega | Ambientes de demonstração — Fase 1 (fundação) |
| Status | Draft (escrita em 15/12/2026) |
| Requisitos | [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §4 · ADR 0008 (2FA) · FND-05, FND-06b, FND-06c |
| Dependências | ADR 0063 aceita; resposta à pergunta D3 |
| Bloqueia | DEMO-02 |
| Repositórios | ERP |
| Ordem | 1 da frente DEMO (primeira de código) |

> **Texto de tela.** Plataforma → Tenants → a empresa → **Segurança**: "Verificação em duas etapas: **Regras de segurança** / **Desligado**"; botão **"Desligar verificação em duas etapas"** → confirmação **"Desligar para {empresa}"** → **"Desligada"**. Na empresa: "A verificação em duas etapas está desligada nesta empresa desde {data}. Recomendamos ligar de novo: fale com o suporte do BemAqui."

## User story
Como **super admin da Plataforma**, quero **desligar a verificação em duas etapas de uma empresa de forma registrada e visível**, para **atender ambientes de demonstração e casos excepcionais sem que a empresa possa desligar sozinha a própria segurança**.

## Contexto (conferido no código em 14/12/2026)
- `TwoFactorRequirement` (`Identity.Application/TwoFactorRequirement.cs`) soma três regras em OU: `TenantRequiresTwoFactorRule` (chave `security.require_2fa` em `tenant_settings`), `GroupRequiresTwoFactorRule` (grupo com "Exigir verificação em duas etapas") e `ApproverRequiresTwoFactorRule` (Proprietário, `*.approve`, `*.pay` e `ModuleCatalog.TwoFactorActions`). Desligar a chave não desliga as outras duas.
- 2FA por ação usa `IStepUpTwoFactor` (`BuildingBlocks/Identity/IStepUpTwoFactor.cs`), chamado direto em: `FinanceParametersService`, `PartnerClosingDecisionService`, `FiscalCertificateService`, `FiscalSettingsService`, `FiscalIntegrationService`, `NfseInvoiceService`, `CommercialParametersService`, `EmployeeComplementService`, `PayrollClosingService`, `PrivacyAnonymizationService`, `OAuthAuthorizeService`, `WebhookCredentials`, `RecentTwoFactorEndpoints` e `ListingPublishService`. Os códigos de erro são `two_factor_required` e `fiscal_two_factor_required`.
- Configurações → Segurança grava a chave pelo `SecuritySettings`.
- O catálogo (`catalog.tenants`) é auditado e avisa a API por NOTIFY (`ResolvedTenant` recarrega no próximo request).

## Glossário
- **Modo:** `two_factor_mode` no catálogo: `rules` ou `off`.
- **Política:** `ITwoFactorPolicy`, o ponto único que responde se o login exige 2FA e se uma ação pede o código.
- **Lista que nunca desliga:** ações que continuam pedindo código em empresa real com o modo desligado (D3).

## Critérios de aceite

### Modo no catálogo
1. **Dado** uma empresa existente, **quando** a migration roda, **então** `catalog.tenants.two_factor_mode` nasce `rules` para todas e nada muda no comportamento (teste: integração do login com as três regras, antes e depois).
2. **Dado** o modo `rules`, **quando** qualquer regra de hoje diz sim, **então** o 2FA é exigido como hoje (teste: regressão das suítes da FND-05, 06b e 06c sem alteração).

### Desligado
3. **Dado** o modo `off`, **quando** um usuário sem 2FA ativo faz login, **então** entra sem ser mandado para a ativação, mesmo sendo Proprietário, aprovador ou membro de grupo que exige (teste: integração por regra).
4. **Dado** o modo `off` e um usuário **com** 2FA ativo, **quando** faz login, **então** o código continua sendo pedido: a proteção é da pessoa (teste: integração).
5. **Dado** o modo `off` numa empresa real, **quando** uma ação com 2FA por ação é chamada, **então**: se a ação está na **lista que nunca desliga**, o comportamento é o de hoje; senão, a ação segue sem código e a tela não pede (a resposta de prévia diz `twoFactorRequired: false`) (teste: integração por ponto de uso, nos dois grupos; a lista é a resposta da D3).
6. **Dado** uma empresa de **demonstração** (DEMO-02), **quando** qualquer login ou ação acontece, **então** nada pede 2FA, sem exceção (teste: integração; entra de fato na DEMO-02, aqui a política já aceita o parâmetro).

### Quem troca
7. **[Segurança]** **Dado** o painel da Plataforma, **quando** o super admin troca o modo, **então** informa o motivo (20 caracteres ou mais) e o próprio código de 2FA; a troca grava quem, quando, de qual para qual modo e o motivo na auditoria do catálogo; a API da empresa passa a valer no próximo request (teste: integração da troca, da auditoria e do recarregamento).
8. **[Segurança]** **Dado** qualquer usuário da empresa, inclusive o Proprietário, **quando** tenta trocar o modo por qualquer rota da empresa, **então** não existe rota: o modo só é escrito pelo painel da Plataforma (teste: varredura de endpoints; nenhum endpoint de tenant escreve o campo).
9. **Dado** o modo `off`, **quando** o Proprietário abre Configurações → Segurança, **então** vê o aviso fixo com a data, e "Exigir para todos" e a opção do grupo aparecem desabilitadas com "Desligado pelo BemAqui para esta empresa"; o painel do Proprietário mostra o mesmo aviso como alerta que não se dispensa (teste: Vitest).
10. **Dado** empresas reais em `off`, **quando** o resumo semanal aos super admins roda, **então** lista cada uma com a data e o motivo (teste: integração do job, com `tenantId` nulo por ser job de plataforma).

### Política única
11. **Dado** o código, **quando** o teste de arquitetura roda, **então** `IStepUpTwoFactor` e `TwoFactorRequirement` só são usados por `ITwoFactorPolicy`; uso direto em módulo falha o teste (teste: `Architecture.Tests`).

### Telas, ajuda e próximo passo
12. **Dado** as telas tocadas, **quando** abro, **então** têm estados de carregando, vazio e erro, e `Ajuda/configuracoes-seguranca.md` e a ajuda da Plataforma explicam os dois modos com um exemplo (teste: cobertura de ajuda).

## Regras de negócio e técnicas
- O modo fica no **catálogo**; `tenant_settings` continua com `security.require_2fa`, que é uma regra do modo `rules`.
- Falha fechada: modo desconhecido ou tenant não resolvido vale `rules`.
- Desligar não apaga o 2FA de ninguém; religar volta a exigir no próximo login.
- O super admin da Plataforma continua com 2FA obrigatório.

## O que muda
- **Catálogo:** `tenants.two_factor_mode`, `two_factor_mode_changed_at`, `_by`, `_reason`.
- **BuildingBlocks:** `ITwoFactorPolicy`; `ResolvedTenant.TwoFactorMode`.
- **Módulos:** os 14 pontos de uso passam a chamar a política.
- **Plataforma:** aba Segurança do tenant; resumo semanal.
- **Web:** aviso em Configurações → Segurança e no painel.
- **Permissões:** nenhuma ação nova no catálogo de módulos; a troca é do super admin.

## Plano de testes
- **Unidade:** a política nos quatro casos (modo × tipo de empresa × ação na lista).
- **Integração (Testcontainers), `TwoFactorModeTests`:** login por regra nos dois modos; usuário com 2FA ativo; cada ponto de 2FA por ação; troca pelo painel com auditoria; recarregamento.
- **Arquitetura:** uso direto proibido.
- **Vitest:** aviso e opções desabilitadas.

## Fora do escopo
- 2FA por SMS ou e-mail. Política de senha. O tipo "demonstração" em si (DEMO-02).

## Riscos
- **Esquecer um ponto de uso:** o teste de arquitetura cobre.
- **Empresa real ficar desligada para sempre:** aviso fixo e resumo semanal.
- **Itens de segurança adiados** (2FA por ação em mais lugares, estorno com aprovação): esta story não os antecipa nem os desfaz.

## Perguntas [PO]
- **D3** Em empresa real com o modo desligado, as ações mais sensíveis continuam pedindo código? **Recomendação: sim**, lista curta: credencial do banco, certificado digital, virada do fiscal para produção, anonimização de dados pessoais e autorização de aplicativo.
- Religar exige motivo? **Recomendação: não**; só desligar.
- O Proprietário pode pedir para religar pela tela? **Recomendação: sim, um botão "Pedir para ligar de novo"** que abre o contato com o suporte; a troca continua sendo do super admin.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita a partir da ADR 0063 e da leitura do código de 2FA. | Claude |
