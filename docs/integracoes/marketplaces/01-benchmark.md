# Marketplaces: benchmark (piso e melhor de mercado) e o que cada canal exige

Parte do [plano de marketplaces](00-plano.md). Pesquisa de 03/12/2026.

**Como ler as fontes.** "(trecho)" marca a afirmação tirada do trecho devolvido pela busca, porque a página recusou a leitura direta. Isso vale para **toda** a documentação do Mercado Livre (`developers.mercadolivre.com.br`) e para a central de ajuda do Bling. As páginas que abriram de fato são comerciais (Omie, Olist, blog do Bling). "Sem fonte" quer dizer que não foi encontrada documentação pública, e não que o recurso não existe. A pesquisa foi interrompida antes do fim; o que faltou está na seção 6.

**Consequência para o desenvolvimento:** todo número deste documento (prazos, validades, limites) é para **conferir na documentação oficial, logada, antes de codar**, e entra no conector como configuração, nunca como constante do núcleo.

## 1. Concorrentes

### 1.1 Bling

| Recurso | Como faz | Fonte |
|---|---|---|
| Canais | Mercado Livre, Amazon, Shopee, Magalu e Via; declara mais de 250 integrações | [blog](https://blog.bling.com.br/integrador-de-marketplace/) |
| Vínculo | Passo manual para ligar anúncios existentes a produtos ou variações (trecho) | [ajuda](https://ajuda.bling.com.br/hc/pt-br/articles/8272412893591) |
| Publicar anúncio | Sim, de um cadastro único | [blog](https://blog.bling.com.br/integrador-de-marketplace/) |
| Estoque | Baixa em todos os canais "em tempo real" (texto comercial); o saldo enviado segue o depósito; anúncio sem vínculo fica fora (trecho) | [ajuda](https://ajuda.bling.com.br/hc/pt-br/articles/360041377893-Sincroniza%C3%A7%C3%A3o-de-estoque-com-o-Mercado-Livre) |
| Depósito por canal | "Multi Origem": mapeia depósitos do Bling para depósitos do Mercado Livre (trecho) | [ajuda](https://ajuda.bling.com.br/hc/pt-br/articles/28205897101463) |
| Preço | "Preço multiloja" e regras automáticas | [blog](https://blog.bling.com.br/integrador-de-marketplace/) |
| Nota | Emissão pode ser automática depois do pedido confirmado | mesma fonte |
| Etiqueta | Uma a uma ou em lote (trecho) | [blog](https://blog.bling.com.br/imprimir-etiqueta-mercado-livre/) |
| **Tarifas no pedido** | "Importar taxas do Marketplace nos totais da venda", automática, ou percentual por pedido (trecho) | [ajuda](https://ajuda.bling.com.br/hc/pt-br/articles/8930132309911-Como-configurar-as-taxas-de-marketplaces-nas-vendas) |
| **Conferência de repasse** | "Conferência de Recebíveis", **só Mercado Livre e só leitura**: por pedido, compara bruto, líquido esperado e repasse real, mostra comissão, taxa fixa e frete e destaca a diferença. Não corrige nada; a contestação é no painel do canal (trecho) | [ajuda](https://ajuda.bling.com.br/hc/pt-br/articles/41957704803607-Confer%C3%AAncia-de-Receb%C3%ADveis-Como-auditar-seus-repasses-do-Mercado-Livre-no-Bling) |

Sem fonte: reserva de segurança por canal, envio do XML ao canal, DIFAL, cancelamento e devolução, baixa automática do contas a receber e tarifa lançada como despesa.

### 1.2 Tiny / Olist ERP

| Recurso | Como faz | Fonte |
|---|---|---|
| Canais | Mercado Livre, Shopee, TikTok Shop e Amazon | [Olist](https://olist.com/blog/olist/tiny-news/tiny-versao-332/) |
| Vínculo | Por SKU, com anúncios existentes (trecho) | [Olist](https://olist.com/blog/olist/tiny-news/parceria-tiny-mercado-livre/) |
| Estoque | "Vendeu em outros canais? O ERP abate o saldo na hora." Depósito do Full separado, sem alterar o saldo das outras integrações (trecho) | [Olist](https://olist.com/hub-de-integracao/mercado-livre) · [ajuda](https://ajuda.tiny.com.br/hc/pt-br/articles/4415632523540-Integra%C3%A7%C3%A3o-Mercado-Livre-Fulfillment) |
| Pedidos | Importação automática | [Olist](https://olist.com/hub-de-integracao/mercado-livre) |
| Nota | "Emita notas fiscais em lote automaticamente" | mesma fonte |
| Etiqueta | Em lote; impressão automática de etiqueta e DANFE no plano mais alto; Full, Flex e coleta; conferência por leitura de código | mesma fonte |
| **Margem** | Calculadora de margem **antes** da venda | mesma fonte |
| **Repasse** | Uma assistente pode "conciliar as vendas com os recebimentos do Mercado Pago" e mandar resumo diário | [Olist](https://olist.com/blog/olist/tiny-news/tiny-versao-332/) |
| Limite | Anúncios por plano, de 2.000 a 20.000 | [Olist](https://olist.com/hub-de-integracao/mercado-livre) |

Sem fonte: conferência de repasse por pedido dentro do ERP, margem realizada por canal, envio do XML, DIFAL.

### 1.3 Omie (Omie.Hub)

| Recurso | Como faz | Fonte |
|---|---|---|
| Canais | Treze marketplaces, lojas virtuais e logística | [Omie.Hub](https://www.omie.com.br/omie-hub/) |
| Vínculo | Importa anúncios ativos e vincula aos produtos; variações e kits | [Omie](https://www.omie.com.br/integracoes/mercado-livre/) |
| Estoque | Atualiza a cada venda aprovada; pausa o anúncio quando zera | mesma fonte |
| Preço | Regra de preço por loja (custo mais margem) | mesma fonte |
| Nota | O Omie emite e o Hub **envia a nota ao canal**; parâmetro decide o que fazer com a nota no cancelamento | mesma fonte |
| Etiqueta | Capturada na emissão da nota, em ZPL; Full, Flex e coleta | mesma fonte |
| **Financeiro** | O pedido lança no contas a receber. **Não descreve** conferência de repasse, tarifas nem margem por canal | mesma fonte |
| Preço do plano | A partir de R$ 468 por mês | [Omie.Hub](https://www.omie.com.br/omie-hub/) |

### 1.4 Quem faz só conciliação

O hub Anymarket aponta ferramentas especializadas (Koncili, GeFinance, Equals) para conciliar repasses e lista as divergências típicas: pedido não repassado, desconto, comissão diferente e frete divergente (trecho): [Anymarket](https://marketplace.anymarket.com.br/conciliacao-financeira-marketplace-comparativo/). O Koncili concilia por pedido, SKU e canal (trecho): [Koncili](https://www.koncili.com/blog/conciliacao-mercado-livre-guia-passo-a-passo-do-repasse/).

Conta Azul e Plugg.to não foram pesquisados.

## 2. Checklist de paridade

| Recurso | Bling | Tiny/Olist | Omie | Este plano | Onde |
|---|---|---|---|---|---|
| Vincular anúncio existente | tem | tem | tem | **Tem** | MKT-00e |
| Variações | tem | sem fonte | tem | **Tem** | MKT-00e, 01c |
| Kit | sem fonte | parcial | tem | **Tem** | MKT-00e |
| Publicar anúncio pelo ERP | tem | parcial | tem | **Fora, por decisão** (D-05) | Seção 3 |
| Estoque automático | tem | tem | tem | **Tem**, por evento e com varredura | MKT-00f, 00g |
| Depósito por canal | tem | tem | sem fonte | **Tem** (local por conta) | MKT-00a, 00g |
| Reserva de segurança por canal | sem fonte | sem fonte | sem fonte | **Tem** | MKT-00g |
| Preço por canal | tem | parcial | tem | **Tem**, com trava do mínimo | MKT-00h |
| Pedido importado sozinho | tem | tem | tem | **Tem** | MKT-00j |
| Nota em lote | tem | tem | tem | **Tem**, com um clique | MKT-00p |
| Nota automática, sem clique | tem | tem | tem | **Parcial, por decisão** (D-06) | Seção 3 |
| Nota enviada ao canal | sem fonte | sem fonte | tem | **Tem** | MKT-00p, 01f |
| Etiqueta em lote (PDF e ZPL) | tem | tem | tem | **Tem** | MKT-01g |
| Full, Flex e coleta | sem fonte | tem | tem | **Parcial**: lê os pedidos do Full; Flex e coleta seguem os modos do canal | MKT-01g, D-15 |
| Tarifas do canal no pedido | tem | sem fonte | não declarado | **Tem** | MKT-00l |
| Conferência de repasse por pedido | tem (só ML, só leitura) | parcial | não declarado | **Tem** | MKT-00m, 01h |
| Tarifa lançada como despesa e baixa do título | sem fonte | sem fonte | sem fonte | **Tem**, com confirmação | MKT-00m |
| Margem realizada por pedido e por canal | parcial | só simulação antes | sem fonte | **Tem** | MKT-00n |

**Leitura.** O piso é vínculo por SKU, estoque, pedidos, nota e etiqueta em lote. O teto público encontrado em conciliação é a conferência de recebíveis do Bling: só Mercado Livre e só leitura. Em nenhum dos três foi encontrada, com fonte, a tarifa lançada como despesa do canal com baixa do título nem a margem realizada por canal. É onde este plano supera o piso.

## 3. O que o benchmark mudou no plano

1. **Publicar anúncio é piso** (Bling e Omie publicam). Fica fora desta fase por decisão já tomada, mas entra como épico seguinte (MKT-06, "Publicar anúncio"), para o produto não ficar abaixo do piso por muito tempo. Registrado em D-05.
2. **Emissão automática de nota é piso** (os três anunciam). O plano entrega "Emitir N notas" com um clique e deixa a automática como parâmetro por conta, desligado, à espera da decisão do PO (D-06).
3. **Reserva de segurança por canal não aparece em nenhum concorrente** com fonte. Fica: é barata e é a proteção contra vender o que não tem.
4. **Preço no Mercado Livre pode ser recusado**: anúncio com automatização de preço ativa rejeita a edição por API, e os campos de preço do anúncio serão trocados por uma API de preços. O envio de preço precisa tratar "recusado pelo canal" como estado, não como falha (MKT-01d).
5. **Estoque no Mercado Livre tem dois caminhos**: anúncio comum e anúncio com estoque por origem ("user products"), em que o campo de quantidade do anúncio é ignorado. O conector precisa dos dois (MKT-01d).
6. **Avisos perdidos**: o canal desiste depois de poucas tentativas e guarda os perdidos por pouco tempo. A varredura de conferência consulta essa lista (MKT-01b).

## 4. O que o Mercado Livre exige (tudo de trecho; conferir antes de codar)

| Tema | O que foi encontrado | Fonte |
|---|---|---|
| Token | Acesso válido por 6 horas; escopo `offline_access read write` | [autenticação](https://developers.mercadolivre.com.br/pt-br/autenticacao-e-autorizacao) |
| Renovação | Token de renovação de **uso único**, só o último vale, válido por 6 meses | [autenticação](https://developers.mercadolivre.com.br/en_us/authentication-and-authorization) |
| PKCE | Existe; não foi encontrado texto que o obrigue | mesma fonte |
| Avisos | Tópicos `orders_v2`, `shipments`, `items`, `questions`, `messages`, `payments`. O aviso traz o recurso, o tópico e o número de tentativas; depois consulta-se o recurso | [notificações](https://developers.mercadolivre.com.br/pt_br/produto-receba-notificacoes) |
| Prazo do aviso | Responder em até 500 ms; depois de 8 tentativas em 1 hora o aviso é dado como perdido e fica 2 dias numa lista de perdidos | mesma fonte |
| Limite de taxa | Resposta 429; controle principalmente por aplicativo; recomenda espera crescente | [boas práticas](https://developers.mercadolivre.com.br/pt_br/boas-praticas-para-usar-a-plataforma) |
| Carrinho | `pack_id` agrupa os pedidos do mesmo carrinho | [packs](https://developers.mercadolibre.com.ar/en_us/packs-management) |
| Dados fiscais do comprador | Fora do pedido: consulta própria de faturamento | [faturamento](https://developers.mercadolivre.com.br/pt_br/faturamento) |
| Estoque | Quantidade no anúncio ou na variação; com estoque por origem, recurso próprio | [sincronização](https://developers.mercadolivre.com.br/pt-br/produto-sincronizacao-de-publicacoes) |
| Preço | Anúncio com automatização de preço rejeita edição; campos de preço em descontinuação | [automatizações](https://developers.mercadolivre.com.br/pt-br/automatizacoes-de-precos) |
| Nota | XML enviado no recurso do envio, com o envio aguardando nota | [importar nota](https://developers.mercadolivre.com.br/pt-br/importar-nota-fiscal) |
| Etiqueta | PDF ou ZPL, até 50 envios por chamada; erro para envio do Full | [Mercado Envios](https://developers.mercadolivre.com.br/pt_br/mercado-envios-2) |
| Comissão | `sale_fee` por item do pedido | [vendas](https://developers.mercadolibre.com.ar/en_us/manage-sales) |
| Repasse | Relatório de liberações do Mercado Pago por API, em CSV, gerado a pedido ou agendado | [Mercado Pago](https://www.mercadopago.com.br/developers/en/docs/reports/released-money/api) |
| Reclamações e devoluções | Recursos próprios de pós-venda | [reclamações](https://developers.mercadolivre.com.br/pt-br/gerenciar-reclamacoes) |
| Testes | Não há ambiente de teste: até 10 usuários de teste, em produção, que só negociam entre si | [testes](https://developers.mercadolivre.com.br/pt_br/realizacao-de-testes) |

## 5. O que muda nos outros canais e no frete

| Canal | O que foi encontrado | Fonte |
|---|---|---|
| Shopee | Cada chamada assinada com HMAC; token de acesso de 4 horas e de renovação de 30 dias (fontes de terceiros, trecho) | [terceiro](https://pkg.go.dev/github.com/ultramcu/go-shopee) |
| Amazon | Dado pessoal só com token restrito, de 1 hora, e papéis restritos; o token comum não devolve mais dado pessoal | [SP-API](https://developer-docs.amazon.com/sp-api/docs/authorization-with-the-restricted-data-token) |
| Magalu | Token de 2 horas; escopos por recurso; existe ambiente de teste | [Magalu](https://developers.magalu.com/docs/first_steps/create_an_application/create_application.en/) |
| TikTok Shop | Aviso assinado no cabeçalho de autorização, **sem carimbo de tempo** (sem proteção contra repetição); 4 novas tentativas (terceiro, trecho) | [terceiro](https://hookdeck.com/webhooks/tiktok-shop/verify) |
| Melhor Envio | Token de 30 dias com renovação; cotação por API; ambiente de teste separado (terceiros, trecho) | [terceiro](https://melhorenvio-sdk.readthedocs.io/pt-br/latest/API/5.%20COTA%C3%87%C3%83O/) |

## 6. Obrigações no Brasil e o que ficou sem fonte

- **DIFAL.** O STF validou a cobrança na venda a consumidor final não contribuinte a partir de abril de 2022 (LC 190/2022) (trecho): [STF](https://noticias.stf.jus.br/postsnoticias/stf-define-regras-para-cobranca-do-icms-difal-a-consumidor-final-nao-contribuinte/). A regra para empresa do **Simples Nacional não foi confirmada em fonte oficial**: fica como pendência para a contadora (D-03). Nada disso é fixado no sistema.
- **Nota para despachar pelo Mercado Envios.** A única evidência é o envio ficar "aguardando nota" até o XML chegar. A regra oficial da central de vendedores não foi encontrada.
- **LGPD e guarda de documento fiscal.** Não pesquisados; seguem as dúvidas D-10 a D-12 e a pendência P-28.

**Ficou sem fonte e precisa de uma segunda rodada antes de codar:** no Mercado Livre, os endereços de origem dos avisos, o tópico de reclamações, os números do limite de taxa, o que vem mascarado do comprador e por quanto tempo pode ser guardado, anúncios de catálogo, o prazo e a consequência de não enviar a nota, os modos de envio e o prazo de despacho, a data de liberação do dinheiro, impostos retidos e a certificação de integrador. Nos concorrentes: Conta Azul e Plugg.to, preços oficiais, cancelamento e devolução. Nos outros canais: avisos, logística e repasse da Shopee; fila de avisos e nota no Brasil da Amazon; avisos do Magalu; nota no TikTok Shop; documentação oficial do Melhor Envio.

Isto é contexto para o desenho, não parecer fiscal nem jurídico.

## 7. Reconferência do piso da publicação (MKT-06a, 13/12/2026)

Leitura da ajuda pública de cada ERP em 13/12/2026, linha por linha do piso do [plano do M6](09-publicar-anuncio.md) §3. "Sim" só com trecho da ajuda oficial; "sem fonte" quando a ajuda pública não trata do assunto (não quer dizer que o recurso não exista). Piso = pelo menos dois dos três com fonte.

| Recurso | Bling | Tiny/Olist | Omie | Piso? | M6 |
|---|---|---|---|---|---|
| Publicar a partir do cadastro do produto | Sim [B1] | Sim [T1] | Sim [O1] | Sim | MKT-06d |
| Publicar em lote | Sim [B1] | Sim [T1] | Sim [O1] | Sim | MKT-06g |
| Categoria e ficha técnica (atributos) | Sim [B2] | Sim [T1] | Sim [O2] | Sim | MKT-06b |
| Várias fotos e descrição | Sim [B3] | Sim [T1] | Sim [O3] | Sim | CAT-10a, CAT-10b, MKT-06c |
| Variações (grade) | Sim [B4][B5] | Sim [T1] | Sim [O4] | Sim | MKT-06e |
| Tipo de anúncio (Clássico e Premium) | Sim [B3] | Sim [T1] | sem fonte | Sim | MKT-06b, 06d |
| Editar, pausar, reativar e encerrar | Editar sim [B3]; pausar e encerrar só de forma indireta | Editar sim [T1]; pausar e encerrar sem fonte clara | Exportar pausados [O6]; encerrar sem fonte | Editar sim; pausar e encerrar fraco nos três | MKT-06f |
| Estoque e preço mantidos depois | Sim | Sim | Sim | Sim | Já entregue (M3) |
| Anúncio de catálogo (P6-03) | Sim [B6] | Sim [T1] | sem fonte | Não fecha piso (2 de 3, mas a Omie não tem fonte); segue P6-03 | Fora do M6 |
| Dois anúncios do mesmo produto na mesma conta (P6-04) | Sim [B1] | sem fonte | sem fonte | Diferencial | MKT-06a (um por tipo, P6-04) |
| Adotar anúncio importado (trazer anúncios já existentes) (P6-05) | Sim [B7] | Sim [T1] | Sim [O5] | **Parece piso** | **Vira a MKT-06i** (P6-05: "se for piso, vira a MKT-06i"); o PO confirma antes da 06d |

Fontes (ajuda oficial, lidas em 13/12/2026):
- [B1] Bling, publicação em lote: https://ajuda.bling.com.br/hc/pt-br/articles/34879855035927
- [B2] Bling, atributos: https://ajuda.bling.com.br/hc/pt-br/articles/8612003686039
- [B3] Bling, editar anúncio, modalidade e fotos: https://ajuda.bling.com.br/hc/pt-br/articles/34346724609687
- [B4] Bling, variações: https://ajuda.bling.com.br/hc/pt-br/articles/34366219361047
- [B5] Bling, preço por variação: https://ajuda.bling.com.br/hc/pt-br/articles/28281558949655
- [B6] Bling, catálogo: https://ajuda.bling.com.br/hc/pt-br/articles/22745682264599
- [B7] Bling, trazer anúncios: https://ajuda.bling.com.br/hc/pt-br/articles/34130380190743
- [T1] Olist (Tiny), configurações e uso do Mercado Livre: https://ajuda.olist.com/mercado-livre/mercado-livre-configuracoes-e-utilizacao
- [O1] Omie, publicar: https://ajuda.omie.com.br/pt-BR/articles/5822535
- [O2] Omie, categoria: https://ajuda.omie.com.br/pt-BR/articles/6800168
- [O3] Omie, imagens: https://ajuda.omie.com.br/pt-BR/articles/4701752
- [O4] Omie, variações: https://ajuda.omie.com.br/pt-BR/articles/7937440 (kits virtuais: https://ajuda.omie.com.br/pt-BR/articles/12986931)
- [O5] Omie, coleção do Omie.Hub: https://ajuda.omie.com.br/pt-BR/collections/10561442
- [O6] Omie, exportar pausados: https://ajuda.omie.com.br/pt-BR/articles/6800154

**O que muda no M6:** nada no núcleo; o piso da seção 3 se confirma. Duas consequências: (1) **adotar anúncio importado** parece piso e, pela decisão P6-05, vira a MKT-06i (a escrever; o PO confirma antes da MKT-06d); (2) pausar e encerrar estão fracos nos três, então a MKT-06f fica acima do piso nesse ponto.
