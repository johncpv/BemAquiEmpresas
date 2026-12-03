# MKT-01z — Homologação com usuários de teste, E2E do fluxo principal e roteiro de implantação

| Campo | Valor |
|---|---|
| ID | MKT-01z |
| Título | Fechamento da feature: as 37 histórias conferidas por entrega (M0 a M5), o conector do Mercado Livre homologado com usuários de teste do canal, um E2E por fluxo principal com o conector de teste, e a implantação por um roteiro escrito, com piloto, primeira nota real acompanhada e volta atrás |
| Tamanho | P |
| Status | Ready (revisada em 03/12/2026; aguarda as decisões [PO] de duvidas.md) |
| Requisitos | [Revisão independente](../integracoes/marketplaces/05-revisao.md) §2 (entregas e histórias), §4 (A-13), §6 e §8 (itens 1, 5 e 6) · [Plano de marketplaces](../integracoes/marketplaces/00-plano.md) §1.4, §3, §7, §8 e §10 · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §5.1 (conector de teste) e §8 · [fluxos](../integracoes/marketplaces/03-fluxos.md) §15 · [telas](../integracoes/marketplaces/04-telas.md) §2 e §14 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §4 (linha "Testes") e §6 · [cadastros](../integracoes/cadastros/00-pre-requisitos.md) e [Mercado Livre](../integracoes/cadastros/01-mercado-livre.md) · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) (Testes) · [dúvidas](../integracoes/marketplaces/duvidas.md) D-01, D-19 e D-20 · `CLAUDE.md` (E2E por feature) |
| Dependências | As outras 36 histórias (lista abaixo) · MKT-000 em especial (aplicativo cadastrado, D-01, e respostas gravadas) · VND-02b-1, VND-02b-2, VND-02b-3 e o DIFAL, para as entregas M2 e M4 |
| Bloqueia | Deploy de homologação e de produção de cada entrega; MKT-02 em diante |
| Repositórios | ERP |
| Ordem / Marco | Fechamento (executada uma vez por entrega, de M1 a M5) |

> **Regra do repositório.** E2E é por feature, não por história: este é o único lugar da feature que escreve e roda Playwright. A rodada completa do CI (`workflow_dispatch`: E2E e carga) precisa estar verde antes do deploy de homologação de cada entrega.

## User story
Como **PO do BemAqui**, quero **a integração com o Mercado Livre provada de ponta a ponta, entrega por entrega, e com um roteiro de implantação que se possa desfazer**, para **ligar o primeiro lojista sem risco para a conta dele no canal nem para as outras empresas**.

## Contexto (conferido no código em 03/12/2026)
- **E2E e carga não rodam no PR:** o CI do PR roda unidade, integração, arquitetura, Vitest, lint e build; E2E e carga ficam na rodada completa, à mão (`workflow_dispatch`) e toda noite na `main` (`.github/workflows/ci.yml:5-13` e `:165-169`). Os E2E moram em `src/Web/e2e/*.spec.ts`, com `src/Web/playwright.config.ts`. A revisão pede um bloco próprio do CI para os testes do módulo (A-13), criado na MKT-00a.
- **O conector de teste** (`test`) é entregue na MKT-00a, só para os testes (modelo §5.1). É ele que o E2E usa: nenhum teste automatizado fala com canal real.
- **O Mercado Livre não tem ambiente de teste**, pelo levantamento (benchmark §4): há usuários de teste, criados pela API, **em produção**, que só negociam entre si. A MKT-000 confere a quantidade e as regras na documentação oficial.
- **Nada foi enviado nem aprovado em canal algum**, até onde os documentos registram (plano §1.4; D-01, aberta). Sem o aplicativo não há MKT-000, e sem ela nada começa (revisão §8 item 1).
- **A nota de homologação nunca sai do ERP** (MKT-00p CA 15), e os usuários de teste do canal operam em produção. Os dois fatos juntos impedem homologar "nota aceita pelo canal" com usuário de teste (revisão §8 item 5).
- **Divergências de documentação já apontadas** (plano §1.4): backlog marca CAT-08, CAT-03a e PRC-04 como pendentes; o épico ECM-06 do PDV não está marcado como substituído; `docs/integracoes/cadastros/` não registra o que foi enviado.

