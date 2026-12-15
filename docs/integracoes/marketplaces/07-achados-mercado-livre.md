# Marketplaces: achados da leitura da documentação pública do Mercado Livre (MKT-000a)

Parte do [plano de marketplaces](00-plano.md) e da história [MKT-000](../../stories/MKT-000-preparacao-aplicativo-documentacao-e-respostas.md), parte **000a**. A [revisão](05-revisao.md) prevalece sobre o plano.

**Como foi lido.** Em 04/12/2026, só com as páginas públicas da documentação oficial (sem login, sem aplicativo cadastrado, sem usuário de teste). O leitor automático recebeu recusa (403) das páginas de `developers.mercadolivre.com.br`; a leitura foi feita por requisição HTTP direta às mesmas páginas, que abrem sem login. Diferente do que o benchmark supunha, **a documentação do Mercado Livre é pública**: o que ficou "não documentado" abaixo não está na página, e não depende de login. Nenhuma credencial, token ou dado real foi usado.

**Regras das tabelas.** Cada linha traz valor, unidade, fonte e data da leitura (todas 04/12/2026). Linha sem número oficial leva "não documentado — conferir na MKT-000b com usuário de teste". Número de blog, fórum ou concorrente **não conta**; quando diverge, aparece só como observação. As páginas oficiais trazem a data da própria última atualização, anotada junto da fonte: a MKT-01z reconfere tudo antes da implantação.

## 0. Fontes oficiais lidas

| Código | Página | Última atualização dita pela página |
|---|---|---|
| F1 | https://developers.mercadolivre.com.br/pt_br/autenticacao-e-autorizacao | 29/12/2025 |
| F2 | https://developers.mercadolivre.com.br/pt_br/produto-receba-notificacoes | 03/11/2026 |
| F3 | https://developers.mercadolivre.com.br/pt_br/rate-limit-erro-429 | 05/05/2026 |
| F4 | https://developers.mercadolivre.com.br/pt_br/boas-praticas-para-usar-a-plataforma | 30/12/2025 |
| F5 | https://developers.mercadolivre.com.br/pt_br/itens-e-buscas | 31/08/2026 |
| F6 | https://developers.mercadolivre.com.br/pt_br/realizacao-de-testes | 30/12/2025 |
| F7 | https://developers.mercadolivre.com.br/pt_br/gerenciar-reclamacoes | 20/08/2026 |
| F8 | https://developers.mercadolivre.com.br/pt_br/variacoes | 29/12/2025 |
| F9 | https://developers.mercadolivre.com.br/pt_br/produto-sincronizacao-de-publicacoes | página sem data |
| F10 | https://developers.mercadolivre.com.br/pt_br/estoque-distribuido | 22/04/2026 |
| F11 | https://developers.mercadolivre.com.br/pt_br/estoque-multi-origem | 15/05/2026 |
| F12 | https://developers.mercadolivre.com.br/pt_br/convivencia-full-e-flex | 15/05/2026 |
| F13 | https://developers.mercadolivre.com.br/pt_br/mercado-envios-2 | 06/07/2026 |
| F14 | https://developers.mercadolivre.com.br/pt_br/importar-nota-fiscal | página sem data |
| F15 | https://developers.mercadolivre.com.br/pt_br/gestao-packs | 29/12/2025 |
| F16 | https://developers.mercadolivre.com.br/pt_br/elegibilidade-de-catalogo | página sem data |
| F17 | https://developers.mercadolivre.com.br/pt_br/user-products | 17/06/2026 |
| F18 | https://developers.mercadolivre.com.br/pt_br/gerenciamento-de-vendas | 21/09/2026 |
| F19 | https://www.mercadopago.com.br/developers/en/docs/reports/released-money/api | página sem data |

## 1. Token e autorização (CA 3)

