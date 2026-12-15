# MKT-06d — Publicar e acompanhar a moderação: prévia com quanto sobra, sem publicar duas vezes

| Campo | Valor |
|---|---|
| ID | MKT-06d |
| Título | Com a ficha **Pronta**, quem tem `marketplaces.publish` vê a **prévia** (preço da tabela da conta, nunca abaixo do mínimo; estoque publicado; tarifa estimada pelo canal e **quanto sobra** por tipo de anúncio) e confirma **"Publicar"**; o ERP valida no canal, cria o anúncio **sem nunca repetir às cegas** uma criação sem resposta, sobe fotos e descrição, e o anúncio nasce **vinculado**; a revisão do canal aparece como **"Em revisão no canal"** ou **"Reprovado pelo canal"**, com o motivo e como corrigir |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio |
| Status | Ready for Review (implementada em 14/12/2026; P6-01 a P6-12 aceitas pelo PO em 13/12/2026; 2FA na publicação depende da confirmação do PO) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §3, §5, §6 e §7 (R-04, R-05, R-08, R-10, R-11, R-12, R-13, R-20) · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §1, §4, §7 e §10 · [plano](../integracoes/marketplaces/00-plano.md) §2.2 (princípios 2, 3, 5 e 12) · [revisão](../integracoes/marketplaces/05-revisao.md) S-4, S-11, A-1, U-4 · MKT-00g1, 00g2, 00h, 00n |
| Dependências | MKT-06b, MKT-06c, MKT-00g2 (estoque publicado e disjuntor), MKT-00h (preço publicado), MKT-00n (margem por venda, para quanto sobra), MKT-01b (aviso `items` já roteado) |
| Bloqueia | MKT-06e, 06f, 06g, 06h2 |
| Repositórios | ERP |
| Ordem | 6 do M6 |

> **Texto de tela.** Botão **"Publicar"** → confirmação **"Publicar no {canal}"** → mensagem **"Anúncio enviado ao canal"**; depois, **"Publicado"** ou **"Em revisão no canal"**. Situações novas na lista: **"Conferindo no canal"** ("Não tivemos a resposta do canal. Estamos procurando o anúncio antes de tentar de novo") e **"Reprovado pelo canal"**.

## User story
Como **dono de uma loja**, quero **publicar o anúncio sabendo antes o preço, a quantidade e quanto vai sobrar em cada tipo de anúncio**, e **acompanhar se o canal aprovou**, para **não publicar no prejuízo, não publicar duas vezes e corrigir rápido o que o canal recusar**.

## Contexto (conferido no código em 12/12/2026)
- O preço publicado é o alvo da tabela da conta × quantidade por unidade vendida, conferido com `PriceFloor.IsBelow` e `IMinimumPrices` (MKT-00h; `SharedKernel/PriceFloor.cs:14`); produto sem mínimo não tem preço publicado (S-4).
- O estoque publicado é o disponível do local da conta menos a reserva de segurança, kit pelo menor componente, nunca negativo (MKT-00g1); o disjuntor retém lote acima do limite de lote da conta para `marketplaces.approve` (MKT-00g2).
- O vínculo (`ListingLink.cs:16-31`) tem as fontes de sugestão e as manuais; a quantidade por unidade vendida é inteira ≥ 1 (S-4). O anúncio importado (`Listing.cs`) entra pela importação e pelo aviso `items` com reconsulta (MKT-01b, `FetchListingExecutor.cs`).
- A margem por venda tem um dono (Vendas, A-8) e o resultado do canal acrescenta tarifas e imposto estimado (MKT-00n, U-5); o custo só aparece com `sales.view_cost`.
- Os avisos de saúde têm tipos por assunto (`Marketplaces.Domain/Queue/ChannelThrottle.cs:85-162`); `RejectedError(Code, SafeMessage)` é estado, não falha (`MarketplaceConnector.cs:171`).
- No Mercado Livre ([08](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md)): `POST /items/validate` antes; criar; descrição depois; **sem sandbox**; anúncio duplicado é fechado pelo canal; situação `under_review` com subsituações e `GET /moderations/last_moderation` com motivo e solução; tipos de anúncio com custo diferente.

