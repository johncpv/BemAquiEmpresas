# UX-01 — Upload de imagem que se ajusta sozinho

| Campo | Valor |
|---|---|
| ID | UX-01 |
| Título | Componente único de envio de imagem: no navegador reduz, comprime e corta a margem vazia, com prévia no tema claro e no escuro; o servidor revalida tipo, tamanho, dimensão e pixels e não aceita SVG (o navegador converte) |
| Tamanho | P |
| Status | Done |
| Requisitos | Backlog "Pós-go-live: melhorias", UX-01 · decisão do PO de 29/11/2026 ("o logo é ajustado sozinho, com prévia, e o sistema nunca recusa uma imagem por tamanho") · ADR 0009 (allowlist de anexos; adendo desta story: SVG não é aceito no servidor) · ADR 0019 §7 (anexos e ClamAV) · ADR 0045 (modelo único de PDF) |
| Dependências | CAD-06 (logo da empresa), PAT-01a (foto do bem), CAT-01 (foto do produto), FND-07 (anexos) |
| Bloqueia | CAD-07 (logo do terceiro) |

## User story
Como **quem cadastra a empresa, um terceiro, um bem ou um produto**, quero **escolher qualquer imagem do computador ou do celular e ver como ela vai ficar antes de salvar**, para **não precisar abrir um editor de imagem só porque o arquivo era grande, tinha margem branca ou estava no formato errado**.

## Critérios de aceite
**Navegador (componente `ImageUpload`)**
1. **Dado** um PNG, JPG, WebP ou SVG de qualquer tamanho, **quando** escolho o arquivo, **então** o navegador o lê, reduz ao maior lado do uso (logo: 1024 px; foto: 2048 px), corta a margem vazia em volta (só no logo: fundo transparente ou da cor do canto) e comprime até caber no limite do servidor (logo: 1 MB; foto: 5 MB). O sistema **nunca** recusa a imagem por tamanho: se não couber, comprime mais e, por fim, reduz o lado.
2. **Dado** um SVG, **quando** escolho o arquivo, **então** o navegador o converte em imagem (PNG/WebP) antes da prévia; o SVG em si não sai do navegador.
3. **Dado** o arquivo ajustado, **quando** a prévia abre, **então** vejo a imagem sobre o fundo claro e sobre o fundo escuro, lado a lado, com "antes → depois" (tamanho em KB/MB e dimensão em px) e os botões "Salvar logo" (ou "Salvar foto"), "Escolher outra" e "Cancelar". Nada é enviado antes de eu salvar.
4. **Dado** um arquivo que não é imagem ou que o navegador não consegue ler, **quando** escolho, **então** aparece "Não foi possível ler esta imagem. Envie PNG, JPG, WebP ou SVG." e nada é enviado.
5. **Estados:** "Ajustando a imagem…" enquanto processa, "Enviando…" no botão, erro do servidor na própria prévia (com a mensagem em PT-BR), "Aguardando verificação" quando o antivírus ainda não liberou; sem imagem, o quadro vazio com a ação de enviar.
6. **Celular:** a prévia ocupa a largura da tela, os dois fundos ficam um embaixo do outro e os botões têm no mínimo 44 px; o seletor abre a galeria ou a câmera do aparelho.
7. **Reuso:** o mesmo componente envia o logo da empresa (Configurações → Empresa), a foto do bem (Patrimônio → Documentos), a foto do produto (Catálogo) e o logo do terceiro (CAD-07).

