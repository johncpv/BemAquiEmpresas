# MKT-00c3 — Origens confiáveis por canal

| Campo | Valor |
|---|---|
| ID | MKT-00c3 |
| Título | O operador da plataforma mantém, por canal, a lista de IPs de onde vêm os avisos (colada à mão ou trazida pelo "Sincronizar"), com prévia, 2FA e auditoria no catálogo; a rota de avisos só aceita origem da lista, e canal sem lista fica com a recepção desligada em produção |
| Tamanho | P |
| Marco | M1 — Conectar e vincular |
| Status | Done (implementada em 08/12/2026; aguarda revisão) |
| Requisitos | [Dúvidas do PO](../integracoes/marketplaces/duvidas.md) D-24 (aprovada em 07/12/2026) · [achados do Mercado Livre](../integracoes/marketplaces/07-achados-mercado-livre.md) §2 (endereços de origem) · [revisão](../integracoes/marketplaces/05-revisao.md) §3 (S-2) · MKT-00c2 (CA 10 e revisão de segurança M1) · MKT-01b (decisões 7 e 14) · ADR 0060 §4 |
| Dependências | MKT-00c2 (caixa de entrada e rota de avisos), MKT-00b1 (painel da plataforma "Canais de venda") |
| Bloqueia | Ligar a recepção dos avisos do Mercado Livre em produção (MKT-01z) |
| Repositórios | ERP |
| Ordem | Depois da 00c2, no marco M1 |

> **Texto de tela.** Diz-se **"origens confiáveis"** e **"aviso do canal"**. A pessoa vê IPs e faixas, nunca "webhook", "CIDR" sem explicação nem "allowlist".

## User story
Como **operador da plataforma**, quero **cadastrar, por canal, os endereços de onde o canal manda os avisos**, para **ligar a recepção em produção sabendo que aviso de qualquer outro endereço é recusado, sem precisar mexer em configuração do servidor nem reiniciar a API**.

## Contexto (conferido no código em 08/12/2026)
- **Hoje a lista é configuração do servidor.** `Marketplaces:Notices:AllowedSources:{canal}` (`MarketplaceAppRules.cs`, `MarketplaceNoticeOptions`), lida uma vez na subida pelo `NoticeSourceFilter` (`src/Host/BemAqui.Host/Marketplaces/ChannelNoticeRoute.cs`). Em produção, com a recepção ligada, a API **não sobe** sem a lista de todo canal com conector (`NoticeOptionsValidator`, revisão de segurança M1 da MKT-00c2). Mudar a lista exige editar o compose e reiniciar.
- **O aviso do Mercado Livre não é assinado** (achados §2): o id do vendedor é público, e a origem é a barreira contra aviso forjado antes da reconsulta (S-2).
- **A lista oficial existe, mas não se lê por máquina.** A página F2 traz 92 endereços IPv4 (contados em 04/12/2026); em 07/12/2026 ela respondia **403** a leitura automática. Por isso a colagem à mão é o caminho principal.
- **O painel da plataforma já tem "Canais de venda"** (`/plataforma/canais-de-venda`, MKT-00b1), com a sessão do super admin, o filtro de origem dos POST e PUT e o 2FA no ato (`PlatformAuthService.VerifyStepUpAsync`). A auditoria do catálogo é explícita (`AuditEntry` com `Origin = "Plataforma"`).
- **Descartes já são contados** por canal e motivo (`MarketplaceNoticeMonitor`, métrica `marketplace_notice_discarded` e alerta de plataforma), sem vendedor nem corpo.

## Glossário
- **Origens confiáveis:** os IPs e faixas de onde o canal manda os avisos. Vale para todas as empresas daquele canal.
- **Faixa:** um bloco de endereços escrito com prefixo (`203.0.113.0/24`), sempre pelo início do bloco.
- **Recepção desligada:** o canal não tem a lista e ela é obrigatória; todo aviso dele é recusado (com a mesma resposta de sempre) até a lista ser cadastrada.
- **Sincronizar:** ler a página oficial do canal, cujo endereço é fixo no conector, e montar a prévia. Nunca grava sozinho.

## Critérios de aceite

