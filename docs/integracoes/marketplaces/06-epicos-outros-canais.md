# Marketplaces: épicos dos outros canais, de publicar anúncio e do frete fora do canal

Parte do [plano de marketplaces](00-plano.md) (§9). Proposta de 03/12/2026. Nível de **épico**: objetivo, o que muda sobre a base (MKT-00) e sobre o conector do Mercado Livre (MKT-01), o que a base precisa ganhar, pré-condições externas, histórias previstas (só título e tamanho), riscos e o que falta pesquisar. **Sem critérios de aceite:** eles nascem quando o épico for detalhado, depois da pesquisa indicada em cada seção.

Regras que valem para todos, herdadas da base e não repetidas abaixo:

- Um conector por canal, atrás do `IMarketplaceConnector`; nada do canal no núcleo. Um módulo por canal (`marketplace_<canal>`), fora dos perfis, ligado por empresa.
- Aviso só dispara reconsulta com o token da conta dona. Efeito fiscal e financeiro sempre com confirmação de pessoa (nota com um clique, D-06; repasse confirmado com `marketplaces.approve`).
- Tarifas, contas, prazos e limites são configuração (D-13). Nada do DIFAL é fixado (D-03).
- Dado do comprador mínimo, com `marketplaces.view_buyer_data`, retenção e eliminação. Jobs sempre com `tenantId`. Migration só aditiva.
- Os números de cada canal abaixo vieram de trecho de busca, de guia de terceiro ou do levantamento de cadastro: são **a confirmar na documentação oficial** e entram como configuração do conector.
- Nenhum dado real de lojista, comprador ou resposta de canal em código, seed ou teste. E2E só no fechamento de cada épico.
- Direto ou por hub (Magalu e TikTok) segue em aberto (D-18, PP-21): um hub seria só mais um conector.

Ordem sugerida: **MKT-06** logo depois do MKT-01 (é piso de mercado), **MKT-02**, **FRT-01**, **MKT-03** (quando as lacunas de segurança fecharem), **MKT-04** e **MKT-05** (sob demanda).

---

## MKT-02 — Shopee

**Objetivo.** O lojista conecta a loja da Shopee e passa a ter estoque e preço mantidos pelo ERP, pedidos importados, nota e etiqueta, e o repasse conferido, na mesma tela de Canais de venda.

**O que muda em relação à base e ao Mercado Livre**

| Tema | O que muda |
|---|---|
| Autorização | Não é o OAuth comum: o vendedor autoriza por um **link assinado com HMAC** (segredo do parceiro), que devolve o código e o **id da loja**. O id da loja, e não o do vendedor, é a chave no índice do roteador. Validades de token próprias (pelo levantamento, acesso de cerca de 4 h e renovação de cerca de 30 dias): ler sempre a validade da resposta |
| Avisos | Endereço único no roteador, como no Mercado Livre. Se o aviso é assinado, por qual esquema e quais tópicos existem: sem fonte |
| Chamadas | **Toda chamada é assinada com HMAC** com o segredo do parceiro, o caminho, o carimbo de tempo e o token. O conector precisa do segredo do aplicativo a cada chamada, não só na troca do token |
| Estoque e preço | Mesmo cálculo da base. O modelo de anúncio e de variação da Shopee (item e modelo) e o limite de taxa: sem fonte |
| Pedido e comprador | O que vem mascarado do comprador e por quanto tempo: sem fonte. Premissa: a mesma do Mercado Livre (mínimo, sem telefone nem e-mail) |
| Nota | O cadastro prevê "emite a NF-e e a envia à Shopee". Como o canal recebe a nota (XML ou chave) e se é obrigatória para despachar: sem fonte |
| Envio | Logística própria do canal, com modelo de etiqueta e de coleta diferente. Sem fonte |
| Repasse | Modelo de **custódia** (o dinheiro fica retido até a entrega e é liberado por pedido). Promete um casamento por pedido mais simples que o do Mercado Pago, mas o relatório e os tipos de tarifa são outros |

**O que a base (MKT-00) precisa ganhar**

