# DEMO-03 — Motor de roteiros de dados, banco-modelo e volta diária da vitrine

| Campo | Valor |
|---|---|
| ID | DEMO-03 |
| Título | Um motor que executa **roteiros de dados em código**, pelos **casos de uso**, com relógio do dia simulado e resultado determinístico; um **tenant-modelo** por ramo, que avança um dia por madrugada; e o job que **recria a vitrine a partir do modelo** toda noite, sem nunca deixá-la pela metade |
| Tamanho | G |
| Entrega | Ambientes de demonstração — Fase 1 (fundação) |
| Status | Em revisão (motor no PR; roteiros de ramo nas DEMO-05 a 10) |
| Requisitos | [ADR 0063](../adr/0063-ambientes-de-demonstracao.md) §3 e §5 · [dados por ramo](../demo/02-dados-por-ramo.md) (regras gerais e volume) · `docs/operacao/provisionamento.md` |
| Dependências | DEMO-02 |
| Bloqueia | DEMO-05 a DEMO-10 |
| Repositórios | ERP |
| Ordem | 3 da frente DEMO |

> **Texto de tela.** Plataforma → Demonstração: lista por ramo com "Modelo: 92 dias, roteiro v3, avançou hoje às 03:04" · "Vitrine: restaurada hoje às 03:21" · botões **"Restaurar a vitrine agora"** e **"Recarregar o laboratório do modelo"** (confirmação digitando a chave da empresa) → **"Restaurada"** / **"Recarregado"**. Vitrine em preparo: "Ambiente de demonstração em preparo. Volte em alguns minutos."

## User story
Como **quem apresenta o BemAqui**, quero **abrir a vitrine de manhã e encontrá-la sempre igual, com a história em dia até ontem**, para **apresentar sem preparar nada e sem medo de estragar**.

## Contexto (conferido no código em 14/12/2026)
- Provisionamento em etapas com log (`ProvisioningService`), role `bemaqui_provisioner` (`CREATEDB`, `CREATEROLE`, não superuser), banco `tenant_<chave>` com dono `tenant_<chave>`.
- O `TenantMigrator` migra todos os tenants do catálogo no deploy; os seeds são idempotentes; os pacotes por perfil (`BusinessProfileSeeds.cs`, `ProfileSeedPackages.cs`) trazem só cadastros base.
- Jobs Hangfire sempre recebem `tenantId`. A resolução de tenant recarrega por NOTIFY; permissões ficam em cache versionado.
- Não existe "zerar" uma empresa (INT-12c não foi feita). Arquivos ficam em pasta por id do tenant.
- Não há seeder de demonstração: o tenant `demo` atual é montado à mão em 17 etapas ([operação demo](../apresentacao/operacao-demo.md)).
- Simuladores de banco e de emissor existem (INT-12b).

## Glossário
- **Roteiro de dados:** `IDemoScript`, com `SeedAsync`, `RunDayAsync(dia)` e `OpenTodayAsync`.
- **Modelo:** tenant `modelo-<ramo>`, sem domínio, fonte da vitrine e do laboratório.
- **Versão do roteiro:** número no código; mudou, o modelo é refeito.

## Critérios de aceite

### Spike do relógio (primeiro passo, com resultado escrito na story)
1. **Dado** os casos de uso que os roteiros vão chamar (vender no PDV, abrir e fechar caixa, pedido de venda, compra e recebimento, contas a pagar e a receber, baixa, orçamento, projeto, OS e apontamento, folha), **quando** executados com o relógio de escopo num dia passado, **então** o spike lista quais gravam a data do dia simulado e quais usam a hora do sistema por fora do `TimeProvider`; os de fora são corrigidos nesta story ou viram limite declarado, com a lista no Change Log (teste: integração por caso de uso, conferindo a data gravada).

### Motor
2. **Dado** um roteiro, **quando** o motor o executa, **então** só resolve serviços de aplicação e contratos dos módulos; referência a `DbContext`, a `Infrastructure` de módulo ou a SQL falha o teste de arquitetura (teste: `Architecture.Tests`).
3. **Dado** o mesmo ramo, a mesma versão e o mesmo dia, **quando** o roteiro roda duas vezes em bancos vazios, **então** produz os mesmos documentos, valores e totais (teste: integração comparando totais e contagens).
4. **Dado** o roteiro em execução, **quando** um caso de uso geraria efeito externo, **então** usa os simuladores (banco e emissor) pelo escopo "roteiro"; nada chama a rede, exceto as notas marcadas para homologação, limitadas por ramo (teste: integração com o detector de saída).
5. **[Segurança]** **Dado** um tenant que não é `demo`, **quando** qualquer comando do motor é chamado nele, **então** recusa antes de resolver qualquer serviço; teste explícito com a chave `konebras` e com uma empresa de teste (teste: integração).
6. **Dado** os nomes usados nos roteiros, **quando** o teste de nomes roda, **então** nenhum texto bate com a lista de nomes proibidos do repositório, todo e-mail termina em `.example` e todo CPF ou CNPJ é da lista de documentos de teste (teste: unidade varrendo os dados dos roteiros).

