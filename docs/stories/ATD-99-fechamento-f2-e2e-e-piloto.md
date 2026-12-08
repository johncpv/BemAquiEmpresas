# ATD-99 — Fechamento da F2: E2E ponta a ponta e roteiro do piloto

| Campo | Valor |
|---|---|
| ID | ATD-99 |
| Título | Fechamento da feature "Conecta ↔ BemAqui Empresas": um E2E por fluxo principal (ERP + Conecta + ERP falso do Inter e canal falso), a rodada completa do CI (`workflow_dispatch`, E2E e carga) verde antes do deploy, e o roteiro do piloto do BemAqui usando o próprio Conecta com o próprio ERP |
| Tamanho | P |
| Status | Parcial (08/12/2026): CA 2 (testes de contrato) feito, nos dois repositórios, em PR sem merge (ERP e Conecta #7); faltam os E2E (CA 1), a rodada completa, o roteiro e o relatório do piloto (CA 3 e 4) |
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
- [ ] E2E dos fluxos (CA 1).
- [x] Testes de contrato (CA 2): `OutboundWebhookContractVectorsTests` no ERP; `ErpContractTests` e `ErpEventSignatureVectorsTests` no Conecta (#7).
- [ ] Rodada completa verde antes do deploy de produção da F2.
- [ ] Roteiro e relatório do piloto (CA 3 e 4); runbooks dos dois lados atualizados.

## Situação em 08/12/2026

Conferida no código dos dois repositórios (ERP f798ee20; Conecta 47d10ca2). O que falta:

- **CA 1, ERP e Conecta:** nenhum E2E (a a h, d2). O ERP tem `src/Web/e2e` sem spec de Conecta, opt-out ou WhatsApp; o Conecta não tem Playwright.
- **CA 2, feito em 08/12/2026 (ERP e Conecta #7, sem merge):**
  - **Contrato (Conecta):** `bemaqui-atende-api/tests/BemAquiAtende.Tests/Contrato/openapi-integration-v1.json` é a cópia do contrato do ERP, com SHA-256 fixo `dc28aa838259ea26e72655ecc9868ebad5b4bb1e3637823b3b935703dfb8514d` no `ErpContractTests` (quebras de linha normalizadas para LF). Se o ERP mudar o contrato, o teste falha e manda copiar o arquivo novo. O mesmo teste confere as 29 chamadas do cliente do Conecta (rota, método, parâmetros de consulta, campos do corpo e itens de `lines`) contra o contrato e varre o código: rota `/api/v1/integration` nova fora da tabela falha. Nenhuma divergência achada entre o cliente e o contrato.
  - **Assinatura (os dois lados):** `docs/integracoes/vetores-assinatura-avisos-v1.json` (ERP) e o mesmo arquivo em `Contrato/` (Conecta), com segredos de teste fictícios e 4 vetores (um segredo, ambiente de teste, rotação com dois `v1`, corpo com acentos). No ERP, `OutboundWebhookContractVectorsTests` confere que o `OutboundWebhookSigner` e o envio real (`PostAsync`, com os cabeçalhos) produzem exatamente os vetores. No Conecta, `ErpEventSignatureVectorsTests` confere que o recebedor (`ErpEventSignatureVerifier`) aceita os vetores e recusa corpo, hora, segredo e janela alterados. O SHA-256 do arquivo de vetores, fixo nos dois testes: `4450f561964bb24baa54c0c677a16c7eff9df2b94dbf988640830fc021b33408`.
  - **Como atualizar:** mudou o contrato ou os vetores no ERP, copie o arquivo para `Contrato/` do Conecta e troque o hash fixo no teste dos dois lados.
- **CA 3 e 4, ERP e Conecta:** sem roteiro nem relatório do piloto (21/12 a 23/12); existe só o plano geral e o runbook do Conecta.
- **Dependências abertas:** ATD-06a CA 11 e ATD-07 CA 17 (sentido ERP para Conecta) em PR (ERP #424, Conecta #6); ATD-04 CA 2 (documento).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 27/11/2026 | 0.1 | Criada nas revisões de 27/11/2026 (arquitetura) para fechar a F2 com E2E e o roteiro do piloto. | Claude (planejamento) |
| 28/11/2026 | 0.2 | Decisão do PO de 28/11/2026: SAIR por categoria; VOLTAR geral; unificar com o opt-out existente do Conecta. O mantenedor (Thiago) revisa. E2E (d) cobre as categorias e o VOLTAR. | Claude (planejamento) |
| 28/11/2026 | 0.3 | Decisões do PO de 28/11/2026 (2ª rodada): janela configurável por tela; registro único de supressão com IsBlocked espelhado; telas de opt-out no Conecta; Conecta funciona sem o ERP. E2E (d) cobre telas, janela, contagem da campanha e o Conecta sem o ERP (d2). | Claude (planejamento) |
| 08/12/2026 | — | Status conferido contra o código dos dois repositórios: Draft, não iniciada. | Claude (auditoria) |
| 08/12/2026 | 0.4 | CA 2 feito: teste de contrato do Conecta (cópia do contrato por hash e chamadas do cliente) e vetores de assinatura compartilhados com teste nos dois lados. Só testes e documentação. | Claude (dev) |