### Acesso
1. **[Segurança]** **Dado** a tela "Origens confiáveis" e as rotas `GET /api/v1/platform/marketplaces/notice-sources`, `POST …/{canal}/preview`, `POST …/{canal}/sync` e `PUT …/{canal}`, **quando** quem chama não é o operador da plataforma (sem sessão, com token de usuário de empresa, mesmo o Proprietário, ou no host de uma empresa), **então** a resposta é 401 ou a rota não existe, e nada é lido nem gravado (teste: integração).
2. **Dado** o operador da plataforma, **quando** abre a tela, **então** vê um cartão por canal com conector: a lista gravada, como chegou (colada ou sincronizada), quando mudou, a situação da recepção e a Saúde do dia (teste: integração e Vitest).

### Validação e prévia
3. **Dado** um texto colado, **quando** peço a prévia, **então** cada entrada é IPv4, IPv6 ou faixa (CIDR); a lista volta normalizada, sem repetição e em ordem; o que entra, o que sai e quantas ficam aparecem separados; nada é gravado e o 2FA não é pedido (teste: unidade e integração).
4. **[Segurança]** **Dado** uma entrada que não é IP, com prefixo inválido, faixa escrita fora do início (`203.0.113.5/24`), faixa larga demais (IPv4 abaixo de /16, IPv6 abaixo de /32), IPv4 com zero à esquerda, ou endereço privado, local, de loopback, multicast ou reservado, **quando** peço a prévia ou salvo, **então** ela é recusada com o motivo em português e a lista não é gravada (teste: unidade por caso).
5. **Dado** mais de **500** entradas válidas, **quando** salvo, **então** a lista é recusada com a sugestão de usar faixas (teste: unidade).

### Salvar
6. **[Segurança]** **Dado** a prévia conferida, **quando** clico "Salvar lista", **então** o código do 2FA é pedido de novo no ato; a lista é conferida **antes** do 2FA (erro de digitação não gasta código); lista igual à gravada não salva ("Nada a salvar"); a versão lida pela tela é conferida e outra edição no meio vira 409 (teste: integração).
7. **Dado** a lista salva, **quando** confiro o catálogo, **então** `catalog.marketplace_notice_sources` tem uma linha por canal, e a auditoria do catálogo registra quem, quando, o IP do operador, como chegou e **o que entrou e o que saiu** (teste: integração).
8. **Dado** a lista salva, **quando** chega o próximo aviso, **então** a regra nova já vale neste processo (a leitura em memória é invalidada ao salvar); outro processo enxerga a mudança no fim do prazo da leitura (60 s, configurável) (teste: integração).

### Sincronizar
9. **Dado** o botão "Sincronizar", **quando** a página oficial do canal recusa a leitura (403), não responde ou não traz endereço nenhum, **então** aparece uma mensagem clara com o caminho de colar à mão; **quando** a página traz endereços, **então** eles viram a prévia (só os que passam nas regras do CA 4) e o operador salva com o 2FA. O endereço lido é só o declarado no conector, nunca vem da requisição, e a leitura passa pelo guarda de rede (só `https`, só IP público, sem redirecionamento, 10 s, até 1 MiB) (teste: integração com leitor falso; unidade da extração).

### Recepção dos avisos
10. **[Segurança]** **Dado** um canal **sem lista** em produção (ou com `Marketplaces__Notices__RequireAllowedSources=true`), **quando** chega um aviso dele, **então** ele é recusado com **503** sem corpo, no tempo mínimo (revisão de segurança M1: o canal reenvia ou guarda nos perdidos em vez de dar o aviso por entregue; é estado do canal inteiro, igual para todo aviso, e não revela nada do vendedor), nada entra na caixa de entrada, o descarte é contado como "recepção desligada" e o primeiro do dia dispara o alerta de plataforma `marketplace_notice_sources_missing`. Origem fora da lista segue com o 200 de sempre; a API **sobe normalmente** (a falta da lista não derruba mais a subida, só desliga aquele canal) (teste: integração).
11. **[Segurança]** **Dado** um canal **com lista**, **quando** chega um aviso de endereço fora dela, **então** ele é recusado com a resposta de sempre e contado como "origem fora da lista"; **quando** vem de dentro, segue o caminho da MKT-00c2. A lista vale para **todas as empresas** daquele canal (teste: integração).
12. **[Segurança]** **Dado** um aviso recusado pela origem, **quando** confiro o log e a auditoria, **então** não há endereço de origem, vendedor, recurso nem corpo: só o canal e o motivo (teste: integração com o log em memória).