### Modelo
7. **Dado** um ramo sem modelo, **quando** rodo `demo model build --branch <ramo>`, **então** o tenant `modelo-<ramo>` é provisionado, o roteiro semeia os cadastros e roda os 90 dias até ontem, e o catálogo guarda a versão do roteiro e o último dia gerado (teste: integração com um roteiro mínimo de teste, de 5 dias).
8. **Dado** um modelo em dia, **quando** o job `demo.model.advance(tenantId)` roda às 03:00, **então** executa só o dia de ontem; se pulou noites, executa os dias que faltam; se a versão do roteiro mudou ou a história passou de 120 dias, refaz do zero (teste: integração de cada caso).
9. **Dado** um deploy com migration nova, **quando** o `TenantMigrator` roda, **então** o modelo é migrado como qualquer tenant, e a vitrine restaurada depois nasce no schema atual (teste: integração).

### Volta diária
10. **Dado** a vitrine de um ramo, **quando** o job `demo.showcase.restore(tenantId)` roda, **então**, nesta ordem: marca "em preparo" (a API responde 503 `demo_preparing` com a mensagem); guarda o próximo número de cada série fiscal; encerra as conexões; apaga o banco; recria a partir do modelo (`CREATE DATABASE … TEMPLATE`); ajusta o dono; apaga os arquivos da vitrine e copia os do modelo; reaplica os números fiscais pelo caso de uso; roda `OpenTodayAsync`; invalida os caches de tenant e de permissões; roda a fumaça (login do dono e painel); reativa. Cada etapa grava início, fim e resultado, como o provisionamento (teste: integração ponta a ponta com roteiro mínimo).
11. **Dado** uma falha em qualquer etapa, **quando** acontece, **então** a vitrine continua "em preparo", o job tenta mais duas vezes com espera, e sai alerta de plataforma com a etapa; nunca reativa sem a fumaça verde (teste: integração injetando falha em três etapas).
12. **Dado** o que alguém fez na vitrine ontem (vendas, cadastros, arquivos enviados, senha), **quando** a restauração termina, **então** nada disso existe mais, e as sessões abertas caem no login (teste: integração).
13. **Dado** os seis ramos, **quando** a madrugada roda, **então** os jobs rodam **um ramo por vez** e o conjunto termina dentro de 60 minutos com os volumes de [dados por ramo](../demo/02-dados-por-ramo.md); a medição do supermercado fica registrada (teste: `[Trait(LoadTest.Trait, LoadTest.Value)]`, na rodada completa).
14. **Dado** o laboratório, **quando** a madrugada roda, **então** ele não é tocado; "Recarregar o laboratório do modelo" só pelo super admin, com a chave digitada, e faz `pg_dump` antes (teste: integração).

### Operação
15. **Dado** a Plataforma → Demonstração, **quando** abro, **então** vejo por ramo o estado do modelo, da vitrine e do laboratório, a última execução com as etapas, e as ações manuais; estados de carregando, vazio e erro; ajuda da tela escrita (teste: Vitest; cobertura de ajuda).
16. **Dado** o dump antes do deploy e o backup, **quando** rodam, **então** pulam os tenants de papel `showcase` e `model` e incluem os `lab` (teste: revisão do script; teste do filtro).

## Resultado do spike do relógio (15/12/2026)
- **Como o relógio entra:** um único `TimeProvider` na aplicação (`ScopedTimeProvider`), registrado no Host antes dos módulos. Todo `TryAddSingleton(TimeProvider.System)` dos módulos vira nada. Dentro do quadro do roteiro (`ScriptScope`, por `AsyncLocal`), ele devolve a hora simulada; fora do quadro, a do sistema. Request de usuário nunca abre quadro.
- **Quem age:** o `HttpCurrentUser`, sem request (job), devolve o ator do quadro. A auditoria e as regras de quem aprova enxergam o usuário do papel.
- **Usam o `TimeProvider` (gravam o dia simulado):** vender no PDV, abrir e fechar caixa, pedido de venda, compra e recebimento, contas a pagar e a receber, baixa, orçamento, projeto (`ProjectStageService`), OS e apontamento (`LaborWorkflow`) e folha. A varredura não achou `DateTime.UtcNow` nesses casos de uso, nem `now()` como padrão de coluna no `TenantDbContext`. O teste `DemoEngineTests` confere o relógio e o ator dentro de cada dia.
- **Usam a hora do sistema por fora (limite declarado, não corrigido aqui):**
  - `PermissionService`: `valid_from` do retrato de permissões. Não é dado de negócio.
  - `BillingSlipProcessor`: cancelamento de boleto sem data, só no simulador.
  - Emissor HTTP, tokens e pedidos dos canais, aplicativo parceiro e webhooks: barrados na demonstração.
