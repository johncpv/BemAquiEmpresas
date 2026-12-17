# MKT-06g — Publicar em lote a partir de uma seleção de produtos

| Campo | Valor |
|---|---|
| ID | MKT-06g |
| Título | O dono escolhe vários produtos ("todos de Ferragens sem anúncio nesta conta"), o sistema cria as fichas com categoria lembrada ou sugerida e ficha técnica preenchida, mostra numa grade o que falta em cada uma, e **"Publicar 37 prontos"** publica com **teto por envio e por dia**, **retenção para aprovação** acima do limite de lote e **resumo aos Proprietários** |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio |
| Status | Done (16/12/2026; P6-07 decidida em 13/12) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §3, §6 e §7 (R-04, R-05, R-08) · [revisão](../integracoes/marketplaces/05-revisao.md) S-4, S-9, A-1, U-1 · MKT-00g2 (limite de lote e retidos) · MKT-00e2 (lote com "Desfazer", referência de tela) |
| Dependências | MKT-06d (MKT-06e para produtos com grade) |
| Bloqueia | MKT-06z |
| Repositórios | ERP |
| Ordem | 9 do M6 |

## User story
Como **dono de uma loja com centenas de produtos**, quero **publicar muitos de uma vez, só completando o que o sistema não conseguiu preencher**, para **colocar o catálogo no canal em uma tarde, sem medo de publicar errado em massa**.

## Contexto (conferido no código em 12/12/2026)
- O vínculo em lote (MKT-00e2) já tem o padrão de tela: prévia com marcados e desmarcados, contagem no botão, resultado em `aria-live` e "Desfazer" por alguns minutos. Publicar **não tem desfazer** no canal: o equivalente é "Pausar os publicados deste lote".
- O limite de lote da conta e a tela "Retidos" com `marketplaces.approve` existem para estoque e preço (MKT-00g2, 00h); a aprovação fica presa ao valor visto (MKT-00h 1.1, A1).
- A fila tem lote e tempo máximos por execução, rodízio entre contas e cotas do aplicativo no catálogo (A-1, S-9); a 06d põe publicar na menor prioridade com fatia do orçamento.
- O Catálogo lista produtos com busca e página (`ICatalogLookup.ListAsync`, `Catalog.Contracts/CatalogContracts.cs:86`) e tem categoria por produto.
- A 06b guarda a memória de categoria (categoria do ERP → categoria do canal, por conta) e o "Lembrado" dos atributos.

## Glossário
- **Lote de publicação:** a seleção de produtos que vira fichas de uma vez, com um id e um dono.
- **Teto por envio / por dia:** o máximo de anúncios publicados por confirmação e por conta em 24 h.

## Critérios de aceite

### Selecionar e criar as fichas
1. **Dado** `marketplaces.edit` e uma conta, **quando** abro "Publicar vários" em Anúncios → "A publicar", **então** escolho produtos com filtros (categoria do ERP, marca, "sem anúncio nesta conta" marcado por padrão, com estoque publicado, com fotos) e vejo a contagem; até **200 produtos por lote** (parâmetro); "Criar fichas de 120 produtos" cria as fichas em Rascunho por job (com `tenantId`), uma por produto, pulando quem já tem ficha aberta ou anúncio vinculado nesta conta (com o motivo) (teste: integração; Vitest).
2. **Dado** as fichas criadas, **quando** o job preenche, **então** cada uma recebe a categoria da **memória** da conta para a categoria do ERP do produto; sem memória, a **1ª sugestão do canal** pelo título, marcada **"Sugerida: confira"** (nunca aceita em silêncio); a ficha técnica "Do produto" e "Lembrado" (06b), as fotos prontas (06c) e o tipo de anúncio escolhido no lote (um para todas, mudável por ficha) (teste: integração; o preditor chamado pela fila com a fatia do orçamento).

