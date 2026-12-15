# MKT-06i — Adotar anúncio importado: o ERP cria a ficha a partir do que o canal informa e passa a editar o conteúdo

| Campo | Valor |
|---|---|
| ID | MKT-06i |
| Título | Um anúncio que já existia no canal (importado ou vinculado, sem ficha do ERP) pode ser **"adotado"**: o ERP lê o conteúdo do canal, cria a **ficha neutra** (MKT-06a) com ele, e a partir daí o título, a descrição, as fotos, os atributos e o preço são editados pelas MKT-06f e 06h2, com as mesmas travas e a mesma proteção contra sobrescrita calada. **Adotar não muda nada no canal** |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio |
| Status | Draft (escrita em 14/12/2026; P6-05 aprovada pelo PO em 14/12/2026) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §3, §5, §6 e §7 (R-02, R-03, R-04, R-06, R-10, R-11, R-17, R-21, R-22, R-23) · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §2, §4 e §7 · [benchmark](../integracoes/marketplaces/01-benchmark.md) §7 (adotar anúncio importado parece piso) · MKT-06f (decisão P6-05) · MKT-00e2 (lote com prévia e "Desfazer", referência de tela) |
| Dependências | MKT-06f, MKT-06h2 |
| Bloqueia | MKT-06z |
| Repositórios | ERP |
| Ordem | 12 do M6 (antes do fechamento) |

> **Texto de tela.** Ações: **"Adotar anúncio"** → "Anúncio adotado: agora você edita por aqui"; **"Adotar os selecionados"** (lote) → "12 anúncios adotados". Chips: **"Adotado"**, **"Alterado no canal"** (06f), **"Abaixo do mínimo"**. Nunca "adotar" sozinho sem dizer o que acontece: a confirmação diz "O anúncio no canal não muda agora. Você passa a poder editá-lo pelo sistema." Nunca "draft", "item" ou "listing".

## User story
Como **dono de uma loja que já tinha anúncios no Mercado Livre antes de usar o sistema**, quero **escolher um anúncio que veio da importação e passar a editar título, descrição, fotos, ficha técnica e preço por aqui, sem republicar nem perder a venda e o histórico dele**, para **ter um lugar só de verdade para o conteúdo, também dos anúncios antigos**.

## Contexto (conferido nos documentos em 14/12/2026)
- A 06f decidiu (P6-05, aprovada em 14/12): o ERP edita o conteúdo do que **publicou**; o anúncio **importado** só muda de situação (pausar, reativar, encerrar) e recusa edição com 409 `not_published_by_system`. A adoção é o caminho para o importado entrar no grupo editável.
- O anúncio importado tem `origin = Imported`, não tem ficha (`draft_id` vazio) e, pela política de conteúdo do site, **não guarda foto** (`Listing.cs:60-65`); a tela mostra a foto do produto do ERP, nunca a do canal (06c).
- A ficha (06a) é por (conta, produto, tipo de anúncio) enquanto não encerrada, **não tem preço nem quantidade** (R-11): o preço do anúncio adotado continua vindo da tabela da conta e do mínimo (MKT-00h), pelo caminho do preço de hoje.
- O anúncio publicado pelo ERP guarda o hash do conteúdo publicado (06f); a divergência "Alterado no canal" compara esse hash com o lido do canal.
- O conteúdo do canal é entrada não confiável (R-03): limpo e cortado por `ChannelText.Clean`, sem HTML, nunca vira link (exceto "Ver no canal", só `https` no host do canal, S-11).
- O ERP **nunca baixa imagem de URL** informada por pessoa ou pelo canal (R-02).

## Glossário
- **Adotar:** criar a ficha neutra a partir do conteúdo lido do canal e ligá-la ao anúncio existente (`origin = Adopted`, `draft_id` preenchido). O anúncio, o vínculo com o produto, as vendas e o histórico **continuam os mesmos**.
- **Anúncio elegível:** anúncio da conta, **vinculado a um produto confirmado**, em situação ativa, pausada ou em revisão, sem ficha. Encerrado e sem vínculo não são elegíveis.
- **Hash adotado:** o hash do conteúdo lido na adoção; vira o "último conteúdo conhecido" da 06f.