**Servidor (o ajuste do navegador não substitui a checagem)**
8. **[Segurança]** **Dado** um envio direto pela API, **quando** o arquivo chega, **então** o tipo é conferido pelo conteúdo (magic bytes, e a extensão tem de concordar), o tamanho pelo limite do dono e a dimensão pelo cabeçalho da imagem, sem decodificar: maior lado (`MaxImageSide`) **e** total de pixels (`MaxImagePixels`, contra bomba de descompressão). Fora da regra: 422 com o motivo em PT-BR. Limites: logo 1 MB, 1024 px e 1.048.576 px; foto 5 MB, 8192 px e 40 MP.
9. **[Segurança]** **Dado** um SVG enviado direto à API, a qualquer dono (inclusive `TenantLogo` e `PartyLogo`), pelo nome (`.svg`) ou pelo conteúdo (`<svg`), **quando** chega, **então** é recusado com 422 `attachment.svg_not_accepted` e a mensagem "Envie a imagem em PNG, JPG ou WebP. O sistema converte o SVG automaticamente quando você usa a tela." *(Revisado na revisão de segurança de 29/11/2026: antes, o SVG era limpo e aceito nos donos de logo.)*
10. **[Segurança]** **Dado** o logo, **quando** sai pela rota pública ou pelo download, **então** vai com `X-Content-Type-Options: nosniff` e `Content-Security-Policy` sem script (`default-src 'none'`; no download, também `sandbox`).
11. **[Segurança]** **Dado** um logo que não é PNG, JPEG nem WebP pelos primeiros bytes (um SVG gravado antes, por exemplo), **quando** o PDF é gerado, **então** o cabeçalho sai sem esse logo, sem travar, e o log registra um aviso sem nenhum dado do arquivo. *(Revisado na revisão de segurança: antes, o SVG era desenhado como vetor.)*
12. **Regressão Konebras:** o logo PNG já publicado continua no topo, no login e nos PDFs, sem reenviar; documentos saem como hoje.

**Ajuda**
13. As ajudas de Configurações → Empresa, da aba Documentos do bem e do produto explicam o ajuste automático e a prévia.

## Permissões, eventos e tabelas
- Sem permissão nova: cada uso segue a do dono (`settings.edit`, `assets.edit`, `catalog.edit`, `parties.edit`).
- Sem tabela nova. `AttachmentOwnerRules` ganha `MaxImagePixels`; `AttachmentPolicy` ganha `LooksLikeSvg` e a mensagem de recusa do SVG.

## Telas e estados
- Componente `src/Web/src/components/ui/image-upload.tsx` + funções puras em `src/Web/src/lib/image-fit.ts`.
- Prévia em `Dialog` com dois quadros (`bg-preview-light` e `bg-preview-dark`, tokens fixos que não mudam com o tema).

## Plano de testes
- Unidade (.NET): `AttachmentPolicyTests` (SVG pelo nome e pelo conteúdo), `ImageMetadataTests` (JPEG até o primeiro EOI, APP2 só ICC, allowlist de chunks PNG/WebP), `PdfPartyLogoTests` (SVG gravado sai sem logo, com o PoC de `<use>` encadeado).
- Integração: `CompanySettingsTests` (SVG recusado com a mensagem de converter, inclusive o PoC; imagem acima de pixels recusada; regressão do PNG), `AttachmentsTests` (SVG recusado no dono genérico, pelo nome e pelo conteúdo).
- Vitest: `image-fit.test.ts` (caixa de conteúdo, tamanho alvo, plano de compressão) e `image-upload.test.tsx` (prévia, salvar, cancelar, erro de leitura).

## Tarefas
1. [x] Recusa do SVG em todos os donos no `AttachmentService.UploadAsync` (revisão de segurança: o `SvgSanitizer` foi removido).
2. [x] `MaxImagePixels` no `AttachmentOwnerRules` e na checagem; limites nos donos de logo e de foto.
3. [x] `PdfLogo` (só raster; outro conteúdo sai sem logo, com aviso no log) no cabeçalho do modelo único.
4. [x] Front: `image-fit.ts`, `ImageUpload`, tokens de prévia; troca no logo da empresa, na foto do bem e na foto do produto.
5. [x] Ajuda e ADR 0009 (adendo: SVG não é aceito no servidor; o navegador converte).
6. [x] Testes.

## Dev Notes
- O navegador sempre envia raster: o servidor não tem caminho de SVG, e a prévia mostra exatamente o que vai ser gravado.
- Corte de margem: referência é o pixel do canto superior esquerdo; "vazio" = alfa < 16 ou cor a menos de 24 de distância do canto; 2% de respiro em volta. Foto não corta.
- Plano de compressão (logo): PNG → WebP 0,92 → 0,8 → 0,65 → 0,5 → reduz o lado 15% e repete. Foto: WebP (ou JPEG quando o navegador não codifica WebP) 0,85 → 0,7 → 0,55 → reduz o lado.
- `ImageInfo` lê largura e altura do cabeçalho (PNG, JPEG, WebP), sem decodificar; a checagem de pixels usa o mesmo valor.
- Metadados: `ImageMetadata` por allowlist de chunks (PNG e WebP); no JPEG, os dados comprimidos são percorridos até o primeiro EOI real e o resto é descartado.

