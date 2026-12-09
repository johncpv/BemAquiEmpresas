# ATD-99 — Fechamento da F2: E2E ponta a ponta e roteiro do piloto

| Campo | Valor |
|---|---|
| ID | ATD-99 |
| Título | Fechamento da feature "Conecta ↔ BemAqui Empresas": um E2E por fluxo principal (ERP + Conecta + ERP falso do Inter e canal falso), a rodada completa do CI (`workflow_dispatch`, E2E e carga) verde antes do deploy, e o roteiro do piloto do BemAqui usando o próprio Conecta com o próprio ERP |
| Tamanho | P |
| Status | Parcial (09/12/2026): CA 2 com merge (ERP #428, Conecta #7); CA 1 escrito nos dois lados (E2E Playwright do ERP com Conecta falso; testes ponta a ponta do Conecta com ERP falso conferido pelo contrato), em PR; roteiro e modelo do relatório do piloto escritos (CA 3 e 4); faltam o piloto (21/12 a 23/12) e o relatório preenchido |
| Requisitos | CLAUDE.md do ERP ("E2E é por feature, não por story") · [Plano](../integracoes/00-plano-integracoes.md) §8 (piloto 21/12 a 23/12) |
| Dependências | INT-04, ATD-01, ATD-02, ATD-03a, ATD-03b, ATD-04, ATD-05a, ATD-05b, ATD-06a, ATD-06b, **ATD-07** |
| Repositórios | **ERP** (E2E e roteiro) e **Conecta** (ambiente de teste e roteiro) |
| Ordem | Última da F2 |

## Critérios de aceite
1. **Dado** os ambientes de teste dos dois produtos, **quando** a rodada completa roda, **então** há um E2E (Playwright) para cada fluxo: (a) pareamento, conexão e `ping`; (b) cliente identificado pelo telefone e por código, painel e 2ª via; (c) pedido pelo atendente até pago (Inter falso), com aviso de pagamento ao cliente que aceitou; (d) SAIR por categoria da ATD-07 (depois de um aviso, para só os avisos e mantém a campanha; depois de uma campanha, o inverso; sem mensagem recente, tudo; **a mensagem SAIR não dispara IA nem palavra-chave**), com a tela "Opt-out e bloqueios" mostrando origem e prova, a contagem "X contatos não receberão (opt-out)" na campanha, a janela alterada por tela com auditoria, o opt-out chegando ao ERP **só com a conexão ativa**, VOLTAR geral sem recriar o aceite e o bloqueio do atendente espelhado na supressão; e **(d2) o mesmo SAIR no Conecta sem nenhuma conexão com o ERP** (nada pendente); (e) IA criando rascunho e o "Sim, confirmo" por botão; (f) WhatsApp do ERP pelo Conecta para um número de teste; (g) desconectar dos dois lados e reconectar sem pedido órfão; (h) pedido de orçamento da fábrica.
2. **Dado** o contrato, **quando** o CI de cada lado roda, **então** há teste de contrato: o Conecta valida as chamadas contra `docs/integracoes/openapi-integration-v1.json` (cópia versionada no Conecta, conferida por *hash*), e o ERP valida o corpo e os cabeçalhos dos avisos contra o recebedor do Conecta (vetores de assinatura compartilhados).
3. **Dado** o piloto (21/12 a 23/12, tenant `bemaqui` no ERP SaaS e conta do BemAqui no Conecta), **quando** roda, **então** segue o roteiro: conectar com pareamento; "Enviar teste" e "Trocar segredo" sem perder aviso; 10 clientes reais identificados (telefone e código); 5 pedidos com boleto do Inter em homologação; avisos com aceite e um SAIR (e um bloqueio e uma reativação com motivo); 20 conversas com a IA, incluindo tentativas de injeção; desconectar e reconectar; restaurar um backup do Conecta em cópia e conferir que a conexão pede "conectar de novo" (runbook).
4. **Dado** o fim do piloto, **quando** o PO avalia, **então** o relatório tem os números (pedidos, avisos, aceites, SAIR, falhas por motivo, uso das cotas) e a lista do que liga para outras empresas (IA confirmando e cobrando, avisos por canal não oficial) fica para decisão.

## Tarefas
- [x] E2E dos fluxos (CA 1), com falsos: `src/Web/e2e/conecta-f2.spec.ts` no ERP; `PontaAPonta/FluxosF2Tests.cs` no Conecta. O que só o piloto valida está em "Cobertura do CA 1".
- [x] Testes de contrato (CA 2): `OutboundWebhookContractVectorsTests` no ERP; `ErpContractTests` e `ErpEventSignatureVectorsTests` no Conecta (#7).
- [x] Rodada completa verde (09/12/2026, run 48264616617 no branch `feat/atd-99-e2e-piloto`): E2E 684 aprovados, 67 pulados, 0 falhas, 0 flaky; Vitest 1485; .NET 7256 em 15 lotes, 0 falhas.
- [x] Roteiro e modelo do relatório do piloto (CA 3 e 4): [piloto-f2-roteiro.md](../integracoes/conecta/piloto-f2-roteiro.md); runbooks: [ERP](../integracoes/conecta/runbook-erp.md) (novo) e Conecta §21.
- [ ] Piloto de 21/12 a 23/12 e relatório preenchido (`docs/integracoes/conecta/piloto-f2-relatorio.md`).

## Cobertura do CA 1 (09/12/2026)

**Abordagem decidida:** subir os dois sistemas reais juntos no CI é caro e frágil e não há infraestrutura para isso (o Conecta não tem CI). Cada lado prova o seu com o outro FALSO, e os dois falsos ficam presos ao mesmo contrato:

- **ERP:** E2E Playwright (`src/Web/e2e/conecta-f2.spec.ts` e `conecta-api.ts`) no padrão da INT-99 (`partner-connect-billing`): o backend em memória atende as telas pelo `mockApi`; um **Conecta falso** (servidor HTTP local do Node) faz o pareamento, o OAuth com PKCE S256 e `client_secret_basic`, o `ping`, as chamadas do integration-v1 com token e `Idempotency-Key`, a renovação (que entrega o segredo novo) e o `/oauth/revoke`, e recebe os avisos conferindo a assinatura (inclusive os 4 vetores de `vetores-assinatura-avisos-v1.json`); um **Inter falso** emite e paga o boleto. Roda só na rodada completa (`workflow_dispatch` e toda noite). As regras reais do ERP estão nos testes .NET de cada story.
- **Conecta:** testes de integração .NET (`tests/BemAquiAtende.Tests/PontaAPonta/`) que encadeiam os serviços reais do Conecta, do gatilho ao efeito final, contra o `ErpFalsoDoContrato`: ele responde no formato de `Contrato/openapi-integration-v1.json` (a cópia conferida por hash) e **confere cada chamada** do Conecta (rota, método, parâmetros, campos obrigatórios e desconhecidos do corpo); chamada fora do contrato falha o teste. Meta, WhatsApp e Inter são os dublês já existentes; EF InMemory.

| Fluxo | ERP (Playwright) | Conecta (.NET) |
|---|---|---|
| (a) pareamento, conexão, `ping` | Coberto: "Conectar" com código (formato inválido bloqueia), autorização com 2FA (errado e certo), troca do código, `ping`, "Conectado à conta…", "Enviar teste" entregue e assinado, "Trocar segredo" com dois `v1` e o segredo novo depois da renovação | Coberto: código → prévia → autorizar → retorno → `GET /connection`; aviso de teste; rotação sem perder aviso (dupla assinatura; segredo antigo aceito em 24 h e recusado depois) |
| (b) telefone, código, painel, 2ª via | Coberto pela API: busca pelo telefone e pelo documento (só o primeiro nome), código de identidade com erro e acerto, painel (cliente, pedidos, cobranças), 2ª via com PDF; cliente de outra pessoa dá 404 | Coberto: identificação sozinha pelo telefone; por documento → `identity-challenges` → código na conversa → `verify` → painel → 2ª via |
| (c) pedido até pago | Coberto: rascunho (idempotente), confirmar, cobrar no Inter falso, pago, avisos `billing_slip.*` e `sales_order.paid` assinados; Loja → Pedidos com o chip "Conecta" | Coberto: pedido, confirmação, aceite pelo botão, aviso só depois do aceite ("NotSent" antes), boleto enviado, aviso de pagamento |
| (d) SAIR por categoria e telas | Parcial (o lado do ERP): opt-out `transactional` aplica e cancela a pendente, `marketing` não aplica, VOLTAR limpa; marca do ERP chega ao Conecta (`whatsapp_opt_out.changed`, listagem só do que nasceu no ERP); sem conexão, 401 e nada pendente | Coberto: SAIR depois de aviso (só avisos) e de campanha (só marketing), sem mensagem recente (tudo), SAIR sem IA nem palavra-chave, janela alterada pela tela com auditoria, origem e prova na tela, contagem da campanha, bloqueio espelhado, VOLTAR sem recriar o aceite, opt-out ao ERP só com conexão ativa |
| (d2) SAIR sem ERP | Não se aplica (acontece inteiro no Conecta) | Coberto: SAIR e VOLTAR sem conexão, nenhuma linha na fila do ERP, nenhum job, nenhuma requisição ao ERP |
| (e) IA e "Sim, confirmo" | Parcial (o lado do ERP): pedido do aplicativo nasce rascunho, cobrar antes de confirmar dá 409 | Coberto: IA cria rascunho e resumo com botões; "sim, confirmo" digitado não confirma; o toque no botão confirma; nenhum `confirm` da IA com "A IA confirma e cobra" desligada |
| (f) WhatsApp do ERP pelo Conecta | Coberto: ligar o envio, código ao número de teste, Conecta lista, lê e devolve `sent` e `delivered` (não volta atrás; enviada dá 410), tela mostra "Entregue" e a cota | Coberto: `whatsapp_message.requested` → leitura → envio ao número de teste → `sent` com o `wamid` → `delivered` da Meta volta ao ERP → varredura pega aviso perdido |
| (g) desconectar e reconectar | Coberto: "Desconectar" no ERP (`app.disconnected` assinado, token antigo 401), reconectar pela tela, pedido anterior continua ligado e confirmável; desconexão pelo Conecta (`/oauth/revoke`) | Coberto: Conecta desconecta (`/oauth/revoke`), ERP revoga com aviso e sem aviso (401 e `invalid_grant`), reconexão com um só pedido e uma só conexão ativa |
| (h) pedido de orçamento | Coberto: `POST /quote-requests` cria o orçamento rascunho, idempotente; chip "Pelo Conecta" em Orçamentos | Coberto: formulário → `POST /quote-requests` → cartão com o número e o link do ERP → "Avisar o cliente" |

**Limites conhecidos dos testes (e o plano):**
- As telas do Conecta (Vue) não entram nos dois testes; ficam nos Vitest do Conecta e no piloto. Plano: Playwright no Conecta quando ele tiver CI.
- No Conecta, a releitura dos pedidos depois de reconectar é enfileirada pelo controller; o teste roda a releitura direto. A mensagem de campanha é gravada como marketing, sem o serviço de disparo.
- No ERP, os textos das telas vêm do backend simulado; as regras reais estão nos testes .NET de cada story (ATD-01 a ATD-07).
- O 2FA ao ligar o WhatsApp do ERP não é simulado no E2E (coberto no teste .NET da ATD-06a).

**Só o piloto valida (dependem de terceiros):** WhatsApp oficial e Meta reais (modelos aprovados, status reais, webhook assinado com o App Secret e o campo `user_preferences`), boleto e aviso de pagamento do Inter em homologação, os dois sistemas reais pela internet (DNS, certificados, `WebhookAllowedHosts`, relógio dentro da janela da assinatura), a IA real diante de injeções escritas por pessoas e a restauração de backup real.

**Divergências achadas:** nenhuma entre as chamadas do Conecta e o contrato. No lado dos testes do Conecta, o `FakeErpOrderApi.OrderJson` antigo devolvia `dates` incompleto (o contrato exige todas as datas de `IntegrationOrderDates`); corrigido. O `/connection` padrão do `FakeErp` antigo e o `PanelKit.Order` não trazem todos os campos do contrato; os fluxos novos usam o `ErpFalsoDoContrato`.

## Situação em 08/12/2026

Conferida no código dos dois repositórios (ERP f798ee20; Conecta 47d10ca2). O que falta:

- **CA 1, ERP e Conecta (em 08/12):** nenhum E2E (a a h, d2). Feito em 09/12/2026: ver "Cobertura do CA 1".
- **CA 2, feito em 08/12/2026 (ERP e Conecta #7, sem merge):**
  - **Contrato (Conecta):** `bemaqui-atende-api/tests/BemAquiAtende.Tests/Contrato/openapi-integration-v1.json` é a cópia do contrato do ERP, com SHA-256 fixo `dc28aa838259ea26e72655ecc9868ebad5b4bb1e3637823b3b935703dfb8514d` no `ErpContractTests` (quebras de linha normalizadas para LF). Se o ERP mudar o contrato, o teste falha e manda copiar o arquivo novo. O mesmo teste confere as 29 chamadas do cliente do Conecta (rota, método, parâmetros de consulta, campos do corpo e itens de `lines`) contra o contrato e varre o código: rota `/api/v1/integration` nova fora da tabela falha. Nenhuma divergência achada entre o cliente e o contrato.
  - **Assinatura (os dois lados):** `docs/integracoes/vetores-assinatura-avisos-v1.json` (ERP) e o mesmo arquivo em `Contrato/` (Conecta), com segredos de teste fictícios e 4 vetores (um segredo, ambiente de teste, rotação com dois `v1`, corpo com acentos). No ERP, `OutboundWebhookContractVectorsTests` confere que o `OutboundWebhookSigner` e o envio real (`PostAsync`, com os cabeçalhos) produzem exatamente os vetores. No Conecta, `ErpEventSignatureVectorsTests` confere que o recebedor (`ErpEventSignatureVerifier`) aceita os vetores e recusa corpo, hora, segredo e janela alterados. O SHA-256 do arquivo de vetores, fixo nos dois testes: `4450f561964bb24baa54c0c677a16c7eff9df2b94dbf988640830fc021b33408`.
  - **Como atualizar:** mudou o contrato ou os vetores no ERP, copie o arquivo para `Contrato/` do Conecta e troque o hash fixo no teste dos dois lados.
- **CA 3 e 4 (em 08/12):** sem roteiro nem relatório. Em 09/12/2026: roteiro, preparação, volta atrás e modelo do relatório em [piloto-f2-roteiro.md](../integracoes/conecta/piloto-f2-roteiro.md); falta rodar o piloto e preencher o relatório.
- **Dependências:** ATD-06a CA 11 e ATD-07 CA 17 com merge em 09/12 (ERP #424, Conecta #6); ATD-04 CA 2 (documento) segue aberta.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 27/11/2026 | 0.1 | Criada nas revisões de 27/11/2026 (arquitetura) para fechar a F2 com E2E e o roteiro do piloto. | Claude (planejamento) |
| 28/11/2026 | 0.2 | Decisão do PO de 28/11/2026: SAIR por categoria; VOLTAR geral; unificar com o opt-out existente do Conecta. O mantenedor (Thiago) revisa. E2E (d) cobre as categorias e o VOLTAR. | Claude (planejamento) |
| 28/11/2026 | 0.3 | Decisões do PO de 28/11/2026 (2ª rodada): janela configurável por tela; registro único de supressão com IsBlocked espelhado; telas de opt-out no Conecta; Conecta funciona sem o ERP. E2E (d) cobre telas, janela, contagem da campanha e o Conecta sem o ERP (d2). | Claude (planejamento) |
| 08/12/2026 | — | Status conferido contra o código dos dois repositórios: Draft, não iniciada. | Claude (auditoria) |
| 08/12/2026 | 0.4 | CA 2 feito: teste de contrato do Conecta (cópia do contrato por hash e chamadas do cliente) e vetores de assinatura compartilhados com teste nos dois lados. Só testes e documentação. | Claude (dev) |
| 09/12/2026 | 0.5 | CA 1 escrito nos dois lados com falsos presos ao contrato (abordagem e cobertura por fluxo em "Cobertura do CA 1"): E2E Playwright do ERP com Conecta e Inter falsos (`conecta-f2.spec.ts`, 8 testes) e testes ponta a ponta do Conecta com o `ErpFalsoDoContrato` (9 testes, a a h e d2). Roteiro e modelo do relatório do piloto (CA 3 e 4), runbook do ERP novo e §21 no runbook do Conecta. Rodada completa disparada. | Claude (dev) |
