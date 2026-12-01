# 05 — Backlog por fase

Formato: `ID — Como <perfil>, quero <ação> para <benefício>` + critérios de aceite (CA).
Tamanho relativo: P (até 1 sessão de trabalho), M (2–3), G (4+). Marque `[x]` ao concluir.
Regra: não comece uma fase sem a anterior concluída, exceto quando indicado.

---

## Fase 0 — Fundação

Stories detalhadas em [`docs/stories/`](stories/README.md), com critérios de aceite completos, ordem de execução, Definition of Ready e pontos em aberto. A linha `Requisitos:` usa o prefixo `R-` (ADR 0005 D9). Aqui fica o resumo de cada uma.

**Ordem de execução** (revisão pré-Fase 0 §2.3 + stories novas): FND-01 → FND-11 → FND-07 → FND-02 → FND-03a → FND-08 → FND-12 → FND-04 → FND-05 → FND-13 → FND-03b → FND-06 → FND-06b → FND-06c → FND-06d → FND-10 → FND-14 → FND-15. Em paralelo desde a FND-01: FND-09a → FND-09b e FND-09c. Antes da Fase 1: FND-09d (D7 da revisão pré-Fase 1). Antes da Fase 2: FND-09e (revisão pré-Fase 2 §3).

**Definition of Ready:** story sem CA testável não entra em execução.

**FND-01 [x] Estrutura da solução, CI e cadeia de suprimentos (M)** — [story](stories/FND-01-estrutura-solucao.md)
- Requisitos: PRD §6 (Segurança).
- CA: `dotnet test` e `pnpm build` passam no CI; NetArchTest impede módulo referenciar outro que não pelo `*.Contracts`; `dotnet list package --vulnerable` e `pnpm audit` no CI; actions fixadas por SHA; Dependabot ativo.

**FND-11 [x] Segredos e Data Protection (M)** — nova — [story](stories/FND-11-segredos-data-protection.md)
- Requisitos: R-PLT-1, PRD §6 (Segurança).
- CA: key ring protegido por certificado e com cópia offline; propósito por tenant e por tipo de segredo; segredos write-only e nunca logados; backup da chave em trilha separada (ADR 0007).

**FND-07 [x] Building blocks (G)** — [story](stories/FND-07-building-blocks.md)
- Requisitos: R-SEC-5, R-COM-2, R-COM-3, R-COM-4, R-PRP-5.
- CA: diff gravado na mesma transação, `audit_log` só INSERT, PII mascarada e segredos omitidos; outbox transacional com retry, dead-letter e inbox idempotente; numeração sem duplicidade com 50 chamadas paralelas; anexos com allowlist, magic bytes, ClamAV e permissão do documento dono; job de tenant suspenso não roda.

**FND-02 [x] Catálogo e resolução de tenant (G)** — [story](stories/FND-02-catalogo-resolucao-tenant.md)
- Requisitos: R-PLT-1, R-PLT-2.
- CA: dois tenants isolados; host inexistente → 404; tenant suspenso → 403 com página amigável, valendo em < 10 s; token de `a.localhost` rejeitado em `b.localhost` (REST e hub); Host/X-Forwarded-For forjados ignorados; credencial de A não conecta em B; sem CORS; HSTS, CSP e frame-ancestors; Swagger desligado em prod.

**FND-03a [x] Migrator multi-tenant e provisionamento por serviço/CLI (G)** — quebra da FND-03 — [story](stories/FND-03a-migrator-provisionamento.md)
- Requisitos: R-PLT-1, R-PLT-3.
- CA: provisionar tenant novo em < 1 min; falha em uma etapa registra log e permite retomar; migrations aplicadas a todos os tenants no deploy com relatório, advisory lock e 503 para schema defasado; role do Postgres por tenant com `REVOKE CONNECT FROM PUBLIC`; role dedicado ao provisionamento.

**FND-08 [x] E-mail (M)** — [story](stories/FND-08-email.md)
- Requisitos: R-COM-1.
- CA: falha de envio faz retry 3×, depois marca falha visível no log; templates do tenant só em Fluid sandboxed; nunca buscar URL fornecida pelo tenant; links com o host primário do catálogo.

**FND-12 [x] Observabilidade (M)** — nova — [story](stories/FND-12-observabilidade.md)
- Requisitos: PRD §6 (Observabilidade, Disponibilidade).
- CA: logs JSON com tenant, usuário e correlação, sem segredos; `/health/live` e `/health/ready`; alerta de job esgotado, dead-letter, falha de migração e de integração.

**FND-04 [x] Autenticação (G)** — [story](stories/FND-04-autenticacao.md)
- Requisitos: R-SEC-1, R-SEC-3, R-SEC-4, R-SEC-5, R-PLT-3.
- CA: access 15 min / refresh 7 dias; reuso de refresh revoga a família, com tolerância a refresh concorrente; 5 tentativas erradas bloqueiam 15 min; recuperação expira em 1 h, é de uso único, revoga as sessões e não desliga o 2FA; access token só em memória; anti-CSRF por Origin + header; respostas uniformes; desativar vale no próximo request; rate limit por IP real + tenant + usuário. Inclui as telas de login, recuperação e aceite de convite.

**FND-05 [x] 2FA TOTP (M)** — [story](stories/FND-05-2fa-totp.md)
- Requisitos: R-SEC-2.
- CA: login com 2FA pede código; código de recuperação usável uma vez; proprietário obriga 2FA e usuários sem 2FA são levados à configuração no próximo login; anti-replay; 5 tentativas por desafio; token intermediário só com escopo de 2FA. Inclui as telas de 2FA.

**FND-13 [x] Autenticação do super admin (M)** — nova — [story](stories/FND-13-autenticacao-super-admin.md)
- Requisitos: R-PLT-4.
- CA: login em `plataforma.bemaquiapp.com.br` com 2FA obrigatório e allowlist de IP (ADR 0005 D2); tokens da plataforma e do tenant não valem um no outro; painel da plataforma e `/hangfire` respondem 404 em host de tenant.

**FND-03b [x] Tela do super admin: tenants (M)** — quebra da FND-03 — [story](stories/FND-03b-tela-super-admin-tenants.md)
- Requisitos: R-PLT-4, R-PLT-3.
- CA: listar, provisionar com progresso por etapa, retomar, suspender (com motivo) e reativar tenants; ações auditadas; 404 em host de tenant.

**FND-06 [x] Catálogo de módulos e liberação por tenant (M)** — [story](stories/FND-06-catalogo-modulos-liberacao.md)
- Requisitos: R-SEC-11, R-SEC-10, R-SEC-12.
- CA: endpoint de módulo não liberado → 403 `module_not_released`; seed idempotente com `module_actions` (ADR 0003); liberar ou bloquear um módulo reflete no tenant no próximo request, sem deploy.

**FND-06b [x] Grupos de usuários e permissões (G)** — [story](stories/FND-06b-grupos-permissoes.md)
- Requisitos: R-SEC-9, R-SEC-10, R-SEC-12, R-SEC-5.
- CA: habilitar módulo marca "ver"; desmarcar "ver" limpa o módulo; marcar outra ação marca "ver"; módulos não liberados aparecem desabilitados com "Não liberado"; Proprietário não editável e nunca sem membro; ninguém concede ação ou grupo que não possui, e só o Proprietário concede `*.approve`, `*.pay`, `hr.view_sensitive` e o grupo Proprietário (ADR 0008); revogar vale no próximo request; serviço de permissão efetiva e policy `perm:{modulo}.{acao}`; alterações auditadas.

**FND-06c [x] Usuários, convite e permissão efetiva (M)** — [story](stories/FND-06c-usuarios-convite-permissao-efetiva.md)
- Requisitos: R-SEC-4, R-SEC-12, R-SEC-2.
- CA: usuário em dois grupos recebe a união; remover do grupo tira o acesso no próximo request; rota sem permissão → 403 `forbidden`; teste de integração cobrindo as três camadas; convite respeita a delegação; 2FA obrigatório para o Proprietário e para quem aprova ou paga; tela Configurações → Segurança (exigir 2FA para todos, `settings.edit`).

**FND-06d [x] Menu por permissão e tela de módulo não liberado (P)** — [story](stories/FND-06d-menu-permissao-modulo-nao-liberado.md)
- Requisitos: R-SEC-11, R-SEC-12.
- CA: acessar a URL de um módulo bloqueado mostra a tela padrão "Funcionalidade não liberada nessa versão do sistema.", nunca uma tela quebrada ou em branco; módulo sem permissão some do dock e da paleta.

**FND-09a [x] Tokens, tema e componentes visuais base (M)** — validada pelo PO em 18/10/2026 — quebra da FND-09 — [story](stories/FND-09a-tokens-tema.md)
- Requisitos: PRD §6 (Usabilidade).
- CA: tokens do protótipo mapeados para o shadcn, com as correções de contraste da revisão (§2.4); `--signal` separado de `--warn`; tema claro/escuro/automático salvo no perfil, sem flash; Archivo self-hosted; chips, indicador de etapa e `Money`; lint proíbe cor literal.

**FND-09b [x] Shell do backoffice e navegação (M)** — validada pelo PO em 18/10/2026 — quebra da FND-09 — [story](stories/FND-09b-shell-navegacao.md)
- Requisitos: PRD §6 (Usabilidade), R-COM-2.
- CA: dock com as 7 áreas, cada uma abrindo popover (desktop) ou sheet (celular) com os módulos (ADR 0005 D8); sub-telas em abas na topbar; Ctrl K abre a paleta; topbar a 400px com busca em ícone e tema no menu do usuário; `<nav>`, skip link, foco e título na troca de rota.

**FND-09c [x] DataTable, estados e formulário base (M)** — quebra da FND-09 — [story](stories/FND-09c-datatable-estados-formulario.md)
- Requisitos: PRD §6 (Desempenho), R-SEC-5, R-PRP-2.
- CA: tabela padrão com filtro, ordenação e paginação server-side; Skeleton, EmptyState, ErrorState e InlineError ligados ao TanStack Query; formulário RHF + Zod com mensagens PT-BR e erros do ProblemDetails; cliente Orval sem `fetch` à mão; histórico por registro.

**FND-09d [x] Componentes de formulário e moldes de tela (G)** — moldes aprovados pelo PO em 18/10/2026 — [story](stories/FND-09d-componentes-formulario.md)
- Requisitos: PRD §6 (Usabilidade), R-PRP-1, R-PRP-2, R-PRP-3, R-AJD-4.
- CA: pré-requisito "PO valida FND-09a/09b e aprova os moldes"; três moldes (cadastro em seções, detalhe com abas na URL, painel lateral); máscaras (CNPJ/CPF inclusive alfanumérico, CEP, telefone, NCM, CBO), números no padrão brasileiro, Combobox com criação rápida, chips acessíveis, ToggleGroup, Sheet, TreeTable `treegrid`, editor de linhas, data/hora, aviso `warning`, "obrigatório" com `aria-required`, faixa "Próximos passos", `ConfirmDialog` com `recovery`, `Tag` e tom neutro, filtros na URL, `Dica` de 24 px; CAs de teclado e 400 px.

**FND-09e [x] Componentes e convenções compartilhados da Fase 2 (M)** — nova (revisão pré-Fase 2 §3), antes da FIN-01 — [story](stories/FND-09e-componentes-convencoes-fase2.md)
- Requisitos: PRD §6 (Usabilidade, Acessibilidade), R-PRP-2, R-PRP-7, R-COM-2, R-SEC-5.
- CA: mensagens numa região `role="status"` no topo do conteúdo, erro dentro do diálogo e próximo passo só no `NextSteps` (ADR 0021, resolve a P-18); `ConfirmDialog` grande com formulário, pré-condições e erro por campo; `applyServerErrors` com caminhos aninhados; `RowsEditor` com modelo de colunas; `DataTable` com seleção, totais e linha expansível; tokens de gráfico e `Chart`; menu do Financeiro em dois grupos (D12); `xmin` com 409, `Idempotency-Key`, `dedup_key` nas notificações, regra Contracts × Contracts e teste de posse de tabela (ADR 0019). Sem o filtro de 2FA por ação (P-19).

**FND-10 [~] Deploy em homologação (G)** — FND-10a [x] (repositório) · FND-10b [ ] (VPS, aguarda o PO; ADR 0015) — [story](stories/FND-10-deploy-homologacao.md)
- Requisitos: PRD §6 (Backup, Disponibilidade, Segurança).
- CA: push na main publica na homologação (host sugerido `homolog.konebras.com.br`) atrás do `stack-nginx`; `app.konebras.com.br` continua com o Dolibarr até a GOL-01 (ADR 0005 D1); Postgres em rede interna, sem `ports:`; containers não-root, `read_only` e `cap_drop`; WebSocket com `proxy_read_timeout` ≥ 120 s; logs do nginx mascaram tokens; backup diário cifrado fora da VPS (RPO 24 h, D6), credencial sem delete; restauração de um tenant testada e documentada.

**FND-14 [x] Ajuda contextual e Dica (M)** — [story](stories/FND-14-ajuda-contextual-dica.md)
- Requisitos: R-AJD-1, R-AJD-2, R-AJD-3, R-AJD-4, R-AJD-6, R-AJD-7.
- CA: toda rota do front tem ajuda (o teste falha se faltar); a ajuda de um módulo sem permissão não aparece no índice; a primeira visita abre a ajuda uma vez por usuário e por tela, em qualquer dispositivo.

**FND-15 [x] Pergunte ao BemAqui (G)** — [story](stories/FND-15-pergunte-ao-bemaqui.md)
- Requisitos: R-AJD-5, R-AJD-8, R-AJD-6.
- CA: a resposta sempre cita a seção usada; sem provedor configurado, sem IA ou com citação inválida, devolve os trechos encontrados; trocar de provedor na tela vale na próxima pergunta, sem deploy; a chave nunca volta na API nem aparece em log; teste prova que nenhum dado de negócio do tenant entra no prompt.

---
## Fase 1 — Cadastros e migração