- Contrato do conector: um jeito de o conector **assinar cada chamada** com o segredo do aplicativo sem que o segredo saia do cofre (hoje o `ChannelCall` leva só o token do lojista). Sugestão: um assinador entregue pela fila, que nunca devolve o segredo.
- Autorização por link assinado: `BuildAuthorizationUrl` precisa do assinador; o retorno traz o id da loja no lugar do id do vendedor.
- Índice do catálogo: a chave passa a ser "identificador da conta no canal" (loja ou vendedor), já prevista como texto.
- Renovação: validade de renovação curta pede alerta de "token a vencer" com mais antecedência (parâmetro, não constante).

**Pré-condições externas**

- Conta de desenvolvedor verificada e aplicativo do tipo **"ERP System"** criado; o aplicativo nasce em teste e só vai a produção depois da revisão ("Go Live"), que pede **conta de vendedor de teste com acesso para os revisores**. Prazo não informado: começar já (D-01).
- Site do produto, política de privacidade e termos no ar (já estão; falta a revisão jurídica e o nome do encarregado).
- Um lojista interessado para o piloto.

**Histórias previstas**

- MKT-02a Conectar a loja da Shopee: link assinado, token e renovação (M)
- MKT-02b Chamadas assinadas e limites do canal (P)
- MKT-02c Avisos da Shopee e reconsulta (P)
- MKT-02d Anúncios e variações da Shopee, estoque e preço (M)
- MKT-02e Pedidos da Shopee e dado do comprador (M)
- MKT-02f Nota e envio na Shopee: etiqueta e situação (M)
- MKT-02g Tarifas e repasse da Shopee (M)
- MKT-02z Homologação, revisão do canal, E2E e implantação (P)

**Riscos**

- Prazo e critérios da revisão do canal desconhecidos; reprovação atrasa o épico inteiro.
- Segredo do aplicativo usado em toda chamada aumenta a exposição: um vazamento afeta todas as empresas.
- Renovação de validade curta: conta parada por semanas volta em "Reautorizar".
- Toda a parte técnica vem de guia de terceiro (confiança baixa, pelo levantamento de cadastro).

**Sem fonte no benchmark: pesquisar antes de detalhar**

Avisos (tópicos, assinatura, novas tentativas); logística (modos, etiqueta, prazo de despacho); repasse (relatório, tipos de tarifa, data de liberação); nota (como o canal a recebe e se bloqueia o despacho); limite de taxa; o que vem mascarado do comprador; validades reais de token; se existe ambiente de teste além do aplicativo em teste.

---

## MKT-03 — Amazon

**Objetivo.** O lojista conecta a conta de vendedor da Amazon e passa a ter estoque, preço, pedidos, nota, envio e repasse pelo ERP, com o dado do comprador tratado no nível que a Amazon exige.

**O que muda em relação à base e ao Mercado Livre**

| Tema | O que muda |
|---|---|
| Autorização | OAuth do canal com **dois endereços** no roteador (início e retorno). Código de autorização de vida muito curta e fluxo inteiro com prazo. Renovação **sem validade fixa**, com reautorização periódica recomendada (pelo levantamento, anual) |
| Avisos | **Não são HTTP.** Chegam por **fila ou barramento de eventos do provedor de nuvem do canal**. O roteador de hoje não serve: é preciso um **consumidor de fila**, roteando pelo identificador do vendedor |
| Estoque e preço | Mesmo cálculo da base, por papéis de anúncio, estoque e preço do aplicativo |
| Pedido e comprador | **O token comum não devolve dado pessoal.** Nome, endereço e documento do comprador só vêm com um **token restrito de vida curta**, pedido por chamada, e só para aplicativo com **papéis restritos** aprovados. Sem eles, o pedido entra sem comprador (a base já prevê `BuyerDataMissing`) |
| Nota | Papel restrito próprio de faturamento. Como a NF-e é entregue ao canal no Brasil: sem fonte |
| Envio | Papel restrito de envio direto ao consumidor. Modelo de etiqueta e centro do canal (equivalente ao Full): sem fonte |
| Repasse | Papel de finanças, sem dado pessoal. Formato do relatório e tipos de tarifa: sem fonte |

**O que a base (MKT-00) precisa ganhar**