## Glossário
- **Usuário de teste:** conta de vendedor ou de comprador criada no canal só para testes.
- **Conector de teste:** implementação `test` do contrato do conector, com respostas montadas, registrada só em ambiente de teste.
- **Resposta gravada:** resposta real do canal, sem dado pessoal, guardada pela MKT-000 como base dos testes de contrato.
- **Piloto:** o primeiro lojista real, com as três chaves da conta desligadas até ele mesmo ligar.
- **Rodada completa:** a execução do CI com E2E e carga.

## As 37 histórias, por entrega (revisão §2.1)

| Entrega | Histórias | O lojista passa a | Depende de fora |
|---|---|---|---|
| **M0 — Preparação** (1) | MKT-000 | (nada visível) | Aplicativo cadastrado no canal (D-01) |
| **M1 — Conectar e vincular** (12) | MKT-00a, 00b1, 00b2, 00c1, 00c2, 00d1, 00d2, 00e1, 00e2 · MKT-01a, 01b, 01c | Conectar a conta e ligar os anúncios aos produtos | — |
| **M2 — Pedidos e resultado previsto** (11) | MKT-00i1, 00i2, 00j1, 00j2, 00k1, 00o, 00l0, 00l, 00n · MKT-01e, 01i | Receber os pedidos com reserva e ver quanto sobra em cada um | VND-02b-1 |
| **M3 — Estoque e preço** (5) | MKT-00f, 00g1, 00g2, 00h · MKT-01d | Parar de vender o que não tem | — |
| **M4 — Nota e envio** (4) | MKT-00p, 00k2 · MKT-01f, 01g | Emitir a nota, entregá-la ao canal e imprimir a etiqueta | VND-02b-2, VND-02b-3, DIFAL |
| **M5 — Repasse** (3) | MKT-00m1, 00m2 · MKT-01h | Conferir e confirmar o repasse; resultado realizado | — |
| **Fechamento** (1) | MKT-01z | Homologação e implantação | — |

## Critérios de aceite

### Regressão e isolamento
1. **Dado** um tenant sem `marketplaces`, **quando** o E2E de regressão roda, **então** o menu não mostra "Canais de venda", a busca e a ajuda não o citam, a rota direta mostra a tela "Funcionalidade não liberada nessa versão do sistema." e o fluxo de venda, título, conciliação, DRE e nota funciona como hoje; e a varredura única "módulo desligado, nada muda" da MKT-00a tem **um caso para cada história da entrega que está fechando**, todos verdes (teste: E2E `channels-off.spec.ts`; conferência dos casos da varredura contra a tabela acima; A-13).
2. **[Segurança]** **Dado** a suíte automatizada inteira (unidade, integração e E2E), **quando** roda, **então** **nenhuma** chamada sai para host de canal: os hosts dos conectores ficam bloqueados no ambiente de teste e uma tentativa reprova o teste; o conector de teste **não é registrado** em produção (teste de composição do Host; teste de rede no E2E).
3. **[Segurança]** **Dado** o repositório, **quando** a varredura do fechamento roda, **então** não há credencial de aplicativo, token, nem dado de lojista ou de comprador em código, seed, teste, captura de tela ou documentação; as respostas gravadas pela MKT-000 passam pela mesma varredura (sem dado pessoal, com vendedor de teste); os valores usados na homologação ficam fora do repositório (teste: varredura de padrões de token, CPF, CNPJ e domínio do canal em `tests/`, `src/` e `docs/`).