## Glossário
- **Prévia de publicar:** o que vai ao canal e o que sobra, calculado na hora e guardado com uma versão (a confirmação aponta a prévia vista).
- **Chave da tentativa:** id único de cada tentativa de criar, guardado antes da chamada.
- **Conferindo no canal:** a criação saiu e a resposta não chegou (tempo esgotado, queda, erro do canal depois do envio): o ERP **procura** o anúncio antes de qualquer nova tentativa.
- **Quanto sobra:** preço − tarifa estimada pelo canal − custo − imposto estimado, por unidade.

## Critérios de aceite

### Pré-condições (P6-02, P6-08)
1. **Dado** uma ficha "Pronta", **quando** abro "Prévia", **então** a publicação só é oferecida com: conta "Conectada"; **"Importar pedidos" e "Enviar estoque" ligadas** (P6-02); tabela de preço na conta; produto ativo com preço mínimo e alvo **igual ou acima** do mínimo; **estoque publicado de 1 ou mais** (P6-08); perfil de publicação lido há menos de 24 h; sem cada uma, a prévia diz o motivo e a ação ("Ligue Importar pedidos na conta", "Defina o preço mínimo", "Sem estoque para publicar: ajuste o estoque"); "Enviar preço" desligada só avisa: "Depois de publicado, o preço não acompanha a tabela até você ligar Enviar preço" (teste: integração por pré-condição).

### Prévia (P6-06)
2. **Dado** as pré-condições atendidas, **quando** a prévia é calculada, **então** mostra: título (ou nome do grupo e "o canal monta o título"), categoria, tipo de anúncio, fotos, preço (alvo da tabela e o mínimo ao lado), quantidade (estoque publicado e o disponível) e, por tipo de anúncio disponível, a **tarifa estimada pelo canal** (`EstimateFeesAsync`, quando o conector tem; senão "Tarifa: o canal não informa antes da venda") e **quanto sobra** por unidade e em %, com o chip "Estimado"; custo e quanto sobra só aparecem com `sales.view_cost` (sem ela: preço, tarifa e "Sem acesso ao custo"); o imposto é o estimado da MKT-00n (U-5) ou "Sem imposto: falta a nota"; a prévia ganha versão (teste: integração nos dois perfis; unidade da conta).
3. **Dado** a prévia, **quando** algo muda antes de confirmar (preço, mínimo, estoque, ficha, perfil), **então** confirmar devolve 409 `preview_stale` e a tela recalcula ("A prévia mudou: confira de novo") (teste: integração).

### Publicar
4. **Dado** `marketplaces.publish` (P6-01) e a prévia vista, **quando** confirmo "Publicar no {canal}", **então** a ficha vai a **"Publicando"**, grava a **chave da tentativa** e a prévia usada, e a fila executa `listing.publish` (prioridade de publicação, a menor; chave `publish:<ficha>`): (a) relê preço, mínimo, estoque e perfil; se algo saiu da regra, para em "Pronta" com a pendência, sem chamar o canal; (b) sobe as fotos que faltam (06c); (c) **valida no canal** (`ValidateListingAsync`): causa de erro devolve a ficha a "Rascunho" com as pendências; (d) **cria** (`CreateListingAsync` com a chave da tentativa); (e) envia a descrição (06c) (teste: integração com o conector de teste em cada passo).
5. **Dado** a criação aceita, **quando** o canal devolve o id, **então**, numa transação: o anúncio entra em `listings` com origem **`PublishedBySystem`** e a ficha, situação lida do canal; nasce o **vínculo confirmado** com a fonte nova **`Published`**, quantidade 1 por unidade vendida e as chaves da conta valendo; o estado publicado de estoque e preço (`published_states`) nasce com o que foi enviado; a ficha guarda o **hash do conteúdo publicado** (06f); tudo auditado com quem publicou (teste: integração conferindo anúncio, vínculo, estado publicado e auditoria).
6. **[Dinheiro]** **Dado** a criação, **quando** o preço e a quantidade vão ao canal, **então** são o alvo da tabela (2 casas, em real) e o estoque publicado do momento da execução, nunca os da prévia se mudaram para pior (preço abaixo do mínimo ou estoque menor: volta a "Pronta" com pendência); publicar **não gera lançamento** financeiro, fiscal nem de estoque no ERP (teste: integração; contagem de lançamentos).