- **Jobs agendados pelo próprio roteiro** (`Schedule` com atraso) rodam depois, na hora real e fora do quadro. O motor entrega o outbox dentro do dia, mas os roteiros não devem depender de job agendado.
- **Arquivos:** os arquivos ficam no disco por caminho relativo, fora do banco. A cópia do banco leva as referências, mas não os arquivos. Por isso, nesta versão, **os roteiros não gravam arquivos** e a restauração não copia arquivos. O que um visitante sobe na vitrine fica órfão no disco até a limpeza: é limite declarado, com limpeza a fazer.
- **Numeração fiscal:** com o emissor simulado (D5), a série recomeça todo dia, sem efeito na SEFAZ. Guardar e reaplicar os números entra junto com a homologação pelo emitente de teste (D4).

## Decisões de implementação
- O motor e os roteiros ficam em `src/Demo/BemAqui.DemoScripts`, fora de `src/Modules`. Os roteiros chamam serviços de aplicação de vários módulos, e a regra da ADR 0006 só deixa um módulo ver o `Contracts` de outro. O projeto compõe como o Host e nunca referencia `Infrastructure`, EF ou Npgsql (`DemoScriptRulesTests`).
- A única operação de banco fica atrás de `IDemoDatabaseAdmin`, na Plataforma.
  - Roda com o role próprio `bemaqui_demo_admin` (`ConnectionStrings:DemoAdmin`). Ele tem CREATEDB, mas não CREATEROLE nem SUPERUSER, e é membro só dos roles das demonstrações; o provisionamento de cada demonstração concede o role. Sem essa connection string, a demonstração não roda.
  - A cópia nasce como `<alvo>_novo` por `CREATE DATABASE … TEMPLATE`. Numa transação só, `REASSIGN OWNED` e `DROP OWNED` tiram o role do modelo da cópia e o banco do modelo volta ao dono dele.
  - Só então os nomes são trocados: o banco atual vira `_antes` no laboratório e `_velho` na vitrine, apagado no fim.
  - Refazer o modelo apaga os bancos dele, mas o role fica, porque o `bemaqui_demo_admin` não tem CREATEROLE e o provisionamento só alinha a senha do role.
  - Só aceita bancos `tenant_demo_*`, `tenant_lab_*` e `tenant_modelo_*` (com os sufixos `_novo`, `_velho` e `_antes`) e roles sem sufixo.
- O **CLI só enfileira** (`demo model build`, `demo showcase restore`, `demo lab reload`). O roteiro roda no servidor de jobs da API, que compõe todos os módulos e o relógio. A senha comum vem de `BQ_DEMO_PASSWORD` ou de `--password-file`; só o hash vai para a fila. Para refazer o modelo do zero, o motor reaproveita o hash do dono.
- Na recarga, o laboratório anterior fica como banco `_antes`, renomeado e não copiado: é mais rápido que um `pg_dump`, e a imagem da API não tem o binário. Se a última recarga falhou (o laboratório fica em preparo, porque recarga que falha nunca reativa) ou ainda está em andamento, outra recarga é recusada (`demo_lab_review`), porque apagaria a `_antes`. Quem opera confere pelo runbook e reativa.
- **Trava por ramo:** gerar, avançar, restaurar e recarregar seguram `pg_try_advisory_lock` do ramo durante a operação. A ação da Plataforma e o CLI recusam com 409 `demo_busy` (código de saída 2) quando há execução em andamento no ramo nas últimas 6 horas.
- **Madrugada:** um job só percorre os ramos em sequência, com a trava de cada ramo. Falha num ramo vira alerta e o ramo seguinte roda; a vitrine que falhou ganha nova tentativa em 10 minutos.
- **Quadro do roteiro:** só abre em tenant de demonstração resolvido no escopo. O ator só vale quando o tenant do escopo é o do quadro. Ao sair, o quadro fica fechado, inclusive para fluxos que capturaram o contexto lá dentro.
- **Auditoria:** a ação da Plataforma e o CLI gravam o pedido antes de enfileirar, e a recusa também, com o código.