- **Consumidor de fila de avisos**, com **ADR própria**: quem consome (um processo da plataforma, fora de tenant), credencial do provedor de nuvem (tipo de segredo novo, escopo de plataforma), como a mensagem vira o mesmo registro de aviso de hoje (dedupe, outbox, "ignorado" com módulo desligado), o que acontece com mensagem de vendedor desconhecido e como o limite e o alerta se aplicam. É adendo à ADR 0031 e à ADR 0060 §4.
- Contrato do conector: um passo de **"obter acesso restrito"** antes de ler dado pessoal, com o token restrito só em memória e nunca guardado; e a capacidade "dado do comprador exige acesso restrito".
- Roteador: rota de **início** da autorização, além do retorno.
- Conta do canal: lembrete de **reautorização periódica** (parâmetro por canal), sem derrubar a conta.
- **Fechar as lacunas de segurança** de `cadastros/00-pre-requisitos.md`, que não são do conector e sim da plataforma: backup externo do ambiente, cifragem em repouso do dado pessoal do comprador, eliminação do dado no prazo (a MKT-00o entrega) e plano de resposta a incidente por escrito. A marcação de nome e endereço de terceiro como dado pessoal (modelo §10 ponto 13) entra aqui.

**Pré-condições externas**

- Perfil de **desenvolvedor público** aprovado pela Amazon (revisão de funcionalidade, uso aceitável, proteção de dados e segurança). Perguntas da Amazon têm prazo curto de resposta.
- **Duas etapas de papéis:** primeiro os sem dado pessoal (anúncio, estoque e pedido sem comprador, preço, finanças); depois os restritos (envio e faturamento), só com as lacunas fechadas. **Nada pode ser declarado como pronto antes de existir.**
- Política de privacidade e termos com revisão jurídica e nome do encarregado.
- Aplicativo publicado na loja de aplicativos do canal para atender qualquer vendedor; antes disso, só poucos vendedores autorizados em versão de teste.

**Histórias previstas**

- ADR: consumidor de fila de avisos de canal (P)
- MKT-03a Consumidor de fila de avisos na plataforma (M)
- MKT-03b Conectar a conta da Amazon: início e retorno, token e reautorização periódica (M)
- MKT-03c Anúncios, estoque e preço na Amazon (M)
- MKT-03d Pedidos da Amazon sem dado do comprador (etapa 1) (M)
- MKT-03e Tarifas e repasse da Amazon (M)
- MKT-03f Acesso restrito: dado do comprador com token de vida curta (etapa 2) (M)
- MKT-03g Nota e envio na Amazon (etapa 2) (M)
- SEG-01 Backup externo do ambiente e plano de resposta a incidente (M)
- SEG-02 Cifragem em repouso do dado pessoal do comprador (M)
- MKT-03z Revisão de segurança da Amazon, homologação, E2E e implantação (P)

**Riscos**

- É a revisão mais exigente; reprovação ou pergunta sem resposta no prazo fecha o caso.
- A etapa 1 entrega pedido **sem comprador**: sem nome e endereço não há nota nem etiqueta pelo sistema. O valor para o lojista é parcial até a etapa 2.
- Uma peça nova de infraestrutura (consumidor de fila) e uma credencial de nuvem de plataforma a operar e a proteger.
- Declarar controle de segurança que não existe é motivo de descredenciamento.

**Sem fonte no benchmark: pesquisar antes de detalhar**

A fila de avisos (tipos, formato, entrega repetida, custo); a nota no Brasil (como e quando é entregue ao canal); logística e etiqueta; relatório financeiro e tipos de tarifa; limites de taxa por operação; regras de retenção do dado pessoal exigidas pelo canal (podem ser mais curtas que a retenção da base).

---

## MKT-04 — Magalu

**Objetivo.** O lojista conecta a conta do Magalu e opera estoque, preço, pedidos, nota, envio e repasse pelo ERP.

**O que muda em relação à base e ao Mercado Livre**