### Sem publicar duas vezes (R-05)
7. **Dado** a chamada de criar sem resposta certa (tempo esgotado, conexão caída, erro transitório **depois** do envio), **quando** o conector devolve `TransientError` na criação, **então** a ficha vai a **"Conferindo no canal"** e **a criação não é repetida pela fila**: o job de conferência (`listing.check`, 1, 5, 15 e 60 minutos) procura o anúncio pelo SKU e pela chave da tentativa (`FindListingsBySkuAsync`, só anúncios criados depois do início da tentativa, do mesmo tipo de anúncio); achou um, segue o CA 5 com ele; achou mais de um, fica "Conferindo no canal" com o alerta "Pode haver anúncio em dobro: confira no canal" e a lista com "Ver no canal" (teste: integração simulando tempo esgotado com o anúncio criado e sem ele; dois achados).
8. **Dado** as quatro conferências sem achar, **quando** termina, **então** a ficha vai a **"Não publicado: erro"** com "Tentar de novo" (`marketplaces.publish`, nova chave de tentativa e **nova procura antes** de criar); a nova tentativa nunca sai sozinha (teste: integração).
9. **Dado** erro de criação **antes** do envio (sem acesso, limite de taxa, conta pausada) ou recusa do canal (`Rejected`), **quando** acontece, **então** segue a fila de hoje (nova tentativa só para o que não saiu) e a recusa vira "Reprovado pelo canal" com o motivo limpo, sem nova tentativa (teste: integração por tipo de erro).

### Moderação (R-20)
10. **Dado** o anúncio criado com situação de revisão do canal, **quando** o conector a traduz, **então** a ficha mostra **"Em revisão no canal"** (aguardando o canal), ou **"Reprovado pelo canal"** quando o canal pede correção, esconde ou cancela, com o **motivo** e **como corrigir** lidos por `GetModerationAsync` (texto limpo, cortado a 500, sem HTML, sem link); "Corrigir" abre a ficha no campo apontado quando o conector indica a seção (fotos, categoria, ficha técnica); a pendência vai ao aviso de quem publicou e à Saúde (`listing_rejected`, informativo, fora da contagem de erro) (teste: integração com as respostas montadas de cada subsituação neutra).
11. **Dado** o aviso de anúncio do canal (tópico já roteado na MKT-01b), **quando** a reconsulta traz um anúncio com origem `PublishedBySystem`, **então** a situação da ficha acompanha (aprovado → "Publicado"; reprovado → CA 10), e uma **conferência diária** relê os anúncios da empresa que estão "Em revisão no canal" há mais de 24 h, para o aviso perdido (teste: integração do consumidor e da conferência).
12. **Dado** "Reprovado pelo canal" sem volta (o canal cancelou e não aceita correção), **quando** o conector indica, **então** a ficha vai a "Encerrado" com o motivo e o próximo passo "Criar outra ficha a partir desta" (copia tudo, sem o id do canal) (teste: integração).

### Segurança
13. **[Segurança]** **Dado** a prévia, publicar, tentar de novo e corrigir, **quando** recebem ficha, conta ou produto de outra empresa ou de outra conta, **então** 404 igual ao de inexistente; sem `marketplaces.publish`, 403 `forbidden` (a prévia fica visível com `marketplaces.view`, sem o botão); conta pausada, com "Acesso vencido", "Canal não liberado" ou módulo desligado: nada sai, a ficha fica "Aguardando a conta" e volta sozinha (R-10) (teste: integração de IDOR; caso na varredura "módulo desligado").
14. **[Segurança]** **Dado** o que o canal devolve (id do anúncio, situação, motivo, link), **quando** chega, **então** id com a forma conferida pelo conector, link só `https` no host do canal (S-11), texto limpo; nada do comprador; publicar fica no histórico da conta com quem, quando e o que foi enviado (sem fotos) (teste: respostas montadas malformadas).