## Critérios de aceite

### Adotar um anúncio
1. **Dado** um anúncio importado elegível, **quando** abro o detalhe, **então** vejo **"Adotar anúncio"** (`marketplaces.edit`) no lugar do aviso "Feito no canal"; sem vínculo com produto, a tela diz "Vincule o anúncio a um produto para poder adotá-lo" com a ação "Vincular"; encerrado não oferece a ação (teste: Vitest; integração das condições de elegibilidade).
2. **Dado** "Adotar anúncio", **quando** clico, **então** a tela mostra a **prévia do que será lido** (título, categoria, tipo de anúncio, condição, quantidade de fotos, ficha técnica, descrição), todo texto do canal limpo e cortado, e a confirmação "O anúncio no canal não muda agora. Você passa a poder editá-lo pelo sistema."; só **depois da confirmação** a ficha é criada (teste: Vitest; integração).
3. **[Segurança]** **Dado** a confirmação, **quando** a adoção roda, **então** o conector **lê** o anúncio (leitura, nunca escrita), o conteúdo passa por `ChannelText.Clean` e pelos limites neutros da 06a (título 200, descrição 5.000, valor de atributo 255, sem caracteres de controle) e nasce a ficha com situação **"Publicado"**, `origin = Adopted`, o hash adotado e a auditoria de quem adotou; **nenhuma chamada de escrita** sai ao canal e a fila só leva ids (R-17) (teste: integração com conector de teste que falha se qualquer escrita for chamada; conferência do `payload`).
4. **Dado** a ficha adotada, **quando** abro, **então** ela é a do Publicado da 06f: editável (`marketplaces.edit`), com "O que muda no canal", as **travas** do conector (`EditRules`, ex.: título travado com vendas) e "Enviar alterações" (`marketplaces.publish`); o título que o canal monta no modelo novo vira "Nome do grupo" e segue a regra da 06a (teste: integração com os dois perfis; Vitest).
5. **Dado** a ficha adotada, **quando** a pessoa ainda **não editou nem confirmou envio**, **então** o canal continua **exatamente** como estava: nenhuma chamada de escrita, nenhum item na fila, nenhum aviso de "Alterações a enviar"; só a edição confirmada pela 06f (CA 2) escreve (teste: integração conferindo a fila vazia e o hash).

### Categoria, ficha técnica, fotos e descrição
6. **Dado** a categoria e os atributos lidos do canal, **quando** a ficha nasce, **então** vêm marcados **"Do canal"** (não "Do produto" nem "Lembrado") e entram na validação da 06b; categoria ou atributo que o canal devolve e o cache da plataforma não conhece fica como lido, com a pendência "Confira a categoria", sem inventar valor (teste: integração).
7. **Dado** as fotos do anúncio, **quando** a ficha nasce, **então** elas ficam **referenciadas pelo id do canal** ("Foto do canal 1 de 4"), **sem baixar a imagem** (R-02) e sem URL gravada; para trocar, a pessoa escolhe fotos da galeria do produto (06c) e o envio segue a 06c/06h2; fotos do canal não escolhidas de novo continuam como estão (teste: integração; teste de arquitetura: nenhum acesso HTTP de imagem na adoção).
8. **Dado** a descrição lida, **quando** a ficha nasce, **então** é a descrição **"Própria deste anúncio"** em texto simples (a 06c), sem HTML, com "Voltar à do produto"; a descrição do produto no ERP **não é alterada** (teste: integração).

