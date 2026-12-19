# DEMO-10 — Roteiro de dados: indústria sob encomenda (Amostra Plataformas e Estruturas)

| Campo | Valor |
|---|---|
| ID | DEMO-10 |
| Título | Roteiro `factory`: dois produtos configuráveis, 14 orçamentos, 5 contratos, 38 OS com apontamentos diários, compras por projeto com o aço 12% mais caro, instalação terceirizada com NFS-e, recebimento em três marcos e um projeto que fecha com 17% de margem contra 28% orçados |
| Tamanho | G |
| Entrega | Ambientes de demonstração — roteiros de dados por ramo |
| Status | Em revisão (PR, 15/12/2026) |
| Requisitos | [Dados por ramo](../demo/02-dados-por-ramo.md) §6 e regras gerais · [roteiro de apresentação](../demo/03-roteiros-de-apresentacao.md) §6 · [lacunas](../demo/01-lacunas-por-ramo.md) §6 · [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §5 |
| Dependências | DEMO-03 (motor) e DEMO-04 (tenants) |
| Bloqueia | DEMO-0z |
| Repositórios | ERP |
| Ordem | 5 da frente DEMO (Fase 2, primeiro ramo) |

## User story
Como **quem apresenta o BemAqui para indústria sob encomenda**, quero **uma empresa de exemplo com 90 dias de história coerente e um problema financeiro escondido nos números**, para **mostrar em 15 minutos o que o dono não enxerga hoje**.

## Contexto
- É o ramo mais completo e o primeiro a entrar. Substitui a montagem manual do tenant `demo` ([operação demo](../apresentacao/operacao-demo.md), 17 etapas), que serve de referência de ordem dos casos de uso. **Não reaproveita nome, produto, cliente nem fornecedor da Konebras.**
- O módulo `configurator` é liberado por exceção manual (DEMO-04).
- Existem: configurador com regras, orçamento, contrato e projeto, estrutura e roteiro pela configuração, OS e Kanban, apontamento no app do operador (PIN), capacidade e Gantt, qualidade, compras com cotação, expedição com romaneio, OS de instalação, NFS-e, recebíveis por marco, boleto, folha calculada, custo orçado × real.
- Não existem: MRP, Bloco K, portal do cliente, assinatura digital.

## Critérios de aceite

### Cadastro
1. **Dado** o modelo vazio, **quando** `SeedAsync` roda, **então** existem os 2 produtos configuráveis (Plataforma de carga PC e Mezanino MZ) com perguntas, regras, casos de teste e revisão liberada; 160 itens; 3 estruturas padrão; o roteiro de 7 etapas; 6 postos; 22 funcionários (12 operadores com PIN); 24 clientes; 20 fornecedores; 3 instaladores; 7 usuários por papel (teste: integração de contagem; os casos de teste do configurador passam).

### Movimento
2. **Dado** os 90 dias, **quando** o roteiro roda, **então** nascem 14 orçamentos pelo configurador (5 viram contrato, 3 recusados, 6 em negociação), 5 projetos nos estágios descritos (2 entregues e instalados, 2 em fabricação com um atrasado, 1 em engenharia) e 38 OS (teste: carga, por contagem e estágio).
3. **Dado** um dia útil, **quando** `RunDayAsync` roda, **então** os operadores apontam as etapas das OS em andamento pelo caso de uso do app do operador, respeitando o roteiro e a capacidade dos postos; há uma reprovação de qualidade na pintura com retrabalho de 46 horas no projeto PC-2 (teste: integração de um dia; integração do retrabalho).
4. **[Dinheiro]** **Dado** as compras dos projetos, **quando** são lançadas, **então** passam por cotação e pedido vinculados ao projeto; o aço sobe 12% em D-50, depois de dois contratos fechados (teste: integração).
5. **[Dinheiro]** **Dado** os contratos, **quando** são aprovados, **então** geram os recebíveis de 40%, 40% e 20% com boleto (banco simulado ou sandbox, D5); uma parcela de R$ 59.200 fica vencida há 12 dias (teste: integração).
6. **[Fiscal]** **Dado** os dois projetos entregues, **quando** o roteiro fatura, **então** a NF-e do equipamento e a NFS-e da instalação saem em homologação pelo emitente de teste, na série da empresa (teste: integração com o emissor simulado; uma conferência manual em homologação registrada no PR).

### Números-alvo e momento uau
7. **[Dinheiro]** **Dado** o projeto "PC-2 Logística Exemplo", **quando** abro orçado × real, **então** a margem orçada é 28% e a real 17%, com a diferença explicada pelo aço e pelas horas de retrabalho, em ±2 pontos (teste: carga).
8. **Dado** a capacidade, **quando** abro a ocupação, **então** a fábrica está em cerca de 82% e a solda passa de 100% em duas semanas (teste: carga).
9. **[Dinheiro]** **Dado** o fluxo de caixa projetado, **quando** abro, **então** há um vale de cerca de R$ −38.000 na sétima semana à frente (teste: carga, ±10%).
10. **Dado** `OpenTodayAsync`, **quando** a vitrine abre, **então** há uma OS atrasada no Kanban e no Painel da TV, operadores com etapa em andamento e um orçamento em rascunho pronto para configurar na apresentação (teste: integração).

### Aposentar a montagem manual
11. **Dado** o `demo-industria` no ar e o roteiro de apresentação conferido, **quando** a story fecha, **então** `docs/apresentacao/operacao-demo.md` ganha o aviso de que foi substituído pelo roteiro em código, e o tenant `demo` antigo é desativado com o OK do PO (teste: revisão).

### Regras de todo roteiro
- **Dado** o roteiro, **quando** o teste de arquitetura e o de nomes rodam, **então** ele só chama casos de uso, nenhum nome bate com a lista proibida, e-mails terminam em `.example` e documentos são da lista de teste (teste: os da DEMO-03, sem teste novo).
- **Dado** o roteiro rodado duas vezes, **quando** comparo, **então** os totais são iguais (teste: o de determinismo da DEMO-03, com este roteiro num período de 7 dias).
- **Dado** uma lacuna do ramo, **quando** o roteiro é escrito, **então** ele **não** simula a funcionalidade que não existe; o contorno usado é o descrito em [lacunas](../demo/01-lacunas-por-ramo.md).
- **Dado** os usuários por papel, **quando** cada um faz login na vitrine, **então** vê só o que o grupo permite; grupo que não vem do pacote do perfil é criado pelo roteiro, pelo caso de uso de grupos (teste: integração de um login por papel).
- **Dado** o roteiro de apresentação do ramo, **quando** alguém do time o executa na vitrine com cronômetro, **então** cada passo abre a tela e mostra o dado descrito, dentro do tempo; o que divergir é corrigido no roteiro de dados ou no de apresentação, no mesmo PR.

## Permissões
Nenhuma ação nova no catálogo. O roteiro cria usuários e grupos pelos casos de uso do Identity; só roda em empresa de demonstração e só pelo motor (super admin ou job).

## Plano de testes
- **Integração (Testcontainers), com 7 dias de roteiro:** cadastros criados; um dia gera as contagens esperadas; números-alvo proporcionais dentro da tolerância; login por papel.
- **Carga (`[Trait(LoadTest.Trait, LoadTest.Value)]`, só na rodada completa):** os 90 dias inteiros, com o tempo registrado e os números-alvo do mês fechado em ±5%.
- Sem E2E aqui: o E2E da vitrine é da DEMO-0z.

## Fora do escopo
- Implementar qualquer lacuna do ramo. Material comercial (slides, vídeo).

## Riscos
- **Vale de caixa relativo a hoje:** depende de datas futuras; o avanço diário mantém os marcos à frente (o roteiro abre um contrato novo a cada 18 dias, em ciclo).
- **Configurador:** as regras dos dois produtos são conteúdo novo; ficam versionadas com os casos de teste.

## Perguntas [PO]
- Plataforma de carga e mezanino servem como produtos de exemplo, ou o PO prefere outro produto sob encomenda (portões, esquadrias, móveis)? **Recomendação:** manter; ficam perto do que o configurador já prova, sem usar o produto da Konebras.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita a partir da especificação de dados e do roteiro de apresentação. | Claude |
| 15/12/2026 | 0.2 | Roteiro em código (`src/Demo/BemAqui.DemoScripts/Industria`), testes de 7 dias (PR) e de 90 dias (carga). Configurador liberado por exceção só na demo da indústria. Roteiro de apresentação conferido com as telas de hoje (docs/demo/03 §6). Lacunas encontradas: boleto, NF-e e NFS-e não saem enquanto D4 e D5 não ligarem os ambientes de teste; a folha não é rodada (o fechamento exige tabelas e cálculo do mês), então o fluxo de caixa não tem a folha; o planejamento finito não passa de 100% (a solda aparece lotada, não acima); o PIN exige aparelho registrado; a expedição não é simulada; o contrato novo a cada 18 dias (risco do vale relativo a hoje) fica para depois. | Claude |
| 15/12/2026 | 0.3 | Números do teste de 90 dias: PC-2 de 28% para 17,95% (estouro de R$ 16.776), parcela de R$ 66.788 vencida, vale de R$ −37.485 na 7ª semana; 90 dias em cerca de 2,5 min no CI. Ajustes para fechar os números com dado coerente: política de preço pelo custo médio (sem ela o memorial do configurador custava zero), custo-hora com encargos, estouro da solda e montagem nos conjuntos do PC-2, MZ-2 com parcela de 50% numa data combinada e o investimento de uma dobradeira no trimestre. Achados fora do roteiro: (1) o rascunho de requisição diz "BOM não liberada" na revisão 0 (`MaterialRequisitionService.Views`: `BomRevision > 0`); (2) o modelo não tem host e os casos de uso que montam link de e-mail falhavam (o motor passa a usar o host da vitrine); (3) refazer o modelo no mesmo servidor falha no ALTER ROLE (42501), e o teste de determinismo fica pulado até o motor corrigir; (4) o despachante do outbox do host web disputa as linhas com o roteiro (deadlock 40P01) e entregaria eventos com o relógio real. Não coberto: login por papel e a ocupação de 82%. | Claude |
| 19/12/2026 | 0.4 | **Calibragem: o teste de carga falhava na `main`** (menor saldo de R$ −78.375; alvo de R$ −38.000 ± 12.000). **Causa:** o fluxo de caixa projetado, relativo a hoje, é o mesmo em qualquer data, menos as contas fixas, que venciam nos dias 10, 15 e 20 do calendário; e a segunda parcela do aço do MZ-2 (dia 138 da história) caía dentro do vale, 4 dias antes da parcela combinada do MZ-2 (dia 142). O menor fechamento de semana pegava esse fundo (≈ −78 mil) quando um domingo caía nesses 4 dias, ou as contas do fim do horizonte nos outros casos: de R$ −43 mil a R$ −104 mil conforme a data. **Correção (roteiro versão 2):** o dia do vencimento das contas fixas sai do dia da apresentação (apresentação + 36, 38 e 40 dias, limitado ao dia 28: `IndustriaData.BillDueDay`), então cada conta vence duas vezes antes do vale e nenhuma dentro dele; a compra do aço do MZ-2 passou do dia 76 para o 71, e a segunda parcela abre o vale sempre 43 dias depois da apresentação, 9 dias antes da parcela do MZ-2 (sempre com um domingo dentro, semana 7 ou 8); o saldo de implantação passou de R$ 40 mil para R$ 106 mil, o que leva o vale a R$ −37.775 em qualquer data (7ª ou 8ª semana, conforme o dia da semana; conferido em 11 datas no CI); o prazo das negociações sai de um sorteio do dia da história (`DemoDay.Stream`), não da data. O `DemoCalibrationTests` confere sem banco, em sete datas, que as contas ficam fora do vale e que o vale começa e termina nos mesmos dias. Os números da apresentação não mudaram (vale de cerca de R$ −38 mil na sétima semana). | Claude |