| Item | Valor | Unidade | Fonte | Lida em |
|---|---|---|---|---|
| Validade do token de acesso | 21600 (campo `expires_in`; a página diz "expirará após 6 horas") | segundos | F1 | 04/12/2026 |
| Validade do token de renovação | 6 meses; expira sozinho e exige novo fluxo de autorização | meses | F1 (seção "Erro Invalid Grant") | 04/12/2026 |
| Renovação é de uso único? | **Sim.** Cada renovação devolve um `refresh_token` novo; "apenas o último" vale; o usado "se tornará inválido"; só o `client_id` dono pode usá-lo | regra | F1 | 04/12/2026 |
| O que o canal responde ao reuso | HTTP 400, `error: invalid_grant`, `error_description: "Error validating grant. Your authorization code or refresh token may be expired or it was already used"`, `cause: []` | código e corpo | F1 | 04/12/2026 |
| Quando renovar | Sugestão do canal: renovar "somente quando perder validade" | regra | F1 | 04/12/2026 |
| Tolerância ao reuso do token anterior | não documentado — conferir na MKT-000b com usuário de teste | — | F1 | 04/12/2026 |
| Escopos existentes | `offline_access`, `read`, `write` (os únicos aceitos; outro dá `invalid_scope`) | lista | F1 | 04/12/2026 |
| Escopo mínimo que serve | A página mostra o conjunto `offline_access read write` na resposta e não diz qual é o mínimo: não documentado — conferir na MKT-000b com usuário de teste | — | F1 | 04/12/2026 |
| PKCE | **Opcional por aplicativo**: só vale se o aplicativo tiver o fluxo habilitado; "ao ser ativada esta opção, o envio do campo se torna obrigatório" (`code_challenge` e `code_challenge_method` na autorização; `code_verifier` na troca) | regra | F1 | 04/12/2026 |
| Métodos de PKCE | `S256` (SHA-256) e `plain` (o canal desaconselha) | lista | F1 | 04/12/2026 |
| Quem pode autorizar | Só a conta principal (administrador); operador ou colaborador recebe `invalid_operator_user_id` | regra | F1 | 04/12/2026 |
| Eventos que invalidam o token de acesso antes do prazo | Troca de senha do usuário; troca do Client Secret do aplicativo; revogação pelo usuário; **4 meses sem nenhuma chamada** do aplicativo à API | lista | F1 | 04/12/2026 |
| Causas de `invalid_grant` | Código ou token inválido, expirado, revogado, de outro fluxo ou de outro cliente; `redirect_uri` diferente; vendedor com pendência de dados ou documentos; revogação interna do canal (senha, desvinculação de dispositivo, fraude) | lista | F1 | 04/12/2026 |
| Códigos de erro do endpoint de token | `invalid_client` (client_id ou segredo), `invalid_grant`, `invalid_scope`, `invalid_request`, `unsupported_grant_type`, `forbidden` 403, `local_rate_limited` 429, `unauthorized_client` (sem grant do usuário), `unauthorized_application` (aplicativo bloqueado) | lista | F1 | 04/12/2026 |
| `redirect_uri` | Igual ao cadastrado, sem parte variável; o que variar vai em `state` | regra | F1 | 04/12/2026 |
| `state` | Recomendado; o canal **não o valida**, quem confere é o aplicativo | regra | F1 | 04/12/2026 |
| Revogação | Revogar o grant (pelo integrador ou pelo vendedor) invalida acesso e renovação | regra | F1 | 04/12/2026 |
| Formato do token | `APP_USR-...` (acesso) e `TG-...` (renovação), com o `user_id` no fim | formato | F1 | 04/12/2026 |

## 2. Avisos (CA 4)

| Item | Valor | Unidade | Fonte | Lida em |
|---|---|---|---|---|
| Prazo de resposta ao aviso | HTTP 200 em até 500 | milissegundos | F2 | 04/12/2026 |
| Consequência de não responder | Os tópicos podem ser **desativados** ("fall back"); os avisos desse período **não são guardados** e é preciso se inscrever de novo nos tópicos | regra | F2 | 04/12/2026 |
| Quanta falha desativa o tópico | não documentado — conferir na MKT-000b com usuário de teste | — | F2 | 04/12/2026 |
| Tentativas e janela | Reenvios durante 1 hora; "oitava tentativa (1 hora)" sem 200 vira aviso perdido; depois disso é excluído | tentativas e hora | F2 | 04/12/2026 |
| Intervalo entre as tentativas | não documentado — conferir na MKT-000b com usuário de teste | — | F2 | 04/12/2026 |
| Contador no aviso | Campo `attempts` (1 na primeira entrega) | campo | F2 | 04/12/2026 |
| Avisos perdidos: permanência | 2 | dias | F2 | 04/12/2026 |
| Avisos perdidos: consulta | `GET /missed_feeds?app_id=$APP_ID`, com `Authorization: Bearer`; filtros `topic`, `limit`, `offset`; padrão de 10 por página; o tópico `items` **exige** `site_id` (sem ele, HTTP 400); um site por chamada | endpoint | F2 | 04/12/2026 |
| Avisos perdidos: de quem é a lista e quem lê | A lista é do **aplicativo inteiro** (todos os vendedores). Se o token do vendedor basta para lê-la, ou se é preciso o token do dono do aplicativo: **a confirmar (MKT-000b)** com usuário de teste. Desenho definitivo (revisão de segurança da MKT-01b, M1): **uma** conferência por aplicativo, num job de plataforma com o token do dono do aplicativo, roteando cada aviso pelo índice de vendedores para a caixa de entrada (**MKT-01b2**, implementada em 12/12/2026: acesso do dono por `client_credentials`, a confirmar). A conferência por conta saiu; a por aplicativo fica **desligada por padrão** (`Marketplaces:Queue:MissedNoticesEnabled=false`) até a MKT-000b, e toda falha conta como tentativa e espera o intervalo | regra | F2; a confirmar (MKT-000b) | 07/12/2026 |
| Avisos perdidos: id do aviso | Os itens da lista trazem `_id` (a confirmar, MKT-000b): é o que separa dois avisos do mesmo recurso; sem ele, o ERP usa o `sent` e, sem os dois, o dia em que o aviso foi achado | campo | F2; a confirmar (MKT-000b) | 07/12/2026 |
| Autenticidade do aviso | **A documentação não descreve assinatura, segredo nem cabeçalho de validação** no aviso. A defesa é reconsultar o recurso com o token da conta (já prevista, S-2) | observação | F2 | 04/12/2026 |
| Endereços de origem dos avisos | **Publicados**: tabela com 92 endereços IPv4 na página (contados em 04/12/2026), para quem usa filtro; a MKT-01a/01b transcreve a lista para a configuração, não este documento | 92 endereços | F2 | 04/12/2026 |
| Zona horária dos carimbos | UTC | — | F2 | 04/12/2026 |
| Campos de todo aviso | `resource`, `user_id`, `topic`, `application_id`, `attempts`, `sent`, `received`; alguns têm `_id` ou `id` e `actions` (subtópicos) | campos | F2 | 04/12/2026 |
| Recomendação do canal | Confirmar 200 de imediato, em fila, e só depois consultar o recurso | regra | F2 | 04/12/2026 |
| Duplicidade de aviso | O canal avisa que perguntas podem vir por dois tópicos (`items` e `vis_leads`) e que a repetição por tentativa dá "sensação de duplicado"; regra de deduplicação (chave estável): não documentado — conferir na MKT-000b com usuário de teste | — | F2 | 04/12/2026 |

