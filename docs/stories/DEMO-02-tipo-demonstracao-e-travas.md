# DEMO-02 — Tipo "demonstração" no catálogo e travas de efeito externo

| Campo | Valor |
|---|---|
| ID | DEMO-02 |
| Título | A empresa ganha no catálogo um **tipo** (`live`, `sandbox`, `demo`), imutável, que estende o `is_sandbox`. Em empresa de demonstração: nota só em **homologação**, Inter só em **sandbox**, Mercado Livre só com **usuário de teste**, e-mail e WhatsApp **desviados** para a "Caixa de demonstração", faixa fixa **"Ambiente de demonstração"**, PDFs com marca d'água, 2FA desligado e, na vitrine, usuários fixos |
| Tamanho | G |
| Entrega | Ambientes de demonstração — Fase 1 (fundação) |
| Status | Em revisão (PR da fundação, 15/12/2026): núcleo entregue; Caixa de demonstração, IA com teto, usuário de teste do canal e homologação pelo emitente de teste ficam para um PR seguinte (ver Change Log) |
| Requisitos | [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §1, §2, §3, §7 e §8 · INT-12a e INT-12b (empresa de teste) · ADR 0058 §18 |
| Dependências | DEMO-01; ADR 0063 aceita; respostas D4, D5, D6 e D7 |
| Bloqueia | DEMO-03, DEMO-04 |
| Repositórios | ERP |
| Ordem | 2 da frente DEMO |

> **Texto de tela.** Faixa: **"Ambiente de demonstração"** + "Vitrine: volta ao estado inicial às 3h" ou "Laboratório: os dados ficam guardados". Menu Sistema → **"Caixa de demonstração"**: "Aqui ficam os e-mails e as mensagens que o sistema enviaria. Em demonstração, nada chega ao destinatário." Recusas: "Em ambiente de demonstração, a nota só sai em homologação." · "Em ambiente de demonstração, só a conta de teste do banco é aceita." · "Em ambiente de demonstração, só usuário de teste do canal pode ser conectado." · "Na vitrine, os usuários são fixos."

## User story
Como **PO do BemAqui**, quero **que uma empresa marcada como demonstração não consiga, nem por engano, emitir nota válida, cobrar de verdade, mexer em conta real de marketplace ou mandar mensagem a alguém**, para **deixar o time e, depois, clientes em potencial usarem o sistema completo sem risco**.

## Contexto (conferido no código em 14/12/2026)
- `Tenant.IsSandbox` (`Platform.Domain/CatalogEntities.cs`) é imutável, com gatilho e `CHECK` no banco. `ResolvedTenant` leva a marca a cada request.
- `SandboxEffects` (`BuildingBlocks/Sandbox/SandboxEffects.cs`) lista toda saída (17 hoje) com o tipo `Barred`, `Limited`, `Allowed`, `Platform` ou `Exempt` e o ponto de decisão; `RefusesBarred` é falha fechada; o teste de arquitetura cobra todo `AddHttpClient` e as saídas não HTTP.
- Fiscal: `FiscalEmitterAccess` devolve o `SimulatedFiscalEmitter` em empresa de teste e confere `fiscal_environment_allowed` nas reais.
- Banco: `BankIntegrationService` e `InterApiClient` recusam empresa de teste; há `SimulatedBankProviders`.
- E-mail: `SandboxEmailGuard` (`IEmailSendGuard`) barra modelos de negócio e libera os de conta com prova selada.
- Canais: `ConnectorResolver` não resolve conector em empresa de teste; `catalog.marketplace_test_users` guarda os usuários de teste criados pela Plataforma.
- Módulos: `TenantModuleService` limita o que a empresa de teste pode liberar.
- Rota anônima `GET /api/v1/public/tenant-context` já existe (nome e logo para o login).

## Glossário
- **Tipo:** `catalog.tenants.kind`. **Papel:** `showcase` (vitrine), `lab` (laboratório) ou `model` (banco-modelo).
- **Desviado:** a mensagem é gerada como seria, não chega ao destinatário e fica visível na Caixa de demonstração.

## Critérios de aceite

### Tipo no catálogo
1. **Dado** o catálogo de hoje, **quando** a migration roda, **então** `kind` nasce `sandbox` onde `is_sandbox` é verdadeiro e `live` nos demais; `is_sandbox` passa a ser derivado de `kind`; nenhuma leitura de `IsSandbox` muda de resultado (teste: integração da migration e regressão das suítes da INT-12a e 12b).
2. **Dado** uma empresa criada como `demo`, **quando** alguém tenta mudar `kind`, o papel, a chave ou o nome do banco, **então** o banco recusa (gatilho) (teste: integração direto no catálogo).
3. **Dado** `Platform:Demo:Enabled=false` (padrão; o dedicado da Konebras), **quando** se tenta provisionar uma empresa `demo`, **então** 409 `demo_disabled`; e uma `demo` que exista no catálogo fica suspensa na subida, com alerta de plataforma (teste: integração).
4. **Dado** o painel da Plataforma, **quando** crio uma empresa, **então** posso escolher "Demonstração" com papel e ramo; a chave segue `demo-`, `lab-` ou `modelo-` conforme o papel; papel `model` não aceita domínio (teste: integração do provisionamento).

### Nada sai de verdade
5. **[Fiscal]** **Dado** uma empresa `demo`, **quando** emite nota, **então** só em homologação: `fiscal_environment_allowed` nasce `Homologation`, um `CHECK` impede `Production`, e trocar o ambiente para produção na tela responde 409 `demo_only_homologation` antes de qualquer outra regra; a série é a reservada da empresa (teste: integração; tentativa por API e por catálogo).
6. **[Dinheiro]** **Dado** uma empresa `demo`, **quando** grava credencial do Inter, **então** só a de sandbox é aceita; a de produção é recusada ao salvar, e o cliente HTTP recusa o host de produção mesmo com credencial gravada por fora (teste: integração das duas travas). Sem sandbox disponível (D5), vale o banco simulado.
7. **[Segurança]** **Dado** uma empresa `demo`, **quando** conecta uma conta do Mercado Livre, **então** o id do vendedor devolvido pelo canal precisa estar em `catalog.marketplace_test_users` ativo; fora da lista, a conexão é recusada, os tokens são descartados sem gravar e o fato vai à auditoria (teste: integração com o conector de teste devolvendo id dentro e fora da lista).
8. **Dado** uma empresa `demo`, **quando** um e-mail de negócio é enviado (cobrança, nota, pedido, orçamento), **então** o destinatário original **não** recebe: o envio vai à caixa interna (`Platform:Demo:MailSink`), com o destinatário original no assunto, ou a lugar nenhum se a caixa não estiver configurada; nos dois casos a mensagem aparece na Caixa de demonstração com destinatário, assunto, corpo e anexos (teste: integração do transporte; nenhuma mensagem com o endereço original).
9. **Dado** uma empresa `demo`, **quando** uma mensagem de WhatsApp sairia pelo Conecta, **então** o Conecta não é chamado e a mensagem aparece na Caixa de demonstração (teste: integração; zero chamadas ao cliente do Conecta).
10. **Dado** as demais saídas, **quando** a empresa é `demo`, **então** valem as da tabela da ADR 0063 §2 (webhooks da empresa e avisos a parceiro barrados; IA com teto diário; importação de XML liberada; consulta pública com teto de 30) (teste: integração por saída).
11. **Dado** a lista de saídas, **quando** o teste de arquitetura roda, **então** toda saída declara o comportamento em `live`, `sandbox` e `demo`; saída sem a coluna `demo` falha (teste: `Architecture.Tests`).

### O que a pessoa vê
12. **Dado** qualquer tela de uma empresa `demo`, inclusive o login, o PDV, o app do operador e o Painel da TV, **quando** abro, **então** a faixa "Ambiente de demonstração" aparece no topo, sem botão de fechar, com o papel; usa tokens de cor (âmbar de estado), não cobre conteúdo e tem `role="status"` (teste: Vitest por layout).
13. **Dado** um PDF gerado em empresa `demo`, **quando** abro, **então** tem a marca d'água "DEMONSTRAÇÃO" (teste: unidade do `PdfRenderer`).
14. **Dado** a Caixa de demonstração, **quando** abro, **então** vejo as mensagens da mais nova para a mais antiga, filtro por canal, estados de carregando, vazio ("Nenhuma mensagem ainda. Envie um orçamento por e-mail para ver aqui.") e erro; só quem tem `settings.view` vê; `Ajuda/caixa-de-demonstracao.md` existe (teste: Vitest; cobertura de ajuda).

### Vitrine e 2FA
15. **Dado** uma empresa `demo`, **quando** qualquer login ou ação com 2FA acontece, **então** nada pede código (`two_factor_mode = off` por `CHECK`) (teste: integração; fecha o CA 6 da DEMO-01).
16. **Dado** a vitrine, **quando** alguém tenta trocar senha ou e-mail, convidar, excluir usuário ou ativar 2FA, **então** 409 `demo_showcase_locked`; no laboratório, as mesmas ações funcionam, e o convite só sai para endereço do domínio configurado do BemAqui (teste: integração por ação e por papel).

### Limites
17. **Dado** uma empresa `demo`, **quando** passa da cota de arquivos (500 MB) ou do teto de escritas por minuto da vitrine, **então** responde como a empresa de teste (`sandbox_quota_exceeded` ganha o equivalente `demo_quota_exceeded`) (teste: integração).
18. **[Segurança]** **Dado** uma empresa `live`, **quando** qualquer rota ou comando de demonstração é chamado nela (Caixa de demonstração, roteiro de dados, restauração), **então** 404 ou recusa; o tenant `konebras` é caso de teste explícito (teste: integração).

## Regras de negócio e técnicas
- Quem decide é o catálogo, nunca o host. Tipo desconhecido ou tenant não resolvido se comporta como o mais restrito.
- A demonstração pode liberar qualquer módulo, inclusive os de exceção manual: as travas estão nas saídas.
- Webhooks de entrada: a empresa `demo` tem chave, aceita só de provedor em ambiente de teste.

## O que muda
- **Catálogo:** `tenants.kind`, `demo_role`, `demo_branch`; `CHECK` de chave, ambiente fiscal e modo de 2FA; gatilho de imutabilidade.
- **BuildingBlocks:** `TenantKind` em `ResolvedTenant`; `SandboxEgress` com o comportamento por tipo; `DemoOutbox` (mensagens desviadas, no banco da empresa); guarda de e-mail e de WhatsApp.
- **Módulos:** Fiscal, Finance, Marketplaces, Identity e Platform nos pontos de decisão.
- **Web:** faixa, Caixa de demonstração, recusas.
- **Permissões:** nenhuma ação nova; a Caixa usa `settings.view`.

## Plano de testes
- **Unidade:** política por tipo e por saída; marca d'água.
- **Integração (Testcontainers), `DemoTenantEffectsTests`:** um caso por saída; imutabilidade; desligado no servidor; vitrine travada; `konebras` intocado.
- **Arquitetura:** lista de saídas com as três colunas.
- **Vitest:** faixa em todos os layouts; Caixa de demonstração.

## Fora do escopo
- Gerar dados e restaurar (DEMO-03). DNS, certificado e criação dos 12 tenants (DEMO-04).
- NFC-e (não existe). Usuário de teste em outros canais.

## Riscos
- **Saída esquecida:** coberto pelo teste de arquitetura que já existe.
- **Homologação da SEFAZ fora do ar durante a apresentação:** recurso ao emissor simulado, com aviso na tela ("Homologação indisponível: nota simulada").
- **Caixa interna recebendo anexos com dado do time:** os dados são fictícios; a caixa é do BemAqui.

## Perguntas [PO]
- **D4** Emitente de teste do EmissorFiscal em todas as empresas de demonstração? **Recomendação: sim**, com série própria por empresa.
- **D5** Sem o sandbox do Inter: banco simulado? **Recomendação: sim**, até o Inter liberar.
- **D6** WhatsApp só na Caixa de demonstração? **Recomendação: sim.**
- **D7** IA ligada com teto? **Recomendação: sim.**
- Qual o endereço da caixa interna de e-mail? **Recomendação:** um endereço de grupo do BemAqui, criado para isso.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita a partir da ADR 0063 e da leitura do código da empresa de teste. | Claude |
| 15/12/2026 | 0.2 | Núcleo implementado: `kind`/`demo_role`/`demo_branch`/`two_factor_mode` no catálogo com `CHECK` e gatilho (CA 1, 2, 5); `Platform:Demo:Enabled` (CA 3); provisionamento por papel e ramo, modelo sem domínio, chaves e hosts reservados (CA 4); banco e emissor **simulados** na demonstração (D5; homologação pelo emitente de teste depois, D4); canais, webhooks, WhatsApp, IA e todo e-mail **barrados** (CA 7 a 10, por ora sem desvio para a Caixa); importação de XML/PDF liberada; consulta pública com teto de 30; coluna da demonstração obrigatória em toda saída (CA 11); faixa no app, no login e no caixa (CA 12); marca d'água "DEMONSTRAÇÃO" (CA 13); 2FA desligado em todas as regras e por ação pela política única (CA 15); vitrine travada (CA 16); cota de 500 MB (CA 17). Pendentes para o PR seguinte: Caixa de demonstração (CA 8, 9 e 14), IA com teto (D7), conexão de usuário de teste do Mercado Livre (CA 7) e convite no laboratório. | Claude |
| 15/12/2026 | 0.3 | Revisão de segurança do #483. **M1**: na vitrine, senha errada não bloqueia o usuário compartilhado (vale o limite por IP das rotas de autenticação); editar e desativar grupo, PIN e código offline do caixa, usuários de operação e configurações de segurança também respondem 409. **M2**: o Down da migration recusa com tenant demo no catálogo (runbook: suspender os demo antes de rollback de imagem). **B3**: chave e host de demonstração recusados no cadastro da Plataforma e no `tenant promote`. **B4**: `ResolvedTenant.Kind` obrigatório. **B5**: o step-up da política recusa a sessão de PIN. **B6**: o aviso `AppDisconnected` só sai de empresa real ou de teste. **B7**: teste de arquitetura da política única do 2FA. **B8 (registrado, fica para depois)**: com `Platform:Demo:Enabled` desligado, o `migrate` ainda migra os tenants demo (ficam suspensos e sem host); a decisão de pular ou não fica para a DEMO-04. | Claude |