## Regras de negócio e técnicas
- O relógio simulado existe só no escopo do job do roteiro; nenhum request de usuário o enxerga.
- `CREATE DATABASE … TEMPLATE` é a única operação fora dos casos de uso: copia um banco inteiro que os casos de uso produziram.
- Um ramo por vez; limite de tempo por job; sem paralelismo na VPS de produção.
- Numeração legível (ORC-2026-0001) segue o ano do dia simulado.

## O que muda
- **Projeto novo `src/Modules/Demo/`** (5 camadas): motor, contrato `IDemoScript`, jobs, comandos de CLI (`demo model build`, `demo showcase restore`, `demo lab reload`).
- **Catálogo:** `demo_models` (ramo, versão do roteiro, último dia) e `demo_runs` (execuções e etapas).
- **Plataforma:** tela Demonstração.
- **Scripts:** `deploy-saas.sh` e o backup pulam vitrine e modelo.
- **Permissões:** só super admin; nenhuma ação nova de tenant.

## Plano de testes
- **Unidade:** gerador determinístico; sazonalidade; decisão avançar × refazer.
- **Integração (Testcontainers), `DemoEngineTests` e `DemoShowcaseRestoreTests`:** com um roteiro mínimo de teste (o motor não depende dos roteiros de ramo).
- **Arquitetura:** roteiro sem acesso a banco; `DependencyGraphTests`.
- **Carga:** janela da madrugada.

## Fora do escopo
- Os roteiros de cada ramo (DEMO-05 a 10). DNS e criação dos tenants no servidor (DEMO-04). Zerar empresa de teste de parceiro (INT-12c), que pode reaproveitar a restauração depois.

## Riscos
- **Relógio:** é o maior risco técnico; por isso o spike vem primeiro e pode mudar o tamanho da story.
- **Conexão presa no modelo** impedindo o `TEMPLATE`: o modelo não tem host; o job encerra conexões; plano B é `pg_dump | pg_restore`.
- **Eventos do outbox e jobs disparados pelo roteiro** rodando fora do relógio: o motor drena o outbox do tenant dentro do escopo antes de fechar o dia.
- **Tempo de geração do supermercado:** medido aqui com volume sintético, decidido na DEMO-07 (D9).

## Perguntas [PO]
- **D10** O laboratório recebe o dia de ontem? **Recomendação: não.**
- Horário da volta: 03:00? **Recomendação: sim**, depois do backup e antes do horário comercial.
- "Restaurar a vitrine agora" durante o dia, para quem bagunçou antes de uma apresentação? **Recomendação: sim**, só super admin; leva poucos minutos.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 15/12/2026 | 0.1 | História escrita a partir da ADR 0063 e da leitura do provisionamento. | Claude |
| 15/12/2026 | 0.2 | Spike do relógio e motor entregues: relógio de escopo e ator do roteiro; `demo_models` e `demo_runs`; geração e avanço do modelo, que é refeito com versão nova ou história acima de 120 dias; restauração da vitrine e recarga do laboratório por TEMPLATE, com as etapas registradas e alerta na falha; madrugada, um ramo por vez; CLI; ações "Restaurar a vitrine agora" e "Recarregar do modelo" na Plataforma, com a chave digitada e auditoria; usuários de demonstração prontos (sem convite); testes `DemoEngineTests` e `DemoScriptRulesTests`.. Pendentes: tela Plataforma → Demonstração (CA 15), filtro do dump e do backup (CA 16), carga da madrugada (CA 13) e reaplicação da numeração fiscal (com a D4). | Claude |
| 15/12/2026 | 0.3 | Revisão de segurança do #484 corrigida:
- M1: trava por ramo e 409 `demo_busy`.
- M2: cópia ao lado com troca de nomes, e recarga recusada depois de uma falha.
- M3: madrugada num job só, com try/catch por ramo.
- B1: role `bemaqui_demo_admin` com connection string própria, e falha fechada sem ela.
- B2: posse numa transação, com `DROP OWNED`; o modelo é refeito depois das cópias.
- B5: quadro preso ao tenant de demonstração.
- B6: auditoria antes de enfileirar e na recusa, também no CLI.
- B7: senha do dono conferida antes de apagar o modelo.
- B8: demonstração ligada conferida na restauração e nas ações.

Testes novos: restaurar durante o avanço é recusado; o laboratório recarrega e o modelo é refeito depois das cópias.

Fica registrado: B3, o hash da senha nos argumentos do job do Hangfire. O risco é baixo, porque é hash PBKDF2 de uma senha que só abre as demonstrações e o painel do Hangfire é só do super admin; a mudança fica para depois. | Claude |