| Tema | O que muda |
|---|---|
| Autorização | OAuth pela identidade do canal, com **escopos por recurso que passam de pendente a disponível**: a conta pode conectar com parte dos escopos e ganhar o resto depois. Token de acesso de vida curta (pelo levantamento, até 2 h). O aplicativo é criado por ferramenta de linha de comando, e o segredo **não pode ser recuperado** depois |
| Avisos | Configurados **pela API**, e não num painel. **Assinados com HMAC**, com carimbo de tempo e troca de segredo com tolerância: validação de origem mais forte que a do Mercado Livre. O aviso traz **só o endereço do recurso** |
| Estoque e preço | Mesmo cálculo da base. Modelo de produto e SKU do canal e limite de taxa: sem fonte |
| Pedido e comprador | Sem fonte sobre o que vem do comprador |
| Nota | Sem fonte |
| Envio | Escopo de entregas existe; modelo de etiqueta: sem fonte |
| Repasse | Escopo financeiro do vendedor existe; formato: sem fonte |

**O que a base (MKT-00) precisa ganhar**

- Conta do canal: situação **"Conectada com escopos pendentes"**, com o que já funciona e o que espera aprovação; a Saúde mostra os escopos.
- Roteador: validador de origem **por assinatura** para canal que assina (já previsto na ADR 0060 §4.4), com o segredo de avisos do aplicativo no catálogo e a troca com tolerância, no padrão da ADR 0031.
- Conector: operação de **registrar e renovar a inscrição de avisos** pela API, e conferência periódica de que ela continua ativa.
- Reconsulta por endereço do recurso: o conector só aceita endereço dentro da lista fixa de hosts do canal (um aviso não pode fazer o ERP buscar em outro lugar).

**Pré-condições externas**

- **Confirmar com o Magalu se um ERP fora do programa de parceiros pode usar a API para vários vendedores**, e se há homologação ou certificação. Sem a confirmação, o épico não começa.
- Conta de identidade do canal da empresa e aplicativo criado; escopos aprovados.
- Política de privacidade e termos com revisão jurídica (são campos obrigatórios do cadastro).
- Decisão direto × hub (D-18).

**Histórias previstas**

- MKT-04a Conectar a conta do Magalu: escopos pendentes e disponíveis (M)
- MKT-04b Avisos assinados do Magalu: inscrição pela API e reconsulta por endereço (P)
- MKT-04c Anúncios, estoque e preço no Magalu (M)
- MKT-04d Pedidos do Magalu e dado do comprador (M)
- MKT-04e Nota e envio no Magalu (M)
- MKT-04f Tarifas e repasse do Magalu (M)
- MKT-04z Homologação no ambiente de teste do canal, E2E e implantação (P)

**Riscos**

- A resposta do Magalu pode ser "só pelo programa de parceiros", o que empurra o canal para um hub.
- Escopo que nunca sai de pendente deixa a conta meio conectada: a tela precisa dizer o que não funciona.
- Segredo irrecuperável: perda obriga a recriar o aplicativo e reautorizar todos os lojistas.
- Reconsulta por endereço vindo do aviso é vetor de requisição forjada se a lista de hosts não for fixa.

**Sem fonte no benchmark: pesquisar antes de detalhar**

Tópicos e formato dos avisos; modelo de produto, SKU e variação; o que vem do comprador; nota (como o canal a recebe); logística e etiqueta; repasse e tarifas; limites de taxa; o que o ambiente de teste do canal cobre.

---

## MKT-05 — TikTok Shop

**Objetivo.** Quando houver cliente do segmento, o lojista conecta a loja do TikTok Shop e opera estoque, preço, pedidos, nota, envio e repasse pelo ERP.

**O que muda em relação à base e ao Mercado Livre**

| Tema | O que muda |
|---|---|
| Autorização | OAuth com código; as fontes divergem sobre as validades: ler sempre as da resposta. A conta de parceiro tem **região fixa** (Brasil) na criação |
| Avisos | Entrega "pelo menos uma vez", com poucas novas tentativas. Assinatura no **cabeçalho de autorização**, **sem carimbo de tempo**: não protege contra repetição. A defesa é a da base (aviso nunca é verdade, dedupe, reconsulta) |
| Estoque e preço | Mesmo cálculo da base. Sem fonte sobre o modelo de produto |
| Pedido e comprador | Sem fonte |
| Nota | Existe um **aviso de situação da nota fiscal próprio do Brasil**: o canal acompanha a nota, o que sugere um fluxo de nota diferente do "enviar XML ao envio" |
| Envio | Permissão de logística existe; modelo: sem fonte |
| Repasse | Permissão financeira existe; formato: sem fonte |