### 2.1 Tópicos e formato do recurso, por tópico

Exemplos da própria página F2 (valores fictícios do canal). O recurso de cada aviso se consulta com `GET https://api.mercadolibre.com{resource}` e o token da conta.

| Tópico | Quando avisa | Recurso (campo `resource`) | Exemplo da documentação | Fonte |
|---|---|---|---|---|
| `orders_v2` | Venda confirmada criada ou alterada (recomendado) | `/orders/{id}` | `{"resource":"/orders/2195160686","user_id":468424240,"topic":"orders_v2","application_id":5503910054141466,"attempts":1,"sent":"...","received":"..."}` | F2 |
| `shipments` | Envio das vendas confirmadas criado ou alterado | a página não traz exemplo nem o formato do `resource`: não documentado — conferir na MKT-000b com usuário de teste | — | F2 |
| `items` | Qualquer mudança em anúncio publicado | `/items/{id}` | `{"resource":"/items/MLA686791111","user_id":123456789,"topic":"items",...}` | F2 |
| `payments` | Pagamento criado em um pedido ou com status alterado | `/collections/{id}` | `{"resource":"/collections/3043111111","user_id":123456789,"topic":"payments",...}` | F2 |
| `questions` | Pergunta ou resposta | `/questions/{id}` | `{"resource":"/questions/5036111111","user_id":"123456789","topic":"questions",...}` (aqui `user_id` vem como texto) | F2 |
| `messages` | Mensagem criada ou lida (`actions`: `created`, `read`) | código da mensagem, sem barra inicial | `{"id":"...","resource":"3f6da1e35ac84f70a24af7360d24c7bc","topic":"messages","actions":["created"],...}` | F2 |
| `post_purchase` (**reclamações**) | `actions`: `claims` (reclamação) e `claims_actions` (ação na reclamação) | `post-purchase/v1/claims/{id}`; o canal avisa que o prefixo `/post-purchase` passou a vir no `resource` | `{"resource":"post-purchase/v1/claims/5108684499","topic":"post_purchase","actions":["claims"],...}` (o exemplo da página não traz a barra inicial) | F2, F7 |
| `invoices` | Notas geradas pelo Faturador do canal | `/users/{user}/invoices/{id}` | `{"resource":"/users/123456789/invoices/$INVOICE_ID","topic":"invoices",...}` | F2 |
| `items_prices` | Preço criado, alterado ou excluído | `/items/{id}/prices` | `{"_id":"...","resource":"/items/MLB686791111/prices","topic":"items_prices",...}` | F2 |
| `stock-location` | `quantity` de uma localização de estoque do User Product mudou | `/user-products/{id}/stock` | `{"topic":"stock-location","resource":"/user-products/$USER_PRODUCT_ID/stock",...}` | F2 |
| `user_products` | `actions`: `created`, `updated`, `purged` | `/user-products/{id}` | `{"resource":"/user-products/MLBU1234567","topic":"user_products","actions":["created"],...}` | F2 |
| `user_products_families` | Família criada, alterada, removida ou ajustada | `/sites/{site}/user-products-families/{id}` | ver F2 | F2 |
| `fbm_stock_operations` | Operação de estoque do Full | `/stock/fulfillment/operations/{id}` | `{"resource":"/stock/fulfillment/operations/9876","topic":"fbm_stock_operations",...}` | F2 |
| `flex-handshakes` | Transferência e primeiro escaneamento no Flex | `/flex/sites/{site}/shipments/{id}/assignment/v1` | ver F2 | F2 |
| `price_suggestion`, `public_offers`, `public_candidates`, `catalog_item_competition_status`, `catalog_suggestions`, `leads-credits`, `vis_leads` | Preço sugerido, promoções, concorrência de catálogo, sugestões de catálogo, crédito e leads (veículos e imóveis) | ver F2 | ver F2 | F2 |