### As 37 histórias e as entregas
4. **Dado** o fechamento de uma entrega (M1 a M5), **quando** o PR de fechamento é aberto, **então** traz a conferência da tabela acima: cada história da entrega marcada no backlog, com o PR e a situação; nenhuma história maior que M; as dependências de fora da entrega em produção (VND-02b-1 para o M2; VND-02b-2, VND-02b-3 e o DIFAL, ou a saída pelo XML do lojista, para o M4); e o que ficou para a entrega seguinte dito por escrito (teste: revisão do PR; conferência da contagem: 1 + 12 + 11 + 5 + 4 + 3 + 1 = 37).
5. **Dado** a ordem das entregas, **quando** o roteiro libera uma conta, **então** "Enviar estoque" **só** pode ser ligado com "Importar pedidos" ligado (os pedidos vêm antes do estoque: revisão §2.1), e o roteiro não oferece a entrega M3 a um lojista que ainda não usa a M2 (teste: E2E do passo; revisão do roteiro).

### E2E do fluxo principal (com o conector de teste)
6. **Dado** um tenant de teste com `marketplaces` e o canal de teste liberados, **quando** o E2E `channels-main-flow.spec.ts` roda, **então** percorre, pela tela, o que a entrega em fechamento já tem, nesta ordem: conectar a conta (ida e volta simulada, com 2FA), importar anúncios, confirmar vínculos sugeridos, ligar "Importar pedidos", receber um pedido pago e ver **quanto sobra** nele ("Previsto"), ver a prévia do estoque e ligar "Enviar estoque", separar, **"Emitir todas (1)"** (emissor falso), ver "Aguardando o canal aceitar a nota" e "Nota aceita pelo canal", imprimir a etiqueta **sem confirmação**, ver o pedido enviado e entregue, importar o repasse e ver o pedido **"Realizado"**, e **"Confirmar 1 repasse sem diferença"** (2FA) (teste: E2E, desktop, cortado no último passo disponível da entrega).
7. **Dado** o mesmo tenant, **quando** o E2E `channels-pending.spec.ts` roda, **então** cobre os desvios que mais custam: pedido "Vendido sem saldo" resolvido por "Ajustar estoque", pedido "Aguardando vínculo" resolvido por "Vincular agora", pedido com nota bloqueada pelo DIFAL resolvido por **"Enviar o XML da nota"**, conta em **"Acesso vencido"** resolvida por "Reautorizar", e repasse com diferença confirmado com justificativa (teste: E2E, desktop).
8. **Dado** o celular (400 px), **quando** o E2E `channels-mobile.spec.ts` roda, **então** o dono vê a visão geral abrindo com "Este mês no {canal}: vendeu R$ X, sobrou R$ Y (Z%)", a Saúde, um pedido com o prazo em destaque e o Resultado do canal, e as ações em conjunto e a confirmação do repasse mostram "Disponível no computador" (teste: E2E, celular).
9. **Dado** o fechamento de uma entrega, **quando** a rodada completa é disparada (`workflow_dispatch`), **então** E2E e testes de carga da feature ficam verdes, e só então o deploy de homologação é feito (teste: execução registrada no PR de fechamento).