**O que a base (MKT-00) precisa ganhar**

- Validador de origem por assinatura **sem carimbo de tempo**: a base já trata o aviso como gatilho de reconsulta; acrescentar janela de dedupe mais longa para esse canal (parâmetro).
- Fluxo de nota: se o canal exige um retorno de situação, a fila ganha um tipo de chamada para ler a situação da nota no canal e o espelho, um estado a mais. Só depois da pesquisa.

**Pré-condições externas**

- **Cliente do segmento** (moda, beleza, acessórios): o canal é sob demanda (decisão do PO).
- Conta no centro de parceiros na região Brasil; aplicativo público revisado (relatos de mais de três semanas em outros países); dá para começar como aplicativo restrito a vendedores escolhidos.
- Decisão direto × hub (D-18).

**Histórias previstas**

- MKT-05a Conectar a loja do TikTok Shop (P)
- MKT-05b Avisos do TikTok Shop: assinatura sem carimbo de tempo e reconsulta (P)
- MKT-05c Anúncios, estoque e preço no TikTok Shop (M)
- MKT-05d Pedidos do TikTok Shop e dado do comprador (M)
- MKT-05e Nota no TikTok Shop: envio e situação da nota (M)
- MKT-05f Envio, tarifas e repasse do TikTok Shop (M)
- MKT-05z Homologação, E2E e implantação (P)

**Riscos**

- Construir sem cliente: o épico só começa com demanda real.
- Aviso sem proteção contra repetição: custo em chamadas se alguém reenviar avisos antigos.
- Informação técnica de confiança baixa a média; a revisão do aplicativo é demorada.

**Sem fonte no benchmark: pesquisar antes de detalhar**

A nota no Brasil (o que o canal exige e o que o aviso de situação significa); modelo de produto e variação; o que vem do comprador; logística e etiqueta; repasse e tarifas; validades de token; limite de taxa; se existe ambiente de teste.

---

## MKT-06 — Publicar anúncio

**Objetivo.** O lojista cria e edita o anúncio a partir do produto do ERP, sem redigitar no canal, começando pelo Mercado Livre.

**Por que existe.** O benchmark mostrou que publicar anúncio é **piso de mercado** (dois dos três concorrentes publicam). Ficou fora da primeira fase por decisão (D-05), e este épico é o que tira o produto de baixo do piso.

**O que muda em relação à base e ao Mercado Livre**

| Tema | O que muda |
|---|---|
| Autorização | Nada: usa a conta já conectada. Confirmar se o escopo de escrita de anúncios já está no que o aplicativo pede |
| Avisos | Os de anúncio passam a importar mais: o canal pode pausar, moderar ou reprovar o anúncio criado pelo ERP, e isso precisa aparecer |
| Estoque e preço | Passam a nascer com o anúncio. A regra do mínimo vale também na criação: não se publica abaixo do mínimo |
| Produto | É onde está o trabalho: o produto não tem **marca, peso, dimensões, descrição longa nem várias fotos** (plano §1.3, lacuna 14), nem **categoria e atributos por canal** |
| Pedido, nota, envio, repasse | Nada muda: o anúncio publicado pelo ERP nasce vinculado e segue a cadeia da base |

**O que a base (MKT-00) e o Catálogo precisam ganhar**

- **Catálogo:** marca, peso e dimensões da embalagem, descrição longa, galeria de fotos (com verificação de arquivo e limite), e código de barras conferido. Colunas e tabelas aditivas, úteis também à loja própria e ao frete.
- **Contrato do conector:** árvore de categorias e atributos obrigatórios por categoria (lidos do canal e guardados em cache), validar antes de publicar, criar, editar, pausar e encerrar anúncio, enviar fotos.
- **Base:** ficha do anúncio por conta do canal (categoria, atributos, título e descrição próprios do canal, condições), estados "Rascunho", "Em revisão no canal", "Reprovado" com o motivo, e a regra "o que o ERP publicou, o ERP edita; o que foi editado no canal vira divergência visível, sem sobrescrever calado".
- **Permissão:** publicar é ato com efeito comercial externo. Avaliar se cabe em `marketplaces.create` ou se pede ação própria (ADR 0003), com confirmação e prévia.