### Saúde
13. **Dado** a tela "Origens confiáveis", **quando** abro, **então** cada canal mostra a situação da recepção ("Ligada", "Desligada: falta a lista", "Desligada na plataforma" ou "Sem filtro, fora de produção") e, do dia, os recusados por origem fora da lista (com a hora do último) e os recusados com a recepção desligada (teste: Vitest).
14. **Dado** uma empresa com conta conectada num canal com a recepção desligada por falta da lista, **quando** abre a Saúde da integração, **então** vê, como informação (fora do chip), "Os avisos deste canal ainda não estão ligados na plataforma…", e a informação some quando a lista é cadastrada (teste: integração e Vitest).

### Tela e ajuda
15. **Dado** a tela, **então** tem carregando, vazio ("Nenhum canal com conector nesta versão.") e erro ("Não foi possível carregar as origens" com "Tentar de novo"); a 400 px os cartões ocupam a largura; `Ajuda/plataforma-canais-de-venda-origens.md` nasce no mesmo commit e `Ajuda/canais-saude.md` explica a informação nova (teste: cobertura de ajuda).

## Escopos e permissões
- **Quem:** só o operador da plataforma (sessão do super admin, `PlatformSessionAuthenticationHandler.Policy`), no host da plataforma, com o filtro de origem dos POST e PUT. Nenhuma permissão de tenant dá acesso; nada entra no `ModuleCatalog`.
- **2FA:** "Salvar lista" pede o código no ato (ação `marketplace_notice_sources.save`); prévia e "Sincronizar" não gravam e não pedem.
- **Saúde da empresa:** a informação nova aparece para quem já vê a Saúde (`marketplaces.view`).

## Auditoria
- Auditoria explícita no catálogo, por gravação: entidade `MarketplaceNoticeSources`, id = canal, ações `MarketplaceNoticeSourcesCreated` e `MarketplaceNoticeSourcesUpdated`, com `added`, `removed`, `kept`, `total` e `method` (decidido pelo servidor: `synced` só quando a lista salva é idêntica à selada pelo "Sincronizar", com HMAC de chave do processo; qualquer outra é `pasted`), o operador, o IP dele e `Origin = "Plataforma"`.
- Os endereços da lista são do canal, não dado pessoal. O endereço de quem mandou um aviso recusado **não** é gravado em lugar nenhum.

## Regras de negócio e técnicas
- **Uma lista por canal, para todas as empresas.** Fica no catálogo (`catalog.marketplace_notice_sources`), não em configuração do servidor.
- **Lista obrigatória em produção.** Sem ela, a recepção **daquele canal** fica desligada; os outros canais seguem. Fora de produção, canal sem lista não tem filtro (como antes). `Marketplaces__Notices__RequireAllowedSources=true` liga a exigência fora de produção; `false` em produção é recusado na subida (revisão de segurança M2).
- **Leitura em memória** por 60 s (`Marketplaces__Notices__SourcesCacheSeconds`), invalidada ao salvar no processo que salvou.
- **Aviso nunca é verdade** (S-2): a origem é uma barreira a mais; a reconsulta com o token da conta continua obrigatória.
- **"Sincronizar" nunca grava**: monta a prévia, e quem salva é o operador, com o 2FA.
- **A configuração antiga (`Marketplaces__Notices__AllowedSources__*`) deixa de ser lida**; a lista passa a ser cadastrada pela tela antes de ligar a recepção.

## O que muda
- **Tabela (catálogo):** `catalog.marketplace_notice_sources` (canal único, `entries text[]`, como chegou, quando, quem, `xmin`). Migration `MarketplacesMkt00c3NoticeSources`.
- **Plataforma:** `NoticeSourceRules` (validação, prévia, extração da página), `MarketplaceNoticeSourceCache`, `MarketplaceNoticeSourcePolicy`, `NoticeSourceAdminService`, leitor `HttpNoticeSourceFetcher` (cliente `marketplace-notice-sources`, na lista do `SandboxEffects`), contagem do dia no `MarketplaceNoticeMonitor` e o motivo de descarte `sem_origens`.
- **Rota de avisos:** a origem é conferida pela política (catálogo), no lugar do `NoticeSourceFilter`; o validador da subida deixa de exigir a lista.
- **Conector:** `ConnectorLimits.NoticeSourcesUrl` (a página oficial; no Mercado Livre, a F2) e `IMarketplaceChannelInfo.Channels`/`NoticeSourcesUrl`.
- **Saúde da empresa:** causa informativa `notices_off`, por `IMarketplaceDirectory.NoticeReceptionOffAsync`.
- **Endpoints da plataforma:** lista, prévia, sincronizar e salvar; OpenAPI e cliente gerado.
- **Front:** `/plataforma/canais-de-venda/origens`, link na tela "Canais de venda", texto novo na Saúde.
- **Docs:** `docs/infra/host-integracoes.md` (a lista sai do compose e vai para a tela).