### Homologação com usuários de teste
10. **Dado** o aplicativo do ERP aprovado no canal e o segredo cadastrado pelo super admin com 2FA, **quando** a homologação é executada num tenant de homologação com um vendedor e um comprador de teste, **então** o roteiro escrito é cumprido e cada passo tem evidência (data, quem, resultado, sem dado pessoal): conectar e reautorizar; renovar o acesso duas vezes seguidas; receber aviso e reconsultar; importar anúncios com variação; comprar com o comprador de teste e ver o pedido importado com reserva; carrinho com dois itens; cancelar um pedido antes da nota; ler tarifas; publicar estoque e preço e ver no canal; ler o envio e baixar a etiqueta; pausar, retomar e desconectar (teste: roteiro `07-implantacao.md`, seção Homologação, preenchido).
11. **[Segurança]** **Dado** a homologação, **quando** termina, **então** a conferência de segurança está feita e registrada: canário de token, `code`, `state` e segredo do aplicativo ausente dos logs da aplicação e do nginx; aviso com vendedor de **outro** tenant não chega ao tenant errado; aviso forjado só gera reconsulta negada e não ocupa a fila; nenhuma coluna de dado do comprador em log, fila ou evento; a conta de teste é desconectada, o acesso é revogado no canal e os dados de teste são eliminados do tenant de homologação (teste: checklist do roteiro, com o resultado de cada item).
12. **Dado** a nota do pedido (revisão §8 item 5), **quando** a entrega M4 é homologada, **então** "nota aceita pelo canal" é conferida **por resposta gravada** (os testes de contrato da MKT-01f sobre as respostas da MKT-000) e o roteiro registra, com todas as letras, que esse passo **não foi provado de ponta a ponta** com usuário de teste; **nenhuma nota de homologação é enviada ao canal** e nenhuma marca de "conta de teste" afrouxa a regra; os números do canal em `connector_limits` trazem a data e a página conferidas na MKT-000, e o que continuar sem fonte fica como risco aceito, assinado pelo PO (teste: revisão do roteiro; tabela de números sem linha "a confirmar" em aberto).

### Roteiro de implantação
13. **Dado** `docs/integracoes/marketplaces/07-implantacao.md`, **quando** é escrito, **então** traz: pré-condições (dependências da entrega em produção, decisões [PO] de `duvidas.md` registradas, dump do banco antes do deploy); ordem do deploy (ambiente SaaS antes da instalação dedicada; migrations só aditivas); liberação dos módulos por exceção manual só no tenant piloto; cadastro do aplicativo do canal; criação da fila própria (os avisos só vão a produção com ela, S-9); conferência depois do deploy (saúde, fila, um aviso de teste); o item de restauração de backup (conta nasce pausada em outro ambiente, S-6); e **volta atrás** (desligar o módulo do tenant: avisos ignorados, jobs parados, acesso revogado e token apagado no prazo, dados preservados, e a eliminação de dado pessoal continua rodando) (teste: revisão do documento).
14. **Dado** o piloto, **quando** o primeiro lojista é ligado, **então** o roteiro define: conta conectada com as **três chaves desligadas**; a pergunta "Outro sistema atualiza o estoque desta conta?" respondida antes de ligar; primeiro pedido real acompanhado até a etiqueta; **a primeira nota real emitida e enviada ao canal com alguém do BemAqui acompanhando**, do clique em "Emitir nota" até "Nota aceita pelo canal", com o resultado registrado (é a prova de ponta a ponta que a homologação não dá); primeiro repasse conferido antes da primeira confirmação; critérios de seguir ou parar, com dono e prazo; o que fazer se a conta for a "Acesso vencido"; e, no PR final, as divergências do plano §1.4 corrigidas, a ADR 0060 e os adendos aceitos (A-12), e todas as ajudas `canais-*.md` e `integracoes-canais.md` passando no teste de cobertura (teste: revisão; registro do piloto; cobertura de ajuda).

## Regras de negócio e técnicas
- **Nenhum teste automatizado depende de canal real.** A homologação com usuários de teste é manual, guiada pelo roteiro, e não entra no CI.
- **Um E2E por fluxo principal:** o caminho feliz, os desvios e o celular. Nada de E2E por tela.
- **Credencial só pela tela** do super admin, com 2FA. Nunca em arquivo, variável do repositório, e-mail ou conversa.
- **Efeito fiscal e financeiro continua com confirmação** também no E2E: o teste clica "Emitir todas (1)" e "Confirmar 1 repasse sem diferença". A etiqueta não pede confirmação.
- **A nota de homologação não sai do ERP.** O que a homologação não prova, o roteiro diz e o piloto prova, acompanhado.
- **Implantação reversível:** desligar o módulo fecha tudo sem apagar dado.
- **Sem migration e sem job novo.** Se a homologação mostrar ajuste, ele volta para a história dona.