**Pré-condições externas**

- MKT-01 em produção.
- Decisão do PO sobre o escopo (D-05): só Mercado Livre primeiro; anúncio de catálogo do canal dentro ou fora.
- Regras de publicação do canal conferidas na documentação oficial (títulos, fotos, categorias com restrição).

**Histórias (detalhadas e revisadas em 12/12/2026)** — [plano do M6](09-publicar-anuncio.md), com as perguntas P6-01 a P6-12 e a revisão adversarial; leitura pública da publicação no Mercado Livre em [08](08-achados-publicacao-mercado-livre.md)

- CAT-10a Produto: marca, peso e medidas da embalagem, prazo de fabricação e descrição de venda (M)
- CAT-10b Produto: galeria de fotos com envio seguro (M)
- MKT-06a Ficha do anúncio: rascunho neutro por conta, contrato de publicação e permissão (M)
- MKT-06b Categoria e atributos obrigatórios do canal (M)
- MKT-06c Fotos e descrição enviadas (M)
- MKT-06d Publicar e acompanhar a moderação (M)
- MKT-06e Variações (M)
- MKT-06f Editar, pausar, reativar e encerrar (M)
- MKT-06g Publicar em lote (M)
- MKT-06h1 Mercado Livre: categorias, atributos, tipos de anúncio, fotos e descrição (M)
- MKT-06h2 Mercado Livre: validar, criar, conferir sem duplicar, moderação, custo de vender, editar e encerrar (M)
- MKT-06z Fechamento do M6: homologação, E2E e implantação (P)

**Riscos**

- Anúncio mal publicado afeta a reputação e pode gerar punição da conta do lojista no canal: prévia e confirmação são obrigatórias, e publicar em lote precisa de teto.
- Categorias e atributos mudam no canal com frequência: o cache envelhece e a publicação passa a falhar.
- O cadastro de produto cresce para todos os tenants: precisa continuar simples para quem não vende em canal.
- Edição nos dois lados (ERP e painel do canal) gera divergência.

**Sem fonte no benchmark: pesquisar antes de detalhar**

Anúncios de catálogo do Mercado Livre e o que pode ser editado neles; regras de título, foto e descrição; categorias com exigência de marca ou de autorização; tipos de anúncio e o efeito na tarifa; a troca dos campos de preço do anúncio por uma API de preços (benchmark §3 item 4); limites de publicação por conta; como os concorrentes tratam atributos por categoria.

---

## FRT-01 — Frete fora do canal (Melhor Envio)

**Objetivo.** Para pedido sem envio do canal e para a loja própria, o lojista cota o frete, compra a etiqueta e acompanha o rastreio pelo ERP, com a conta que já tem no Melhor Envio.

**O que muda em relação à base e ao Mercado Livre**

| Tema | O que muda |
|---|---|
| Autorização | Outro cliente OAuth, **da conta do lojista no intermediador de frete**, não de um canal. Pelo levantamento (terceiros), token de cerca de 30 dias com renovação, e **ambiente de teste separado** |
| Avisos | Rastreio por aviso ou por consulta: sem fonte |
| Estoque e preço | Não se aplica |
| Pedido e comprador | O endereço de entrega **sai** do ERP para o intermediador, para cotar e gerar a etiqueta: é compartilhamento de dado pessoal com um terceiro novo, a registrar na política de privacidade |
| Nota | A etiqueta de transportadora costuma exigir a chave da nota ou uma declaração de conteúdo: a compra da etiqueta vem depois da nota |
| Envio | O ERP passa a **criar** o envio (cotar, escolher serviço, comprar, imprimir, rastrear), em vez de só ler. Com envio por conta do vendedor em pedido de canal, o ERP passa a **informar o rastreio ao canal** (hoje a pessoa informa lá) |
| Repasse | Não há repasse. O frete comprado é **despesa** com efeito financeiro: a compra da etiqueta pede confirmação e gera lançamento (ou título a pagar ao intermediador) |

**O que a base (MKT-00) e os outros módulos precisam ganhar**