Stories detalhadas em [`docs/stories/`](stories/README.md#fase-1--cadastros-e-migração), com critérios de aceite completos, ordem de execução e a validação do PO. Decisões do PO de 18/10/2026 aplicadas (revisão pré-Fase 1, ADRs 0016, 0017 e 0018): as 13 stories da fase estão `Ready`. Aqui fica o resumo de cada uma.

**Escopo da migração (decisão do PO, 18/10/2026):** migra todos os cadastros do Dolibarr, inclusive condições de pagamento e contas bancárias e caixas sem saldo. Não migra lançamentos nem financeiro transacional (títulos, pagamentos, recebimentos, movimentos e saldos bancários, saldos de estoque), que começam no BemAqui (ADR 0017).

**Ordem de execução (D1):** FND-09d (Fase 0) → **Marco A, terceiros reais:** CAD-01a → MIG-01a → CAD-05b → MIG-01b → CAD-01b → **Marco B, catálogo real:** CAD-06 → CAD-03 → CAD-02a → CAD-02b → MIG-01c → **Marco C, base de custo:** CAD-05a → CAD-04a → CAD-04b. A CAD-04c vai para o início da Fase 3.

**Quebras:** CAD-01 → 01a/01b · CAD-02 → 02a/02b · CAD-04 → 04a/04b/04c (D6) · CAD-05 → 05a/05b · MIG-01 → 01a/01b/01c. **Canceladas pelo PO:** MIG-01d e MIG-01e. Re-estimadas: CAD-03 e CAD-06 (P → M), CAD-04b (G → M).

**CAD-01a [x] Terceiros (G)** — Marco A, ordem 1 — [story](stories/CAD-01a-terceiros.md)
- Requisitos: R-TER-1, R-TER-2, R-PRP-1, R-PRP-3, R-SEC-5, PRD §6 (Desempenho, LGPD).
- CA: `BrazilianDocuments` (CNPJ alfanumérico e CPF); duplicidade conferida antes de tudo e também em gravação simultânea, oferecendo adicionar o papel; documento opcional com "Sem documento"; situação Ativo/Inativo; endereço de cobrança na criação; CPF mascarado na lista e busca exata; Ctrl K; permissões padrão por seed patch; auditoria e log sem dado pessoal; lista com 50 mil registros em menos de 1 s.

**MIG-01a [x] Mapeamento e infraestrutura de importação do Dolibarr (G)** — Marco A, ordem 2 — [story](stories/MIG-01a-infra-importacao-dolibarr.md)
- Requisitos: R-TER-5, PRD §6 (Segurança, LGPD), R-SEC-5.
- CA: mapeamento só das tabelas de cadastro aceito pelo PO; snapshot cifrado com GRANT por coluna, sem conexão ao banco do Dolibarr; módulo `Migrations` com `I*Import`; idempotência por `xmin`; `--dry-run` desfeito no fim; proteção por `MAIN_INFO_SIREN`; relatório pelo total lido, CSV sem injeção de fórmula; tela só de leitura "Configurações → Importação do Dolibarr"; expurgo da staging em até 30 dias.
- Mapeamento aceito pelo PO em 18/10/2026 (CA 1). Origem padrão: API REST do Dolibarr com a chave do Konebras UI (ADR 0017, adendo 2), sem usuário no MariaDB de produção; o snapshot fica como alternativa. Painel da plataforma sem allowlist por decisão do PO (adendo da ADR 0018).

**CAD-05b [x] Contas bancárias, caixas e condições de pagamento (M)** — Marco A, ordem 3 — [story](stories/CAD-05b-contas-bancarias-condicoes-pagamento.md)
- Requisitos: R-FIN-2, R-TER-2, R-PRP-1, R-SEC-5.
- CA: saldo inicial opcional, travado depois de movimentação; conta padrão única; troca de dados bancários só com Proprietário ou `finance.approve`, notificada; condições do Finance com parcelas somando 100% e `IPaymentTerms.Split`; seed À vista, 30, 30/60 e 30/60/90 dias; condição padrão do terceiro.

**MIG-01b [x] Carga de terceiros, contatos, condições de pagamento e contas bancárias (M)** — Marco A, ordem 4 — [story](stories/MIG-01b-carga-terceiros-cadastros-financeiros.md)
- Requisitos: R-TER-5, R-TER-1, R-TER-2, R-FIN-2.
- CA: só depois da allowlist da plataforma fechada (ADR 0018); mesmo documento vira um terceiro com vários papéis; prospects como Cliente, encerrados inativos, instaladores pela lista do PO; condições por de-para com o seed; contas sem saldo e sem `opening_date`; nada de `birthday`, IBAN, BIC ou titular; relatório pelo total lido.

**CAD-01b [x] Consulta de CNPJ e de CEP (M)** — Marco A, ordem 5 — [story](stories/CAD-01b-consulta-cnpj.md)
- Requisitos: R-TER-1, R-PRP-3, R-PRP-7.
- CA: BrasilAPI para CNPJ e CEP, sem reserva automática; só grava com confirmação; cache de 30 dias por tenant, sem QSA; falha não trava o cadastro e conta para o alerta; regex, sem redirect, resposta até 64 KB, limite global e circuit breaker.

**CAD-06 [x] Configurações da empresa (M)** — Marco B, ordem 6 — re-estimada — [story](stories/CAD-06-configuracoes-empresa.md)
- Requisitos: R-COM-4, R-COM-3, R-RH-2, R-COML-1, R-SEC-5, R-AJD-1.
- CA: perfil da empresa como fonte da verdade, CNPJ só leitura; logo até 1 MB pela rota pública própria; numeração com "próximo número" que só sobe (inclusive em ano sem linha) e reinício anual bloqueado depois do primeiro número; % de encargos com 80,00%, histórico e `PayrollChargesChanged`; markup como modo padrão.

**CAD-03 [x] Locais de estoque, centros de trabalho e calendário (M)** — Marco B, ordem 7 — re-estimada — [story](stories/CAD-03-locais-centros-trabalho-calendario.md)
- Requisitos: R-EST-2, R-PLN-1, R-SEC-5, R-PRP-1.
- CA: `delete` em `inventory` e `production`; local padrão "ALM"; turnos definem as horas por dia; feriados nacionais sugeridos e confirmados; capacidade diária por centro (`IWorkCenterCapacity` por id) com a fixture reaproveitada pela PLN-01.

**CAD-02a [x] Itens, unidades, categorias e garantia padrão (M)** — Marco B, ordem 8 — [story](stories/CAD-02a-itens-unidades-categorias.md)
- Requisitos: R-EST-1, R-EST-8, R-PLT-3, R-PRJ-7, R-PRP-1, R-PRP-3, R-SEC-5.
- CA: seed de unidades; NCM obrigatório para item ativo de matéria-prima, componente e produto acabado; lote e série para qualquer tipo exceto Serviço; garantia padrão no Inventory (12/3/3 meses); item com movimento não troca a unidade; Ctrl K; lista com 50 mil itens em menos de 1 s.

**CAD-02b [x] Conversões de unidade e códigos do fornecedor (M)** — Marco B, ordem 9 — [story](stories/CAD-02b-conversoes-codigos-fornecedor.md)
- Requisitos: R-EST-3, R-FIS-5, R-PRP-3, R-SEC-5.
- CA: conversão kg → m² por item pelo `IUnitConversion`; sem conversão, erro claro (nunca fator 1); código do fornecedor único por fornecedor e só para terceiro com papel Fornecedor.

**MIG-01c [x] Carga de itens, categorias, unidades, códigos do fornecedor e locais (M)** — Marco B, ordem 10 — [story](stories/MIG-01c-carga-itens-locais.md)
- Requisitos: R-TER-5, R-EST-1, R-EST-2, R-EST-3, R-PRJ-7.
- CA: de-para de unidades e tipos; produto sem NCM entra inativo; `elev_garantia` vira a garantia do item (P-11); depósito único ligado ao ALM; sem saldo, custo médio nem preço; relatório pelo total lido.

**CAD-05a [x] Plano de contas gerencial e centros de custo (M)** — Marco C, ordem 11 — [story](stories/CAD-05a-plano-contas-centros-custo.md)
- Requisitos: R-FIN-1, R-PLT-3, R-FIN-13, R-SEC-5, R-PRP-1.
- CA: seed v1 editável (máscara `9.9.99`, grupos da DRE, contas "A classificar"), sem sobrescrever; só conta analítica recebe lançamento; excluir sem uso, inativar com uso; centros Administrativo, Comercial, Produção e Instalação.

**CAD-04a [x] Cargos, jornadas, sindicatos e custo-hora (M)** — Marco C, ordem 12 — [story](stories/CAD-04a-cargos-jornadas-custo-hora.md)
- Requisitos: R-RH-2, R-RH-1, R-PRD-4, R-SEC-5, R-SEC-10, PRD §6 (LGPD).
- CA: custo-hora = salário de referência × (1 + % encargos) ÷ horas mensais (semanais × 5), ou ajustado à mão; recálculo idempotente quando o % muda; faixa salarial só em `/sensitive` com `hr.view_sensitive`; custo-hora só por cargo.

**CAD-04b [x] Funcionários: cadastro base (M)** — Marco C, ordem 13 — quebra D6 — [story](stories/CAD-04b-funcionarios-base.md)
- Requisitos: R-RH-1, R-RH-3, R-SEC-5, R-SEC-10, PRD §6 (LGPD).
- CA: criação em página única; dados pessoais só em `/sensitive`, com `SensitiveRead`; comandos separados; reajuste de salário, troca de cargo e desligamento com diálogo e linha do tempo; vínculo com o usuário exige `hr.edit` e `identity.edit`.

~~**MIG-01d Saldos iniciais de estoque**~~ e ~~**MIG-01e Títulos em aberto e histórico de pagamentos**~~ — **canceladas pelo PO em 18/10/2026.** A migração não traz saldos nem títulos; o saldo inicial de estoque é digitado na EST-01 (`OpeningBalance`) e o das contas na CAD-05b.

---

## Fase 2 — Comercial, Projetos e Financeiro núcleo

Stories detalhadas em [`docs/stories/`](stories/README.md#fase-2--comercial-projetos-e-financeiro-núcleo), com critérios de aceite completos, ordem de execução, padrões comuns e a validação do PO. As stories foram escritas e validadas em 19/10/2026 e revistas em 20/10/2026 com as decisões do PO sobre a revisão pré-Fase 2 (`docs/revisoes/2026-10-20-revisao-pre-fase2.md`, ADRs 0019 a 0022, adendos às ADRs 0008 e 0016). **Todas estão `Ready`**; FIN-00, COM-03 e COM-06 têm pré-condição externa explícita. Adiadas pelo PO para depois do término do planejamento atual: 2FA a cada ação (P-19) e estorno de pagamento com `finance.approve` (P-20).

**Ordem de execução (seção 4 da revisão):** **Pré:** ADRs 0019, 0020, 0021 e 0022, adendos às ADRs 0008 e 0016 e a FND-09e (Fase 0) → **2.1a "Ver o caixa":** FIN-01 → FIN-02 → FIN-00 → FIN-05 → FIN-06a → **2.1b "Pagar com OP":** FIN-03a → FIN-04 → **2.2 Orçamento:** COM-01a → COM-01b → COM-02 → COM-03 → **2.3 Contrato ao caixa:** COM-04a → COM-04b → COM-04c → COM-05 → COM-06 → **2.4 Controles e D:** FIN-06b → COM-07 (D) → FIN-03b → COM-08 (D). Os dados financeiros reais entram na homologação a partir da FIN-00, e o banco do tenant da homologação é promovido a produção na GOL-01 (ADR 0020).

**Quebras e novas:** COM-01 → 01a/01b · COM-04 → 04a/04b/04c · FIN-03 → 03a/03b · FIN-06 → 06a/06b. **Novas:** FND-09e (Fase 0), FIN-00 (D2), COM-04c (D3). **Re-estimadas:** FIN-01 (M → G), COM-06 (M → G), FIN-04 (P → M, recebeu o lançamento sem OP).

**FIN-01 [x] Contas a receber (G)** — 2.1a, ordem 1 — re-estimada — [story](stories/FIN-01-contas-a-receber.md)
- Requisitos: R-FIN-3, R-FIN-1, R-FIN-2, R-COM-4, R-COM-2, R-PRP-1, R-PRP-7, R-SEC-5.
- CA: título manual e parcelado por `IPaymentTerms.SplitAsync`, com idempotência; baixa total ou parcial com juros, multa e desconto cria transação na conta, na mesma transação; "Quitar o saldo com desconto" sem transação; `paid_amount = Σ baixas` (teste de propriedade); "Vencido" calculado; limites de desconto, cancelamento e data retroativa (D8) e relatório de descontos e cancelamentos; vencimento da parcela do contrato editável com motivo (D14); título nunca apagado; baixa concorrente recusada com 409.

**FIN-02 [x] Contas a pagar e recorrentes (M)** — 2.1a, ordem 2 — [story](stories/FIN-02-contas-a-pagar-recorrentes.md)
- Requisitos: R-FIN-4, R-FIN-6, R-FIN-5, R-FIN-1, R-COM-4, R-PRP-1, R-SEC-5.
- CA: título manual e parcelado com retenções digitadas (P-15); forma de pagamento (Pix, boleto, TED) com aviso de titular diferente (D9); título travado enquanto está em OP; sem baixa fora da OP (teste de arquitetura); `IPayables` idempotente por origem, com data estimada; recorrente gera título com antecedência, sem duplicar, inclusive em paralelo e com dois tenants.

**FIN-00 [x] Implantação financeira (M)** — 2.1a, ordem 3 — nova (D2) — [story](stories/FIN-00-implantacao-financeira.md)
- Requisitos: R-FIN-2, R-FIN-3, R-FIN-4, R-FIN-1, R-PRP-1, R-PRP-3, R-SEC-5.
- CA: data de corte única; saldo das contas no fim do dia de corte; títulos a receber e a pagar em aberto lançados pelo saldo com origem `Opening` (fora do DRE por competência e da pontualidade); relatório de conferência "saldo do sistema = saldo do banco"; pré-condição da primeira carga real: backup verificado e teste de restauração (ADR 0020); testes nunca no tenant `konebras`.

**FIN-05 [x] Fluxo de caixa base (M)** — 2.1a, ordem 4 — [story](stories/FIN-05-fluxo-de-caixa-base.md)
- Requisitos: R-FIN-10, R-FIN-2, R-PRP-5, PRD §6 (Desempenho).
- CA: valores conferem com a soma dos títulos, das recorrentes e das transações (dataset fixo); saldo atual pela consulta desta story; realizado até hoje e projetado depois; CP estimado do instalador como estimativa; diário, semanal e mensal batendo entre si; dia de menor saldo e alerta de caixa negativo acionável; menos de 2 s com 50 mil títulos.

**FIN-06a [x] Inadimplência por cliente e aviso diário (P)** — 2.1a, ordem 5 — quebra da FIN-06 — [story](stories/FIN-06a-aging-aviso-diario.md)
- Requisitos: R-FIN-12 (parte), R-COM-2, R-PRP-5.
- CA: vencidos por cliente nas faixas 0–30, 31–60, 61–90 e 90+ (dataset fixo, com títulos de implantação); aviso diário consolidado sem repetir (`dedup_key`), com teste de dois tenants.

**FIN-03a [x] Ordem de pagamento: criar, aprovar e pagar (G)** — 2.1b, ordem 6 — quebra da FIN-03 — [story](stories/FIN-03a-ordem-de-pagamento.md)
- Requisitos: R-FIN-5, R-COM-2, R-COM-3, R-COM-4, R-PRP-2, R-PRP-5, R-PRP-7, R-SEC-2, R-SEC-5.
- CA: `finance.pay` para o Financeiro por seed patch (D5); OP com 1+ títulos e retrato do envio (fornecedor, líquido, forma de pagamento); pagamento limitado ao aprovado + tolerância (409 `exceeds_approved`); avisos de titular, fornecedor novo e dados alterados; regra do solicitante pela D6; pagamento sem OP aprovada bloqueado em todos os caminhos; aprovação e pagamento concorrentes gravam uma vez; 2FA no login de quem aprova ou paga; estorno com `finance.pay` (estado `Reversed`); comprovante só em OP paga; auditoria completa.

**FIN-04 [x] Movimentação bancária, transferências e lançamento sem OP (M)** — 2.1b, ordem 7 — re-estimada — [story](stories/FIN-04-movimentacao-bancaria.md)
- Requisitos: R-FIN-2, R-FIN-1, R-FIN-10, R-COM-2, R-PRP-7, R-SEC-5.
- CA: extrato com saldo inicial, saldo anterior e saldo acumulado conferidos com dataset fixo; transferência com as duas pernas na mesma transação, idempotente, aviso acima do limite e aprovação para conta nova; lançamento bancário sem OP (tarifa, IOF, juros, rendimento) com conta do plano, motivo, aviso ao Proprietário e a lista "Movimentos sem OP" (D4); sem edição de transação de título; 5 mil transações em menos de 1 s.

**COM-01a [x] Orçamento: itens, composição de custo, preço e margem (G)** — 2.2, ordem 8 — quebra da COM-01 — [story](stories/COM-01a-orcamento-itens-custo-preco.md)
- Requisitos: R-COML-1, R-COM-4, R-PRP-1, R-PRP-3, R-SEC-5, R-SEC-10.
- CA: `quotes.view_cost` e `projects.view_cost` com seed patch para Comercial e Financeiro e DTO sem custo para os demais (D7); preço = custo × (1 + markup) ou custo ÷ (1 − margem) conforme o modo do tenant, com % padrão; editor de custo por natureza; totais e margem ao vivo e gravados com as mesmas fórmulas, arredondando só na linha; mão de obra pelo custo-hora do cargo; imposto digitado enquanto a P-01 está aberta; índices de número com revisão na primeira migration; orçamento enviado não é alterado.

**COM-01b [x] Orçamento: marcos, validade, perda e cópia (M)** — 2.2, ordem 9 — quebra da COM-01 — [story](stories/COM-01b-orcamento-marcos-validade-copia.md)
- Requisitos: R-COML-6, R-COML-4, R-COML-2, R-COML-9, R-PRP-1, R-PRP-3.
- CA: marcos por data ou evento com prazo após o evento, valores pelo `PaymentTermSplitter` e "Faltam X%"; soma = 100% exigida para aprovar; % revalidado no servidor; "Preencher pela condição de pagamento"; validade padrão; perda com motivo da lista; copiar orçamento, itens ou projeto anterior.

**COM-02 [x] Revisões, validade e prorrogação (M)** — 2.2, ordem 10 — [story](stories/COM-02-revisoes-validade.md)
- Requisitos: R-COML-3, R-COML-4, R-COM-2, R-PRP-5.
- CA: nova revisão congela a anterior (`Superseded`) com o mesmo número; só a revisão mais recente é editável/aprovável; "Prorrogar validade" sem nova revisão (D16); histórico comparável lado a lado; job diário expira e avisa antes, sem repetir.

**COM-03 [x] PDF e envio do orçamento (M)** — 2.2, ordem 11 — pré-condição: SPF/DKIM/DMARC — [story](stories/COM-03-pdf-envio-orcamento.md)
- Requisitos: R-COML-5, R-COM-1, R-COM-3, R-PRP-2, R-SEC-5.
- CA: PDF pelo `IPdfRenderer` (QuestPDF, Archivo embutida, teste na imagem Alpine; ADR 0022) e sem custo nem margem (teste de extração de texto); PDF anexado como arquivo do sistema e ao log de e-mail; envio pela fila com anexo lido por id depois do `Clean`, cópia, Reply-To e limite diário; mensagem do usuário nunca vira template.

**COM-04a [x] Aprovação → contrato + projeto (G)** — 2.3, ordem 12 — quebra da COM-04 — [story](stories/COM-04a-aprovacao-contrato-projeto.md)
- Requisitos: R-COML-7, R-PRJ-1, R-PRJ-2, R-FIN-1, R-COM-3, R-COM-4, R-PRP-2, R-PRP-3, R-PRP-7, R-SEC-5.
- CA: aprovar gera, numa transação, contrato `Active` com data de assinatura editável (D3), snapshot sem dado pessoal, marcos, projeto com itens e orçamento do projeto por natureza, com `QuoteApproved` e `ContractSigned` (com a conta de receita validada) no outbox; aprovação dupla gera um contrato só; projeto e natureza do custo no título a pagar; próximo passo "Ver projeto criado".

**COM-04b [x] Recebíveis do contrato e liberação por marco (M)** — 2.3, ordem 13 — quebra da COM-04 — [story](stories/COM-04b-recebiveis-marcos-contrato.md)
- Requisitos: R-COML-7, R-PRJ-6, R-FIN-3, R-COM-2, R-PRP-5, R-PRP-7.
- CA: marcos por data = `Open`, por evento = `Planned`, criados pelo Finance ao receber `ContractSigned`, idempotente; registro de gatilhos para eventos fora de ordem; evento do marco libera a parcela com vencimento = data do evento + prazo; "fabricação concluída" e "entrega" (venda sem instalação, D15) registradas à mão; cancelar contrato cancela os recebíveis sem baixa; contrato concluído quando tudo é quitado e reaberto por estorno.

**COM-04c [x] Contrato de implantação (P)** — 2.3, ordem 14 — nova (D3) — [story](stories/COM-04c-contrato-de-implantacao.md)
- Requisitos: R-COML-7, R-PRJ-1, R-PRJ-6, R-FIN-3, R-PRP-3, R-PRP-7.
- CA: contrato já em andamento aprovado com data de assinatura e marcos no passado; marco "Recebido antes da implantação" não gera título e só vale até a data de corte; eventos já ocorridos registrados com a data real.

**COM-05 [x] Projeto 360 (M)** — 2.3, ordem 15 — [story](stories/COM-05-projeto-360.md)
- Requisitos: R-PRJ-1, R-PRJ-4, R-PRJ-2, R-PRJ-5 (parte), R-COM-3, R-PRP-2, R-PRP-5.
- CA: abas Resumo, Itens e OS, Financeiro, Custos, Documentos, Linha do tempo e Histórico na URL; Financeiro só com `finance.view`; Custos e margem só com `projects.view_cost`; orçado, realizado, projetado e desvio por natureza, com margem projetada pela fórmula do `04-fluxos` §3.3.

**COM-06 [x] OS de Instalação (G)** — 2.3, ordem 16 — re-estimada — [story](stories/COM-06-os-instalacao.md)
- Requisitos: R-PRJ-3, R-FIN-4, R-PRJ-6, R-COM-4, R-COM-3, R-PRP-2, R-PRP-7.
- CA: criar a partir do projeto com instalador e valor, que gera o CP previsto do instalador com data estimada, na mesma transação; etapas e checklist de entrega técnica (alvos de 56 px); aceite técnico confirma o CP e dispara o evento que entrega o projeto e libera o recebível vinculado; mudança de valor avisa o financeiro.

**FIN-06b [x] Inadimplência por projeto, pontualidade e histórico do terceiro (M)** — 2.4, ordem 17 — quebra da FIN-06 — [story](stories/FIN-06b-inadimplencia-projeto-pontualidade.md)
- Requisitos: R-FIN-12 (parte), R-TER-4, R-TER-3, R-PRP-5.
- CA: vencidos por projeto; atraso médio do cliente (sem títulos de implantação) para a FIN-07; aba "Comercial e financeiro" no terceiro, com cada bloco pela permissão do módulo dono.

**COM-07 [x] Aditivo de contrato (M)** — D — 2.4, ordem 18 — [story](stories/COM-07-aditivo-contrato.md)
- Requisitos: R-COML-8, R-PRJ-5, R-PRP-7, R-SEC-5.
- CA: aditivo em página própria com prévia "antes → depois", aprovado com `projects.approve`, ajusta o orçado por natureza, a data prometida e os recebíveis futuros (cria os do acréscimo, reduz os sem baixa), com revalidação no servidor e sem mudar o contrato original; autor não aprova o próprio aditivo (D6).

**FIN-03b [x] Alçadas multinível e aprovação pelo e-mail (M)** — 2.4, ordem 19 — quebra da FIN-03 — [story](stories/FIN-03b-alcadas-multinivel.md)
- Requisitos: R-FIN-5, R-COM-1, R-COM-2, R-PRP-5, R-SEC-5.
- CA: regras por faixa de valor e por conta (com teto), com aprovador por grupo ou usuário; a mais específica vence; valor de referência contra fracionamento; alçada viável; todas as aprovações do nível N antes do N+1; fora da alçada recusa mesmo com `finance.approve`; e-mail só com número, total e link, que exige login e não aprova sozinho.

**COM-08 [x] Funil comercial (P)** — D — 2.4, ordem 20 — [story](stories/COM-08-funil-comercial.md)
- Requisitos: R-COML-9, PRD §5.14 (Comercial).
- CA: orçamentos por situação no período (só a revisão corrente), conversão = aprovados ÷ decididos, motivos de perda, filtro por autor, drill-down e "Vencendo" com "Prorrogar validade".

_MIG-01e (títulos em aberto e histórico de pagamentos) não entra aqui: cancelada pelo PO em 18/10/2026. Os títulos em aberto entram pela FIN-00 (implantação financeira) e a pontualidade dos clientes (R-TER-4) começa com os títulos do BemAqui, sem os de implantação. O histórico comercial e financeiro do terceiro (R-TER-3) está na FIN-06b._

---

## Fase 3 — Engenharia, Estoque, Compras e Produção

Stories detalhadas em [`docs/stories/`](stories/README.md#fase-3--engenharia-estoque-compras-e-produção), com critérios de aceite completos, ordem de execução, padrões comuns, validação do PO e rastreabilidade da revisão. Escritas pelo @sm e validadas pelo @po em 21/10/2026; revistas no mesmo dia depois das decisões do PO sobre a revisão pré-Fase 3 (D1 a D17, os 95 pontos da tabela 1.1, §2.1 a §2.3, §3 e §4; ADRs 0023 a 0026): **todas `Ready`**, 10/10. Aqui fica o resumo de cada uma.

**Ordem de execução (D1):** **3.1 "Fábrica visível":** ENG-01 → PRD-01 → PRD-02 → CAD-04c1 → PRD-03a → *(ADR 0025)* PRD-04 → PRD-05 → PRD-06a1 → *(ADR 0026)* PRD-03b → **3.2 "Estoque e BOM":** *(ADR 0023)* EST-01a → ENG-02 → EST-02 → EST-03 → **3.3 "Comprar o que falta":** *(ADR 0024)* CMP-01 → CMP-03a → CMP-04 → CMP-02 → CMP-03b → **3.4 "Fechar e rastrear":** PRD-06a2 → PRD-06b → EST-04 → EST-01b → EST-05 → EST-06 (D). **O PO valida no fim do 3.1:** OS no Kanban, horas no Projeto 360 e a parcela "fabricação concluída" liberada sozinha.

**Quebras:** EST-01 → 01a/01b · CMP-03 → 03a/03b · PRD-03 → 03a/03b · PRD-06 → 06a1/06a2/06b · CAD-04c → 04c1/04c2 (D9). **Re-estimadas:** PRD-01 (M → G), CMP-04 (M → G), PRD-04 (P → M). **Adiado:** o funcionamento sem rede da PRD-03b, depois do piloto (P-23). **CAD-04c2 movida para a Fase 6 (D9)**, antes da RH-02.

**ENG-01 [x] Templates de roteiro (M)** — 3.1, ordem 1 — [story](stories/ENG-01-templates-roteiro.md)
- Requisitos: R-ENG-1, R-ENG-2, R-PRP-1, R-PLN-1, R-SEC-5.
- CA: roteiros com etapas (centro, horas padrão, qualidade, exige aprovação, checklist) e campo "Letra" (D10); primeira etapa marcada "Começa sem BOM" (D12); produto único por roteiro (`routing_template_items`); seed do exemplo com a Expedição "Preparar e embalar para o romaneio" (D4); `engineering.delete` e seed patch `engineering-permissions` (D13); `StageIndicator` corrigido (D17 b).

**PRD-01 [x] Geração da OS de fabricação (G)** — 3.1, ordem 2 — re-estimada de M — [story](stories/PRD-01-geracao-os-fabricacao.md)
- Requisitos: R-PRD-1, R-PRJ-2, R-ENG-1, R-ENG-6, R-PRP-1, R-PRP-2, R-COM-3, R-COM-4, R-SEC-5.
- CA: `Equipment` gera OS sozinho, `Product` pelo botão, `Service` e contrato de implantação nunca (D14); "Gerar OS" em lote; mesma `ProductionOrder` da COM-06 com `CHECK` por tipo e deploy em duas etapas; cancelar OS iniciada com `production.approve`; dwg/dxf de 25 MB e leitura pelo operador por endpoint que confere a fila (D16); `OrderHeader`/`FactsBar` e ordem das abas.

**PRD-02 [x] Kanban da produção (M)** — 3.1, ordem 3 — [story](stories/PRD-02-kanban.md)
- Requisitos: R-PRD-2, R-COM-2, PRD §5.14, PRD §6, R-PRP-5, R-SEC-5.
- CA: colunas pela letra da etapa, sem arraste; "Concluir etapa" no menu do cartão com `production.approve` (D10); "Em risco" numa função só; coluna "Pronta para concluir" (D12); job diário "OS atrasada"; `ProductionHub` com `RequireModule` e permissão no `MapHub`, conexão fechada quando muda a permissão ou o security stamp, token fora dos logs; push depois do commit.

**CAD-04c1 [x] Funcionários: afastamentos e situação (P)** — 3.1, ordem 4 — quebra da CAD-04c (D9) — [story](stories/CAD-04c1-afastamentos-situacao.md)
- Requisitos: R-RH-3, R-SEC-5, R-SEC-10, PRD §6 (LGPD).
- CA: afastamentos com seis tipos; situação "Afastado" calculada na leitura ("Desligado" prevalece); `IEmployees.Status` para a PRD-03a; job diário publica início e fim do afastamento com data futura, uma vez; afastamentos na exportação e anonimização (ADR 0018).

**CAD-04c1b [x] Funcionários: editar e encerrar antes um afastamento (P)** — 3.1, depois da CAD-04c1 — decisão do PO de 22/10/2026 — [story](stories/CAD-04c1b-editar-encerrar-afastamento.md)
- Requisitos: R-RH-3, R-SEC-5, R-SEC-10, R-PRP-1, PRD §6 (LGPD).
- CA: editar o previsto ou o em curso com as validações do registro (datas, sobreposição, desligado, `xmin`); encerrar antes com a volta entre o início e o fim previsto, até hoje, situação recalculada na hora e `EmployeeLeaveEnded` uma vez só; cancelar (cancelamento lógico, com motivo) só o que não começou; rastro antes → depois na linha do tempo e na auditoria, sem tipo nem motivo em log e evento; `hr.view_health` (seed patch `hr-view-health`) para Doença e Acidente de trabalho, sem ela só "Afastado" e as datas.

**PRD-03a [x] App do operador: fila, apontamento e checklist (G)** — 3.1, ordem 5 — quebra da PRD-03 — [story](stories/PRD-03a-pwa-fila-apontamento.md)
- Requisitos: R-PRD-3, R-PRD-6, PRD §6 (Usabilidade), R-PRP-5, R-SEC-5.
- CA: fila com todas as etapas prontas, as do meu centro primeiro, e busca pelo número (D11); primeira etapa sem BOM (D12); pausa com motivos e aviso ao almoxarifado; "Finalizar etapa · {h} h apontadas"; supervisor aponta por funcionário sem sobreposição e com até 7 dias; quem apontou não corrige nem aprova, salvo sem outro aprovador elegível (`SoleOwnerRule`, marca e aviso ao Proprietário); kit "chão de fábrica"; DTO sem custo.

**PRD-04 [x] Custo de mão de obra e custo real do projeto (M)** — 3.1, ordem 6 — re-estimada de P; ADR 0025 — [story](stories/PRD-04-custo-mao-de-obra.md)
- Requisitos: R-PRD-4, R-RH-2, R-PRJ-5, R-SEC-5, PRD §6 (LGPD).
- CA: snapshot do custo-hora no fechamento; nenhuma pausa entra no custo; cria `commercial.project_costs` como razão de diferenças; troca o cálculo da COM-05 (realizado, "Comprometido" e projetado, D2) com teste de regressão sobre cópia do `konebras` (D17 a); recompõe os apontamentos já fechados com "Calculado na implantação" (D3); aba Custos da OS.

**PRD-05 [x] Qualidade e não conformidade (M)** — 3.1, ordem 7 — [story](stories/PRD-05-qualidade-nao-conformidade.md)
- Requisitos: R-PRD-6, R-COM-2, R-COM-3, R-COM-4, R-PRP-5, R-SEC-5, R-SEC-10.
- CA: ação `production.approve_quality`, usável por PIN, que só aprova ou reprova a qualidade (D6), com seed patch `production-quality` para a Supervisão; quem fez etapa da tentativa não aprova ("Autoinspeção" sem outro aprovador); NC com responsável padrão = quem reprovou; última etapa deixa a OS "Pronta para concluir", nunca `Completed`.

**PRD-06a1 [x] Conclusão da OS e fabricação concluída do projeto (P)** — 3.1, ordem 8 — quebra da PRD-06a (D1) — [story](stories/PRD-06a1-conclusao-os.md)
- Requisitos: R-PRD-7, R-PRJ-6, R-COM-4, R-PRP-2, R-PRP-7, R-SEC-5.
- CA: estado `ReadyToComplete`; concluir com `production.approve` e login completo; projeto "Fabricado" e `ProjectFabricated` liberando a parcela, sem estoque; registro manual de fabricação bloqueado quando o projeto tem OS; sem conclusão parcial; estorno `Completed → InProgress` e `Fabricated → InProgress`, recusado com a parcela recebida.

**PRD-03b [x] App do operador: aparelho registrado e PIN (M)** — 3.1, ordem 9 — ADR 0026 — [story](stories/PRD-03b-pwa-pin-aparelho.md)
- Requisitos: R-PRD-3, PRD §6 (Usabilidade, Segurança), R-SEC-1, R-SEC-3, R-SEC-7, R-SEC-5.
- CA: PIN de 6 dígitos só em aparelho registrado (segredo rotativo, 180 dias, revogado depois de 30 dias sem uso); sessão de 12 h com saída depois de 15 min sem toque; `amr=pin` e lista `[PinSessionAllowed]` com teste de arquitetura; perfil sensível apaga o PIN, exceto `production.approve_quality`; prazo absoluto de 30 dias também na sessão completa (D17 d). Sem rede: fora do escopo (P-23).

_MIG-01d (saldos iniciais de estoque) não entra aqui: cancelada pelo PO em 18/10/2026. O saldo inicial é digitado na EST-01a (`OpeningBalance`, ADR 0016)._

**EST-01a [x] Saldos, movimentos e custo médio (G)** — 3.2, ordem 10 — quebra da EST-01; ADR 0023 — [story](stories/EST-01a-saldos-movimentos-custo-medio.md)
- Requisitos: R-EST-4, R-EST-5, R-EST-6, R-EST-7, R-EST-2, R-EST-3, R-EST-8, R-COM-4, R-PRP-7, R-SEC-5.
- CA: posição agregada com `CHECK`s e trava item → local → lote; `PostAsync` exige transação; movimento imutável (trigger) e estorno por movimento inverso; numeração `MOV`; janela de implantação com "Concluir implantação do estoque"; entrada e saída manual acima de R$ 1.000,00 ou com desvio acima de 20% aprovadas por outra pessoa (D7); `SoleOwnerRule`; `CostByOrderAsync`.

**ENG-02 [x] BOM da OS (M)** — 3.2, ordem 11 — [story](stories/ENG-02-bom-da-os.md)
- Requisitos: R-ENG-3, R-ENG-4, R-ENG-5, R-EST-3, R-PRP-2, R-PRP-3, R-SEC-5.
- CA: BOM por unidade com a necessidade da OS; liberar com `engineering.approve` (seed patch `engineering-release-bom`, D13); revisão com `Superseded`; liga o bloqueio da D12 no início de etapa (PRD-03a) e na "Concluir etapa" (PRD-02) com 409 `bom_not_released`; filtro "OS que vão parar sem BOM"; `IBoms.ReleasedForOrderAsync`.

**EST-02 [x] Reservas e disponível (M)** — 3.2, ordem 12 — [story](stories/EST-02-reservas-disponivel.md)
- Requisitos: R-EST-4, R-ENG-4, R-ENG-5, R-EST-5, R-CMP-1, R-PRP-5, R-SEC-5.
- CA: reserva na posição agregada, reconciliada a partir da fonte (BOM vigente e situação da OS; alvo 0 para OS cancelada ou concluída); `StockShortageChanged` só como aviso; material que chega completa as faltas; recomposição das BOMs já liberadas (D3); `ReleaseForOrderAsync` síncrono para a conclusão.

**EST-03 [x] Requisição de material para a OS e devolução (M)** — 3.2, ordem 13 — [story](stories/EST-03-requisicao-material-os.md)
- Requisitos: R-PRD-5, R-EST-4, R-EST-6, R-EST-8, R-PRJ-5, R-PRJ-4, R-PRP-7, R-SEC-5.
- CA: baixa síncrona pelo motor com lote sugerido; numeração `REQ`; consumo acima da BOM acima de R$ 1.000,00 aprovado por outra pessoa; "Pedir material" no `/fab` (API e botão desta story), que nunca baixa; custo na razão `project_costs`; devolução pelo custo da baixa original; recomposição das saídas com projeto (D3).

**CMP-01 [x] Solicitação de compra (M)** — 3.3, ordem 14 — [story](stories/CMP-01-solicitacao-compra.md)
- Requisitos: R-CMP-1, R-CMP-6, R-COM-2, R-COM-4, R-PRP-2, R-PRP-4, R-PRP-5, R-SEC-5.
- CA: manual ou pela falta da BOM, recomposta a partir de `OpenShortagesAsync` (ADR 0023 §6); job do mínimo descontando o que já está em compra (saldo a receber pelo `OpenQuantityByItemAsync` da CMP-03a); prazo de 15 dias; Serviço recusado; `purchasing.receive` e seed patch `purchasing-permissions` (Almoxarifado só `view` + `receive`, D8); job e consumidores conferem o módulo liberado.

**CMP-03a [x] Pedido de compra: criação, aprovação por alçada e CP previsto (G)** — 3.3, ordem 15 — quebra da CMP-03; ADR 0024 — [story](stories/CMP-03a-pedido-compra-alcada-cp.md)
- Requisitos: R-CMP-3, R-CMP-4, R-CMP-6, R-FIN-4, R-FIN-5, R-FIN-10, R-COM-2, R-COM-4, R-PRP-1, R-PRP-7, R-SEC-5.
- CA: pedido manual, da SC ou pela API com `rfqId` (para a CMP-02); alçada pelo `IApprovalRouting` com valor de referência contra fracionamento e `SoleOwnerRule`; `finance.approve` sem `purchasing.approve` recebe 403; aprovação gera os títulos `Planned` por parcela na mesma transação; "Comprometido" pela D2; aviso "1 cotação"; `IPurchaseOrders.OpenQuantityByItemAsync` (saldo a receber por item).

**CMP-04 [x] Recebimento manual contra o pedido (G)** — 3.3, ordem 16 — re-estimada de M — [story](stories/CMP-04-recebimento-manual.md)
- Requisitos: R-CMP-5, R-EST-6, R-EST-7, R-EST-8, R-FIN-4, R-COM-4, R-PRP-2, R-PRP-7, R-SEC-5.
- CA: registro com `purchasing.receive`, por quem não pediu nem aprovou (D8); entrada com custo rateado (P-16); cada recebimento gera os próprios títulos em aberto (`CreateOpenInstallmentsAsync`) e replaneja os previstos para o saldo; Σ recebido ≤ aprovado + tolerância; estorno cancela os títulos do recebimento (409 se em OP).

**CMP-02 [x] Cotação (M)** — 3.3, ordem 17 — [story](stories/CMP-02-cotacao.md)
- Requisitos: R-CMP-2, R-CMP-6, R-COM-4, R-PRP-1, R-PRP-3, R-SEC-5.
- CA: comparativo com rádio por linha e tag "Sugerido"; IPI % por fornecedor; quem lançou cada resposta; anexo da proposta obrigatório acima de R$ 5.000,00 (D8); "Gerar pedidos de compra" pela API da CMP-03a e "Enviar todos para aprovação".

**CMP-03b [x] PDF e envio do pedido de compra ao fornecedor (P)** — 3.3, ordem 18 — quebra da CMP-03 — [story](stories/CMP-03b-pdf-envio-pedido.md)
- Requisitos: R-CMP-3, R-COM-1, R-COM-3, R-PRP-2, R-SEC-5.
- CA: PDF pelo `IPdfRenderer` sem custo nem projeto; envio pela fila depois do `Clean`; confirmação de destinatário fora dos contatos do fornecedor; mensagem escapada, sem links; CR/LF recusado; pedido a `Sent`.

**PRD-06a2 [x] Produto acabado: entrada no estoque, séries e lotes consumidos (M)** — 3.4, ordem 19 — quebra da PRD-06a (D1) — [story](stories/PRD-06a2-produto-acabado.md)
- Requisitos: R-PRD-7, R-EST-8, R-EST-7, R-COM-4, R-PRP-2, R-PRP-7, R-SEC-5.
- CA: na transação da conclusão, entrada `Production` pelo custo da OS (fontes síncronas, ADR 0025 §2), séries `{código}-{AAAA}-{seq}` (D15), lotes consumidos em `inventory.serial_components` e reservas liberadas; produto obrigatório; OS concluídas antes ficam sem entrada no estoque, documentado; estorno reverte a entrada e as séries não expedidas.

**PRD-06b [x] Expedição: romaneio e saída do produto acabado (M)** — 3.4, ordem 20 — [story](stories/PRD-06b-expedicao-romaneio.md)
- Requisitos: R-PRD-8, R-EST-6, R-EST-8, R-COM-3, R-COM-4, R-PRP-2, R-PRP-7, R-SEC-5.
- CA: o romaneio confirmado baixa de forma síncrona, com 409 `insufficient_stock` sem gravar nada (D4); na Fase 5 a NF-e referencia o romaneio; numeração `ROM`; estoque geral confirmado por outra pessoa com `inventory.approve` (`SoleOwnerRule`); estorno síncrono; série em dois romaneios recusada.

**EST-04 [x] Lote, série e rastreabilidade (M)** — 3.4, ordem 21 — [story](stories/EST-04-lote-serie-rastreabilidade.md)
- Requisitos: R-EST-8, R-PRD-7, R-PRJ-4, R-SEC-5, PRD §6 (Desempenho, LGPD).
- CA: série → OS, projeto, cliente, romaneio e lotes (a série herda os lotes da OS inteira); lote → OS, séries e clientes; cliente PF por iniciais para quem não tem `parties.view` (tela, DTO e CSV); OS concluída antes da PRD-06a2 aparece "Sem série"; lote em 200 OS em menos de 1 s.

**EST-01b [x] Ajuste de estoque com motivo e aprovação (M)** — 3.4, ordem 22 — quebra da EST-01 — [story](stories/EST-01b-ajuste-estoque-aprovacao.md)
- Requisitos: R-EST-6, R-EST-5, R-EST-7, R-COM-2, R-PRP-5, R-PRP-7, R-SEC-5, R-SEC-10.
- CA: numeração `AJ`; um modo por ajuste; todo ajuste aprovado por outra pessoa com `inventory.approve`, que decide sem editar (`SoleOwnerRule`); saldo abaixo do reservado recusado; modo Delta de origem `InventoryCount` para a EST-05; ponto de bloqueio do local (`ILocationCountLock`): com contagem aberta, lançar, aprovar e estornar recebem 409; seed patch `inventory-adjust-warehouse`.

**EST-05 [x] Inventário (contagem por local) (M)** — 3.4, ordem 23 — [story](stories/EST-05-inventario.md)
- Requisitos: R-EST-9, R-EST-6, R-EST-5, R-PRP-7, R-SEC-5.
- CA: numeração `INV`; contagem cega também no celular (kit chão de fábrica), sem custo no DTO do contador; recontador diferente do primeiro, conferido no servidor; ajuste Delta pela EST-01b sobre o saldo da aprovação; ajuste e estorno manual bloqueados no local durante a contagem (liga o bloqueio da EST-01b); contagem abaixo do reservado reduz primeiro as reservas das OS com a BOM liberada mais recentemente, gera a falta e avisa quem tem `inventory.approve` (PO, 23/10/2026).

**EST-06 [x] Capacidade de produzir (P)** — D, desejável; pode ir à Fase 4 — 3.4, ordem 24 — [story](stories/EST-06-capacidade-de-produzir.md)
- Requisitos: R-EST-10, R-PRP-2, R-CMP-1.
- CA: para uma BOM, quantas unidades o disponível permite, o item que limita e a falta; linha informativa "Com os pedidos em aberto: {n}" só com `purchasing.view` (pelo `OpenQuantityByItemAsync`), sem mudar o total; atalho para a solicitação preenchida, sem gravar sem confirmação.

_CAD-04c2 (dependentes, banco/Pix, adicionais, vale-transporte e documentos, M, `Ready`) movida para a Fase 6 (D9), antes da RH-02 — [story](stories/CAD-04c2-funcionarios-complemento.md)._

---

## Fase 4 — Planejamento, painéis e visão do dono

Stories detalhadas em [`docs/stories/`](stories/README.md#fase-4--planejamento-painéis-e-visão-do-dono), revistas em 21/10/2026 depois das decisões do PO sobre a revisão pré-Fases 4 a 8 (`docs/revisoes/2026-10-21-revisao-pre-fases4-8.md`): **todas `Ready`** (10/10 na revalidação do @po). **Decisão do PO (D1 mudada):** as Fases 4 a 8 inteiras vêm antes do go-live, e as GOL-01a/01b formam o [marco final "Go-live"](#marco-final--go-live). ADRs 0025 (adendo), 0028, 0029, 0030 e 0033.

**Ordem de execução:** **4.1 "O dinheiro do jeito que ele vai acontecer":** FIN-07 → DSH-02 → FIN-08 → **4.2 "O painel do dono, parte do dinheiro":** DSH-04 → DSH-01a → **4.3 "Datas que a fábrica cumpre":** PLN-01a → PLN-01b → PLN-02 → PLN-04 → PLN-03 → **4.4 "A fábrica na parede":** PNL-01a → PNL-01b → DSH-03 → **4.5 "A visão completa do dono":** DSH-01b → PLN-05 (D).

**Quebras:** PLN-01 → 01a/01b · PNL-01 → 01a/01b · DSH-01 → 01a/01b. **Re-estimadas (M → G):** FIN-08, DSH-02, DSH-01b. O "Resultado gerencial por projeto" saiu da FIN-08 para a DSH-01b.

**FIN-07 [x] Projeção de caixa ajustada pelo histórico do cliente (M)** — 4.1, ordem 1 — `Done` — [story](stories/FIN-07-projecao-ajustada.md)
- Requisitos: R-FIN-11, R-FIN-10, R-TER-4, R-PRP-5, PRD §5.14 (Caixa), PRD §6 (Desempenho).
- CA: recebível deslocado pelo atraso médio do cliente (sem histórico, a média do tenant), em dias corridos; ponderado pela inadimplência (vencido há mais de 30 dias ÷ faturado em 12 meses) acima do limite de 20%; vencido em aberto em max(hoje, vencimento + atraso médio); base × ajustado com o menor saldo de cada um; `ICashForecast` igual à tela; `ChartFrame` e a troca do `--chart-3`; 50 mil títulos em menos de 2 s.

**DSH-02 [x] Orçado × realizado e margem, por projeto e consolidado (G)** — 4.1, ordem 2 — re-estimada de M — [story](stories/DSH-02-orcado-realizado-margem.md)
- Requisitos: R-PRJ-5, PRD §5.14 (Margem), PRD §1.1 e §1.2, R-PRP-5, PRD §6.
- CA: um cálculo só (`IProjectMargins`) para o Projeto 360, o relatório e o painel; comprometido de material por saldo com fonte única nos títulos (ADR 0025 adendo); imposto realizado só pela nota (`InvoiceTax`/`InvoiceTaxReversal`), até lá o orçado; custo da NC informativo; margem do consolidado ponderada pela receita; `Kpi`, `DashboardCard` e `ColumnChart`; tudo só com `projects.view_cost`; 5 mil projetos e 200 mil custos em menos de 1 s.

**FIN-08 [x] DRE gerencial mensal (G)** — 4.1, ordem 3 — re-estimada de M — `Done` (parâmetros da contadora pré-configurados, a confirmar) — [story](stories/FIN-08-dre-gerencial.md)
- Requisitos: R-FIN-13, R-FIN-1, R-PRP-5, PRD §5.14 (Faturamento), PRD §6.
- CA: DRE pelos grupos do plano de contas; receita pela data da nota (antes do go-live, `issue_date` do título com o rótulo "provisório"; sinal como adiantamento); compra para estoque na 2.1 pela data do documento; juros, multa e desconto em contas pré-configuradas "a confirmar"; sinal no rótulo e "Δ mês anterior"; `TreeTable` com drill-down por célula (salário com nome só com `hr.view_sensitive`); aviso "Mudou desde a última consulta"; `IRevenueSummary`; 24 meses em menos de 2 s.

**DSH-04 [x] Minha pauta (M)** — 4.2, ordem 4 — `Done` — [story](stories/DSH-04-minha-pauta.md)
- Requisitos: R-PRP-4, R-PRP-5, R-COM-2, PRD §5.14 (Pendências do dono), PRD §6.
- CA: detectores por módulo (`IAgendaSource`), cada um com a sua permissão; ordem pelo que destrava outra pessoa ou dinheiro, depois o vencimento; pauta no Início (página inicial de todos), sem item no dock; item some quando resolvido; resposta parcial se uma fonte falhar; menos de 1 s.

**DSH-01a [x] Painel do proprietário: módulo Dashboard e cards de caixa, faturamento, inadimplência, comercial e decisões (G)** — 4.2, ordem 5 — `Done` (caixa ajustado, faturamento e pauta por portas a ligar com FIN-07, FIN-08 e DSH-04) — [story](stories/DSH-01a-painel-dono-financeiro-comercial.md)
- Requisitos: PRD §5.14, R-FIN-10, R-FIN-11, R-FIN-12, R-FIN-13, R-COML-9, R-PRP-4, R-PRP-5, PRD §6.
- CA: módulo `Dashboard` só de composição (ADR 0028); cards de saldo, caixa 30/60/90 base × ajustado, faturamento × meta ("provisório" antes das notas), vencido, comercial e pendências, cada um pela permissão do dono; metas mensais por ano com `settings.edit`; cache de 60 s por usuário e versão de permissão com geração por tenant e "Atualizar"; Proprietário com `dashboard.view` em `/app/painel`; `IBusinessCalendar`; painel em menos de 2 s.

**PLN-01a [x] Motor de agendamento finito (G)** — 4.3, ordem 6 — `Done` — [story](stories/PLN-01a-motor-agendamento.md)
- Requisitos: R-PLN-3, R-PLN-1, R-SEC-5, PRD §6 (Desempenho).
- CA: algoritmo do `04-fluxos` §3.4: fila de projetos pela data prometida e depois a assinatura, etapa em andamento primeiro com mínimo de 10% do padrão, etapa seguinte no dia útil seguinte, retrabalho com as horas padrão; datas só nas tabelas do plano (`schedule_runs`, `schedule_allocations`, `schedule_step_forecasts`, ADR 0029), um escritor, fora da auditoria; cenário fixo batendo as datas; 50 OS em menos de 2 s.

**PLN-01b [x] Recálculo por evento, data prevista do projeto e risco de atraso (M)** — 4.3, ordem 7 — `Done` — [story](stories/PLN-01b-recalculo-previsao-risco.md)
- Requisitos: R-PLN-3, R-PLN-4, R-COM-2, R-PRP-5, PRD §1.2, PRD §6.
- CA: o plano se refaz a cada evento, com pedidos agrupados (1 rodando, 1 pendente), em até 10 s; data prevista do projeto em `commercial.project_forecasts` = fim da fabricação + prazo de instalação (5 dias úteis, parâmetro); `ProjectForecastChanged` com `computedAt`; prevista > prometida avisa o responsável e `production.approve`, sem tolerância.

**PLN-02 [x] Fila de prioridade dos projetos (M)** — 4.3, ordem 8 — `Done` — [story](stories/PLN-02-fila-prioridade.md)
- Requisitos: R-PLN-2, R-PLN-3, R-PLN-4, R-PRP-2, R-SEC-5.
- CA: fila de projetos no Production (`production.planning_queue`, ADR 0029), reordenada com `production.edit`, auditada; projeto novo pela data prometida; prévia "antes → depois" sem gravar; salvar com versão (409) e recálculo; `commercial.projects.priority` sem uso, sem apagar.

**PLN-04 [x] Ocupação da fábrica por semana e centro (M)** — 4.3, ordem 9 — `Done` — [story](stories/PLN-04-ocupacao-fabrica.md)
- Requisitos: R-PLN-6, R-PLN-1, PRD §5.14 (Produção), PRD §6.
- CA: horas comprometidas ÷ capacidade por semana e centro, até 100% no plano finito com o quadro "Depois de"; "Acima da capacidade" só quando a capacidade cai depois do plano; faixas < 60% "Folga" e ≥ 95% "Lotado"; `ColumnChart` com tabela equivalente; `IFactoryLoad`; menos de 1 s.

**PLN-03 [x] Cronograma (Gantt) por projeto e por centro de trabalho (G)** — 4.3, ordem 10 — `Done` — [story](stories/PLN-03-gantt.md)
- Requisitos: R-PLN-4, R-PLN-3, R-PRP-5, PRD §5.14 (Entregas), PRD §6.
- CA: Gantt próprio em SVG (ADR 0033) por projeto e por centro; OS de instalação como barra só de leitura; escala dia/semana/mês; teclado e tabela equivalente; 300 OS em menos de 1,5 s.

**PNL-01a [x] Tokens de tela, sessão de quiosque e tempo real da TV (G)** — 4.4, ordem 11 — `Done` — [story](stories/PNL-01a-tokens-tela-sessao-quiosque.md)
- Requisitos: R-SEC-6, PRD §2, PRD §5.14 (Painel de produção), PRD §6 (Segurança), R-SEC-5.
- CA: token de 256 bits só como hash; `/tv#token` trocado por cookie `__Host-bq_kiosk` (ADR 0030), sessão de 30 dias sem uso e 180 absolutos; `kiosk.delete` e criar com `production.view`; principal de quiosque só em GET do painel; revogação em menos de 1 min; kit TV e prévia no backoffice; sem cache no service worker.

**PNL-01b [x] Visões do painel da TV (M)** — 4.4, ordem 12 — `Done` — [story](stories/PNL-01b-visoes-painel-tv.md)
- Requisitos: PRD §5.14 (Painel de produção), R-PRD-2, R-PLN-4, PRD §6.
- CA: quadro por etapa e fila com previsão × prometido, com 32/28/48 px, até 3 cartões por coluna; operador pelo primeiro nome e inicial; cliente nunca aparece, só o nome curto do projeto; as 3 visões, pulando "Atrasos" vazia; atualização em menos de 2 s após o apontamento.

**DSH-03 [x] Painel do supervisor (M)** — 4.4, ordem 13 — `Done` — [story](stories/DSH-03-painel-supervisor.md)
- Requisitos: PRD §5.14 (Painel do supervisor), R-PRD-2, R-PRD-6, R-PLN-6, R-EST-4, R-CMP-1, R-PRP-4, R-PRP-5, PRD §6.
- CA: blocos Quadro, Capacidade, Qualidade (`production.approve_quality`), Faltas nos próximos 5 dias úteis (situação da compra só leitura, "Gerar solicitação" com `purchasing.create`) e Indicadores (horas paradas e taxa de NC); composição no `Dashboard`; menos de 1,5 s.

**DSH-01b [x] Painel do proprietário: margem, carteira, produção, entregas e resultado gerencial por projeto (G)** — 4.5, ordem 14 — re-estimada de M — `Done` — [story](stories/DSH-01b-painel-dono-margem-producao.md)
- Requisitos: PRD §5.14, R-PRJ-5, R-PLN-4, R-PLN-6, R-PRP-5, PRD §6.
- CA: margem projetada (com custos reais) nos em andamento e realizada nos encerrados, com a orçada como contexto; carteira a produzir e a faturar (contratado − notas depois do go-live); produção e entregas; "Resultado gerencial por projeto" vindo da FIN-08, com a nota de que não fecha com o DRE mensal; números iguais às origens.

**PLN-05 [x] Simulação de prazo do orçamento (M)** — 4.5, ordem 15 — `Done` — [story](stories/PLN-05-simulacao-prazo-orcamento.md)
- Requisitos: R-PLN-5, R-COML-1, R-PRP-1, R-PRP-2.
- CA: projeto virtual pelas horas por centro do orçamento (etapas sem roteiro na ordem das linhas), simulado sem gravar; simular com `quotes.view`, só datas; "Usar este prazo" só preenche o formulário; rate limit por política nomeada; menos de 2 s.

---

## Fase 5 — Integrações fiscais e bancárias

Stories detalhadas em [`docs/stories/`](stories/README.md#fase-5--integrações-fiscais-e-bancárias), revistas em 21/10/2026: **todas `Ready`** (11 com pré-condição externa explícita: conta Inter, lacunas do EmissorFiscal, e-CNPJ A1 e conteúdo da contadora pré-configurado em Configurações). O go-live saiu desta fase e foi para o [marco final](#marco-final--go-live). SEFAZ e Inter em produção só na GOL-01b; homologação SEFAZ e sandbox no tenant `demo`. ADRs 0027, 0031, 0032 e 0042; adendos às 0003, 0007, 0008 e 0009. **Novo requisito do PO:** telas Configurações → Cobrança (BNK-01b, FIN-09), Integrações → Banco Inter (BNK-01a), Fiscal e Fiscal → Certificado digital (FIS-02a), pré-configuradas e editáveis, com o chip "A confirmar com a contadora".

**Ordem de execução:** **5.1:** FND-16 → trilha do banco **5.2:** BNK-01a → BNK-01b → BNK-02 → **5.3:** BNK-03a → BNK-03b; trilha fiscal (FIS-01 em paralelo à do banco) **5.1:** FIS-01 → **5.4:** FIS-02a → FIS-02b → FIS-03a → FIS-03b → **5.5:** FIS-04a → FIS-04b → FIS-05 → **5.6:** FIS-06 → FIN-09 (D).

**Quebras e novas:** FIS-02, FIS-03, FIS-04, BNK-01, BNK-03 em a/b · **nova:** FND-16. **Re-estimadas (M → G):** FIS-01, BNK-02, BNK-01a, FIS-02a.

**FND-16 [x] Recepção de webhooks: rota pública, validação, idempotência e processamento por fila (M)** — 5.1, ordem 1 — `Done` — [story](stories/FND-16-webhooks-de-entrada.md)
- Requisitos: R-FIN-7, R-FIS-3, PRD §6 Segurança e Observabilidade, R-SEC-5.
- CA: rota `/webhooks/{provider}/{tenantKey}` no host da plataforma, fora da allowlist e do middleware de tenant por host (ADR 0031); HMAC com timestamp ou token `?t=` (só hash), resposta uniforme; evento e outbox na mesma transação; deduplicação pelo id e pelo SHA-256 do corpo; GET de verificação só para o provedor que o declara (Meta); corpo 90 dias; rotação com 24 h de sobreposição; canário no `access_log` e no `error_log`; dois tenants.

**BNK-01a [x] Banco Inter: Configurações → Integrações → Banco Inter, credenciais por conta, mTLS em memória, token OAuth2 e rotação (G)** — 5.2, ordem 2 — re-estimada de M — `Done` — [story](stories/BNK-01a-inter-configuracao-mtls.md)
- Requisitos: R-FIN-7, R-FIN-8, R-FIN-2, PRD §6 Segurança, R-SEC-5.
- CA: Configurações → Integrações → Banco Inter por conta, com `settings.edit` e 2FA de novo; credenciais e certificado (`.crt`/`.key` ou `.pfx`) só de escrita, com canário; handler mTLS por conta em memória e saída só para o Inter (ADR 0032); recusa de credencial com escopo de pagamento; teste de conexão; produção só na GOL-01b; filtro comum `RequireRecentTwoFactor`, aplicado também a pagar e estornar a OP; `EnvironmentBanner`; alerta de vencimento ao Proprietário.

**BNK-01b [x] Bolepix a partir do título a receber: Configurações → Cobrança, emissão, PDF, linha digitável, Pix copia-e-cola, e-mail e cancelamento (G)** — 5.2, ordem 3 — `Done` — [story](stories/BNK-01b-bolepix-emissao-cancelamento.md)
- Requisitos: R-FIN-7, R-FIN-3, R-COM-1, R-COM-3, R-PRP-7.
- CA: Configurações → Cobrança pré-configurada (multa 2%, juros 1% a.m., desconto 0, envio automático, 200 e-mails/dia) com o `ToConfirmChip`; boleto pelo saldo do título, assíncrono, com "seu número" opaco; desconto, multa e juros acima do limite da D8 com `finance.approve`; um boleto ativo por título; cancelamento; `ConfirmDialog` com impacto em lista; fluxo completo no sandbox.

**BNK-02 [x] Webhook de pagamento do Inter: reconsulta, baixa automática do título, transação e conferência diária (G)** — 5.2, ordem 4 — re-estimada de M — `Done` (confirmações no sandbox do Inter: pré-condição externa) — [story](stories/BNK-02-webhook-pagamento-baixa.md)
- Requisitos: R-FIN-7, R-FIN-3, R-FIN-2, R-TER-4.
- CA: webhook com token na URL que só dispara reconsulta por mTLS; baixa uma vez só; pagamento com diferença vai para conferência humana; estorno de baixa e do pagamento da OP com `finance.approve` (P-20); conferência diária; resumo por hora acima de 5 avisos.

**BNK-03a [x] Extrato do banco: importação pela API do Inter e por arquivo OFX (M)** — 5.3, ordem 5 — `Done` — [story](stories/BNK-03a-extrato-api-ofx.md)
- Requisitos: R-FIN-8, R-FIN-2, R-FIN-10.
- CA: importação às 06:30 e "Buscar agora" sem duplicar; OFX bloqueado em conta com API (contingência por conta com `finance.approve`), parser sem DTD, hash e FITID únicos, linhas "não verificadas pelo banco"; contraparte mascarada para `finance.view`; aviso ao Proprietário a cada importação.

**BNK-03b [x] Conciliação bancária: sugestão de par, conciliação manual, lançamento a partir do extrato e fechamento do período (G)** — 5.3, ordem 6 — `Done` — [story](stories/BNK-03b-conciliacao-bancaria.md)
- Requisitos: R-FIN-8, R-FIN-5, R-FIN-3, R-PRP-6, R-PRP-7.
- CA: sugestão por valor, data (janela de 3 dias) e documento; uma linha por par e as seções "Sem par no banco" e "No sistema, não no banco"; quem confirma não é quem importou; lançamento sem OP com `finance.pay`, teto e 2FA de novo; fechamento por período com `finance.approve`.

**FIS-01 [x] Integração com o EmissorFiscal (ADR 0027) e adaptador `IFiscalEmitter` (G)** — 5.1, ordem 7 — re-estimada de M — `Done` (suíte `emissor-homolog` no `demo`: pré-condição externa) — [story](stories/FIS-01-emissorfiscal-adr-adaptador.md)
- Requisitos: R-FIS-1, R-FIS-8, R-FIS-6, R-FIS-7, PRD §6 Segurança, R-SEC-5.
- CA: ADR 0027 aceita; `IFiscalEmitter` sem DTO do EmissorFiscal e fake para os testes; `nfe-{invoiceId}-{tentativa}` com o hash do payload; chave por tenant sem escopo `admin`; webhook HMAC que só dispara reconsulta; job de pendentes; rede `bqe-fiscal`; lacunas do Emissor (P-27) como pré-condição externa.

**FIS-02a [x] Configurações → Fiscal e Certificado digital: parâmetros pré-configurados "a confirmar", A1 direto ao Emissor, permissões do módulo `fiscal` (G)** — 5.4, ordem 8 — re-estimada de M — `Done` (validação real no `demo` e conteúdo da contadora: pré-condição externa) — [story](stories/FIS-02a-configuracao-fiscal-tenant.md)
- Requisitos: R-FIS-2, R-COM-2, R-SEC-10.
- CA: Configurações → Fiscal pré-configurada (Lucro Presumido, série exclusiva, CFOP/CST e alíquotas por cenário, tributos no custo, NFS-e, IBS/CBS, prazos) com "A confirmar com a contadora" e "Marcar como conferido"; Configurações → Fiscal → Certificado digital com o A1 direto ao cofre do EmissorFiscal, `settings.edit` e 2FA de novo; `fiscal.approve` (reservada) e `fiscal.import_incoming` no catálogo, seed `fiscal-permissions`; produção só com os campos críticos conferidos; alerta de vencimento 30/15/7/1 dias.

**FIS-02b [x] Regras fiscais por operação e cálculo dos tributos da nota (G)** — 5.4, ordem 9 — `Done` (conferência da contadora, casos de referência dela e frequência do DIFAL: pré-condição externa) — [story](stories/FIS-02b-regras-fiscais-calculo.md)
- Requisitos: R-FIS-4, R-FIS-3, R-FIS-8, R-PRJ-5.
- CA: regras por operação com versão e ativação por outra pessoa, nascidas do seed pré-configurado "a confirmar"; motor puro de ICMS, ST, IPI, PIS, COFINS e IBS/CBS batendo com os casos de referência; "Simular" em painel lateral; sem regra, sem nota; DIFAL bloqueado; tributos que entram no custo do projeto (ICMS, PIS, COFINS, ISS, IBS/CBS; IPI fora).

**FIS-03a [x] NF-e de saída: rascunho a partir do romaneio, emissão, autorização, rejeição, DANFE e XML ao cliente, impostos e receita pela nota (G)** — 5.4, ordem 10 — `Done` (homologação SEFAZ dos 3 cenários no `demo`, A1 real e conferência da contadora: pré-condição externa) — [story](stories/FIS-03a-nfe-saida-emissao.md)
- Requisitos: R-FIS-3, R-PRD-8, R-PRJ-5, R-FIS-4, R-COM-1, R-COM-3.
- CA: rascunho a partir do romaneio (a nota só referencia o romaneio, sem baixar estoque); venda mista pela D4 (equipamento em NF-e, instalação em NFS-e, parcela é só cobrança); saneamento pelos limites do esquema antes de reservar o número; emissão idempotente com reconciliação no Emissor; `InvoiceAuthorized` lança o imposto como `InvoiceTax`; imposto nunca digitado; os 3 cenários em homologação SEFAZ no `demo`.

**FIS-03b [x] NF-e de saída: cancelamento em uma etapa com `fiscal.approve`, carta de correção e inutilização de numeração (M)** — 5.4, ordem 11 — `Done` (homologação SEFAZ dos eventos no `demo` e lacuna L-n do XML do evento: pré-condição externa) — [story](stories/FIS-03b-nfe-cancelamento-cce-inutilizacao.md)
- Requisitos: R-FIS-3, R-SEC-10, R-PRJ-5.
- CA: cancelamento em uma etapa com `fiscal.approve` e 2FA de novo, "Pedir cancelamento" para os demais, prazo de 24 h com contagem no `ConfirmDialog`; cancelar não mexe no estoque (`InvoiceTaxReversal` no custo); carta de correção com `fiscal.edit`; inutilização pelo filtro "A inutilizar"; DANFE de nota cancelada com marca.

**FIS-04a [x] NF-e de entrada por XML: importação segura, de-para dos itens e conferência contra o pedido (M)** — 5.5, ordem 12 — `Done` — [story](stories/FIS-04a-nfe-entrada-xml-importacao.md)
- Requisitos: R-FIS-5, R-CMP-5, R-PRP-3, R-EST-3.
- CA: XML sem DTD, XSD, um `infNFe` e uma assinatura com `Reference URI` igual ao `Id`, CNPJ do certificado igual ao do emitente, sem protocolo recusado; importação com `fiscal.import_incoming`; aviso "situação na SEFAZ não conferida"; chave duplicada recusada; de-para lembrado; nota sem pedido exige `purchasing.approve`.

**FIS-04b [x] Recebimento pela NF-e de entrada: estoque pelo custo da nota e títulos a pagar pelas duplicatas, na mesma transação (M)** — 5.5, ordem 13 — `Done` — [story](stories/FIS-04b-recebimento-pela-nota.md)
- Requisitos: R-CMP-5, R-EST-7, R-FIN-4, R-FIN-10.
- CA: recebimento da CMP-04 preenchido pela nota, chamada síncrona com `purchasing.receive`; duplicatas pelo `CreateOpenInstallmentsAsync` na transação do recebimento (ADR 0024); sem duplicatas, vale a condição do pedido; crédito de impostos pré-configurado "Nenhum" até a P-01; uma vez só.

**FIS-05 [x] NF-e de entrada por PDF (DANFE): chave, leitura assistida em worker isolado, "Digitar a nota" e conferência obrigatória (M)** — 5.5, ordem 14 — `Done` — [story](stories/FIS-05-nfe-entrada-pdf.md)
- Requisitos: R-FIS-6, R-PRP-3.
- CA: extração de texto num worker isolado (`network_mode: none`, memória limitada, kill no tempo limite); sem OCR: PDF sem texto oferece "Digitar a nota"; chave com DV; conferência de todo campo, incertos com texto e foco no primeiro; nota marcada "Lida do PDF" e substituível pelo XML.

**FIS-06 [x] NFS-e da instalação no aceite técnico, com o processo provisório pelo portal da prefeitura (M)** — 5.6, ordem 15 — `Done` (provider da NFS-e de Caçapava no Emissor, homologação da prefeitura e códigos da contadora: pré-condição externa) — [story](stories/FIS-06-nfse-instalacao.md)
- Requisitos: R-FIS-7, R-FIS-8, R-PRJ-3, R-PRJ-5.
- CA: NFS-e a partir do aceite técnico, com o código de serviço e o ISS de Configurações → Fiscal; vínculo à NF-e do equipamento; ISS no custo do projeto; até o provider de Caçapava no Emissor, processo provisório pelo portal da prefeitura com o registro manual.

**FIN-09 [x] Régua de cobrança por e-mail (M)** — D — 5.6, ordem 16 — `Done` (textos padrão a revisar pelo comercial e pelo jurídico; SMTP real: pré-condição externa) — [story](stories/FIN-09-regua-de-cobranca.md)
- Requisitos: R-FIN-9, R-COM-1, R-FIN-12.
- CA: seção "Régua de cobrança" em Configurações → Cobrança (passos −3, 0, +3, +10 dias); uma vez por passo; títulos de implantação fora; conferência antes de enfileirar e de novo no envio; texto editável literal e escapado, com placeholders de lista fixa; pausa por cliente e título.

---

## Fase 6 — RH e Patrimônio (fim do MVP)

Stories detalhadas em [`docs/stories/`](stories/README.md#fase-6--rh-e-patrimônio-fim-do-mvp), revistas em 21/10/2026: **todas `Ready`** (11 com pré-condição externa explícita). **A fase começa pela folha** (Marco 6.2), e o ponto (Marco 6.1) vem depois como **controle interno, sem ser registro oficial** (D15 e decisão do PO; o registro oficial é a P-26, Fase 9). Folha no financeiro pela opção do arquiteto (D14, ADR 0036). ADRs 0035 a 0038; adendos às 0003 e 0026.

**Ordem de execução:** **6.2 Folha lançada:** CAD-04c2 → RH-02a → RH-02c → RH-02b → RH-03 (D) → **6.1 Ponto:** RH-01a → RH-01b → RH-01c → **6.3 LGPD:** LGPD-01a → LGPD-01b. **6.4 Patrimônio** em paralelo: PAT-01a → PAT-01b → PAT-02 → PAT-03a → PAT-03b.

**Quebras:** RH-01 → 01a/01b/01c · RH-02 → 02a/02b/02c · LGPD-01 → 01a/01b · PAT-01 → 01a/01b · PAT-03 → 03a/03b. **Re-estimada (M → G):** RH-02c. Depreciação (R-PAT-6) continua na Fase 9.

**CAD-04c2 [x] Funcionários: dependentes, banco/Pix, adicionais, vale-transporte e documentos (M)** — 6.2, ordem 1 — `Done` — [story](stories/CAD-04c2-funcionarios-complemento.md)
- Requisitos: R-RH-1, PRD §6, R-SEC-5, R-SEC-10.
- CA: dependentes, banco/Pix, adicionais, vale-transporte e documentos; trocar a conta de salário exige `hr.view_sensitive`, 2FA de novo e segunda confirmação quando titular ou Pix não batem com o CPF; aviso ao funcionário e ao Proprietário; quarentena de 30 dias com revisão por quem não fez a troca.

**RH-02a [x] Folha lançada: competência, rubricas, lançamento e importação dos valores da contadora (G)** — 6.2, ordem 2 — `Done` (pré-condição externa: conferência da contadora) — [story](stories/RH-02a-folha-lancada-rubricas.md)
- Requisitos: R-RH-5 (parte), R-RH-1, PRD §6 LGPD, R-SEC-5, R-SEC-10, R-PRP-1, R-PRP-3.
- CA: rubricas pré-cadastradas "a confirmar"; folha por competência e pelos 6 tipos, sem duplicar; uma guia por linha com órgão e vencimento padrão; horas lançadas ou importadas (sem depender do ponto); importação no layout padrão; Configurações → Parâmetros → RH; alerta de variação do líquido de 10%; valores só com `hr.view_sensitive`; nenhum cálculo legal.

**RH-02c [x] Folha lançada: fechamento, títulos a pagar de salários e encargos e folha prevista no fluxo de caixa (G)** — 6.2, ordem 3 — re-estimada de M — `Done (pré-condição externa: contadora)` — [story](stories/RH-02c-fechamento-folha-cp-caixa.md)
- Requisitos: R-RH-5 (parte), R-FIN-4, R-FIN-10, R-FIN-13, R-PRP-2, R-PRP-7, R-SEC-5.
- CA: fechamento síncrono com 2FA de novo chama o `IPayables` na transação (ADR 0036): um título por funcionário (`payee_type = Employee`) e um por guia; conta lida só no "Pagar" da OP com `SensitiveRead`; quarentena fora do pagamento automático; quem fecha não paga; vencimento no 5º dia útil; folha prevista de 3 meses (`PayrollForecast`), substituída pela real.

**RH-02b [x] Folha lançada: holerite em PDF, "Meus holerites" e aviso ao funcionário (M)** — 6.2, ordem 4 — `Done (pré-condição externa: usuários dos funcionários)` — [story](stories/RH-02b-holerite-pdf-envio.md)
- Requisitos: R-RH-5 (parte), R-COM-1, R-COM-3, PRD §6 LGPD, R-SEC-5, R-PRP-2.
- CA: holerite pelo `IPdfRenderer`, sem CPF completo (3+2) nem dados bancários; "Meus holerites" autenticado é o canal; "Avisar funcionários" por e-mail sem anexo, com "Visto em"; só com a folha fechada.

**RH-03 [x] Exportação do RH para a contadora (layout padrão) (M)** — 6.2, ordem 5 — `Done (pré-condição externa: contadora)` — [story](stories/RH-03-exportacao-contadora.md)
- Requisitos: R-RH-8, P-06, PRD §6 LGPD, R-SEC-5, R-PRP-3.
- CA: pacote CSV no layout padrão `v1` documentado; minimização; baixado com `hr.view_sensitive`, sem guardar o arquivo; `SensitiveRead`; teste golden do layout.

**RH-01a [x] Ponto: marcação pelo app (Meu ponto), geolocalização opcional e consulta das marcações (M)** — 6.1, ordem 6 — `Done (pré-condição externa: usuários dos funcionários e tablets)` — [story](stories/RH-01a-marcacao-ponto.md)
- Requisitos: R-RH-4 (parte), PRD §6 (LGPD, Usabilidade), R-SEC-5, R-PRP-1, R-PRP-2.
- CA: "Meu ponto" no tablet e no celular em `/api/v1/me/hr/*` (ADR 0035), com a faixa "Controle interno de jornada" (não substitui o registro legal); marcar no tablet encerra a sessão por PIN; geolocalização desligada por padrão, com ciência registrada; intervalo mínimo de 1 min; sem marcação offline; marcação nunca editada nem apagada.

**RH-01b [x] Ponto: lançamento manual, pedido de ajuste, abono de ausência e aprovação (M)** — 6.1, ordem 7 — `Done` — [story](stories/RH-01b-ajustes-ponto-aprovacao.md)
- Requisitos: R-RH-4 (parte), PRD §6 LGPD, R-SEC-5, R-COM-2, R-COM-3, R-PRP-2, R-PRP-5, R-PRP-6 (D).
- CA: lançamento do RH e pedido do funcionário como ajuste `Pending`, ambos com aprovação; lista única de ausências com os afastamentos; atestado só com `hr.view_health`; quem pede não aprova (Proprietário único com a marca); período fechado bloqueia.
- **`hr.view_health` (decisão do PO de 22/10/2026):** a RH-01b usa a ação `hr.view_health` já entregue pela CAD-04c1b (catálogo e seed patch `hr-view-health` no grupo RH); não cria ação nem seed patch novo.

**RH-01c [x] Ponto: espelho mensal, banco de horas simples e fechamento do período (G)** — 6.1, ordem 8 — `Done` (pré-condição externa: conferência da contadora e do jurídico) — [story](stories/RH-01c-espelho-banco-horas-fechamento.md)
- Requisitos: R-RH-4 (parte), R-RH-5, R-COM-3, PRD §6 (Desempenho, LGPD), R-SEC-5, R-PRP-2, R-PRP-5.
- CA: espelho por dia pela jornada e pelo `IBusinessCalendar`; tolerância de 5/10 min, banco de horas só com acordo e apuração pelo mês civil, pré-configurados "a confirmar"; fecha quem tem `hr.edit`; "Li e confirmo" no Meu espelho; "Usar horas do espelho" na folha; PDF com a faixa de controle interno; 50 funcionários em menos de 1 s.

**LGPD-01a [x] Direitos do titular: registro do pedido, inventário do dado pessoal e exportação dos dados (JSON e PDF) (M)** — 6.3, ordem 9 — `Done (pré-condição externa: jurídico)` — [story](stories/LGPD-01a-pedido-titular-exportacao.md)
- Requisitos: PRD §6 LGPD, ADR 0018, R-SEC-5, R-COM-3.
- CA: pedido do titular em Configurações → Privacidade, só o Proprietário, prazo de 15 dias; identidade conferida antes de exportar; exportação JSON e PDF por `IPersonalDataProvider` em cada módulo, com o inventário da ADR 0037; dependentes mascarados; usuários do sistema como titulares; arquivo por 30 dias, download autenticado de uso único.

**LGPD-01b [x] Direitos do titular: anonimização e eliminação que preservam os documentos com movimento (M)** — 6.3, ordem 10 — `Done (pré-condição externa: contadora e jurídico)` — [story](stories/LGPD-01b-anonimizacao.md)
- Requisitos: PRD §6 LGPD, ADR 0018, R-SEC-5, R-PRP-7.
- CA: tabela de retenção pré-configurada e editável; prévia por módulo; anonimização irreversível com confirmação digitada e 2FA de novo, uma transação por módulo, retomável; preserva documentos com movimento e a auditoria; canário em todas as tabelas.

**PAT-01a [x] Patrimônio: cadastro de bens (M)** — 6.4, ordem 11 — `Done` (NF de entrada pelo `IIncomingInvoices` sem notas até a FIS-04a; "Imprimir etiqueta" com a PAT-01b) — [story](stories/PAT-01a-cadastro-bens.md)
- Requisitos: R-PAT-1, R-COM-3, R-COM-4, R-SEC-5, R-PRP-1, R-PRP-3.
- CA: permissões do `assets` por seed patch; bem com etiqueta `PAT-00001`, responsável, centro e local em `assets.sites`; valor de aquisição com `assets.edit`; foto sem EXIF/GPS; lista com 5 mil bens em menos de 1 s; excluir × baixar.

**PAT-01b [x] Patrimônio: etiquetas com QR code em lote e leitura pelo app (M)** — 6.4, ordem 12 — `Done` (teste manual com a impressora pendente, P-13; E2E no fechamento da feature) — [story](stories/PAT-01b-etiqueta-qr-leitura.md)
- Requisitos: R-PAT-2, R-PRP-6 (D), R-COM-3, R-SEC-5.
- CA: QR gerado no servidor só com a URL `/b/{etiqueta}`; PDF de etiqueta no tamanho do parâmetro (seed 50 × 25 mm) e em grade A4; leitura pelo `BarcodeDetector` e "Ler etiqueta" no `/fab`, depois do login, com `assets.view` conferido antes; `returnUrl` só relativo; 404 uniforme.

**PAT-02 [x] Patrimônio: movimentação de bens e baixa (P)** — 6.4, ordem 13 — `Done` (E2E no fechamento da feature) — [story](stories/PAT-02-movimentacao-bens.md)
- Requisitos: R-PAT-3, R-PRP-1, R-PRP-6 (D), R-SEC-5.
- CA: transferência de local, responsável e centro com histórico imutável; lote; baixa com motivo e reativação; venda do bem com "Lançar título a receber" pré-preenchido.

**PAT-03a [x] Patrimônio: planos de manutenção preventiva e OS de manutenção (M)** — 6.4, ordem 14 — `Done` (pré-condição externa: lista das máquinas com plano e horímetro da Konebras; E2E no fechamento da feature) — [story](stories/PAT-03a-planos-os-manutencao.md)
- Requisitos: R-PAT-4, R-COM-2, R-COM-3, R-COM-4, R-PRP-2, R-PRP-5, R-SEC-5.
- CA: plano por dias ou por horas (horímetro digitado), próximo vencimento a partir da conclusão; job com `tenantId` que avisa e abre a OS uma vez; OS de manutenção no Assets (ADR 0038), aberta com `assets.create`; baixa recusada com OS aberta.

**PAT-03b [x] Patrimônio: custo da manutenção, CP do prestador e redução da capacidade (M)** — 6.4, ordem 15 — `Done` (pré-condição externa: a contadora confere as contas e os centros da manutenção; a Konebras confere as horas paradas sugeridas; E2E no fechamento da feature) — [story](stories/PAT-03b-custo-cp-capacidade.md)
- Requisitos: R-PAT-4 (parte), R-PAT-5 (D), R-FIN-4, R-FIN-10, R-PRD-9 (D), R-PRP-7, R-SEC-5.
- CA: CP previsto do prestador (origem `Maintenance`) confirmado na conclusão; custo por bem e centro com `assets.edit`; contas pré-configuradas "a confirmar"; horas paradas por dia viram parada no `IWorkCenterCapacity` e recálculo do plano.

---

## Fase 7 — Folha calculada

Stories detalhadas em [`docs/stories/`](stories/README.md#fase-7--folha-calculada), revistas em 21/10/2026: **todas `Ready (pré-condição externa)`**. A fase entra antes do go-live (D1 mudada). Regras legais por vigência no banco, pré-cadastradas "a confirmar com a contadora"; o CI roda com dataset sintético (ADR 0039) e a conferência da contadora é pré-condição da virada; a calculada só substitui a lançada depois de 3 competências seguidas aceitas (FLH-06), operação que não segura o go-live. eSocial fica fora do produto (PRD §3.3).

**Ordem de execução:** **7.1:** FLH-01 → FLH-02a → FLH-02b → **7.2:** FLH-03 → FLH-04 → FLH-05 → **7.3:** FLH-06 (começa depois da FLH-02b, em paralelo ao 7.2). **Quebra:** FLH-02 → 02a/02b.

**FLH-01 [x] Folha calculada: tabelas legais por vigência (INSS, IRRF, salário-família e parâmetros) (M)** — 7.1, ordem 1 — `Done (pré-condição externa: contadora e tabelas oficiais)` — [story](stories/FLH-01-tabelas-legais-vigencia.md)
- Requisitos: R-RH-6, R-SEC-5.
- CA: INSS, IRRF, salário-família, salário mínimo, FGTS, VT e encargos por vigência, pré-cadastrados "a confirmar"; quem cadastra não confere; esquema por tipo versionado; arredondamento parametrizado; versão ativa imutável e retificação explícita.

**FLH-02a [x] Folha calculada: cálculo mensal (salário, adicionais, faltas, INSS, IRRF, FGTS, salário-família, VT) (G)** — 7.1, ordem 2 — `Done (pré-condição externa: contadora e conferência paralela)` — [story](stories/FLH-02a-calculo-mensal.md)
- Requisitos: R-RH-6, R-RH-5, R-FIN-10, PRD §6 LGPD, R-SEC-5, R-PRP-7.
- CA: salário proporcional, adicionais, faltas, salário-família (documentos entregues no dependente), VT, INSS, IRRF e FGTS pelo motor puro, centavo a centavo com o dataset sintético do CI; memória de cálculo e retrato das entradas (`calculator_version`); só simulação até a virada.

**FLH-02b [x] Folha calculada: horas extras, adicional noturno e DSR a partir do ponto (M)** — 7.1, ordem 3 — `Done (pré-condição externa: contadora e conferência paralela)` — [story](stories/FLH-02b-horas-extras-dsr.md)
- Requisitos: R-RH-6, R-RH-4, R-SEC-5.
- CA: extras por tipo de dia com percentuais parametrizados, banco de horas pago ou descontado por decisão do RH, adicional noturno opcional, DSR e perda do DSR por parâmetro.

**FLH-03 [x] Folha calculada: férias (períodos aquisitivos, programação, cálculo e recibo) (G)** — 7.2, ordem 4 — `Done (pré-condição externa: contadora e conferência paralela)` — [story](stories/FLH-03-ferias.md)
- Requisitos: R-RH-6, R-RH-4, R-RH-5, R-FIN-10, R-PRP-5, R-SEC-5.
- CA: períodos aquisitivos com alerta de vencimento; programação validada pelas regras parametrizadas; cálculo com 1/3, abono e médias; título antes do início; dias no espelho e no planejamento.

**FLH-04 [x] Folha calculada: 13º salário (1ª e 2ª parcelas) (M)** — 7.2, ordem 5 — `Done (pré-condição externa: contadora e conferência paralela)` — [story](stories/FLH-04-decimo-terceiro.md)
- Requisitos: R-RH-6, R-RH-5, R-FIN-10, R-SEC-5.
- CA: 1ª e 2ª parcelas com avos e médias pela regra da contadora, adiantamento das férias abatido, previsão no fluxo de caixa.

**FLH-05 [x] Folha calculada: rescisão (G)** — 7.2, ordem 6 — `Done (pré-condição externa: contadora, jurídico e conferência paralela)` — [story](stories/FLH-05-rescisao.md)
- Requisitos: R-RH-6, R-RH-3, R-RH-5, R-FIN-10, R-PRP-2, R-PRP-7, R-SEC-5.
- CA: simulação com custo total sem gravar; verbas pela matriz parametrizada por tipo de desligamento; multa do FGTS como encargo; termo de conferência; prazo de pagamento com aviso.

**FLH-06 [x] Folha calculada: conferência paralela com a contadora e virada (M)** — 7.3, ordem 7 — `Done (pré-condição externa: dataset da contadora e assinatura para a virada)` — [story](stories/FLH-06-conferencia-paralela.md)
- Requisitos: R-RH-6, `06` Riscos, R-SEC-5, R-PRP-2.
- CA: lançada × calculada por funcionário e rubrica; diferenças classificadas; aceite da competência; virada pelo Proprietário só depois de 3 competências seguidas aceitas, com volta possível.

---

## Fase 8 — Cliente e comunicação

Stories detalhadas em [`docs/stories/`](stories/README.md#fase-8--cliente-e-comunicação), revistas em 21/10/2026: **todas `Ready`** (POR-01a e WPP-01 com pré-condição externa: DNS do host do portal; parceiro do WhatsApp e modelos aprovados, P-29). Portal em host próprio (D16 pela opção da segurança, ADR 0040); WhatsApp pela API oficial por um parceiro (ADR 0041).

**Ordem de execução:** **8.1:** POR-01a → **8.2:** POR-01b → POR-01c → **8.3:** POR-02 → **8.4:** WPP-01. **Quebra:** POR-01 → 01a/01b/01c.

**POR-01a [ ] Portal do cliente: acesso separado do backoffice e isolamento por cliente (G)** — 8.1, ordem 1 — `Ready (pré-condição externa)` — [story](stories/POR-01a-acesso-portal-cliente.md)
- Requisitos: PRD §5.15, R-SEC-1, R-SEC-2, R-SEC-3, R-SEC-5, R-SEC-11, PRD §6.
- CA: portal em host próprio (ADR 0040) com chave, `aud`, claim e cookies próprios; token cruzado dá 401 nos dois sentidos; convite e recuperação com resposta uniforme e rate limit; 2FA opcional; refresh com detecção de reuso; um contato vê um cliente só; módulo `portal` no catálogo; IDOR testado em todos os endpoints; Kit Portal.

**POR-01b [ ] Portal do cliente: projetos, etapa, previsão de entrega e documentos (M)** — 8.2, ordem 2 — `Ready` — [story](stories/POR-01b-portal-projetos-documentos.md)
- Requisitos: PRD §5.15, R-PRJ-4 (parte pública), R-COM-3, R-SEC-5, PRD §6 LGPD.
- CA: projetos do cliente com o `StageIndicator` (`size="portal"`), etapa em linguagem simples, data prometida e "Nova previsão {data}" com o motivo; documentos só marcados em `portal.shared_documents` (NF-e por padrão); obra só com cidade e bairro; e-mail nos marcos, com opt-out.

**POR-01c [ ] Portal do cliente: parcelas e boletos (M)** — 8.2, ordem 3 — `Ready` — [story](stories/POR-01c-portal-parcelas-boletos.md)
- Requisitos: PRD §5.15, R-FIN-3, R-FIN-7, R-SEC-5, PRD §6 LGPD.
- CA: parcelas dos últimos 12 meses, previstas como "Após {marco}"; boleto com linha digitável, Pix e PDF; segunda via pelo cliente com limite, só do boleto mais recente, com a seção em Configurações → Cobrança; funciona sem o Inter ativo.

**POR-02 [ ] Portal do cliente: aceite online do orçamento (M)** — 8.3, ordem 4 — `Ready` — [story](stories/POR-02-aprovacao-online-orcamento.md)
- Requisitos: R-COML-10, R-COML-4, R-COML-3, R-COM-2, R-PRP-2, R-PRP-7, R-SEC-5.
- CA: revisão corrente com o PDF enviado (hash gravado no envio da COM-03); aceite com código por e-mail obrigatório, nome digitado, IP, user-agent e recibo com o hash; revisão nova invalida o aceite; decisões só de inclusão; só avisa o Comercial e pré-preenche a aprovação interna (ADR 0005 D5).

**WPP-01 [ ] Notificações por WhatsApp (cobrança e status do projeto) (G)** — 8.4, ordem 5 — `Ready (pré-condição externa)` — [story](stories/WPP-01-notificacoes-whatsapp.md)
- Requisitos: backlog WPP-01, R-FIN-9, PRD §3.2, PRD §6 (LGPD, Observabilidade), R-SEC-5.
- CA: Configurações → Integrações → WhatsApp (parceiro BSP, credenciais só de escrita, `settings.edit` + 2FA de novo); só modelos aprovados, com prévia; opt-in pelo próprio contato e queda na troca de número; mensagem só com o aviso e o link do portal; dias úteis das 8 h às 18 h; webhook com assinatura e GET de verificação; falhas reenviáveis.

---

## Marco final — Go-live

Últimas stories do planejamento (D1 mudada pelo PO em 21/10/2026; ADR 0034), [detalhe no README](stories/README.md#marco-final--go-live). A GOL-01a exige **Fases 0 a 7 concluídas** (decisão do PO de 02/11/2026: a Fase 8 não segura o Go) e o PR de reforço da D19; a contadora e o Inter **não seguram o Go** e entram no checklist "Antes da primeira operação fiscal e bancária", feito com o sistema no ar; o ambiente de produção é novo; restauração e rollback são ensaiados numa cópia, obrigatórios. Virada no início de um mês, fora do horário comercial, em data a definir pelo PO. Runbook: [docs/operacao/go-live.md](operacao/go-live.md).

**Ordem de execução:** GOL-01a → GOL-01b.

**Virada feita em 02/11/2026** (decisão do PO do mesmo dia): a homologação virou a produção, `app.konebras.com.br` serve o BemAqui e o Dolibarr foi desligado com backup testado. O ambiente de produção novo e o B2 passam para a fase 2. Registro em [go-live.md](operacao/go-live.md) §12; ADR 0034, adendo de 02/11/2026 à noite.

**GOL-01a [x] Go-live Konebras: critérios de entrada, ambiente de produção novo, runbook e ensaio completo da virada (G)** — Go-live, ordem 1 — re-estimada de M — `Done` (02/11/2026, com desvios: a homologação virou a produção; ambiente novo, recifração e B2 para a fase 2; ensaio numa cópia trocado pela virada no lugar com dumps e rollback guardado; data, métricas, treinamento e comunicados dispensados ou para depois) — [story](stories/GOL-01a-preparacao-ensaio-virada.md)
- Requisitos: PRD §7, §1.2, §6.
- CA: critérios de entrada com evidência e "Go" do PO: Fases 0 a 7 concluídas, EmissorFiscal publicado com as lacunas conferidas, A1 válido, contagem física, folha pela RH-02c, backup B2 do ambiente novo verificado há 7 dias; D6 informativa (fora do Go); checklist "Antes da primeira operação fiscal e bancária" (P-01, P-02, P-03, Configurações → Fiscal, NFS-e de Caçapava, Inter de produção e teste de conexão, marcas de produção, primeira NF-e e primeiro boleto com o PO); ambiente de produção novo (ADR 0034); restauração e rollback ensaiados numa cópia, obrigatórios; inventário de segredos; linha de base da métrica; a virada da folha calculada (FLH-06) não segura o go-live.

**GOL-01b [ ] Go-live Konebras: a virada, o corte do Dolibarr e a primeira semana (M)** — Go-live, ordem 2 — `InProgress` (virada feita em 02/11/2026; Dolibarr desligado com backup testado; faltam a primeira semana, o checklist "Antes da primeira operação fiscal e bancária", a cópia do Dolibarr fora da VPS e o DNS de `erp.`/`adm.`) — [story](stories/GOL-01b-virada-primeira-semana.md)
- Requisitos: PRD §7, §1.2, R-PLT-2, R-TER-5.
- CA: carga final; `DROP USER` e `DOLAPIKEY` regenerada; Dolibarr em `adm.` só leitura com allowlist; todas as famílias de refresh revogadas e security stamp de todos subido; fiscal e Inter em produção pelo checklist "Antes da primeira operação fiscal e bancária", depois da virada (o teste do Inter não adia mais a virada; WhatsApp fora com a Fase 8); primeira nota e primeiro boleto reais com o PO; aviso por e-mail aos clientes; primeira semana acompanhada; Dolibarr desligado depois do primeiro fechamento ou em até 3 meses, backup por 5 anos.

---

## Pós-go-live: documentos e exportação

Pedido do PO de 02/11/2026: todo documento gerado tem PDF para imprimir e as listas e etapas-chave exportam em PDF e Excel, com o financeiro primeiro. Base na [ADR 0045](adr/0045-pdf-e-exportacao.md) (modelo único de PDF, Excel no servidor com ClosedXML, contrato `GET …/export`, teto, máscara sem 2FA e auditoria). Ondas da auditoria de 02/11/2026: EXP-01 (base) → EXP-02 (financeiro) → EXP-03 (compras, romaneio e OS) → EXP-04 → EXP-05.

**EXP-01 [x] Base de PDF e exportação: modelo único, Excel com ClosedXML, contas a pagar e ordem de pagamento (M)** — Pós-go-live, ordem 1 — `Done` (02/11/2026) — [story](stories/EXP-01-base-pdf-exportacao.md)
- Requisitos: pedido do PO de 02/11/2026, PRD §6 (LGPD, auditoria), R-SEC-5, R-PRP-1, ADR 0022, ADR 0045.
- CA: `PdfDocumentFrame` (cabeçalho da empresa, título com número e data, marcas Rascunho/Simulação/Cancelado/Prévia em todas as páginas, rodapé "Emitido por … · Página x de y", cores do `PdfTheme`); `ITabularExporter` xlsx (ClosedXML: tipos, cabeçalho congelado, autofiltro, aba Filtros, anti-fórmula) e PDF de lista; `GET …/export?format=xlsx|pdf` com os filtros e a permissão da lista, teto 10.000/2.000 com 422 `export_too_large`, `{tela}-{AAAA-MM-DD}.{ext}`, máscara por coluna e `Exported` com filtros; `<DocumentActions>`, `<ExportMenu>` e `toolbar` do `DataTable`; pilotos: Contas a pagar e PDF da ordem de pagamento.

**EXP-02 [x] Onda 1: exportação do financeiro (extrato, conciliação, ordens, a receber, DRE, fluxo de caixa e inadimplência) e PDF do extrato, da conciliação e do DRE do período (G)** — Pós-go-live, ordem 2 — `Done` (03/11/2026) — [story](stories/EXP-02-exportacao-financeiro.md)
- Requisitos: pedido do PO de 02/11/2026, R-FIN-5, R-FIN-12, R-FIN-13, PRD §6 (LGPD, desempenho), R-SEC-5, ADR 0045.
- CA: `GET …/export?format=xlsx|pdf` com os mesmos filtros e a mesma `finance.view` em extrato da conta, extrato do banco, conciliação, ordens de pagamento, a receber, DRE, fluxo de caixa e inadimplência (cliente e projeto); PDFs próprios no frame: "Extrato da conta" (`…/statement/pdf`), "Relatório de conciliação" (`…/reconciliation/pdf`, "Prévia" com o período não fechado) e "DRE gerencial" (`/dre/pdf`, paisagem, Provisório e nota gerencial); linhas de saldo e de total iguais à tela; abas a mais (`ExportSheet`) na conciliação, no DRE (Avisos) e no fluxo (Destaques, A receber sem data); hierarquia do DRE com recuo, negrito e agrupamento; máscara do serviço da tela (contraparte, folha), sem 2FA; teto, auditoria e `no-store` da EXP-01; `<ExportMenu>` nas 9 abas com o estado vazio e ajuda "Imprimir e exportar".

**EXP-03 [x] Onda 1: PDF da cotação e do mapa comparativo, pedido de compra no template com prévia, "Baixar PDF" no orçamento, romaneio e ficha da OS de fabricação (M)** — Pós-go-live, ordem 3 — `Done` (03/11/2026) — [story](stories/EXP-03-pdf-compras-orcamento-os-fabricacao.md)

**EXP-04 [x] Onda 2: PDFs do comercial, da produção, das compras e do estoque, Excel das listas operacionais, holerite e boleto à mão (G)** — Pós-go-live, ordem 4 — `Done` (03/11/2026) — [story](stories/EXP-04-pdf-comercial-producao-estoque-listas.md)
- Requisitos: pedido do PO de 02/11/2026, R-PRJ-3, R-PRJ-6, R-CMP-5, R-EST-6, R-EST-9, R-PRD-1, R-RH-5, R-COM-3, PRD §6 (LGPD), R-SEC-5, ADR 0045.
- CA: PDFs no modelo único do contrato (Cancelado, faixa de implantação), do aditivo (Rascunho, Cancelado; IDOR), da OS de instalação (sem valor do instalador), do termo de aceite técnico (em branco, preenchido com "Aceite registrado em", texto fixo, 409 cancelada), do comprovante de recebimento (sem custo), da folha de separação, do ajuste (Prévia, estornado), da folha de contagem cega (sem saldo, só em contagem) e do resultado do inventário (409 em contagem) e da NC (custo estimado só com `projects.view_cost`); xlsx das listas de compras, estoque (Saldos e Movimentos também em PDF), comercial e produção com os filtros da tela, custo e margem omitidos sem a ação (`ExportSensitivity.Omitted`); "Baixar holerite" na folha e bloco Holerites na ficha (`GET /hr/employees/{id}/payslips`, `hr.view_sensitive`, `no-store`); "Baixar boleto" no cabeçalho do título e na lista A receber; ajuda "Imprimir e exportar".

**EXP-05 [x] Onda 3: PDFs restantes, Excel de RH, fiscal, patrimônio e cadastros, e migração dos layouts antigos para o template (M)** — Pós-go-live, ordem 5 — `Done` (03/11/2026) — [story](stories/EXP-05-pdf-restantes-excel-rh-cadastros-migracao.md)

---

## Pós-go-live: usuários e funcionários

Decisões do PO de 14/11/2026: o desligamento desativa o login vinculado; o vínculo continua opcional (usuário externo). [Detalhe no README](stories/README.md#pós-go-live-usuários-e-funcionários).

**USR-01 [x] Usuário ↔ funcionário: convite com funcionário, "Convidar como usuário" na ficha, coluna e filtros na lista de usuários e desligamento que desativa o login (M)** — Pós-go-live, ordem 1 — `Done` (14/11/2026) — [story](stories/USR-01-usuario-funcionario.md)
- Requisitos: decisões do PO de 14/11/2026, FND-06c, CAD-04b CA 17 a 20, R-SEC-5, R-PRP-2, ADR 0006, ADR 0008.
- CA: campo opcional "Funcionário" no convite (só com `hr.edit`; ativos sem usuário; preenche nome e, com `hr.view_sensitive`, o e-mail; o vínculo nasce com o usuário convidado e reserva o funcionário; 409 `employee_already_linked`); "Convidar como usuário" na ficha; coluna "Funcionário" ("Externo" sem vínculo, link para a ficha com `hr.view`) e filtro "Mostrar: Sem funcionário / Sem grupo"; o desligamento registrado desativa o login pelo caminho do "Desativar" (sessões caem, PIN sem efeito, auditoria `DeactivatedByTermination`), mantém o Proprietário pelas regras do grupo e a conclusão diz "O login de Fulano foi desativado."; o estorno do desligamento não reativa sozinho e oferece "Reativar o login".

---

## Pós-go-live: custo orçado do projeto

Decisão do PO de 15/11/2026: edição direta do custo orçado no projeto, protegida por permissão e com auditoria, sem fluxo de aprovação. [Detalhe no README](stories/README.md#pós-go-live-custo-orçado-do-projeto).

**COM-09 [x] Editar o custo orçado do projeto: por natureza, com permissão própria, motivo, versão e histórico (P)** — Pós-go-live, ordem 1 — `Done` (15/11/2026) — [story](stories/COM-09-editar-custo-orcado.md)
- Requisitos: decisão do PO de 15/11/2026, DSH-02 ("Sem orçamento de custo"), R-SEC-5, D7, ADR 0003, ADR 0019.
- CA: "Editar custo orçado" na aba Custos só com `projects.edit_budget` (ação nova, só o Proprietário por padrão) e `projects.view_cost`; diálogo com as seis naturezas, motivo obrigatório e o impacto (total e margem orçada antes e depois); só as naturezas alteradas mudam e os números valem na hora; projeto encerrado ou cancelado recusa com 409; versão antiga dá 409 `concurrency_conflict`; "Edições do custo orçado" mostra quem, quando, o motivo, o valor anterior e o novo, e o drill-down do Orçado fecha com cada edição pela diferença.

---

## Pós-go-live: ambiente SaaS

Decisão do PO de 25/11/2026 ([ADR 0051](adr/0051-ambiente-saas-multitenant.md)): modelo híbrido de instalação; o padrão é um ambiente SaaS multi-tenant novo, com stack e PostgreSQL próprios na VPS compartilhada, e a Konebras segue na stack dela.

**SAAS-01 [x] Ambiente SaaS multi-tenant: compose, deploy, vhosts em template e runbook (M)** — Pós-go-live, ordem 1 — SAAS-01a [x] (repositório: `deploy/saas/`, `scripts/deploy-saas.sh`, CI e runbook "Ambiente SaaS" em `docs/operacao/deploy.md`) · SAAS-01b [x] (VPS em 25/11/2026: plataforma.bemaquiapp.com.br e erp.bemaquiapp.com.br com certificado, tenant `bemaqui` provisionado pelo painel com o perfil Prestação de serviços; SMTP ainda provisório, convite do proprietário por `tenant invite-owner`)
- Requisitos: ADR 0051, ADR 0004, ADR 0015, ADR 0020, ADR 0034.
- CA: stack `bqe-saas` em `/opt/projetos/bemaqui-saas` com o endurecimento da produção e sem nada compartilhado com `bqe-homolog-*`; catálogo, key ring e certificado novos; vhosts com `__PLATFORM_HOST__`, `__APP_HOST__` e `__TENANT_HOST__` validados no CI; deploy com dump de `catalog` e de todo `tenant_*`, migrator e fumaça; backup externo desligado até o primeiro cliente com dado real; ordem de deploy SaaS → Konebras com o mesmo SHA; tenant `bemaqui` provisionado pelo painel (SAAS-01b).
- Observações do PO no primeiro provisionamento (25/11/2026), a rever:
  - O campo "Endereço" do diálogo de provisionar (e as colunas "Endereço"/"Endereços" da lista e do detalhe do tenant) confunde com endereço físico. O que se espera é o domínio, sem `https://` (ex.: `erp.bemaquiapp.com.br`): trocar o rótulo para "Domínio de acesso" e a dica para dizer isso.
  - No detalhe do tenant, a "Versão do banco" mostra o nome inteiro da migration e invade a coluna "Criado em": encurtar (como na lista) ou quebrar a linha.

---

## Pós-go-live: execução depois do contrato (antes da F2 do Conecta)

Decisões do PO de 27/11/2026 ([proposta e decisões](produto/execucao-pos-contrato.md), adendo de 27/11/2026 à [ADR 0046](adr/0046-perfis-de-negocio-e-modulo-oculto.md)). O projeto ganha o tipo **Fabricação** ou **Serviço**; o de serviço anda por etapas de um modelo sugerido pelo perfil, recebe horas com custo pelo cargo e libera parcelas por etapa, entrega ou aceite do cliente. **Prioridade: EXE-01a a EXE-05 antes do código da F2 do Conecta.** Tudo atrás do recurso por perfil `projects.service_execution` (`services`): **a Konebras não vê nada** (migrations aditivas, regressão na cópia do `konebras`). A EXE-01a destrava a BlockWay (CTR-2026-0001 vira Serviço sem ação manual). A EXE-01 foi dividida em 01a (motor) e 01b (telas) nas revisões de 27/11/2026 (arquitetura, segurança e UX).

Ordem: EXE-01a → FIN-10a (pedido do PO, destrava o BemAqui) → EXE-01b (em andamento) → EXE-RH → EXE-02 → EXE-03a → EXE-03b → EXE-05a → EXE-03c → EXE-04a → EXE-04b → EXE-05b (revisão combinada de arquitetura, segurança e UX de 28/11/2026: EXE-03, 04 e 05 divididas e o RH em story própria; EXE-06 a EXE-09 no bloco "Pós-go-live: melhorias do produto").

Decisões do mantenedor na revisão de 28/11/2026 (o PO pode rever): etapa com marco financeiro ligado só conclui ou reabre com `projects.approve` (2FA de login), `Idempotency-Key`, situação esperada e a regra de data retroativa da EXE-01a; etapa sem marco, com `projects.edit`. Horas previstas do modelo e do item são **por unidade** (a quantidade multiplica). Autoaprovação de etapa pelo modo configurável da FIN-10a. Custo de lançamento retroativo = custo-hora de hoje. Reabrir a Entrega é proibido quando o contrato tem parcela ligada à entrega, ao aceite ou à fabricação.

- **EXE-01a [x] Projeto de serviço (motor): tipo do projeto, backfill, início, entrega e aceite do cliente separados (M)** — ordem 1 — [story](stories/EXE-01a-projeto-de-servico-motor.md)
  - CA: `execution_kind` com a regra única (recurso do tenant + todos os itens `Service`) na aprovação e no backfill de uma execução por tenant (só projetos sem OS e sem fabricação; aceite herdado nos entregues; zero evento e zero título alterado); tabela de transições com "Iniciar execução", "Registrar entrega", "Registrar aceite do cliente" e "Desfazer aceite", `Idempotency-Key`, data retroativa até 30 dias com motivo; ação nova `projects.register_acceptance` (só Proprietário, com 2FA de login), segregação opcional; `ProjectFabricated` de compatibilidade só com marco antigo pendente; desfazer com revalidação sob lock no Finance e versão nos eventos; contrato conclui com aceite quando há marco de aceite; validador único de marco por tipo; `executionKind` nos DTOs e na API v1 do Conecta.
- **FIN-10a [x] Autoaprovação configurável da ordem de pagamento (P)** — logo depois da EXE-01a e antes da EXE-01b (pedido do PO de 27/11/2026, destrava o BemAqui; a FIN-10 foi dividida na revisão de 27/11: a conciliação foi para a FIN-10b) — [story](stories/FIN-10a-autoaprovacao-da-op.md)
  - CA: "Quem solicitou a ordem pode aprová-la?" em Configurações → Parâmetros → Financeiro com Nunca / Só o Proprietário / Qualquer aprovador (só no 1º nível); tenants existentes (Konebras) ficam como estão, tenants provisionados daqui em diante nascem com "Só o Proprietário" (passo do provisionamento só para tenant em Provisioning, nunca seeder nem retomada de tenant ativo); selo "Aprovada pelo próprio solicitante" na lista, detalhe, histórico, PDF e exportação; pagar continua com o 2FA; autoaprovação só no nível 1, o mesmo usuário nunca decide dois níveis; trocar o modo só pelo Proprietário, com o código do autenticador, concorrência otimista (409), auditoria antes/depois e aviso aos outros Proprietários; PUT legado compatível; aditivo e pauta do Comercial continuam "só Proprietário".
- **EXE-01b [x] Projeto de serviço (telas): página do projeto, lista, margens, painel do dono, PDFs, rótulos, pauta e ajuda (M)** — ordem 2 — depende de EXE-01a — [story](stories/EXE-01b-projeto-de-servico-telas.md)
  - CA: um próximo passo por estado com linha de contexto; indicador P · I · E · A · C ("A" dispensado sem aceite exigido); diálogos com o bloco "efeito nas parcelas" (prévia do servidor) e caixa de aceite sempre desmarcada; desfazer em "Mais ações"; lista, margens e cartões do painel por tipo; PDF do resumo, exportações e rótulos de marco por tipo; pauta "Aceite do cliente pendente" (com parcela desde a entrega, sem parcela após 7 dias); ajuda por tela e aba.
- **EXE-RH [x] Cargos e funcionários do RH para o perfil Serviços, sem folha nem ponto (P)** — ordem 3 — depende de EXE-01a — [story](stories/EXE-RH-cadastro-de-pessoas-servicos.md)
  - CA: recurso `hr.people_registry` libera só Cargos, Funcionários e o parâmetro de encargos; custo-hora pelo salário de referência + encargos ou manual, visto e editado só com `hr.edit`; `hr.view_sensitive` e `hr.view_health` continuam exigidos; menu "Pessoas" com só os dois itens; `tenant_modules` da Konebras inalterado.
- **EXE-02 [x] Modelos de etapas do projeto de serviço (M)** — ordem 4 — depende de EXE-01a e EXE-RH — [story](stories/EXE-02-modelos-de-etapas.md)
  - CA: Projetos → Modelos de etapas (letra, nome, papel, horas por unidade, cargo pelo lookup do Commercial sem custo, checklist, aprovação, marcos sugeridos); Aceite exige Entrega e nada de Execução depois da Entrega; padrão único com teste de corrida; seed não toma o padrão nem ressuscita excluído; vínculo só com item de serviço; revisão do modelo e `IStageTemplates`.
- **EXE-03a [x] Etapas no projeto: estrutura, cópia do modelo, edição antes de começar e leitura (M)** — ordem 5 — depende de EXE-02 e EXE-01b — [story](stories/EXE-03a-etapas-estrutura-e-leitura.md)
  - CA: etapas congeladas no snapshot; "Usar um modelo" (projeto já entregue sem evento nem título alterado; recusa encerrado/cancelado); edição antes de começar com checagem de marcos; aba Etapas em leitura; `currentStage` separado da `ProjectStageMap`, na API v1 e no PDF sem o responsável.
- **EXE-03b [x] Etapas no projeto: iniciar, checklist, concluir e aprovar (M)** — ordem 6 — depende de EXE-03a — [story](stories/EXE-03b-etapas-andamento.md)
  - CA: iniciar pelo `StartAsync` da EXE-01a; Entrega e Aceite pelos serviços da EXE-01a; `completion_version` e `ProjectStageCompleted` com versão; trava do projeto em todo comando (paralelo: um 409); etapa com marco exige `projects.approve`; autoaprovação pelo modo da FIN-10a.
- **EXE-05a [x] Marco "ao concluir a etapa": gatilho `StageCompleted` de ponta a ponta (M)** — ordem 7 — depende de EXE-03b — [story](stories/EXE-05a-gatilho-de-etapa-ponta-a-ponta.md)
  - CA: `StageCode` no `IProjectMilestoneReached`, registro e índice por etapa; fora de ordem; reabertura pelo consumidor de reversão generalizado (tudo ou nada, lock, baixa/boleto/NF bloqueiam e avisam `finance.edit`); aditivo com etapa já concluída; tipo sempre calculado; `StageCompleted` recusado em Fabricação; teste na cópia do `konebras`.
- **EXE-03c [x] Etapas no projeto: reabrir em cascata, atraso, pauta e linha do tempo (M)** — ordem 8 — depende de EXE-05a — [story](stories/EXE-03c-etapas-reabrir-atraso-pauta.md)
  - CA: reabrir tudo ou nada com validação antes e eventos em ordem inversa; reabrir a Entrega proibido com parcela ligada (sem parcela, `ProjectDeliveryReverted`); "Em risco" parametrizável; pauta e linha do tempo.
- **EXE-04a [ ] Horas: lançamento manual, custo pelo cargo e aba Horas (M)** — ordem 9 — depende de EXE-RH, EXE-03b e USR-01 — [story](stories/EXE-04a-horas-lancamento-e-custo.md)
  - CA: `projects.log_time` com seed patch; lançar, corrigir e excluir com `Idempotency-Key` e versão; razão com `seq` n+1 e exclusão negativa; cargo e custo em snapshot (retroativo usa o custo de hoje); visibilidade por pessoa só com `projects.edit`/`view_cost`; descrição como dado pessoal; projeto encerrado congela.
- **EXE-04b [ ] Horas: cronômetro, Minhas horas, recomposição e avisos (M)** — ordem 10 — depende de EXE-04a — [story](stories/EXE-04b-horas-cronometro-minhas-horas.md)
  - CA: duração só pelo relógio do servidor, teto de 24 h, parada automática; Minhas horas; recomposição dos sem custo pelo `HourlyCostChanged`; avisos na pauta; Excel respeitando `view_cost`.
- **EXE-05b [ ] Orçamento que sugere a execução: "Como será executado", preencher marcos e mão de obra (M)** — ordem 11 — depende de EXE-05a e EXE-02 — [story](stories/EXE-05b-orcamento-sugere-a-execucao.md)
  - CA: tipo calculado e modelo trocável; preencher marcos com escolha explícita por marco afetado e auditoria; revalidação na aprovação; mão de obra por unidade com custo-hora de hoje, botão desabilitado com motivo.

---

## Pós-go-live: integrações (Conecta, marketplaces e API pública)

Decisões do PO de 26/11/2026 ([ADR 0052](adr/0052-integracoes-conecta-e-marketplaces.md), [plano e cronograma](integracoes/00-plano-integracoes.md)). Prioridade: antes das pendências do PDV que aguardam loja parceira. Pré-requisitos dos cadastros nos marketplaces em [integracoes/cadastros/](integracoes/cadastros/00-pre-requisitos.md).

**F1 — Base no ERP**
- **VND-02a [x] Pedido de venda (núcleo): rascunho, reserva, cobrança Pix/boleto do Inter, pagamento e conversão em venda (G−)** — ordem 1 ([story](stories/VND-02a-pedido-de-venda-nucleo.md))
- **VND-02b [ ] Pedido de venda: separação, NF-e com "Emitir nota", envio e entrega (M)** — ordem 1b ([story](stories/VND-02b-pedido-separacao-nota-envio.md))
- **INT-01 [x] Aplicativos conectados: OAuth 2.0 com PKCE, escopos `modulo.acao`, consentimento com 2FA, revogação e auditoria (M)** — ordem 2 ([story](stories/INT-01-aplicativos-conectados.md), [ADR 0053](adr/0053-aplicativos-conectados.md))
- **INT-02 [x] Avisos de saída (webhooks): inscrição na conexão, assinatura HMAC, nova tentativa e registro de entregas (M)** — ordem 3
- **INT-03 [x] API de integração v1: catálogo, estoque, clientes, pedidos, cobranças e notas (M)** — ordem 4 ([story](stories/INT-03-api-integracao-v1.md), contrato em [integracoes/openapi-integration-v1.json](integracoes/openapi-integration-v1.json))

**F2 — Conecta** (repositório do Conecta e ERP). Revisada em 27/11/2026 (arquitetura, segurança, UX) com as decisões do PO: prova de identidade por código, pareamento, pedido do aplicativo + empresa, SAIR por categoria e VOLTAR geral (revisto em 28/11/2026). Ordem: INT-04 → ATD-01 → ATD-02 → ATD-03a → ATD-07 → ATD-05a (a ATD-07 não depende do ERP e pode começar já, em paralelo com a ATD-01); em paralelo, o ERP da ATD-03b e a ATD-06a; ATD-04 depois da ATD-03a; depois ATD-05b, ATD-06b e o fechamento ATD-99.
- **INT-04 [x] Ajustes da base para o Conecta: avisos, segredo, dono do pedido, escopos novos, pareamento e prova de identidade (M)** — ordem 0, ERP ([story](stories/INT-04-ajustes-avisos-e-conexao.md))
- **ATD-01 [ ] Conectar com um clique (começa no ERP), credencial cifrada e recebimento de eventos (M)** — ordem 1 ([story](stories/ATD-01-conectar-conecta-ao-erp.md))
- **ATD-02 [ ] Painel do cliente na conversa: pedidos, cobranças, notas e 2ª via (M)** — ordem 2 ([story](stories/ATD-02-painel-do-cliente-na-conversa.md); nota do pedido com a VND-02b)
- **ATD-03a [ ] Criar pedido e mandar a cobrança pelo atendente (M)** — ordem 3 ([story](stories/ATD-03a-pedido-e-cobranca-pelo-atendente.md))
- **ATD-07 [ ] Opt-out e bloqueios unificados no Conecta: registro único, porta única, SAIR por categoria, janela por tela e telas (G)** — ordem 3b, antes da ATD-05a; funciona sem o ERP ([story](stories/ATD-07-opt-out-e-bloqueios-unificados-no-conecta.md))
- **ATD-05a [ ] Avisos automáticos ao cliente e consentimento (M)** — ordem 5, depois da ATD-07 ([story](stories/ATD-05a-avisos-ao-cliente-consentimento-e-sair.md); separado, nota, envio e entrega com a VND-02b)
- **ATD-03b [ ] Pedido de orçamento para fábrica pelo Conecta (M)** — ERP em paralelo depois da INT-04; Conecta depois da ATD-03a ([story](stories/ATD-03b-pedido-de-orcamento-fabrica.md))
- **ATD-06a [ ] WhatsApp do ERP pelo Conecta: lado do BemAqui Empresas, fecha o P-29 (M)** — em paralelo depois da INT-04 ([story](stories/ATD-06a-whatsapp-do-erp-pelo-conecta-erp.md))
- **ATD-04 [ ] Ferramentas do agente de IA no lugar do bloco `[PEDIDO]` (M)** — depois da ATD-03a ([story](stories/ATD-04-ferramentas-do-agente-de-ia.md))
- **ATD-05b [ ] Funil por evento e gatilho "Evento do BemAqui Empresas" (P)** — depois da ATD-05a ([story](stories/ATD-05b-funil-e-gatilho-por-evento.md))
- **ATD-06b [ ] WhatsApp do ERP pelo Conecta: lado do Conecta (M)** — depois da ATD-06a e da ATD-07 ([story](stories/ATD-06b-whatsapp-do-erp-pelo-conecta-conecta.md))
- **INT-05 [x] Registro de ambiente ERP pelo sistema: código de uso único, 2FA, prova de domínio, segredo só no Conecta, rotacionar e revogar (M)** — ERP e Conecta ([story](stories/INT-05-registro-de-ambiente-erp.md))
- **ATD-99 [ ] Fechamento da F2: E2E ponta a ponta e roteiro do piloto (P)** — última ([story](stories/ATD-99-fechamento-f2-e2e-e-piloto.md))

**F3 — Marketplaces**
- **MKT-00 [ ] Base de canais: domínio central de integrações, anúncio ↔ SKU, estoque por canal, pedido importado, tarifas e repasse (G)**
  - preço por canal ([proposta de custo e preço](produto/produto-custo-preco.md) §7): cada conta de marketplace tem a sua tabela de preço (canal Marketplace, CAT-03a), fixa ou derivada da padrão; a tarifa do canal entra como despesa % "por dentro" na formação (PRC-01), para o sugerido por canal; o anúncio recebe o preço resolvido pelo `IPriceResolver` e nunca é publicado abaixo do mínimo (PRC-04). Depende de CAT-03a e PRC-04.
- **MKT-01 [ ] Mercado Livre (G)** · **MKT-02 [ ] Shopee (M)** · **MKT-03 [ ] Amazon (M)** · **MKT-04 [ ] Magalu (M)** · **MKT-05 [ ] TikTok Shop, sob demanda (M)**

**F4 — API pública**
- **API-01 [ ] API pública e cadastro de aplicativo de terceiros (M)** · **API-02 [ ] Servidor MCP (M)**

**Pré-requisitos dos cadastros**
- **INT-00 [ ] Site do BemAqui Empresas, política de privacidade e termos de uso (P)**

## Pós-go-live: melhorias do produto (pedido do PO de 27/11/2026)

Anotadas pelo PO ao usar o ERP no próprio BemAqui (contrato CTR-2026-0001 do Conecta com a BlockWay). Valem para o **produto inteiro**: todos os tenants (Konebras inclusive), todos os perfis e os documentos de todos os módulos. **Ordem: depois da F2 do Conecta** (decisão do PO de 27/11). Cada uma vira story revisada (arquitetura, UX, cyber) antes de codar, com benchmark (Nibo, Conta Azul, Omie, Bling) para não ficar abaixo do piso de mercado.

Decisões do PO (27/11/2026):
- Assinatura: todo mês o ERP gera o título, emite o boleto com Pix do Inter e envia ao cliente; NFS-e mensal automática fica para uma etapa seguinte (depende da NFS-e da prefeitura no Emissor). 1º mês: escolha por contrato, padrão mês cheio. Reajuste: índice no contrato (IPCA, IGP-M, % fixo ou "sem reajuste"), proposta 30 dias antes do aniversário, confirmada por alguém, com aviso ao cliente.
- Termos: editor com formatação simples e campos automáticos; congelam na aprovação.
- Logo: o sistema ajusta sozinho e mostra prévia; nunca recusa por tamanho.
- Logo do terceiro: no cadastro e no cabeçalho dos documentos feitos para ele; nota fiscal e boleto seguem o padrão oficial.
- Cadastro rápido: painel lateral sobre a tela, componente único.
- Produto, custo e preço ([proposta](produto/produto-custo-preco.md) §14): Precificação (`pricing`) para **todos os perfis desde o início, inclusive a Fábrica**, oculta até alguém configurar e sem efeito visível na Konebras enquanto não configurada (teste de regressão do perfil `factory`); a PRC-00 vale para todos. Impostos, comissão, despesas e tarifa do canal são % "por dentro" na política (markup divisor), com exceção por categoria e por item; com 0% o preço fica igual ao de hoje. Preço mínimo bloqueia sem aprovação (as aprovações que já existem; supervisor no PDV; Conecta e IA nunca confirmam abaixo do mínimo); sem margem mínima, não há mínimo. Base de custo padrão = custo médio; a tabela vence a ficha; tabela por cliente (grupo só com caso real); a tabela não muda sozinha quando o custo muda (vai para "Preços a revisar").

Ordem dentro do bloco: PRC-00 → REC-01a → REC-01b → REC-01c → REC-01d → REC-01e → REC-01f → PRC-01 → PRC-02 → PRC-03 → EXE-06 → EXE-07 → COM-10 → UX-02 → UX-01 → CAD-07 → CAT-08 → CAT-03a → PRC-04 → PRC-05 → ENG-03 → CAT-09, tudo antes do MKT-00 (EXE-08 e EXE-09 opcionais, por decisão).

- **PRC-00 [x] Orçamento busca item cadastrado (P)** — correção da COM-01a CA 7; todos os perfis, Konebras inclusive ([story](stories/PRC-00-orcamento-busca-item.md))
  - "Adicionar item" com busca única por código, nome e GTIN (`IItems` e, onde houver Catálogo, o produto), mostrando tipo, unidade e, com `quotes.view_cost`, o custo médio;
  - escolhido o item: vínculo (`item_id`), descrição, unidade e tipo (Serviço → Serviço, Produto acabado → Equipamento, demais → Produto); **"Digitar à mão"** continua (item sem vínculo);
  - a composição **não** muda nesta story (o custo do material segue a COM-01a CA 11); cadastro rápido de item fica para a UX-02.

- **REC-01 Contrato de assinatura de serviços (receita recorrente)** — dividida em seis stories (revisão de 28/11/2026), em sequência: **REC-01a → REC-01b → REC-01c → REC-01d → REC-01e → REC-01f**. Módulo novo `subscriptions` (Assinaturas) dentro do Commercial; Finance cobra pelo contrato público; um plano = um título por mês. **Inter:** a cobrança real (boleto com Pix) só funciona depois da aprovação do Inter (pedida em 27/11, até 30 dias úteis); o código e os testes com Inter falso ficam prontos antes, e sem a aprovação o título é gerado e o boleto fica pendente. Fora de todas: NFS-e mensal automática (etapa seguinte), cartão e Pix recorrente.
  - **REC-01a [x] Item recorrente no orçamento, contrato com assinatura, PDF e aprovação sem projeto (M)** — depende de PRC-00 e EXE-05a ([story](stories/REC-01a-contrato-assinatura-orcamento.md))
    - plano = item de Serviço marcado recorrente (busca da PRC-00); condições no orçamento (mensalidade, dia de vencimento, início por data ou evento da EXE-05a, fidelidade, carência, 1º mês cheio ou proporcional, índice de reajuste, multa e aviso prévio) convivendo com marcos de setup;
    - aprovação só de recorrentes não cria projeto (contrato + assinatura); mista gera os dois; início por evento ativa a assinatura uma vez; PDF com plano e mensalidade; a conclusão do contrato passa a olhar a assinatura.
  - **REC-01b [ ] Cobrança mensal automática: título, boleto com Pix e e-mail (M)** — depende de REC-01a, BNK-01b, BNK-02, FIN-09; **a emissão real depende da aprovação do Inter** ([story](stories/REC-01b-cobranca-mensal-automatica.md))
    - rotina diária por tenant (Hangfire com `tenantId`) gera o título da competência com antecedência configurável, idempotente por (assinatura, competência) com testes em paralelo e com dois tenants; emite o bolepix e envia por e-mail (falha nunca perde o título);
    - entra na régua (FIN-09), no fluxo de caixa projetado e no DRE em conta própria "Receita de assinaturas".
  - **REC-01c [ ] Migração dos títulos lançados à mão, sem cobrar em dobro (M)** — depende de REC-01b ([story](stories/REC-01c-migracao-titulos-manuais.md))
    - assistente que vincula os títulos existentes (ex.: CR-2026-00004 em diante) às competências, com prévia do que não será gerado; nunca cancela nem altera título; trava de dupla cobrança.
  - **REC-01d [ ] Reajuste anual por índice (M)** — depende de REC-01b e COM-07 ([story](stories/REC-01d-reajuste-anual.md))
    - IPCA e IGP-M das séries do Banco Central com valor editável, proposta 30 dias antes, confirmação com `subscriptions.approve` e 2FA recente, aviso ao cliente, registro como aditivo.
  - **REC-01e [ ] Troca de plano, suspensão, cancelamento com multa e encerramento (M)** — depende de REC-01b e COM-07 ([story](stories/REC-01e-aditivo-suspensao-cancelamento.md))
    - aditivo de troca, suspensão (por atraso só sugerida), cancelamento com aviso prévio e multa de fidelidade calculada (`subscriptions.cancel` + 2FA recente), título da multa, encerramento e conclusão do contrato.
  - **REC-01f [ ] Painel de receita recorrente (M)** — depende de REC-01b, REC-01d e REC-01e ([story](stories/REC-01f-painel-receita-recorrente.md))
    - MRR, ARR, novas, canceladas (churn), em atraso, próximas renovações e reajustes, por plano e cliente, com série de 12 meses.
- **PRC-01 [x] Precificação: módulo, política de preço e motor único (M)** — depende de PRC-00; ADR 0055
  - módulo `pricing` nas cinco camadas, no `ModuleCatalog` (`pricing.view`, que inclui ver custo, e `pricing.edit`) e em **todos os perfis**, `factory` inclusive; oculto no menu até a política ser configurada por quem tem `pricing.edit` (entrada em Configurações), sem nada visível na Konebras enquanto isso; teste de regressão do perfil `factory`;
  - `PriceFormation` (código puro no `SharedKernel`) no lugar do `QuotePricing` e do `MarginRules`: markup divisor com impostos, comissão, despesas e tarifa do canal "por dentro"; com 0% dá o mesmo preço de hoje (regressão com orçamentos reais);
  - tela "Política de preço": base de custo (padrão: custo médio; opções: última compra, manual), modo e % (nascem de `pricing.mode` e `pricing.default_pct`), impostos %, comissão %, despesas %, arredondamento, margem mínima (vazia = sem mínimo), limite do aviso de custo; exceções por categoria do Estoque; a margem por categoria do Catálogo é copiada para elas (campos antigos só leitura).
- **PRC-02 [x] Ficha de custo padrão do item (M)** — depende de PRC-01 ([story](stories/PRC-02-ficha-de-custo-do-item.md))
  - aba "Custo e preço" no item (e no produto do Catálogo): linhas por natureza com o editor do orçamento (material, mão de obra por cargo, instalação, frete, impostos, outros) e as despesas % à parte; nasce pelo tipo (revenda: "o próprio item" no custo de referência; serviço: horas por cargo; acabado: material e horas);
  - custos unitários vivos das fontes (custo médio, última compra, custo-hora do cargo), salvo o fixado à mão; componente com ficha própria entra pelo custo de referência dele (até 5 níveis, ciclo recusado);
  - custo de referência, sugerido, mínimo e margem gravados em `pricing.item_prices`; ficha versionada e auditada; sem `pricing.view`, custo e margem ficam ausentes.
- **PRC-03 [ ] Orçamento traz a ficha e o preço (M)** — depende de PRC-02
  - escolhido o item, o orçamento **copia** a ficha (snapshot editável, origem "Ficha do item, versão N"), a margem/markup e as despesas %; item sem ficha de revenda nasce com "o próprio item" no custo de referência;
  - preço: tabela do cliente/"Venda direta"/padrão quando houver (a tabela vence a ficha; a resolução completa chega na CAT-03a), senão o sugerido; chip de origem ("Da tabela", "Sugerido", "Digitado à mão");
  - na aprovação, as despesas % viram valores por natureza (impostos → `Tax`, demais → `Other`) para o orçado do projeto fechar com o preço; "Atualizar custos" passa a olhar material e ficha, no rascunho, sem mexer em preço digitado;
  - na Fábrica: sem política configurada, o orçamento segue exatamente como hoje.
- **COM-10 [ ] Modelos de termos e condições nos documentos (M)**
  - cadastro de modelos em Configurações por tipo de documento (orçamento, contrato, aditivo, pedido de venda, pedido de compra, cotação, OS de instalação e de manutenção) e por perfil de negócio, com um padrão por tipo;
  - editor com formatação simples (títulos, negrito, listas, cláusulas numeradas) e campos automáticos clicáveis (`{cliente}`, `{cnpj}`, `{valor}`, `{marcos}`, `{mensalidade}`, `{fidelidade}`, `{validade}`…); campo desconhecido é recusado; texto sanitizado (sem HTML livre);
  - o documento escolhe o modelo (o padrão vem sugerido), pode ajustar o texto antes de enviar e o texto **congela** na aprovação (versão guardada); mudança depois só por aditivo;
  - sai no PDF de cada documento e entra na ajuda; seeds sugeridos por perfil (fábrica: fabricação, instalação e garantia; serviço/software: adesão, assinatura, SLA e LGPD), marcados "a revisar pelo jurídico".
- **UX-02 [ ] Cadastro rápido no próprio formulário (M)**
  - componente único: ao lado de um campo de escolha, "+ Nova …" abre o cadastro num painel lateral; ao salvar, fecha e o item novo fica selecionado; nada do formulário de baixo se perde;
  - só aparece para quem tem a permissão de criar daquele módulo (camadas 1 a 3); usa o mesmo formulário e validação da tela de cadastro (sem duplicar regra);
  - primeira leva: condição de pagamento, forma de pagamento, cliente/fornecedor, item, unidade, categoria, conta do plano de contas, centro de custo, conta bancária, cargo, local de estoque e centro de trabalho; o padrão fica documentado para as próximas telas.
- **UX-01 [ ] Upload de imagem que se ajusta sozinho (P)**
  - no navegador: reduz ao tamanho máximo, comprime, corta a margem vazia em volta e aceita PNG, JPG, WebP e SVG (SVG sanitizado no servidor); prévia no tema claro e escuro antes de salvar;
  - o servidor revalida tipo, tamanho e dimensão (o ajuste do navegador não substitui a checagem);
  - componente reaproveitado no logo da empresa, no logo do terceiro (CAD-07) e nas outras imagens do sistema (foto de bem, avatar).
- **CAD-07 [ ] Logo do cliente e do fornecedor nos documentos (P)** — depende da UX-01
  - logo opcional no cadastro do terceiro (Parties), com o mesmo componente;
  - aparece na ficha e nas listas e no cabeçalho dos documentos feitos para ele, ao lado do logo da empresa: orçamento, contrato e aditivo (cliente); pedido de compra e cotação (fornecedor). Nota fiscal e boleto seguem o padrão oficial, sem logo do terceiro;
  - o logo usado num documento aprovado fica congelado com ele (trocar o logo depois não muda o PDF já emitido).

**Execução depois do contrato, continuação** ([proposta](produto/execucao-pos-contrato.md); EXE-01 a EXE-05 na seção própria, antes da F2 do Conecta)
- **EXE-06 [ ] Termo de aceite e recusa do cliente (M)** — depende de EXE-03c
  - termo de aceite em PDF gerado pelo sistema (etapas, checklist, entregáveis, observações), enviado por e-mail; "Registrar recusa" com motivo volta o projeto à etapa escolhida (padrão da reprovação de qualidade, PRD-05);
  - aceite por link com código por e-mail (reaproveita a POR-02) **só depois**, quando o Portal estiver no plano do tenant (decisão do PO de 27/11/2026).
- **EXE-07 [x] Resultado do contrato (M)** — `Done` — [story](stories/EXE-07-resultado-do-contrato.md) — depende de EXE-04a; a parte da assinatura, de REC-01a e REC-01f
  - aba "Resultado" no contrato: receita contratada (marcos + mensalidades emitidas), faturada, recebida, custo (projeto + custos lançados no contrato), margem prevista × atual e MRR do contrato; filtro por tipo (Fabricação/Serviço) no Resultado por projeto do Painel do proprietário.
- **EXE-08 [ ] Projeto de serviço na fábrica (P)** — opcional; depende de EXE-03b e de um caso real da Konebras (decisão do PO de 27/11/2026: não usa agora)
  - liberar o recurso `projects.service_execution` para `factory` (ex.: modernização ou conserto sob contrato), com teste de regressão da Konebras.
- **EXE-09 [ ] Faturar por horas (M)** — opcional, depois; depende de EXE-04a
  - marco "por horas lançadas no período" (tempo e material), com aprovação das horas faturáveis antes de gerar o título.

**Produto, custo e preço, continuação** ([proposta](produto/produto-custo-preco.md); PRC-00 a PRC-03 acima; tudo antes do MKT-00)
- **CAT-08 [ ] Catálogo usa a formação de preço (P)** — depende de PRC-02
  - o produto mostra a ficha (custo de referência, sugerido, mínimo, margem atual) e "Aplicar sugerido" na tabela escolhida, com prévia do impacto na margem (`catalog.edit_price`, pelo `PriceService`, com versão e `PriceChanged`); a margem por categoria do Catálogo deixa de calcular.
- **CAT-03a [ ] Tabelas de preço por canal e cliente, derivadas, vigência e resolvedor (M)** — depende de CAT-08; parte da CAT-03 (atacado, promoção por regra e remarcação em lote ficam na CAT-03b, fase do PDV)
  - tipos: padrão, canal (PDV, loja virtual, delivery, **Venda direta**, **Marketplace** por conta, **Aplicativo conectado** por conexão), cliente (`customer_price_lists` no Catálogo, por `party_id`) e promoção com vigência;
  - tabela derivada: "base ± x%" de outra tabela (acompanha sozinha) ou "custo de referência com margem y%" (não muda sozinha), com arredondamento e exceção por item;
  - `IPriceResolver` (promoção vigente > cliente > canal/loja > padrão) usado pelo orçamento, pelo pedido de venda (no lugar de sempre a padrão) e pela API de integração (tabela da conexão); o documento grava tabela, versão e origem.
- **PRC-04 [ ] Preço mínimo e alçada (M)** — depende de PRC-03 e CAT-03a
  - mínimo = preço com a margem mínima (política, categoria, item) ou valor fixo na ficha; sem margem mínima, não há mínimo; gravado na linha do documento;
  - abaixo do mínimo (líquido de desconto) bloqueia sem aprovação: orçamento enviar/aprovar com `quotes.approve`, pedido confirmar com `sales.approve`, PDV com supervisor (PDV-04; o feed offline leva só o mínimo, nunca o custo); Conecta e agente de IA nunca confirmam abaixo do mínimo (rascunho "para aprovar"); a auditoria mostra preço, mínimo e quem aprovou.
- **PRC-05 [ ] Custo mudou: recálculo e "Preços a revisar" (M)** — depende de PRC-02 e CAT-03a
  - o motor de estoque publica `ItemAverageCostChanged` (outbox); com ele, o custo-hora do cargo, a estrutura padrão liberada e a ficha gravada disparam o recálculo por job Hangfire por tenant (com `tenantId`, idempotente, agrupado), inclusive das fichas que usam o item como componente;
  - lista "Preços a revisar" e sino para quem tem `catalog.edit_price`: margem abaixo da meta, abaixo do mínimo ou sugerido mudou acima do limite; "Aplicar sugerido" (um ou em lote, com prévia) ou "Manter preço"; a tabela nunca muda sozinha por causa do custo;
  - orçamento em rascunho ganha a faixa "O custo de N itens mudou" com "Atualizar custos"; enviado, contrato, pedido confirmado, venda e assinatura nunca mudam.
- **ENG-03 [ ] Estrutura padrão do produto acabado (M)** — depende de PRC-02
  - BOM-modelo por item acabado, da Engenharia, com revisão e liberação; alimenta o material da ficha por contrato (`IStandardBoms`, sem cópia: "Da estrutura padrão, rev. N") e vira o ponto de partida da BOM da OS (o ENG-02 passa a copiar também dela);
  - sem estrutura padrão, a BOM da OS e o orçamento da Fábrica seguem como hoje; teste de regressão do perfil `factory`.
- **CAT-09 [x] Kit (M)** — depende de PRC-02 e CAT-03a — [story](stories/CAT-09-kit.md)
  - produto marcado Kit com componentes (itens e quantidades); a venda baixa os componentes; o disponível é o menor entre os componentes; a ficha nasce dos componentes; CAT-05 (combos) e CAT-06 (ficha técnica) passam a reusar a mesma ficha.

**Financeiro, continuação da FIN-10a**
- **FIN-10b [ ] Autoconfirmação configurável da conciliação (P, Draft a revisar)** — depende de FIN-10a — [story](stories/FIN-10b-autoconfirmacao-da-conciliacao.md)
  - CA: "Quem importou o extrato pode confirmar a conciliação?" com Nunca / Só o Proprietário / Qualquer aprovador; selo e modo em todos os caminhos que chamam a segregação (conciliar, lançar e baixar pela linha, cartões e aceite em lote); "Qualquer aprovador" exige `finance.approve`, mantém o teto `ofx_bank_entry_cap` e tem CA de segurança contra fraude de extrato.

---

## Fase 9 — Evolução
Ponto como registro oficial (REP-P / Portaria 671; P-26, depois do MVP) · Depreciação · Retalhos de corte · Etapas terceirizadas · SSO · Contratos de manutenção recorrente (se validado).