## Telas e estados
- **Plataforma → Canais de venda → Origens confiáveis:** um cartão por canal com a situação, a Saúde do dia e a lista; "Editar lista" abre o painel com o texto (um por linha), "Sincronizar", "Ver prévia", a prévia (entram, saem, ficam, recusadas) e o código do 2FA com "Salvar lista". Carregando, vazio e erro.
- **Saúde da integração (empresa):** linha informativa por conta quando o canal está com a recepção desligada.

## Plano de testes
- **Unidade:** `NoticeSourceRulesTests` (IPv4, IPv6, CIDR, faixa fora do início, larga demais, interno, zero à esquerda, teto, prévia, extração da página, contagem do dia, validador).
- **Integração (Testcontainers):** `PlatformAuthTests.NoticeSources` (acesso negado a quem não é operador, prévia, 2FA, validação antes do 2FA, nada a salvar, 409, auditoria, lista vazia, sincronizar recusado, vazio e com prévia); `ChannelNoticeSourcesTests` (lista vazia desliga e conta, Saúde da empresa avisa, fora recusado e contado, dentro aceito, log sem endereço); `ChannelNoticeInboxTests` passa a gravar a lista no catálogo.
- **Vitest:** tela das origens (situação, prévia, 2FA e mensagem do "Sincronizar") e o texto novo da Saúde.
- Sem teste de padrão repetido. **Sem E2E** (MKT-01z).

## Não faz
- Não busca a lista sozinha de tempos em tempos nem avisa quando a página oficial muda: o "Sincronizar" é manual (a página recusa leitura automática hoje).
- Não grava nada sem o operador: nem o "Sincronizar", nem uma lista vinda de fora da tela.
- Não guarda o endereço de quem mandou um aviso recusado, nem guarda a contagem do dia em banco (ela é do processo e zera ao reiniciar; a métrica guarda a série).
- Não tem lista por empresa: a origem é do canal.
- Não substitui a reconsulta com o token da conta, nem o limite por origem e por vendedor da MKT-00c2.
- Não muda o bloco do nginx nem o limite de taxa da rota.
- Não liga a recepção em produção: isso é da MKT-01z, depois de cadastrar a lista.

## Pontos em aberto
- **Decisão (pendente de confirmação do PO) — faixa mínima.** IPv4 a partir de /16 e IPv6 a partir de /32; o Mercado Livre publica endereços soltos.
- **Decisão (pendente de confirmação do PO) — endereço interno recusado.** Privado, local, loopback, multicast e reservado não entram: com o proxy mal configurado, um endereço interno deixaria passar todo aviso.
- **Decisão (pendente de confirmação do PO) — teto de 500 entradas por canal.**
- **Decisão (pendente de confirmação do PO) — lista vazia pode ser salva** (com 2FA): é o jeito de desligar a recepção de um canal em emergência, sem reiniciar.
- **Decisão (pendente de confirmação do PO) — contagem do dia em memória** (por processo), sem tabela nova; a série fica na métrica.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 08/12/2026 | 0.1 | História escrita a partir da aprovação do PO de 07/12/2026 (D-24), com o contexto conferido no código. | Claude |
| 08/12/2026 | 1.0 | Implementada: tabela no catálogo, tela da plataforma com prévia, "Sincronizar" e 2FA, auditoria, política na rota de avisos (lista obrigatória em produção, por canal), contagem do dia, informação na Saúde da empresa, ajuda. | Claude |

## Revisão de segurança (08/12)
- **M1:** canal sem lista em produção responde 503 (reentrega); origem fora da lista mantém 200. Alerta de plataforma no primeiro descarte `sem_origens` do dia.
- **M2:** `RequireAllowedSources=false` em produção derruba a subida; em produção a lista é sempre obrigatória.
- **Baixas:** cache com contador de geração (leitura em curso não regrava lista velha); "Sincronizar" limitado a 5 por minuto por operador e prazo de 10 s cobrindo o corpo; faixas recusadas ampliadas (64:ff9b::/96, 2002::/16, 2001:db8::/32, ::a.b.c.d, 192.0.0.0/24, 198.18.0.0/15); `method` da auditoria decidido pelo servidor (selo do "Sincronizar"); conflito de criação só no índice único do canal (23505); Saúde da empresa sem o aviso quando o catálogo não responde (nunca 500); tempo esgotado na leitura da página vira "falha de leitura".