- **Módulo próprio** (`shipping` ou equivalente, fora dos perfis), separado de `marketplaces`: frete serve ao pedido de venda de qualquer origem. Reaproveita o cliente OAuth, o cofre de token e a fila de chamadas da base, que precisam sair do módulo de canais para um lugar comum (decisão de arquitetura, com ADR).
- **Contrato de transportador** (`ICarrierConnector`): cotar, comprar, cancelar, etiqueta, rastrear. O intermediador é a primeira implementação.
- **Catálogo:** peso e dimensões do produto (o mesmo acréscimo do MKT-06) e regra de embalagem para somar volumes.
- **Vendas:** a aba Entrega do pedido (VND-02b) ganha "Cotar frete" e "Comprar etiqueta"; o custo do frete entra no pedido.
- **Conector de canal:** operação nova "informar rastreio ao canal", para envio por conta do vendedor.
- **Financeiro:** como a compra da etiqueta vira despesa (saldo pré-pago no intermediador × título a pagar), com a conta no mapa e o selo da contadora.

**Pré-condições externas**

- Conta do lojista no intermediador de frete, com saldo ou forma de pagamento.
- Aplicativo do ERP cadastrado no intermediador (documentação oficial ainda não lida).
- VND-02b em produção (envio e entrega do pedido).
- Política de privacidade atualizada com o compartilhamento do endereço.
- Decisão do PO (D-17): épico separado, depois do MKT-01.

**Histórias previstas**

- ADR: base comum de conexão com terceiros (cliente OAuth, cofre e fila fora do módulo de canais) (P)
- FRT-01a Módulo de frete e conexão da conta do intermediador (M)
- FRT-01b Peso, dimensões e embalagem para cotação (P)
- FRT-01c Cotar frete no pedido de venda (M)
- FRT-01d Comprar etiqueta com confirmação e lançar a despesa do frete (M)
- FRT-01e Imprimir etiqueta e acompanhar o rastreio (M)
- FRT-01f Informar o rastreio ao canal em envio por conta do vendedor (P)
- FRT-01z Homologação no ambiente de teste, E2E e implantação (P)

**Riscos**

- Compra de etiqueta é gasto: erro de peso ou de serviço custa dinheiro ao lojista. Confirmação com o valor, e cancelamento dentro do prazo do intermediador.
- Dado pessoal saindo para mais um terceiro: precisa de base legal registrada e do mínimo necessário.
- Tirar o cliente OAuth e a fila de dentro do módulo de canais mexe em código já em produção.
- Preço cotado diferente do cobrado (peso aferido pela transportadora) gera diferença a conciliar.

**Sem fonte no benchmark: pesquisar antes de detalhar**

A documentação oficial do intermediador (só fontes de terceiros foram lidas): autorização e escopos, cotação, compra e cancelamento, etiqueta, rastreio e avisos, limites, forma de cobrança e o que o ambiente de teste cobre; se o canal aceita rastreio informado por API em envio do vendedor; exigência de nota ou de declaração de conteúdo por transportadora; como os concorrentes tratam a despesa do frete.

---

## Resumo

| Épico | Histórias | O que destrava | Maior dependência externa |
|---|---|---|---|
| MKT-02 Shopee | 8 (3 P, 5 M) | Segundo canal em volume | Revisão do aplicativo, sem prazo |
| MKT-03 Amazon | 11 (2 P, 9 M), em duas etapas | Canal com exigência de segurança | Revisão de segurança e lacunas da plataforma |
| MKT-04 Magalu | 7 (2 P, 5 M) | Cauda, direto | Resposta do canal sobre ERP fora do programa de parceiros |
| MKT-05 TikTok Shop | 7 (3 P, 4 M) | Cauda, sob demanda | Cliente do segmento |
| MKT-06 Publicar anúncio | 12 (1 P, 11 M), detalhadas em 12/12/2026 | Paridade com o piso de mercado e quanto sobra antes de publicar | Usuários de teste do canal, um habilitado no modelo novo (D-01) |
| FRT-01 Frete fora do canal | 8 (4 P, 4 M) | Pedido sem envio do canal e loja própria | Documentação oficial do intermediador |

Nenhuma história prevista é maior que M. As contagens são estimativa de épico e mudam depois da pesquisa de cada um.