### Conteúdo que o canal muda depois (divergência, como na 06f)
9. **Dado** o anúncio adotado, **quando** a importação ou a reconsulta por aviso trazem conteúdo cujo hash difere do hash adotado ou do último enviado, **então** vale a 06f: **"Alterado no canal"** com o que mudou, "Trazer para a ficha" ou "Reenviar a ficha", aviso e evento na Saúde; **nada é sobrescrito calado, nos dois sentidos** (teste: integração com conteúdo montado diferente, reaproveitando os casos da 06f).
10. **Dado** o anúncio adotado com edição não enviada na ficha **e** mudança no canal, **quando** abro, **então** a tela mostra os dois lados ("Sua edição" e "No canal agora") e o envio só segue depois de "Trazer para a ficha" ou "Reenviar a ficha" com a confirmação "Isto desfaz no canal as mudanças feitas lá" (teste: integração; Vitest).

### Preço e estoque
11. **[Dinheiro]** **Dado** o anúncio adotado, **quando** o preço é editado, **então** vale a regra de hoje: o preço publicado é o alvo da tabela da conta e do mínimo (MKT-00h), pelo caminho do preço com disjuntor e lote; **adotar não altera o preço do canal**; o preço do canal diferente do alvo aparece como informação "Preço no canal: R$ X · Pelo sistema: R$ Y", sem corrigir sozinho (teste: integração).
12. **[Dinheiro]** **Dado** preço **abaixo do mínimo** do produto na conta, ou conta sem mínimo, **quando** a ficha adotada é aberta ou o envio é pedido, **então** a ficha ganha o chip **"Abaixo do mínimo"** e a pendência bloqueia **"Enviar alterações"** e a reativação (mesma regra de publicar da 06d/06f); **nada muda no canal sozinho**: o ERP não rebaixa nem sobe o preço do anúncio por causa da adoção (teste: integração; Vitest).
13. **Dado** estoque, **quando** o anúncio é adotado, **então** nada muda: o estoque continua pelas chaves e pelo vínculo (MKT-00g1, 00g2); a adoção **não cria** nem altera vínculo (teste: integração conferindo vínculos antes e depois).

### Adoção em lote
14. **Dado** a lista de anúncios, **quando** seleciono vários elegíveis (ou filtro "Sem ficha e vinculados"), **então** "Adotar os selecionados" mostra a **prévia agrupada** (quantos, quantos não elegíveis e por quê, quantos já abaixo do mínimo) e confirma com o mesmo verbo; o lote tem **teto por adoção** (padrão 50, parâmetro da conta com teto de configuração) e **teto por dia por conta**, e acima do **limite de lote da conta** (MKT-00g2) fica **retido** até alguém com `marketplaces.approve` confirmar, com a lista; tudo auditado, com id do lote (R-04) (teste: integração com os tetos e a retenção).
15. **Dado** o lote em execução, **quando** a fila lê os anúncios do canal, **então** a leitura roda na **menor prioridade**, dentro da **cota de leitura** do aplicativo e com no máximo N anúncios por execução por conta e rodízio entre contas, **sem atrasar pedido nem estoque** de nenhuma empresa; falha de um anúncio (429, 5xx, resposta malformada) não derruba o lote: o anúncio fica "Não adotado: {motivo}" com "Tentar de novo" (teste: integração com duas empresas e o critério de latência da MKT-00g2).
16. **Dado** o lote terminado, **quando** abro o resultado, **então** vejo "47 adotados · 2 não elegíveis · 1 com erro" com o motivo de cada um e "Desfazer adoção" **enquanto a ficha não foi editada** (apaga a ficha adotada e volta o anúncio a importado, sem tocar o canal); depois da primeira edição, não há desfazer: a ficha é encerrada pela 06f (teste: integração; Vitest).

### Erros do canal
17. **Dado** a leitura do anúncio devolvendo **403** do canal, **quando** o anúncio é o **recurso principal** da operação (a adoção em si), **então** vira "não encontrado" (`NotFound`, igual ao de anúncio inexistente ou de outro vendedor) e o anúncio fica "Não adotado: o canal não deixou ler este anúncio"; **403 em recurso secundário** (categoria, atributo, foto, descrição do mesmo anúncio) **não** vira `NotFound`: a ficha nasce sem aquele trecho, com a observação "Não foi possível ler {trecho}", e a pessoa completa (teste: contrato e integração dos dois casos; sem vazar a existência de anúncio alheio).
18. **Dado** resposta do canal com anúncio de **outro vendedor**, id mal formado, corpo acima do limite ou texto fora do padrão, **quando** a adoção lê, **então** descarta como falha de integração, sem criar ficha (teste: respostas malformadas).