Observações da F2: `payments` e `messages` não se aplicam a imóveis, serviços e automóveis; o tópico `quotations` de `items` deixa de existir em 13/08/2026 (passa a `vis_leads`); os tópicos têm dois modelos, o geral e o com subtópicos em `actions`.

## 3. Limites de taxa, lote e paginação (CA 5)

| Item | Valor | Unidade | Fonte | Lida em |
|---|---|---|---|---|
| Limite de taxa geral por aplicativo | não documentado — conferir na MKT-000b com usuário de teste (a página F3 não dá número e manda pedir aumento de cota às equipes comerciais, com evidência de uso) | — | F3 | 04/12/2026 |
| Em que nível se aplica | "Principalmente por Client ID (aplicação), na maioria dos casos, e por endpoint"; o tamanho do payload não entra na conta | regra | F3 | 04/12/2026 |
| Limite por vendedor (conta) | não documentado — conferir na MKT-000b com usuário de teste | — | F3 | 04/12/2026 |
| Limite por IP | não documentado — conferir na MKT-000b com usuário de teste (F4 só recomenda limitar os IPs que usam o token) | — | F4 | 04/12/2026 |
| Leitura de estoque do User Product (`GET /user-products/{id}/stock`) | 100 | requisições por minuto | F12 | 04/12/2026 |
| Outros limites por recurso (itens, pedidos, envios, preços, `PUT` de estoque) | não documentado — conferir na MKT-000b com usuário de teste | — | F3 | 04/12/2026 |
| Código ao estourar | HTTP 429; no endpoint de token o erro é `local_rate_limited` (429), "volte a tentar em alguns segundos" | código | F1, F3 | 04/12/2026 |
| Cabeçalho ao estourar (espera sugerida) | não documentado — conferir na MKT-000b com usuário de teste | — | F3 | 04/12/2026 |
| Orientação do canal para 429 | Espera crescente com variação aleatória (backoff exponencial com jitter), menos concorrência, consolidar chamadas | regra | F3 | 04/12/2026 |
| Consulta em lote de anúncios e usuários | `/items?ids=` e `/users?ids=`: até 20 resultados por chamada; **ambos em descontinuação**: o substituto é `/items/bulk?ids=` e `/users/bulk?ids=`, com migração até **25/10/2026** (data já passada em 04/12/2026) | itens por chamada | F5 | 04/12/2026 |
| Tamanho máximo do lote em `/items/bulk` e `/users/bulk` | não documentado — conferir na MKT-000b com usuário de teste (a página só informa o limite de 20 do formato antigo) | — | F5 | 04/12/2026 |
| Mudanças do lote novo | O campo `code` virou `status_code`; `id` na raiz; atributos pedidos com prefixo `body.` | regra | F5 | 04/12/2026 |
| Etiquetas e consulta de envios em lote | no máximo 50 `shipment_ids` por chamada; acima disso, 400 | envios por chamada | F13 | 04/12/2026 |
| Listar anúncios do vendedor | `GET /users/{id}/items/search`: padrão 50, máximo 100 por página (`limit`) | itens por página | F5 | 04/12/2026 |
| Listas com mais de 1000 anúncios | `search_type=scan` com `scroll_id` (expira em 5 minutos), repetindo o mesmo `scroll_id`; acaba quando devolve nulo; não se mistura `scroll_id` com `offset` e `limit` | regra | F5, F3 | 04/12/2026 |
| Resposta ao `scroll_id` vencido | não documentado — conferir na MKT-000b com usuário de teste; o conector trata só 404 como vencido (400 e 403 falham) e recomeça no máximo 2 vezes por importação (regra do ERP) | — | F5 | 07/12/2026 |
| Tamanho da página nas chamadas com `scroll_id` | não documentado — conferir na MKT-000b com usuário de teste; o conector manda `limit` só na primeira chamada da varredura e espera o mesmo tamanho nas seguintes (página maior é recusada) | — | F5 | 07/12/2026 |
| Ordem da busca por `offset` | não documentado — conferir na MKT-000b com usuário de teste; sem ordem garantida, se `paging.total` muda no meio da importação nada é marcado como removido nessa rodada (regra do ERP) | — | F5 | 07/12/2026 |
| Paginação de reclamações | `offset + limit` deve ser menor que 10000; `order_id` e `pack_id` não vão juntos | regra | F7 | 04/12/2026 |
| Paginação de pedidos | O exemplo usa `limit` 50 e `offset` 0; máximo: não documentado — conferir na MKT-000b com usuário de teste | — | F18 | 04/12/2026 |
| Paginação de avisos perdidos | Padrão 10; `limit` e `offset` | por página | F2 | 04/12/2026 |
| Variações por anúncio | no máximo 100 por categoria (250 em Moda, Acessórios para celulares e Autopartes), conforme `max_variations_allowed` | variações | F8 | 04/12/2026 |
| Vendedor com mais de 200.000 anúncios | A busca perde os blocos de filtros (`aggregations_allowed: false`) | regra | F5 | 04/12/2026 |