## Fora do escopo
- Avatar do usuário: não existe no sistema hoje (nenhuma tela nem campo). Quando existir, usa este componente.
- Recorte manual (arrastar a área) e girar: o ajuste é automático (decisão do PO).

## Change Log
| Data | Autor | Mudança |
|---|---|---|
| 29/11/2026 | Claude (dev) | Story escrita a partir do backlog (UX-01) e das decisões do PO de 29/11/2026. |
| 29/11/2026 | Claude (revisão de segurança) | (1) ClamAV: todo envio continua pelo `AttachmentService` (allowlist, magic bytes, limite por usuário/hora, ClamAV com falha fechada); o SVG é varrido **depois** de limpo, que é o que fica gravado. (2) SVG: allowlist por construção (o arquivo é regravado só com elementos e atributos permitidos), recusa explícita do que é ativo (script, `foreignObject`, `on*`, href externo, `javascript:`, `<style>`, `url()` externo), sem DTD/entidades (XXE e "billion laughs"), limites de tamanho, elementos e profundidade. SVG só nos donos de logo (`ExtraTypes`), nunca na allowlist geral. (3) Bomba de descompressão: `MaxImagePixels` pelo cabeçalho, sem decodificar; o QuestPDF só decodifica logos já dentro de 1024 px. (4) Tipo pelo conteúdo: magic bytes obrigatórios (extensão sozinha não vale). (5) IDOR: nenhuma rota nova nesta story; os donos mantêm `OwnerExists` e a permissão do módulo. (6) Rota pública e download com `nosniff` e CSP sem script. |
| 29/11/2026 | Claude (revisão de arquitetura) | Armazenamento: o mesmo `IFileStorage` (`Storage__Root`) e a tabela `shared.attachments`; o dono do arquivo é o tipo de anexo (`TenantLogo`, `AssetPhoto`, `ProductPhoto`, `PartyLogo`) com o módulo dono no `AttachmentOwnerRegistry`. Nada de storage novo nem de tabela nova. Sanitizador e checagem de pixels no BuildingBlocks (usado por vários módulos). |
| 29/11/2026 | Claude (revisão de UX) | Prévia com os dois fundos ao mesmo tempo (o usuário não precisa trocar de tema); "antes → depois" para mostrar que o sistema ajustou sozinho; erro de leitura com o que fazer; estados de carregando/enviando/aguardando verificação; no celular, quadros empilhados e botões de 44 px. |
| 29/11/2026 | Claude (decisão sem o PO, opção mais segura) | (1) O navegador converte SVG em PNG/WebP: a interface nunca grava SVG; o servidor aceita SVG limpo só pela API, nos donos de logo. (2) SVG com conteúdo ativo é **recusado** (422), não limpo em silêncio: é o mesmo comportamento da CAD-06 CA 6 e sinaliza arquivo suspeito. (3) Foto ganhou limite de 8192 px e 40 MP no servidor (antes não tinha); a interface já envia no máximo 2048 px. (4) Avatar fora: não existe no sistema. |
| 29/11/2026 | Claude (dev) | Implementada. ADR 0009 com adendo do SVG nos donos de logo. |
| 29/11/2026 | Claude (dev) | Verificação: .NET 58/58 (SvgSanitizer, PdfPartyLogo, PdfFrame, AttachmentPolicy, QuoteTests.Logo_do_cliente, PurchaseOrderPartyLogo, CompanySettings.Logo*, AssetTests.Foto_sai) e 11/11 (OpenApiDocument, EndpointAuthorization); Vitest 167/167 nas pastas tocadas; lint, tsc -b e build ok. Sem E2E (por feature). |
| 29/11/2026 | Claude (dev) | Revisão de segurança: SVG removido do servidor. (C1) Um SVG de 105 KB com 400 níveis de `<use>` passava pelo limpador e derrubava o Host no PDF (erro nativo do Skia, fora do `try/catch`): nenhum dono aceita mais SVG (422 com a mensagem de converter), o `PdfLogo` só desenha raster e o `SvgSanitizer` foi removido (B1 e B2 deixam de existir). A main nunca aceitou SVG no `TenantLogo`, então não há SVG gravado em produção. (M2) JPEG termina no primeiro EOI real e o APP2 MPF sai. (B4) Allowlist de chunks no PNG e no WebP. ADR 0009 atualizada. |