### Segurança e telas
19. **[Segurança]** **Dado** anúncio, conta ou ficha de outra empresa ou de outra conta, **quando** adoto, desfaço ou leio, **então** 404 igual ao de inexistente (R-06); **adotar** pede `marketplaces.edit`; **enviar** alterações, pausar, reativar e encerrar o adotado seguem pedindo `marketplaces.publish` (e 2FA no encerrar, 06f); quem só tem `edit` adota e edita a ficha, mas **não envia ao canal**; `marketplaces.publish` nunca é concedida a aplicativo conectado (teste: integração de IDOR e das duas ações; caso na varredura "módulo desligado": sem o módulo, 403 `module_not_released` e nenhuma ficha criada).
20. **Dado** a lista de anúncios e o detalhe, **quando** abro, **então** o importado mostra "Adotar anúncio" e, depois, o chip **"Adotado"**; as ações respeitam a situação (06f); estados de carregando, vazio e erro; resultado em `aria-live`; a 400 px as ações vão para um menu; `Ajuda/canais-anuncios.md` e `Ajuda/canais-ficha-do-anuncio.md` atualizadas no mesmo commit, com **exemplo concreto** (um anúncio antigo de dobradiça: antes e depois de adotar, o que muda e o que **não** muda no canal) e `<Dica>` em "Adotar anúncio", "Do canal" e "Abaixo do mínimo"; o próximo passo propositivo depois de adotar é "Editar a ficha" e, com foto do canal, "Escolher fotos do produto" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Adotar é leitura:** só a edição confirmada pela pessoa e enviada com `marketplaces.publish` escreve no canal.
- **Conteúdo do canal é entrada não confiável:** limpo por `ChannelText.Clean`, cortado e sempre mostrado como texto; nunca cru, nunca link.
- **Nada é sobrescrito calado**, nos dois sentidos (R-22), com a mesma divergência e o mesmo hash da 06f.
- **Preço e estoque não mudam por adoção:** mínimo da conta e disjuntor continuam valendo; abaixo do mínimo sinaliza e bloqueia o envio, nunca corrige o canal.
- **Foto do canal é referência:** sem baixar imagem e sem gravar URL (R-02); troca só pela galeria do produto.
- **Elegível = vinculado a produto confirmado:** a ficha precisa de produto (06a); sem vínculo, o caminho é vincular antes.
- **Uma ficha por (conta, produto, tipo de anúncio):** se já existe ficha não encerrada para o mesmo produto e tipo, a adoção responde 409 `draft_exists` com o link (06a CA 4).
- **Lote com teto**, por adoção e por dia, retenção acima do limite de lote da conta e leitura na menor prioridade.
- **403 do canal vira `NotFound` só no recurso principal** (o anúncio adotado); em recurso secundário vira observação.
- **Jobs com `tenantId`**, fila `channels`; tipo `listing.adopt`, por anúncio, coalescido.
- **Migration só aditiva.**