## 4. Ambiente de teste

| Item | Valor | Unidade | Fonte | Lida em |
|---|---|---|---|---|
| Ambiente de teste (sandbox) | Não existe; os usuários de teste operam em produção | regra | F6 | 04/12/2026 |
| Usuários de teste por conta | até 10 | usuários | F6 | 04/12/2026 |
| Validade | Sem atividade por 60 dias, o usuário de teste é removido; a duração total não é informada ("não estarão ativos durante muito tempo") | dias | F6 | 04/12/2026 |
| O que um usuário de teste faz | Publicar, atualizar, perguntar, responder, comprar, vender, opinar, **apenas entre usuários de teste** (compra com cartão de teste) | regra | F6 | 04/12/2026 |
| Criação | `POST /users/test_user` com `site_id` (exige token); a resposta traz a senha uma única vez; não há listagem posterior | regra | F6 | 04/12/2026 |
| Qual token a criação aceita | A F6 só diz "você deve ter um token" e aponta para a autenticação (F1). O BemAqui usa o **token de usuário da conta dona do aplicativo** (autorização com PKCE pela plataforma, MKT-000b1), descartado depois da chamada; se o `client_credentials` da MKT-01b2 também serve: **a confirmar (MKT-000b)** | regra | F6; a confirmar (MKT-000b) | 13/12/2026 |
| Estoque multi-origem e User Products em teste | Exigem pedir a habilitação dos usuários de teste por formulário (ativação às sextas, a cada 15 dias, segundo F11) | regra | F11, F17 | 04/12/2026 |
| Usuário de teste gera repasse do Mercado Pago? | não documentado — conferir na MKT-000b com usuário de teste | — | F6 | 04/12/2026 |

## 5. Pontos sem fonte (CA 9, benchmark §6 e o que a M1 usa)

| Ponto | Resposta | Fonte |
|---|---|---|
| Onde fica o SKU do anúncio | No **atributo `SELLER_SKU`** do anúncio (e de cada variação), que é o jeito "correto" segundo o canal; o campo `seller_custom_field` é de "uso interno do vendedor" e **não tem relação** com o atributo. Os dois aparecem em `/items` e em `/orders` e "não são combináveis"; o canal só considera o atributo se ele estiver carregado. A busca por SKU existe para os dois (`items/search?sku=` e `?seller_sku=`). O vínculo do ERP precisa ler os dois | F8, F5 |
| Marca de anúncio de catálogo | Campo `catalog_listing` (true ou false) no anúncio e filtro `catalog_listing=true` ou `false` na busca; `catalog_product_id` identifica o produto do catálogo; a tag `catalog_listing_eligible` indica anúncio elegível que ainda não participa | F16 |
| Códigos de situação do anúncio | `payment_required`; `under_review` (substatus `warning`, `waiting_for_patch`, `held`, `pending_documentation`, `forbidden`); `paused` (`out_of_stock`, `paused_by_seller`, `picture downloading pending`); `closed` (`expired`, `deleted`, `suspended`, `freezed`, entre outros); `inactive`. `active` aparece nos exemplos, sem seção própria | F9 |
| Tipos de logística | `drop_off` (Mercado Envios), `xd_drop_off` (Coletas e Places), `self_service` (Flex), `fulfillment` (Full); a página também cita `cross_docking`; modo de envio do anúncio: `me2`, `me1`, `custom`, `not_specified` | F13 |
| Prazo para a nota (NF-e) | não documentado — conferir na MKT-000b com usuário de teste. A página só diz que o envio fica em `ready_to_ship` com substatus `invoice_pending` até o XML ser importado (logísticas `drop_off`, `xd_drop_off`, `cross_docking`, `xd_same_day`); para DC-e o prazo é de 3 dias corridos após a venda, sob pena de cancelamento automático | F14 |
| Estoque por origem | Tipos de localização: `meli_facility` (Full, gerido pelo canal, não editável por API), `selling_address` (depósito do vendedor para as outras logísticas; editável por API só onde a experiência está ativa, citados MLA e MLC) e `seller_warehouse` (várias origens do vendedor, com a tag `warehouse_management`; a tag `multiwarehouse` permite mais de um depósito); `GET /user-products/{id}/stock` devolve o cabeçalho `x-version`, obrigatório na escrita (400 sem ele, 409 se defasado); um User Product tem até duas tipologias; no Brasil só se criam depósitos no estado do CNPJ; o modelo multi-origem não vale para anúncio ME1 | F10, F11, F12 |
| Edição de estoque em MLB fora do multi-origem | não documentado — conferir na MKT-000b com usuário de teste (a página só cita MLA e MLC para `selling_address`) | F10 |
| Quem pode autorizar | Conta principal (administrador); operador ou colaborador recebe `invalid_operator_user_id` | F1 |
| Como o canal sinaliza quem não é o titular | Além do `invalid_operator_user_id` na autorização, não há sinal documentado; vendedor com pendência de dados dá `invalid_grant`. Outros sinais: não documentado — conferir na MKT-000b com usuário de teste | F1 |
| Carrinho | Todo pedido tem `pack_id`; pack agrupa pedidos (1 a N) e tem 0 ou 1 envio; se `pack_id` vier nulo, usa-se o id do pedido; pack dividido guarda `family_pack_id` | F15 |
| Máscara e retenção de dado do comprador | não documentado — conferir na MKT-000b com usuário de teste (as páginas lidas não tratam do assunto) | F18 |
| Data de liberação do dinheiro, impostos retidos | não documentado — conferir na MKT-000b com usuário de teste (assunto do Mercado Pago, ver a seção 6) | F19 |
| Certificação de integrador | A autorização mostra ao vendedor o "DPP (nível integrador)", dizendo se o aplicativo é certificado; requisitos e prazo: não documentado — conferir. Nada nas páginas lidas faz da certificação pré-requisito de uso | F1 |
| Inatividade do aplicativo | 4 meses sem chamada à API invalida os tokens | F1 |

