# MKT-01b2 — Conferência dos avisos perdidos por aplicativo

| Campo | Valor |
|---|---|
| ID | MKT-01b2 |
| Título | Uma conferência da lista de avisos perdidos por aplicativo, num job de plataforma com o acesso do dono do aplicativo, levando cada aviso à caixa de entrada do catálogo, de onde o job de entrega o roteia pelo índice de vendedores para a empresa dona |
| Tamanho | P |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 12/12/2026; aguarda revisão) |
| Requisitos | [Backlog](../05-backlog.md) (MKT-01b2) · [MKT-01b](MKT-01b-avisos-do-mercado-livre-e-reconsulta.md), decisão 9 (revisão de segurança M1) · [MKT-00c2](MKT-00c2-avisos-caixa-de-entrada-e-roteamento.md) (caixa de entrada e entrega) · [achados do canal](../integracoes/marketplaces/07-achados-mercado-livre.md), linhas "Avisos perdidos" · [revisão](../integracoes/marketplaces/05-revisao.md) · ADR 0052 e ADR 0060 |
| Dependências | MKT-01b, MKT-00c2 |
| Repositórios | ERP |

> **Texto de tela.** Diz-se **"aviso do canal"** e **"conferência"**. A pessoa não vê "lista de perdidos", tópico, token nem aplicativo.

## User story
Como **dono de uma empresa que vende no canal**, quero **que os avisos que o canal não conseguiu entregar sejam recuperados e cheguem só à minha empresa**, para **não perder nenhuma novidade da minha conta sem que outra empresa veja o que é meu**.

## Contexto (conferido no código em 12/12/2026)
- **A lista de perdidos é do aplicativo inteiro** (achados F2): todos os vendedores de todas as empresas. A MKT-01b a lia uma vez **por conta**, com o token do vendedor: O(contas) chamadas e o teto de páginas deixava tópicos do fim sem leitura. A revisão de segurança (M1) desligou essa conferência por padrão (`Marketplaces:Queue:MissedNoticesEnabled=false`) e pediu esta história.
- **A caixa de entrada já existe** (MKT-00c2): `catalog.marketplace_notice_inbox` guarda só canal, vendedor, tópico neutro e id do recurso; o job de entrega (`MarketplaceNoticeDelivery`) acha a empresa **só pelo índice de vendedores**, descarta vendedor desconhecido com motivo e contagem, e entrega com o `tenantId` em `shared.webhook_events` com o outbox. Na empresa, o `ProcessWebhookEventJob` (um `TenantJob`) marca "Ignorado" com o módulo desligado, e o handler marca "Ignorado" a conta fora de "Conectada".
- **O segredo do aplicativo** só é lido pelo arquivo do serviço de tokens (`ChannelTokenStore.cs`, teste de arquitetura).
- **A Saúde da empresa** conta como "recuperado" o aviso cujo id da entrega começa por `missed:`.

## Critérios de aceite
1. **Dado** a conferência ligada e o aplicativo do canal ativo, **quando** o job de plataforma roda, **então** existe **uma** conferência por aplicativo (não por empresa nem por conta), com o acesso do dono do aplicativo pedido ao conector na hora, e cada aviso legível vai para a caixa de entrada com a impressão digital (teste: integração, contando as chamadas ao canal falso com várias contas em duas empresas).
2. **[Segurança]** **Dado** avisos de vendedores de duas empresas na mesma lista, **quando** a entrega roda, **então** cada aviso chega só à empresa dona pelo índice de vendedores; nenhum aviso de A nasce em B (teste: integração com dois tenants).
3. **[Segurança]** **Dado** um aviso de vendedor que não está ativo no índice, **quando** a entrega roda, **então** ele é descartado com o motivo `unknown_seller` e contado no monitor, sem tocar em banco de empresa e sem o vendedor no log; a linha fica os dias de retenção, para a próxima conferência não trazê-lo de novo (teste: integração).
4. **[Segurança]** **Dado** o mesmo aviso em duas conferências, **ou** o mesmo recurso já trazido pela rota depois do envio do aviso perdido, **ou** o mesmo recurso esperando a entrega, **quando** a conferência roda, **então** nenhuma linha nova nasce (teste: integração).
5. **[Segurança]** **Dado** o acesso do dono do aplicativo, **quando** a conferência roda, **então** o token só existe em memória: não é gravado em tabela e não aparece no log, nem quando o canal recusa (teste: integração com o log capturado).
6. **Dado** um aviso entregue a uma empresa com o módulo do canal desligado, ou com a conta pausada, **quando** é processado, **então** fica "Ignorado" e nenhuma reconsulta é pedida (teste: integração).
7. **Dado** a conferência desligada (padrão), **quando** o job roda, **então** não pede acesso, não chama o canal e não grava nada (teste: integração).
8. **Dado** uma falha (acesso do dono recusado, lista recusada, canal fora, cota do aplicativo esgotada), **quando** acontece, **então** conta como tentativa e espera o intervalo do conector; a posição na lista não anda, e a posição recusada pelo conector recomeça do início; no teto de páginas a posição fica guardada (teste: integração).
9. **Dado** dois trabalhadores ao mesmo tempo, **quando** os dois tentam conferir, **então** só um reserva a conferência (teste: integração).