## O que muda
- **Colunas (schema `marketplaces`):** `listings.origin` ganha o valor `Adopted` (texto conferido no domínio, sem `CHECK` fechado, A-10); `listing_drafts.adopted_from_listing_id`, `adopted_at`, `adopted_by`; `listing_draft_media.channel_picture_id` (foto referenciada, sem URL); `adoption_batches` (id, conta, quem criou, quem aprovou, prévia vista, resultado).
- **Contrato do conector:** `ReadListingContentAsync(call, listingId)` devolve o `ListingDraftData` neutro (e o hash de conteúdo, o mesmo da 06f); capacidade declarada junto de `ListingEdit`; conector de teste com as duas formas (modelo antigo e novo) e com falha de escrita simulada.
- **Fila:** tipo `listing.adopt` (leitura, menor prioridade, cota de leitura).
- **Endpoints:** `POST .../listings/{id}/adopt` (um), `POST .../listings/adopt-batch`, `POST .../adoption-batches/{id}/undo`; prévia de adoção.
- **Front:** "Adotar anúncio" no detalhe, "Adotar os selecionados" na lista, prévia, resultado do lote; OpenAPI e cliente gerado.
- **Ajuda:** `Ajuda/canais-anuncios.md` e `Ajuda/canais-ficha-do-anuncio.md`.

## Plano de testes
- **Unidade:** elegibilidade; mapeamento do conteúdo lido para a ficha; saneamento por `ChannelText.Clean` e limites; marcação "Do canal"; regra do mínimo.
- **Contrato (conector de teste e respostas montadas do Mercado Livre):** leitura nos dois modelos; 403 no principal e no secundário; outro vendedor; malformados.
- **Integração (Testcontainers, conector de teste), `ListingAdoptionTests`:** adotar sem escrever no canal; ficha editável com travas; divergência depois da adoção; edição e canal mudados; abaixo do mínimo bloqueando envio sem mudar o canal; preço e estoque e vínculo intactos; `draft_exists`; lote com teto, retenção e duas empresas; desfazer antes e depois da edição; IDOR; `edit` sem `publish`; módulo desligado.
- **Arquitetura:** nome de canal só na pasta do conector; nenhum acesso HTTP de imagem na adoção.
- **Vitest:** botão e prévia, chips, lote, menu a 400 px, estados.
- Sem E2E: entra na MKT-06z.

## Fora do escopo
- Adotar anúncio **sem vínculo** com produto (criar o produto a partir do anúncio): é outra frente.
- Baixar as fotos do canal para a galeria do produto (decisão conservadora: referência; baixar exigiria decisão do PO e revisão de segurança, R-01 e R-02).
- Anúncio de catálogo do canal (P6-03), republicar encerrado.
- Trazer o preço do canal para a tabela da conta.
- Homologação com usuário de teste e E2E: **MKT-06z**.

## Riscos
- **Hash de conteúdo adotado diferente do que o canal devolve depois** (o canal normaliza título e atributos): o hash é calculado pelo conector sobre campos neutros, como na 06f, e o primeiro envio mostra a comparação antes de qualquer escrita.
- **Reenvio apagando melhoria feita no canal:** "Isto desfaz no canal as mudanças feitas lá" e a comparação lado a lado (CA 10).
- **Preço do canal fora do mínimo do ERP** em centenas de anúncios adotados de uma vez: o resumo do lote conta quantos e nada é corrigido sozinho.
- **Leitura em massa gastando a cota do aplicativo:** teto por adoção e por dia, menor prioridade e rodízio (CA 14 e 15).
- **Ficha de produto errado** (vínculo errado): a prévia mostra o produto vinculado e a adoção só pega vínculo confirmado.

## Perguntas [PO]
- **P6-05** Adotar anúncio importado? **Aprovada pelo PO em 14/12/2026** como MKT-06i, dependente da 06f e da 06h2.
- **P6-13** Baixar as fotos do canal para a galeria do produto? **Recomendação: não** (referência), reavaliar com a revisão de segurança de imagem.
- **P6-14** Teto padrão de 50 por adoção e 200 por dia? **Recomendação: sim**, como na 06g.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 14/12/2026 | 0.1 | História escrita a partir da decisão P6-05 (06f), do plano do M6 e das histórias 06a, 06b, 06c, 06d, 06f e 06h2: adoção por leitura sem escrita no canal, conteúdo saneado, divergência da 06f, preço abaixo do mínimo que bloqueia sem mudar o canal, fotos por referência, lote com teto e retenção, `edit` para adotar e `publish` para enviar, 403 do canal como `NotFound` só no recurso principal. | Claude |