## 6. Repasse do Mercado Pago: o que a documentação pública permite concluir

A documentação de relatórios de liberações do Mercado Pago (F19) descreve a geração e o agendamento do relatório por API com `Authorization: Bearer` de **token do Mercado Pago**. Nenhuma das páginas lidas do Mercado Livre diz que o token do Mercado Livre (`offline_access read write`) alcança esse relatório. Conclusão: **não documentado** se o acesso concedido no Mercado Livre basta ou se o lojista precisa de **uma segunda autorização no Mercado Pago**. Responder é o CA 6 da MKT-000b, com usuário de teste. Enquanto isso, a premissa segura vira a dúvida **D-22**.

## 7. Comparação Mercado Livre × Shopee (CA 14)

**Limite da leitura.** A documentação da Shopee (`open.shopee.com`) é um aplicativo JavaScript: o conteúdo não vem na página e o leitor automático recusa o domínio. Por isso a coluna da Shopee **não traz número com fonte oficial**: onde o benchmark e o cadastro apontam um valor, ele vem de guias e bibliotecas de terceiros e **não vale como fonte** (anotado só como pista a conferir). A rodada em papel que a MKT-00a precisa (CA 9 dela) deve conferir a Shopee numa leitura com navegador ou com o aplicativo de teste cadastrado.

| Ponto | Mercado Livre (fonte oficial) | Shopee | Difere? |
|---|---|---|---|
| Assinatura por chamada | Nenhuma. A chamada leva só `Authorization: Bearer {token}` (F1) | Documentação oficial não lida. Pista de terceiros: cada chamada assinada com HMAC-SHA256 da chave do parceiro, com texto-base que varia conforme o tipo de chamada. Conferir | Provavelmente sim: é o motivo do autenticador (A-3) |
| Identificador da loja na autorização | O token devolve o `user_id` do vendedor; o `redirect_uri` não tem parte variável e o vínculo se faz pelo `state` aleatório do aplicativo (F1) | Pista de terceiros: o retorno traz `code` e `shop_id`. Conferir | A conferir |
| Validade do acesso | Acesso 6 horas; renovação 6 meses, de uso único; PKCE opcional por aplicativo (F1) | Pista de terceiros: acesso de cerca de 4 horas e renovação de cerca de 30 dias. Conferir; ler sempre o `expire_in` da resposta | Sim, nas pistas. O contrato do conector não pode fixar validade nem uso único: vale o que a resposta traz |
| Formato do aviso | JSON com `resource`, `user_id`, `topic`, `application_id`, `attempts`, `sent`, `received`; **sem assinatura**; resposta 200 em 500 ms; 8 tentativas em 1 hora; perdidos por 2 dias (F2) | Não lido. O cadastro cita só o endereço de push; formato, assinatura e reenvio: conferir | A conferir. O aviso do ML não carrega o conteúdo: obriga a reconsulta |
| Formato do anúncio e da variação | Anúncio (`/items`) com variações em lista; SKU no atributo `SELLER_SKU`; User Products separam produto e condição de venda (F8, F17) | Não lido. Pista de terceiros: item e modelo (variação) como recursos distintos. Conferir | A conferir |

O que isso fixa para a MKT-00a: o contrato neutro não pode assumir (1) credencial só em cabeçalho, (2) renovação de uso único, (3) aviso sem assinatura, (4) identificador da conta vindo na volta da autorização. Os quatro já estão no desenho do autenticador (A-3); falta só confirmá-los na Shopee.

## 8. O que muda nas histórias (CA 13)

