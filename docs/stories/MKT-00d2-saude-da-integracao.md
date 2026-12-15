# MKT-00d2 — Saúde da integração

| Campo | Valor |
|---|---|
| ID | MKT-00d2 |
| Título | O painel "Saúde da integração" diz em uma linha, por conta, se a ligação com o canal está funcionando e o que fazer quando não está; o resumo aparece na Visão geral e no sino, e o que não pode esperar ("Vendido sem saldo", prazo de despacho vencendo) também chega por e-mail |
| Tamanho | P |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 06/12/2026; aguarda revisão) |
| Requisitos | [Revisão](../integracoes/marketplaces/05-revisao.md) §2.2, §5 (U-13, U-14) e §6 · [Plano](../integracoes/marketplaces/00-plano.md) §5 (Saúde) · [modelo de dados](../integracoes/marketplaces/02-modelo-de-dados.md) §2.6 · [telas](../integracoes/marketplaces/04-telas.md) §12 e §13 · [ADR 0060](../adr/0060-marketplaces-base-de-canais.md) §6 |
| Dependências | MKT-00d1 |
| Bloqueia | MKT-01b |
| Repositórios | ERP |
| Ordem | 5 do marco M1 |

> **Texto de tela.** A pessoa vê **"Saúde da integração"**, **"Fila"**, **"Falhas"**, **"Acesso à conta"** e a frase do que fazer. Diz-se "O acesso à conta vence em 3 dias" e **"Acesso vencido"**. Nunca "token", "rate limit", "429", "dead letter" nem o corpo da resposta do canal (revisão §6).

## User story
Como **dono da empresa**, quero **saber em uma linha se a ligação com o canal está funcionando e, quando não está, o que fazer, e ser avisado por e-mail do que não pode esperar**, para **não descobrir pelo cliente que o estoque parou de ser enviado nem perder o prazo de um pedido porque não abri o sistema**.

## Contexto (conferido no código em 03/12/2026)
- **A MKT-00d1 entrega os dados:** `sync_requests`, `channel_throttle`, `health_events` (com `occurrences` e fechamento automático), a porta `IChannelHealth` e as rotas "Reenviar" e "Tentar agora". Não há tela.
- **Avisos no sistema.** O sino e a Minha pauta já existem; as [telas](../integracoes/marketplaces/04-telas.md) §13 pedem avisos de rotina **agrupados**.
- **E-mail** sai por fila, atrás de `IEmailSender` (CLAUDE.md, Integrações externas).
- **O que a revisão achou (UX 12 e 13).** Todo aviso do módulo ficava dentro do sistema: quem vende em marketplace e não abre o ERP naquele dia perdia o prazo de despacho. A Saúde, as pendências e as ocorrências não tinham lugar definido na Visão geral. E o selo da contadora aparecia em telas operacionais, onde só confunde.
- **Quem produz cada evento:** "Vendido sem saldo" nasce na MKT-00j2 e o prazo de despacho na MKT-01g; esta história entrega o **mecanismo** de e-mail e os dois tipos de evento registrados para ele.

## Glossário
- **Chip de saúde:** um por conta, com texto: **"Tudo certo"**, **"Atenção"** ou **"Parado"**.
- **Evento urgente:** tipo de evento de saúde marcado para sair também por e-mail. Nesta fase: "Vendido sem saldo" e "Prazo de despacho vencendo".
- **Selo da contadora:** a marca "Confira com a sua contadora" das telas de parâmetros contábeis.

## Critérios de aceite

### Regressão: módulo desligado, nada muda
1. **Dado** um tenant sem `marketplaces`, **quando** a varredura única roda, **então** os casos desta história passam: `/app/canais/saude` e a API da saúde respondem 403 `module_not_released`, nenhum aviso do módulo aparece no sino e nenhum e-mail de evento urgente é enfileirado, mesmo com eventos antigos gravados (teste: casos acrescentados a `MarketplacesDisabledSweepTests`).

### Painel
2. **Dado** `/app/canais/saude` e `marketplaces.view`, **quando** abro, **então** cada conta tem um chip único com ícone e texto (**"Tudo certo"**, **"Atenção"** ou **"Parado"**) e a frase do motivo, antes dos detalhes; conta com o canal desligado mostra "Canal não liberado", e não "Parado" (teste: Vitest; integração do resumo).
3. **Dado** a tela, **quando** vejo os blocos, **então** há **Fila** (quantos esperam, o mais antigo e, se o canal pediu para ir devagar, "O canal limitou as chamadas; voltaremos ao ritmo normal às {hora}"), **Falhas** (agrupadas por causa, com o texto fixo e a ação das telas §12) e **Acesso à conta** ("O acesso à conta vence em {N} dias", ou "Acesso vencido" com "Reautorizar"; e "O {canal} está temporariamente indisponível no BemAqui. Não é um problema da sua conta." quando o aplicativo está pausado) (teste: Vitest).
4. **[Segurança]** **Dado** a API da saúde, **quando** responde, **então** traz só tipos, contagens, horários e códigos: nunca o `payload`, a resposta do canal, token ou dado de comprador; o texto de cada causa é fixo no front; conta de outra empresa responde 404 (teste: integração inspecionando a resposta e de IDOR).
5. **Dado** a fila parada ou com erro, **quando** abro a Saúde, **então** a tela abre do mesmo jeito (ela lê as tabelas, não depende da fila); erro de um bloco não derruba os outros (teste: integração e Vitest).
6. **Dado** uma falha na tela e `marketplaces.edit`, **quando** olho a linha, **então** ela oferece o próximo passo com verbo claro ("Reautorizar", "Tentar agora", "Reenviar") e a confirmação com o mesmo verbo ("Reenviado"); sem a permissão, a linha mostra o motivo e não o botão (teste: Vitest).