### Revisar em grade
3. **Dado** o lote, **quando** abro a grade, **então** cada linha mostra produto, categoria (com o chip "Lembrada" ou "Sugerida: confira"), pendências contadas, preço, quanto sobra (com `sales.view_cost`) e situação; abas-filtro com contagem: **Prontas · Com pendência · Categoria a conferir · Publicadas · Com erro**; "Aceitar as categorias sugeridas" marca em lote só as que a pessoa selecionar; campo comum a várias fichas (um atributo da mesma categoria, o tipo de anúncio, a condição) pode ser preenchido para as selecionadas de uma vez (teste: integração; Vitest).
4. **Dado** uma ficha com "Sugerida: confira", **quando** calculo as pendências, **então** ela **não é "Pronta"** até a pessoa aceitar ou trocar a categoria (teste: unidade).

### Publicar o lote (P6-07, R-04)
5. **Dado** `marketplaces.publish` e fichas "Prontas" selecionadas, **quando** clico **"Publicar 37 prontos"**, **então** vejo a prévia agrupada ("37 anúncios · preço médio R$ 84,30 · 2 com quanto sobra abaixo de 10% · 412 unidades no canal") e a confirmação diz o efeito; o envio respeita o **teto por envio** (padrão 50) e o **teto por dia por conta** (padrão 200), ambos parâmetros da conta com teto de configuração; acima deles, o botão diz "Publicar 50 agora; 12 ficam para amanhã" (teste: integração com os tetos; Vitest).
6. **Dado** um lote maior que o **limite de lote da conta** (MKT-00g2), **quando** confirmo, **então** o lote inteiro fica **retido** em "Retidos" com a prévia agrupada, até alguém com `marketplaces.approve` aprovar (todos, alguns) ou descartar; aprovar **refaz a prévia** de cada ficha (preço, mínimo, estoque) e publica só as que continuam prontas; quem pediu não aprova o próprio lote quando houver outro aprovador ativo (teste: integração; aprovação presa à prévia vista).
7. **Dado** o lote publicando, **quando** a fila executa, **então** cada ficha segue a 06d (com "Conferindo no canal" e a regra de não publicar duas vezes), com **no máximo N fichas por execução por conta** e rodízio entre contas; pedidos e estoque de qualquer empresa nunca esperam por publicação (prioridade e fatia do orçamento) (teste: integração com duas empresas: a fila de pedidos da outra não atrasa além do critério de latência da MKT-00g2).
8. **Dado** o lote terminado, **quando** abro o resultado, **então** vejo "34 publicados · 2 em revisão no canal · 1 reprovado" com o motivo de cada um e as ações "Corrigir", "Tentar de novo" e **"Pausar os publicados deste lote"** (`marketplaces.publish`; com mais que o limite de lote, retido para `approve`, pela 06f) (teste: integração; Vitest).

### Resumo e auditoria
9. **[Segurança]** **Dado** um dia com publicações na conta, **quando** o dia fecha, **então** os **Proprietários** recebem por e-mail (fila, Hangfire, com `tenantId`) o resumo "Hoje foram publicados 37 anúncios no {canal} — {conta}, por {pessoas}", com o link para a lista; sem publicação, nada é enviado; o e-mail não leva preço, custo nem dado de comprador (teste: integração do job; conteúdo do e-mail).
10. **Dado** o lote, **quando** consulto o histórico, **então** o lote tem id, quem criou, quem confirmou, quem aprovou (se retido), a prévia agrupada vista e o resultado, auditados (teste: integração).

### Segurança e telas
11. **[Segurança]** **Dado** produto, ficha, lote ou conta de outra empresa ou de outra conta, **quando** seleciono, edito em grade, publico, aprovo ou pauso, **então** 404 igual ao de inexistente, também dentro da lista enviada (um id alheio derruba o pedido inteiro com 404, sem publicar o resto); sem a ação, 403 (teste: integração de IDOR com lista mista).
12. **Dado** a tela "Publicar vários", **quando** abro, **então** o passo a passo é: Escolher produtos → Revisar → Publicar → Resultado; estados de carregando (com progresso "Criando fichas: 80 de 120"), vazio ("Nenhum produto com esses filtros", com "Limpar filtros") e erro; resultado em `aria-live`; a 400 px a grade vira cartões; `Ajuda/canais-publicar-varios.md` (nova) no mesmo commit, com `<Dica>` em "Sugerida: confira", "Teto por dia" e "Retido para conferência"; ao fim, o próximo passo é "Ver os anúncios publicados" e, com reprovados, "Corrigir os reprovados" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Nada aceito em silêncio:** categoria sugerida sem conferência não é "Pronta".
- **Tetos por envio e por dia**, parâmetros com teto; acima do limite de lote, retido para `approve` (R-04).
- **Publicar não ocupa a fila** de ninguém: menor prioridade, fatia do orçamento, lote por execução e rodízio (R-08).
- **Sem desfazer no canal**: a saída é pausar o lote, pela 06f.
- **Resumo diário aos Proprietários**, sem preço, custo nem comprador.