| História | Número confirmado | Divergência do levantamento | Ponto que fecha |
|---|---|---|---|
| MKT-00a (módulo e conector) | Contrato com autenticador sem token cru continua certo: o ML usa só `Bearer` | A rodada em papel da Shopee (CA 9 dela) **não pôde ser fechada** com fonte oficial (seção 7) | Registrar a Shopee como "a conferir" na ADR 0060 e repetir a leitura com navegador |
| MKT-00b1 (autorizar a conta) | Fluxo de código; acesso 6 h; renovação 6 meses; `offline_access read write` | **PKCE é opcional por aplicativo** e vira obrigatório depois de ativado; a escolha cabe ao cadastro (**D-23**). Operador ou colaborador **não pode** autorizar (`invalid_operator_user_id`): a tela de retorno precisa orientar "entre com a conta principal" | Mensagem de erro por código; decisão de PKCE |
| MKT-00b2 (renovar, reautorizar, segredo) | Renovação de uso único, só a última vale; reuso dá 400 `invalid_grant` | `invalid_grant` mistura causas da **conta** (revogado, expirado, senha trocada, pendência do vendedor) e do **aplicativo** (`redirect_uri` errado, token de outro cliente): classificar só com a MKT-000b (CA 8). Troca do segredo invalida tokens; 4 meses sem chamada também | Tabela de códigos (CA 8 da 000b); gravar o novo token antes de usar (já previsto) |
| MKT-00c1 (volta da autorização) | `redirect_uri` fixo, sem parte variável; `state` não é validado pelo canal | Nenhuma | Confirma o desenho: tudo que varia por empresa vai no `state` |
| MKT-00c2 (caixa de avisos e roteamento) | Resposta 200 em 500 ms; 8 tentativas em 1 hora; perdidos por 2 dias | **Tópico desativado** se não responder, e os avisos do período não são guardados: não estava no levantamento (**D-21**). **Aviso sem assinatura** e **92 endereços de origem publicados** (**D-24**). Reclamações vêm no tópico `post_purchase` (`claims`, `claims_actions`), com `resource` prefixado por `post-purchase/v1/claims/...` | Limite por origem com a lista de endereços como configuração; formato do `resource` por tópico (seção 2.1); 200 imediato e processamento em fila |
| MKT-00d1 (fila, ordem, limite, orçamento) | 429 ao estourar; backoff com jitter; controle principalmente por aplicativo e por recurso; 100 requisições por minuto na leitura de estoque do User Product | **Nenhum limite geral é publicado**; nenhum cabeçalho de espera documentado | O limite entra em `Limits` do conector como valor inicial prudente, a medir na MKT-000b; orçamento por aplicativo, não só por conta |
| MKT-01a (conectar conta) | Todos os números da seção 1 | `/items?ids=` e `/users?ids=` estão em descontinuação e o prazo (25/10/2026) **já passou**: usar `/items/bulk` e `/users/bulk` | Transcrever a tabela para `Limits`; lote do `bulk` a medir |
| MKT-01b (avisos e reconsulta) | Tópicos `orders_v2`, `shipments`, `items`, `payments`, `questions`, `messages`, `post_purchase`, `invoices`, `items_prices`, `stock-location`, `user_products`; `GET /missed_feeds` | **`items` exige `site_id` em `missed_feeds`** (400 sem ele); `payments` aponta para `/collections/{id}`, não para `/orders` | Varredura de perdidos com o site do Brasil para `items`; um tópico por vez. A lista é do aplicativo inteiro: a conferência por conta fica desligada por padrão e o desenho definitivo é uma conferência por aplicativo (**MKT-01b2**), ligada só depois de a MKT-000b confirmar quem pode ler `/missed_feeds` |
| MKT-01c (anúncios, variações, catálogo) | SKU em `SELLER_SKU`; `seller_custom_field` independente; `catalog_listing` marca o catálogo; teto de 100 variações (250 em Moda etc.); listas grandes por `scroll` | O levantamento tratava o SKU como um campo só: são **dois**, sem relação. Anúncio com User Products tem estoque e preço por variação | Vínculo lê os dois campos; anúncio sem SKU vai para vínculo manual |
| MKT-01d (estoque e preço) | Estoque por origem em `/user-products/{id}/stock` com `x-version` (400 sem, 409 defasado); `selling_address` editável em MLA e MLC | Para o Brasil, o que se edita fora do multi-origem **não está documentado**; preço com automatização rejeita edição (já previsto) | Teste de contrato com `x-version`; conferir a edição de estoque no Brasil na MKT-000b |
| MKT-01e (pedidos) | Todo pedido tem `pack_id` (nulo: usa o id do pedido) | Pagamentos pedem o recurso do Mercado Pago (`/v1/payments`), de outro host | Carrinho por `pack_id`; mascaramento do comprador a conferir na MKT-000b |
| MKT-01f (nota ao canal) | XML no envio com substatus `invoice_pending`, para `drop_off`, `xd_drop_off`, `cross_docking`, `xd_same_day` | Prazo da NF-e **não documentado**; DC-e tem 3 dias corridos | Prazo a conferir na MKT-000b; alerta de nota pendente |
| MKT-01g (etiqueta e envio) | Até 50 envios por chamada; erro para Full; PDF ou ZPL | Tipos de logística: `drop_off`, `xd_drop_off`, `self_service`, `fulfillment` | Lista em `Limits` |
| MKT-01h (tarifas e liberações) | Relatório de liberações do Mercado Pago usa token do Mercado Pago | **Acesso pelo token do Mercado Livre não está documentado**: pode exigir segunda autorização (**D-22**) | CA 6 da MKT-000b; a entrega M5 depende da resposta |
| MKT-01i (reclamações) | Tópico `post_purchase`; busca com `offset + limit` menor que 10000; `status` aberto ou fechado; etapas `claim` e `dispute` | O levantamento listava reclamações como "sem fonte" | Fechado com a seção 2.1 |
| MKT-01z (homologação) | Sem ambiente de teste; 10 usuários de teste; 60 dias de inatividade removem | Estoque multi-origem em teste pede habilitação por formulário, a cada 15 dias | Pedir a habilitação cedo |