### Visão geral e avisos no sistema
7. **Dado** a Visão geral (`/app/canais`), **quando** abro, **então** ela tem um lugar fixo para a saúde: o cartão com o chip e a frase de cada conta e o link "Ver a saúde da integração"; pendências e ocorrências ganham o lugar delas no mesmo quadro com as histórias que as produzem (teste: Vitest; U-14).
8. **Dado** falhas de rotina, **quando** viram aviso no sino e na Minha pauta, **então** saem **agrupadas** ("12 chamadas falharam na conta {apelido}"), nunca uma por chamada, e levam direto à Saúde; quem não tem a permissão da ação não recebe o aviso (teste: integração da notificação).

### Avisos fora do sistema
9. **Dado** um evento urgente aberto ("Vendido sem saldo" ou "Prazo de despacho vencendo"), **quando** ele nasce, **então**, além do sino, sai um **e-mail** pela fila para quem tem `marketplaces.edit` naquela empresa, com o assunto dizendo o que houve e a conta, o número do pedido **no canal**, o que fazer e o link para a tela onde se resolve; o e-mail **não** leva nome, documento, endereço nem telefone do comprador (teste: integração com o remetente de teste e um evento montado; conferência do corpo; U-13).
10. **Dado** vários eventos urgentes da mesma conta em pouco tempo, **quando** os e-mails são montados, **então** saem **agrupados** numa janela configurada ("3 pedidos vendidos sem saldo"), com no máximo um e-mail por conta e tipo na janela; evento resolvido antes do envio sai da lista; falha no envio fica registrada e não trava o evento (teste: integração com o relógio controlado).
11. **Dado** os parâmetros da conta e `marketplaces.edit`, **quando** abro "Avisos por e-mail", **então** vejo os dois tipos ligados por padrão e posso desligar cada um; a mudança é auditada (teste: integração; Vitest).
12. **Dado** a Saúde, a Visão geral, o sino e os e-mails desta história, **então** **nenhum** deles mostra o selo da contadora: ele fica só nos parâmetros ("Onde lançar cada tarifa", "Onde o dinheiro cai") e no repasse (teste: Vitest sobre os componentes desta história; U-13).