## O que muda
- **Tabelas (schema `marketplaces`):** `listing_batches` (conta, quem criou, filtros, situação, prévia agrupada, quem confirmou, quem aprovou, auditoria), `listing_drafts.batch_id`; parâmetros da conta `publish_per_send_max`, `publish_per_day_max`.
- **Jobs:** criar fichas do lote; resumo diário por e-mail.
- **Endpoints:** seleção, criar fichas, grade (ler, editar comum), publicar lote, retidos de publicação, resultado, pausar o lote.
- **Permissões:** `marketplaces.edit` (fichas), `marketplaces.publish` (publicar e pausar), `marketplaces.approve` (retidos).

## Plano de testes
- **Unidade:** "Pronta" com categoria sugerida; tetos; prévia agrupada.
- **Integração (Testcontainers, conector de teste), `ListingBatchTests`:** criar fichas pulando os que já têm; memória e sugestão; edição comum; tetos por envio e por dia; retido e aprovação com prévia refeita; segregação de quem pede e aprova; fila de duas empresas; resultado; pausar o lote; resumo por e-mail; IDOR com lista mista.
- **Vitest:** passo a passo, grade e cartões, abas com contagem, progresso, estados.

## Fora do escopo
- Publicar por planilha (a grade cobre; planilha de fichas pode vir depois).
- Publicar o mesmo lote em várias contas ou canais de uma vez.

## Riscos
- Limite real de publicação do canal desconhecido (08 §10): tetos conservadores e parâmetro; a MKT-06z mede com usuário de teste.
- Categoria sugerida errada em massa: nunca aceita sem conferência; "Aceitar as sugeridas" só para as selecionadas.

## Perguntas [PO]
- **P6-07** Tetos do lote? **Recomendação: 50 por envio e 200 por dia por conta**, parâmetros; acima do limite de lote, retido para `approve`; resumo diário aos Proprietários.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do épico MKT-06 e do plano do M6, com o contexto conferido no código. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): tetos, retenção com prévia refeita, segregação de quem pede e aprova e resumo aos Proprietários (R-04); fila sem atraso para pedidos e estoque de outras empresas (R-08); "não publicar duas vezes" por ficha (R-05); lista com id alheio recusada inteira (R-06). | Claude |
| 16/12/2026 | 0.3 | Correções da revisão de segurança do PR #503. M1: resumo diário às 00:05 (São Paulo) sobre o dia anterior inteiro [início de ontem, início de hoje), marca `publish_digest_on` = ontem, inclui conta desconectada e conta cada tentativa pelo seu horário (variação pela dela). M2: tetos contam anúncios; ficha de grade no formato um anúncio por variação pesa as variações marcadas (Split com peso, janela com `listing_draft_variations.attempt_at`, limite de lote); 409 `publish_send_cap` quando a ficha não cabe no teto por envio. M3: "Tentar de novo só as que faltam" passa pelos tetos e marca a conta (xmin). B1: "quanto sobra" gravado na prévia some para quem não tem `sales.view_cost` (retidos e histórico). B2: "Retomar" só para lote parado pela última atividade (`listing_batches.progress_at`), 409 `batch_running` senão; no job, ficha já aberta do mesmo lote conta como criada e a contagem vem do banco. B6: a pausa do lote avisa quantos ficaram fora do teto de 200. B7: testes de envio simultâneo, fila recusando, retomar, ficha de grade e resumo perto da meia-noite. **Pendências para a MKT-06z:** B3 — desempenho dos retidos (prévia refeita por envio, N+1 em `HeldAsync`); B4 — aprovação do lote sem 2FA (segue o precedente da 06f; 2FA por ação é decisão adiada); B5 — "aprovar alguns" do lote retido não existe (aprova todos os que continuam prontos ou descarta). | Claude |