### Telas, ajuda e próximo passo
15. **Dado** a "Prévia" da ficha e a aba "A publicar", **quando** abro, **então** a prévia mostra o que vai ao canal em blocos com rótulo e, lado a lado por tipo de anúncio, preço, tarifa estimada e quanto sobra ("Clássico: sobra R$ 21,40 (24%) · Premium: sobra R$ 12,10 (13%)"), números com `tabular-nums`, chip "Estimado"; a lista mostra a situação com chip de texto e a faixa lateral âmbar em "Conferindo no canal" e vermelha em "Reprovado pelo canal"; estados de carregando, vazio e erro; resultado em `aria-live`; a 400 px os tipos empilham; `Ajuda/canais-ficha-do-anuncio.md` e `Ajuda/canais-anuncios.md` atualizadas no mesmo commit, com `<Dica>` em "Quanto sobra", "Conferindo no canal" e "Em revisão no canal"; publicado, o próximo passo é "Ver no canal" e "Publicar outro produto" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Criar nunca é repetido às cegas** (R-05): resposta incerta vira procura; nova tentativa só por pessoa, com nova procura antes.
- **Preço e quantidade são do momento da execução**, dentro das regras de sempre (mínimo, sem mínimo não publica, estoque publicado ≥ 1).
- **O anúncio publicado é um anúncio como os outros**: vínculo, estoque, preço, pedidos, nota e repasse seguem a cadeia do M1 ao M5.
- **Quanto sobra é estimativa** (R-12): nunca vira lançamento; a tarifa real vem do pedido (MKT-00l).
- **Publicar é a menor prioridade da fila**, com fatia máxima do orçamento do aplicativo (R-08).

## O que muda
- **Colunas (schema `marketplaces`):** `listing_drafts.publish_attempt_key`, `publish_started_at`, `preview_version`, `published_content_hash`, `moderation_reason`, `moderation_remedy`, `moderation_section`; `listing_link_source` ganha `Published` (texto conferido no domínio).
- **Contrato do conector:** `ValidateListingAsync`, `CreateListingAsync(call, ListingDraftData, attemptKey)`, `FindListingsBySkuAsync(call, sku, since)`, `GetModerationAsync(call, listingId)`, `EstimateFeesAsync(call, categoria, tipo, preço)` (opcional); situações de revisão neutras; conector de teste com criação incerta.
- **Fila:** tipos `listing.publish` e `listing.check`; conferência diária de revisão.
- **Saúde:** `listing_publish_checking`, `listing_rejected`, `listing_possible_duplicate`.
- **Endpoints:** prévia, publicar, tentar de novo, criar outra ficha a partir desta.
- **Permissões:** `marketplaces.publish` (P6-01); `sales.view_cost` para custo e quanto sobra.

## Plano de testes
- **Unidade:** pré-condições; conta de quanto sobra; tradução das situações de revisão; versão da prévia.
- **Integração (Testcontainers, conector de teste), `ListingPublishTests` e `ListingModerationTests`:** cada pré-condição; prévia nos dois perfis; prévia vencida; publicar ponta a ponta; anúncio, vínculo e estado publicado nascidos; preço que caiu abaixo do mínimo entre a prévia e a execução; criação incerta com e sem anúncio no canal; dois achados; tentar de novo; recusa; moderação por subsituação; aviso e conferência diária; sem volta; IDOR; conta pausada; nenhum lançamento.
- **Regressão:** caso na varredura "módulo desligado"; estoque, preço e pedido de anúncio publicado pelo sistema iguais aos de anúncio importado.
- **Vitest:** prévia, tipos lado a lado, chips, faixas, estados, 400 px.

## Fora do escopo
- Variações (06e), editar e encerrar (06f), lote (06g), o conector do Mercado Livre (06h2).
- Publicar com estoque zero ou sob encomenda (P6-08); anúncio de catálogo (P6-03).

## Riscos
- **Duplicado:** a procura depende do SKU no anúncio; o SKU é sempre enviado e é o código do produto. Se o canal demorar a indexar, as conferências em 1, 5, 15 e 60 minutos cobrem; o resto é a pessoa, com o alerta.
- **Tarifa estimada diferente da real:** chip "Estimado" e a tarifa real do pedido no resultado.
- **Revisão do canal demorada:** a conferência diária e o aviso mantêm a ficha honesta.
- **B7 (revisão de segurança do PR, registrado, sem implementar):** duas execuções que adotam o mesmo anúncio ao mesmo tempo podem colidir no `Add` do anúncio (índice único por conta e id no canal). A transação desfaz e a fila repete: na repetição, o anúncio já existe e a adoção segue. Sem efeito em dobro.
- **B8 (registrado, sem implementar):** o detector de link em texto do canal pode marcar como link um texto como "Ltda.ME" ou "frase.Outra" (sem espaço depois do ponto). Efeito: o trecho sai do texto limpo, e nada é publicado nem aceito por causa disso. Afinar com lista de domínios de topo se aparecer em uso real.