**Itens novos em `duvidas.md`** (nenhum decidido aqui): D-21 (tópico desativado), D-22 (repasse do Mercado Pago), D-23 (PKCE no cadastro), D-24 (aviso sem assinatura e filtro por origem).

## 9. Fica para a MKT-000b (depende do cadastro, D-01)

| Critério da MKT-000 | O que falta |
|---|---|
| CA 1 | Registrar o cadastro do aplicativo em `cadastros/01-mercado-livre.md` (data, situação, URLs, tópicos, escopos), sem credencial |
| CA 2 | Criar usuários de teste (um vendedor e um comprador) e registrar o que eles fazem e a validade |
| CA 3, 4 e 5 | As linhas marcadas "não documentado" nas seções 1 a 3: tolerância de reuso da renovação, escopo mínimo, intervalo entre tentativas, o que desativa um tópico, formato do aviso de `shipments`, regra de duplicidade, limites gerais, por vendedor e por recurso, cabeçalho ao estourar, lote do `bulk`, paginação de pedidos |
| CA 6 | Chamar o relatório de liberações do Mercado Pago com o token do Mercado Livre de um usuário de teste: aceito, negado ou pede outra autorização (D-22) |
| CA 7 | Pedir recurso de outra conta de teste (pedido, anúncio, envio) e registrar se o canal nega e com qual código |
| CA 8 | Provocar falhas de credencial (segredo errado, `client_id` errado, renovação inválida, renovação já usada, acesso revogado) e classificar cada código como do aplicativo ou da conta |
| CA 9 (parte) | Máscara e retenção de dado do comprador, prazo da NF-e, edição de estoque no Brasil, outros sinais de conta que não é do titular, liberação do dinheiro |
| CA 10, 11 e 12 | Gravar respostas reais das chamadas da M1 (troca do código, renovação, vendedor, lista e detalhe de anúncio, um aviso por tópico marcado, lista de perdidos, erro de limite e erros de credencial), com saneamento e varredura de dado real; o roteiro de saneamento é escrito na 000b |
| Revisão da MKT-01b (M1, M2, B1) | Chamar `GET /missed_feeds` com o token de um vendedor de teste e com o token do dono do aplicativo: registrar quem é aceito, quem é negado e com qual código; conferir se cada item traz `_id`. A resposta decide a MKT-01b2 e se a conferência pode ser ligada |
| CA 14 (parte) | Conferir a coluna da Shopee da seção 7 com o aplicativo de teste da Shopee ou leitura da documentação com navegador |

## 10. Trocar o segredo do aplicativo (procedimento)

Trocar o Client Secret no Mercado Livre **invalida os tokens já emitidos** e faz o canal responder `invalid_grant` (ambíguo: ver MKT-01a, revisão de segurança M1). Para não tratar isso como erro de conta nem pausar contas à toa:

1. **Pausar o aplicativo antes de trocar.** Pela tela da plataforma, no cadastro do aplicativo do canal, salvar a situação **Pausado**: as renovações e a fila do canal param, e nenhuma conta muda de situação. (`HoldAppAsync` é a pausa que o próprio sistema aplica quando a recusa se repete; a pausa manual é a situação do cadastro. Se o canal já estiver em pausa indeterminada, a retomada é o botão "Retomar" da plataforma, com o 2FA.)
2. Trocar o segredo no painel do canal e gravá-lo no cadastro pela rotação de segredo da plataforma (o segredo anterior vale por mais alguns dias para a troca sem corte).
3. **Retomar o aplicativo** e conferir uma renovação de teste.
4. **Reautorizar as contas**: os tokens emitidos antes da troca deixam de valer; as contas pedem "Reautorizar" (a pessoa entra no canal de novo). Avisar as empresas antes, para a janela cair fora do horário de pico.
5. `invalid_grant` nas renovações logo depois da troca é esperado e **não** deve ser tratado como defeito de conta nem como falha do aplicativo; só a repetição em várias empresas, depois de reautorizar, indica problema real.
