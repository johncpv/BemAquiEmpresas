# MKT-06c — Fotos e descrição: escolha na ficha, regras do canal e envio direto

| Campo | Valor |
|---|---|
| ID | MKT-06c |
| Título | A ficha do anúncio escolhe e ordena as fotos da galeria do produto (só as prontas para canal), confere as regras da categoria (quantidade, tamanho, formato) e as sobe ao canal **por envio direto dos bytes**, guardando o que já subiu para não mandar de novo; a descrição de venda vira o texto do anúncio, conferido e limpo |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio |
| Status | Draft (revisada em 12/12/2026; aguarda P6-11) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §5 e §7 (R-01, R-02, R-03, R-16, R-18) · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §2, §5 e §6 · [revisão](../integracoes/marketplaces/05-revisao.md) S-11, A-1 · CAT-10a, CAT-10b |
| Dependências | MKT-06a, CAT-10b (CAT-10a para a descrição) |
| Bloqueia | MKT-06d, MKT-06h1 |
| Repositórios | ERP |
| Ordem | 5 do M6 |

## User story
Como **dono de uma loja**, quero **escolher quais fotos do produto vão para o anúncio e ver na hora se alguma não serve para o canal**, para **publicar sem foto recusada e sem expor meus arquivos na internet**.

## Contexto (conferido no código em 12/12/2026)
- Com a CAT-10b, o Catálogo expõe `PhotosForChannelAsync(productId, variationProductId?)` em `Catalog.Contracts`: fotos **limpas** no antivírus, JPEG ou PNG, com largura, altura, tamanho e hash, na ordem da galeria, com a marca de variação.
- O arquivo é lido pelo `AttachmentService` (`BuildingBlocks/Attachments/AttachmentService.cs:228-283`, download só de anexo `Clean`); o módulo de canais não lê o armazenamento direto: lê pelo contrato do Catálogo, que confere o dono.
- O anúncio importado não tem foto por decisão (a política de conteúdo do site bloqueia imagem de fora, `Listing.cs:60-65`); **isso continua**: a tela do ERP mostra a foto do produto (do próprio ERP), nunca a do canal.
- No Mercado Livre ([08](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §5 e §6): JPG e PNG, até 10 MB, 500 px mínimo e 1200 recomendado, quantidade por categoria (`max_pictures_per_item`, `max_pictures_per_item_var`), envio direto multipart devolvendo o id da foto, ou por URL (o canal baixa e pausa o anúncio até baixar); descrição só texto simples, enviada depois de criar o anúncio; título sem a palavra "estoque" e sem contato.

## Glossário
- **Foto do anúncio:** foto da galeria escolhida na ficha, com a posição no anúncio.
- **Foto no canal:** o id que o canal devolve depois do envio, guardado por conta e por hash do arquivo.

## Critérios de aceite

### Escolher as fotos
1. **Dado** uma ficha, **quando** abro "Fotos e descrição", **então** a ficha já vem com as fotos prontas para canal da galeria, na ordem dela, até o máximo da categoria (da 06b; sem categoria, até 6); posso desmarcar, reordenar (arrastar e teclado) e escolher a principal do anúncio sem mudar a galeria do produto; foto que não serve aparece desmarcada com o motivo ("Pequena: 420 × 380 px, o canal pede 500 px", "Formato não aceito: reenvie pela tela do produto", "Em verificação") e o atalho "Abrir as fotos do produto" (teste: unidade da escolha; Vitest).
2. **Dado** as regras da categoria e do conector (quantidade mínima e máxima, tamanho, formatos, tipo de anúncio que exige foto), **quando** a ficha calcula as pendências, **então** "Escolha pelo menos 1 foto", "Este tipo de anúncio exige foto" e "Esta categoria aceita até 10 fotos" entram pelo mecanismo da 06a; os números vêm da categoria ou do conector, nunca do núcleo (R-18) (teste: unidade com dois perfis de limite).
3. **Dado** uma foto excluída ou trocada no produto depois de escolhida, **quando** o evento chega, **então** ela sai da ficha (se excluída) e a ficha ganha "A galeria do produto mudou: confira as fotos" (teste: integração do consumidor).

### Enviar as fotos ao canal (R-01, R-02)
4. **Dado** uma ficha em "Pronta" ou indo a "Publicando" (06d), **quando** a fila executa `listing.picture` (um por foto, chave `picture:<conta>:<hash>`), **então** o job lê o arquivo **pelo contrato do Catálogo** (só limpo, só da empresa, só do produto da ficha), envia os **bytes** ao canal com `UploadPictureAsync(call, conteúdo, tipo)` e guarda o id devolvido em `channel_pictures` (conta, hash, id no canal, quando); o arquivo fica só em memória no job, nunca em disco temporário nem em log (teste: integração com o conector de teste contando bytes e chamadas).
5. **Dado** uma foto com o mesmo hash já enviada nesta conta, **quando** outra ficha a usa, **então** não sobe de novo: reaproveita o id; em outra conta, sobe (o id é por conta) (teste: integração).
6. **Dado** o canal recusando uma foto (formato, tamanho, conteúdo), **quando** o conector devolve `Rejected`, **então** a foto fica "Recusada pelo canal: {motivo}" na ficha, sem nova tentativa, e a ficha volta a ter pendência; falha transitória segue a nova tentativa da fila (teste: integração).
7. **[Segurança]** **Dado** o contrato do conector, **quando** esta história entra, **então** não existe operação de foto **por URL**: o núcleo nunca gera URL pública nem assinada de arquivo da empresa e nunca baixa imagem de endereço informado por pessoa ou pelo canal (teste: arquitetura conferindo que o contrato não aceita `Uri` de foto; revisão do conector de teste).

### Descrição
8. **Dado** a descrição de venda do produto (CAT-10a), **quando** a ficha abre, **então** vem como texto do anúncio; posso editar **só na ficha** (fica "Própria deste anúncio", com "Voltar à do produto"); o texto é simples, com quebras de linha, cortado ao limite do conector (sem número do canal no núcleo) e sem caracteres de controle; vazio é pendência só se o conector declarar obrigatório (teste: unidade; integração).
9. **[LGPD]** **Dado** título ou descrição com telefone, e-mail, link ou palavra que o conector declara proibida no título ("estoque"), **quando** salvo, **então** a ficha mostra "Atenção" sem bloquear ("A descrição tem um link: o canal pode moderar o anúncio") (R-16) (teste: unidade do detector com a lista do conector).
10. **Dado** a ficha publicada (06d), **quando** a descrição vai ao canal, **então** vai pela fila depois de criado o anúncio (`SetDescriptionAsync`), com nova tentativa própria; descrição recusada deixa o anúncio publicado com "Descrição não enviada: {motivo}" e a ação "Reenviar descrição" (`marketplaces.publish`) (teste: integração).

### Segurança e telas
11. **[Segurança]** **Dado** ficha, foto ou conta de outra empresa, ou foto de outro produto, **quando** escolho, ordeno ou envio, **então** 404 igual ao de inexistente; o hash e o id no canal nunca saem na API para quem não tem `marketplaces.view` (teste: integração de IDOR).
12. **Dado** a seção "Fotos e descrição", **quando** abro, **então** vejo as miniaturas (servidas pelo ERP, nunca pelo canal) com a posição, o chip ("Principal", "Pequena", "Recusada pelo canal", "Enviada"), o contador "5 de 10" e a descrição com contador de caracteres; estados de carregando, vazio ("Este produto não tem fotos. Envie as fotos no produto.", com "Abrir as fotos do produto") e erro; a 400 px a grade vira duas colunas; `Ajuda/canais-ficha-do-anuncio.md` atualizada no mesmo commit, com `<Dica>` em "Foto principal do anúncio" e "Própria deste anúncio"; completa a seção, o próximo passo é "Ver a prévia" (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Bytes, nunca URL** (R-02). O arquivo passa só pela memória do job.
- **Só foto limpa** (R-01). Pendente de antivírus não entra; infectada nunca existiu.
- **Foto no canal é por conta e por hash.** Trocar o arquivo muda o hash e sobe de novo.
- **Descrição do anúncio pode divergir da do produto**, com marca visível; mudar a do produto não muda a do anúncio sozinha (06f mostra "O produto mudou").
- **Chamadas pela fila**, prioridade de publicação (a menor), com a fatia do orçamento do M6.

## O que muda
- **Tabelas (schema `marketplaces`):** `listing_draft_pictures` (ficha, anexo, hash, posição, variação), `channel_pictures` (conta, hash, id no canal, situação, motivo, quando); `listing_drafts.description_own`.
- **Contrato do conector:** `UploadPictureAsync(call, ReadOnlyMemory<byte>, contentType)`, `SetDescriptionAsync(call, listingId, text)`, limites de foto e de descrição, lista de termos proibidos no título; conector de teste.
- **Fila:** tipo `listing.picture`; executor da descrição dentro do fluxo de publicar (06d).
- **Endpoints:** fotos da ficha (escolher, ordem, principal), descrição da ficha, reenviar descrição.

## Plano de testes
- **Unidade:** escolha automática; motivos de recusa local; detector de contato e de termo proibido; corte da descrição.
- **Integração (Testcontainers, conector de teste), `ListingDraftPicturesTests`:** escolher e ordenar; galeria mudou; envio por bytes; reaproveitamento por hash; outra conta; recusa; transitória; descrição própria; descrição recusada; IDOR.
- **Arquitetura:** sem `Uri` de foto no contrato; leitura de arquivo só pelo contrato do Catálogo.
- **Vitest:** seção, chips, contador, estados, 400 px.

## Fora do escopo
- Vídeo; foto de variação por cor no anúncio com variações (06e usa a marca da CAT-10b); editar foto já publicada (06f).
- Mostrar a foto que está no canal (continua bloqueado pela política de conteúdo).

## Riscos
- Foto com qualidade baixa perde exposição no canal sem recusa: o conector traz a etiqueta de qualidade na leitura do anúncio e a 06d a mostra como "Atenção".
- Muitas fotos num lote de publicação pesando a fila: uma foto por chamada, com a fatia de orçamento do M6 e o reaproveitamento por hash.

## Perguntas [PO]
- **P6-11** Descrição só em texto simples? **Recomendação: sim.**

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do épico MKT-06, do plano do M6 e da leitura pública de publicação do Mercado Livre, com o contexto conferido no código. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): só foto limpa (R-01); sem URL em nenhum sentido, conferido por teste de arquitetura (R-02); arquivo só em memória; texto do canal não confiável (R-03); aviso de contato e de termo proibido (R-16); números do canal fora do núcleo (R-18). | Claude |