## Perguntas [PO]
- **P6-01** Ação própria `marketplaces.publish`? **Recomendação: sim.**
- **P6-02** Exigir "Importar pedidos" e "Enviar estoque" ligadas? **Recomendação: sim, as duas.**
- **P6-06** Quanto sobra na prévia? **Recomendação: sim** (diferencial; custo só com `sales.view_cost`).
- **P6-08** Estoque zero ou sob encomenda? **Recomendação: não no M6**, pendência registrada.
- **2FA ao publicar** (em aberto). **Recomendação aplicada: publicar sem 2FA**; o 2FA fica só para encerrar (06f). Ligar é configuração: `Marketplaces:Publish:RequireTwoFactor=true` (a prévia passa a dizer `twoFactorRequired` e a tela pede o código do autenticador em Publicar e Tentar de novo). **Depende da confirmação do PO.**

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do épico MKT-06, do plano do M6 e da leitura pública de publicação do Mercado Livre, com o contexto conferido no código. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): criação nunca repetida às cegas, com procura por SKU e chave da tentativa e alerta de dobro (R-05); preço e estoque relidos na execução e nunca piores que a prévia (R-11, R-13); quanto sobra só estimado e sem lançamento (R-12); menor prioridade e fatia do orçamento (R-08); conferência diária da revisão (R-20); conta parada e módulo desligado (R-10); texto do canal não confiável (R-03). | Claude |
| 14/12/2026 | 1.0 | Implementada: prévia (sem gravar) com tarifa estimada pela fila e quanto sobra por tipo de anúncio; publicar com a prévia vista (versão da prévia) e relida na execução; marca de criação gravada antes da chamada (re-execução nunca recria: vai para Conferindo no canal, procura pelo SKU e pela chave da tentativa em 1, 5, 15 e 60 min); Tentar de novo procura antes; anúncio, vínculo (fonte Published) e estado publicado numa transação; descrição pela fila; revisão do canal pela fila, pelo aviso do anúncio e pela conferência diária; Criar outra ficha a partir da encerrada. 2FA desligado por configuração (pendente do PO). Achados B1 a B6 da revisão de segurança da 06c: recusa de foto vale 7 dias e Tentar de novo com publish; id de foto fora da forma vira recusa; reenvio da descrição só recusada e com espera; leitura da foto direto no vetor do tamanho do anexo; link em texto com qualquer domínio e formas ofuscadas; miniaturas liberam o blob. | Claude |
| 15/12/2026 | 1.1 | Revisão de segurança do PR: **M1** a ficha nunca fica em "Publicando" para sempre (a conferência diária repõe o pedido parado há mais de 2 h; recusa da validação ou da procura e tentativas esgotadas levam a "Não publicado: erro" com o motivo); **M2** a espera da tentativa (fotos, perfil, teto do "em dobro") conta da tentativa atual (`publish_attempt_at`), e o início do ciclo fica só para a procura; **M3** a adoção grava como publicado o preço e o estoque que o canal mostra, com o alvo do plano (e o mínimo), e o diferente fica "Aguardando envio". **B1** achado sem SKU só vale com a chave exata da tentativa; **B2** "em dobro" e achado que não liga têm teto de 3 dias (depois, erro com o motivo e o alerta aberto), e um achado único que não liga não aparece como "em dobro"; **B3** a conferência diária faz rodízio com carimbo (`follow_up_at`); **B4** leitura de tarifa igual não grava; **B5** "Tentar de novo" confere canal liberado e perfil vencido, e a execução também confere o perfil; **B6** a conferência da prévia na tela espera mais a cada rodada e para em uns 30 minutos. B7 e B8 registrados em Riscos. | Claude |