### Estados e ajuda
13. **Dado** a tela, **então** tem carregando (esqueleto), vazio ("Conecte uma conta para acompanhar a saúde." com "Conectar conta") e erro ("Não foi possível ler a saúde da integração" com "Tentar de novo"); a 400 px os blocos ficam em uma coluna, com o chip e a frase no topo; os chips nunca dependem só de cor; `Ajuda/canais-saude.md` nasce no mesmo commit, com o que significa cada chip e por que chega e-mail (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **A Saúde lê, não executa.** Ela não depende de a fila estar de pé.
- **Texto de causa é fixo no front.** A API manda código; nunca texto do canal.
- **Aviso de rotina é agrupado**, no sino e no e-mail.
- **E-mail só para o que não pode esperar** (U-13), sem dado do comprador, para quem pode agir.
- **O selo da contadora não é de tela operacional** (U-13).
- **Vocabulário da revisão §6:** "Acesso à conta", "Acesso vencido", "Canal não liberado".
- **Jobs sempre com `tenantId`** (o agrupamento dos e-mails é um `TenantJob`), conferindo o módulo no início.
- **Sem migration**, além de colunas aditivas para a preferência de e-mail da conta.

## O que muda
- **Endpoints:** saúde (resumo por conta e blocos); preferência de avisos por e-mail da conta.
- **Coluna aditiva:** preferência de e-mail por tipo em `channel_accounts` (ligada por padrão).
- **Saúde:** tipos de evento urgente registrados (`SoldWithoutStock`, `ShippingDeadline`), ainda sem produtor.
- **Jobs:** agrupador de e-mails de evento urgente (`TenantJob`).
- **E-mail:** modelo de evento urgente, agrupado.
- **Front:** `/app/canais/saude`, cartão na Visão geral, avisos agrupados, "Avisos por e-mail" nos parâmetros da conta; OpenAPI e cliente gerado.

## Telas e estados
- **Saúde da integração** (`/app/canais/saude`), conforme [telas](../integracoes/marketplaces/04-telas.md) §12: resumo por conta, Fila, Falhas e Acesso à conta. O bloco "Números do dia" entra com as histórias que produzem cada número.
- **Visão geral:** cartão de saúde, em lugar fixo (U-14).
- **Avisos:** sino e Minha pauta, agrupados, conforme §13.
- **Conta do canal → Parâmetros:** "Avisos por e-mail".

## Plano de testes
- **Unidade:** chip de resumo por conta; agrupamento dos e-mails.
- **Integração (Testcontainers):** `ChannelHealthTests`: resumo, resposta sem dado sensível, IDOR, fila parada, notificação agrupada e por permissão, e-mail de evento urgente (conteúdo, agrupamento, evento resolvido, preferência desligada).
- **Regressão:** casos na varredura única; `OpenApiDocumentTests`.
- **Vitest:** tela de saúde, blocos, estados, cartão, ausência do selo da contadora, preferência de e-mail.
- Sem teste de padrão repetido e sem E2E (MKT-01z).

## Fora do escopo
- A fila, os limites e as rotas "Reenviar" e "Tentar agora": **MKT-00d1**.
- Quem abre "Vendido sem saldo" (**MKT-00j2**) e "Prazo de despacho vencendo" (**MKT-01g**).
- Os números do dia: **MKT-00e1**, **MKT-00j1** e **MKT-01b**.
- Aviso por WhatsApp ou notificação no celular.
- E2E: **MKT-01z**.

## Pontos em aberto
- **Quem recebe o e-mail (U-13, [PO]).** Premissa: quem tem `marketplaces.edit`; a conta pode desligar por tipo.
- **Janela de agrupamento.** Premissa: 15 minutos, configurável.
- **Fechado (U-13) — avisos só dentro do sistema.** "Vendido sem saldo" e prazo de despacho saem também por e-mail.
- **Fechado (U-13) — selo da contadora.** Só em parâmetros e repasse.
- **Fechado (U-14) — onde mora a saúde.** Tela própria e lugar fixo na Visão geral.
- **Fechado — "Aviso do canal sem conta correspondente" na Saúde.** Sai da tela da empresa: aviso de vendedor desconhecido não tem empresa e fica só no alerta de plataforma (MKT-00c2).
- **Fechado (§6) — bloco "Token".** Passa a se chamar "Acesso à conta".

## Decisões de implementação
- **Decisão (pendente de confirmação do PO) — quem recebe o sino e o e-mail dos eventos urgentes:** quem tem `marketplaces.edit` na empresa (a premissa da história). A conta desliga o e-mail por tipo; o sino não depende da preferência.
- **Decisão (pendente de confirmação do PO) — janela do e-mail:** 15 minutos, em `Marketplaces:Queue:UrgentMailWindowMinutes`. O agrupador roda a cada 5 minutos: os eventos que nasceram desde a última rodada saem juntos; os que chegam dentro da janela de um e-mail já enviado esperam e saem juntos no próximo. No máximo um e-mail por conta e tipo na janela.
- **Decisão (pendente de confirmação do PO) — limites do chip:** o pedido vencido mais antigo da fila atrasado 15 min pede "Atenção" e 120 min vira "Parado"; o acesso avisa quando faltam menos de 7 dias (configuráveis em `Marketplaces:Queue`). Precedência, da mais grave para a mais leve: canal não liberado, acesso vencido, conta pausada, fila parada, aplicativo pausado, canal pediu para ir devagar, chamadas que falharam, acesso a vencer, fila atrasada.
- **Decisão (pendente de confirmação do PO) — aviso agrupado no sino (CA 8):** um aviso por conta e por hora cheia, com o número de chamadas que pararam naquela hora; enquanto não lido, o mesmo aviso é atualizado ("2 chamadas falharam" vira "3 chamadas falharam") em vez de nascer outro (`INotificationService.NotifyGroupedAsync`). Os eventos urgentes têm um aviso no sino por pedido, porque cada pedido pede uma ação própria.
- **Validade do acesso:** a Saúde lê só a data de fim da renovação no cofre de tokens da MKT-00b2 (`refresh_expires_at`), nunca o token.
- **API da saúde sem rota por conta:** as quatro rotas devolvem listas do banco do próprio tenant, então a conta de outra empresa não aparece. A rota por conta desta história (`PUT /marketplaces/accounts/{id}/email-notices`) responde 404 para id de outra empresa.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 03/12/2026 | 0.1 | História escrita a partir do plano de marketplaces (marco M1), como MKT-00d, com o contexto conferido no código. | Claude |
| 03/12/2026 | 0.2 | Revisão independente (segurança, UX, arquitetura): a MKT-00d foi dividida, e esta parte fica com a tela de saúde; e-mail para "Vendido sem saldo" e prazo de despacho, e selo da contadora só em parâmetros e repasse (U-13); lugar fixo na Visão geral (U-14); "Acesso à conta" e "Acesso vencido" no lugar de "Token" (§6); aplicativo pausado explicado ao lojista (S-1); casos na varredura única (A-13). 13 critérios. | Claude |
| 06/12/2026 | 1.0 | Implementada: painel, cartão na Visão geral, aviso agrupado no sino, e-mail agrupado dos eventos urgentes e "Avisos por e-mail" na conta; decisões registradas acima. | Claude |