## O que muda
- **E2E:** `src/Web/e2e/channels-main-flow.spec.ts`, `channels-pending.spec.ts`, `channels-mobile.spec.ts`, `channels-off.spec.ts`, e o apoio de dados do tenant de teste.
- **Testes:** bloqueio de rede para hosts de canal; teste de composição que garante o conector de teste fora de produção; varredura de dado real.
- **Documentos:** `docs/integracoes/marketplaces/07-implantacao.md` (homologação, limite da homologação da nota, implantação, piloto com a primeira nota real, volta atrás); correções do plano §1.4; `docs/integracoes/cadastros/01-mercado-livre.md` com a situação do cadastro.
- **Configuração:** `connector_limits` do Mercado Livre conferido contra o que a MKT-000 registrou.

## Telas e estados
- Nenhuma tela nova. O E2E confere os estados de carregando, vazio e erro das telas principais (lista de pedidos, Repasses, Resultado do canal) no caminho em que aparecem.

## Plano de testes
- **E2E (Playwright):** os quatro arquivos acima, na rodada completa, uma vez por entrega.
- **Composição e rede:** conector de teste só em teste; hosts de canal bloqueados.
- **Varredura:** credencial, resposta gravada com dado pessoal, dado real.
- **Manual:** roteiro de homologação com usuários de teste e checklist de segurança, com evidência; primeira nota real acompanhada no piloto.
- **Cobertura de ajuda:** todas as rotas de Canais de venda.

## Fora do escopo
- Certificação de integrador do Mercado Livre (pedida depois de haver clientes em produção).
- Homologação de Shopee, Amazon, Magalu e TikTok Shop: épicos MKT-02 a MKT-05.
- Teste de carga do roteador com volume real de avisos (fica na MKT-00c2, com a medição do prazo de resposta).
- Segundo processo de jobs: se a fila própria não bastar com dois trabalhadores, entra uma história de infraestrutura (revisão §8 item 6).
- Monitoramento e alertas de plataforma além da Saúde da integração.

## Pontos em aberto
- **Cadastros enviados e aprovados (D-01).** Continua aberto e **passou a bloquear o início** (revisão §8 item 1): sem o aplicativo não há MKT-000. O E2E e o roteiro não dependem disso; a parte manual, sim.
- **Como homologar "nota enviada ao canal".** **Decidido pela revisão §8 item 5:** resposta gravada e uma primeira nota real acompanhada na implantação. A alternativa da marca "conta de teste" foi descartada.
- **Conferência dos números do canal.** **Decidido pela revisão §2.2:** é da MKT-000; aqui só se confere que nada ficou "a confirmar" sem risco assinado.
- **Fechamento parcial.** **Decidido pela revisão §2.1 [PO]:** a história é executada uma vez por entrega, com o E2E cortado no último passo disponível.
- **Prioridade e calendário (D-20).** **Atualizado pela revisão §1:** 14 a 18 semanas, com as três primeiras entregas em 8 a 10; a data segue com o PO.
- **Domínio central e instalação dedicada (D-19; ADR 0060, ponto aberto 7).** Premissa mantida: o piloto é do ambiente SaaS.
- **Homologar o repasse.** Premissa mantida: usuário de teste pode não gerar dinheiro real; o repasse é provado com arquivo gravado ou montado e validado no piloto, com o primeiro relatório real, antes da primeira confirmação.
- **Inatividade do aplicativo.** Premissa mantida: o roteiro registra a data do cadastro e do primeiro uso; a MKT-000 confere a regra.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (fechamento da feature). | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): lista das 37 histórias e das entregas M0 a M5 (pedidos antes de estoque); homologação da nota por resposta gravada e uma primeira nota real acompanhada na implantação (revisão §8 item 5); E2E reescrito pelos fluxos novos ("Emitir todas", "Aguardando o canal aceitar a nota", etiqueta sem confirmação, "Realizado" na importação, "Confirmar N repasses sem diferença", "Enviar o XML da nota", "Acesso vencido"); um caso por história na varredura da MKT-00a (A-13); execução por entrega. | Claude |