## Regras de negócio e técnicas
- **Aviso só pede reconsulta.** Nada nasce do aviso; a reconsulta usa o token da conta dona, na empresa.
- **A conferência não decide a empresa.** Ela só grava os quatro campos na caixa de entrada; quem roteia é o job de entrega, pelo índice.
- **Uma por aplicativo**, com reserva no catálogo (`catalog.marketplace_missed_notice_runs`, uma linha por canal) e cota do aplicativo por página.
- **O acesso do dono do aplicativo** é pedido a cada conferência e nunca é gravado.
- **Jobs:** a conferência é de plataforma (não abre banco de empresa); a entrega leva cada aviso com o `tenantId`, e o processamento na empresa é um `TenantJob`.
- **Migration aditiva** no catálogo: coluna `missed_key` na caixa de entrada (com único parcial e um índice de procura por recurso) e a tabela da conferência.

## O que muda
- **Conector:** `RequestAppAccessAsync` (acesso do dono do aplicativo; no canal, `client_credentials`, **a confirmar na MKT-000b**).
- **Serviço de tokens:** `ChannelAppOwnerAccess`, no mesmo arquivo, que decifra o segredo do aplicativo e devolve o aplicativo com o autenticador da credencial; a conferência pede o acesso ao conector e o guarda só em memória.
- **Arquitetura:** `AppMissedNotices.cs` entra na lista de quem chama o conector direto (a conferência é do aplicativo, não passa pela fila de contas).
- **Plataforma:** `IMarketplaceDirectory` com a reserva, o fechamento e a falha da conferência e o `EnqueueMissedNoticeAsync`; a entrega usa o prefixo `missed:` para o aviso recuperado.
- **Jobs:** `AppMissedNoticesJob` (plataforma, a cada 10 minutos) no lugar do recorrente por tenant (mesmo id do Hangfire). Sai o executor por conta; o tipo `notices.missed` fica só para concluir pedido que tenha sobrado.
- **Saúde:** os "recuperados" de "Números do dia" seguem contando; a causa por conta `webhook_gap` deixa de nascer (a conferência não é mais da conta).
- **Ajuda:** `Ajuda/canais-saude.md` explica que a conferência é feita pela plataforma para todas as empresas.

## Plano de testes
- **Unidade:** impressão digital; leitura da resposta do acesso do dono; código do erro.
- **Integração (Testcontainers):** `AppMissedNoticesTests` com o conector real e o canal falso: uma conferência por aplicativo, roteamento para dois tenants, vendedor desconhecido, idempotência com a rota e entre conferências, módulo desligado e conta pausada, desligada por padrão, falha e intervalo, teto de páginas, reserva única e o token fora do log.
- Sem teste de padrão repetido. Sem E2E (MKT-01z).

## Fora do escopo
- Ligar a conferência em produção: depois da **MKT-000b** confirmar quem lê a lista e se o acesso do dono é `client_credentials`.
- Conectar a conta de usuário do dono do aplicativo, se o canal exigir: história nova.
- Tela da plataforma com a situação da conferência.

## Pontos em aberto
- **Acesso do dono do aplicativo.** Premissa: `client_credentials` com a credencial do aplicativo. Se a MKT-000b mostrar que é preciso o token de usuário do dono, a conferência continua desligada e entra uma história para conectar a conta do dono na tela da plataforma.
- **Recusa do acesso do dono.** Premissa: conta como tentativa e vai ao log como aviso, sem pausar o aplicativo (a pausa continua com a corroboração entre empresas da MKT-00b2).
- **Causa `webhook_gap` por conta.** Premissa: deixa de nascer; os "recuperados" do dia continuam na Saúde.

## Decisões da implementação
| # | Tema | Decisão |
|---|---|---|
| 1 | Onde roteia | A conferência grava na caixa de entrada; o job de entrega da MKT-00c2 roteia pelo índice. Assim, vendedor desconhecido, empresa suspensa e banco fora seguem as regras que já existem. |
| 2 | Idempotência | Impressão digital (`missed_key`) com único parcial; recurso já trazido depois do envio do aviso perdido (`received_at >= sent`) não entra; o mesmo recurso esperando a entrega junta. Sem envio, vale a janela do canal. |
| 3 | Vendedor desconhecido | Descartado na entrega com `unknown_seller`; a linha recuperada fica os dias de retenção (não a hora da linha forjada), para não voltar a cada conferência. |
| 4 | Estado da conferência | Tabela própria no catálogo, uma linha por canal, com reserva (comparar e trocar), marca, tentativa, posição e o código do último erro. |
| 5 | Cota | Uma chamada da cota do aplicativo por página e uma pelo acesso do dono; esgotada antes da primeira página, conta como falha; depois, fecha com a posição guardada. |
| 6 | Revisão do PR #448 (M1) | "Já recebido" só conta linha da rota pendente ou entregue: linha descartada (tentativas, empresa inativa) não pediu reconsulta e não segura a recuperação. |
| 7 | Revisão do PR #448 (B1) | A reserva leva um token (`run_token`); fechar e registrar falha exigem o token. A conferência para na metade da reserva e guarda a posição. |
| 8 | Revisão do PR #448 (B2) | 429 com escopo do aplicativo pausa o aplicativo pelo tempo pedido, dentro do piso e do teto da fila; credencial do aplicativo recusada ou ausente levanta o alerta de plataforma `marketplace_app`. |
| 9 | Revisão do PR #448 (B4, B5, B6) | Ao parar no meio, a posição guardada é a da última página lida (relê uma página; a impressão digital absorve). A linha recuperada fica o maior entre os dias de retenção e 2 dias. Os únicos parciais da caixa estão fixados num teste. |

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 1.0 | História escrita a partir do backlog e implementada. | Claude |
| 12/12/2026 | 1.1 | Revisão do PR #448: M1 e B1 a B6 (decisões 6 a 9). | Claude |
