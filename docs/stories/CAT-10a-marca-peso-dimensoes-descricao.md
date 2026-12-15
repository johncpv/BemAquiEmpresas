# CAT-10a — Produto: marca, peso e medidas da embalagem, prazo de fabricação e descrição de venda

| Campo | Valor |
|---|---|
| ID | CAT-10a |
| Título | O produto do Catálogo ganha **marca** (de uma tabela simples), **peso e medidas da embalagem**, **prazo de fabricação** e **descrição de venda** em texto simples: opcionais no cadastro, conferidos só quando alguém publica anúncio, e úteis também ao frete e à loja própria |
| Tamanho | M |
| Entrega | M6 — Publicar anúncio (pré-requisito; anda já, sem depender do MKT-01) |
| Status | Done (13/12/2026; P6-09, P6-10 e P6-11 aceitas pelo PO como recomendado) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §1, §3, §6 e §7 (R-16) · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §1 e §3 · [plano](../integracoes/marketplaces/00-plano.md) §1.3 (lacuna 14) · [épico MKT-06](../integracoes/marketplaces/06-epicos-outros-canais.md) · ADR 0047 (um produto por item) · CAT-01 (CA 16, variação herda do pai) · CAT-09 (kit) |
| Dependências | CAT-01, CAT-09 |
| Bloqueia | MKT-06a (preenche a ficha), MKT-06b (atributos de marca, peso e medidas), MKT-06c (descrição) |
| Repositórios | ERP |
| Ordem | 1 do M6 |

## User story
Como **dono de uma loja que vende em marketplace**, quero **cadastrar uma vez no produto a marca, o peso e as medidas da caixa, o prazo de fabricação e o texto que descreve o produto**, para **publicar o anúncio sem redigitar nada no canal e calcular frete com a medida certa**, sem que o cadastro fique mais pesado para quem só vende no balcão.

## Contexto (conferido no código em 12/12/2026)
- `Product` (`src/Modules/Catalog/BemAqui.Catalog.Domain/Catalog.cs:51-110`) tem nome de venda, categoria, PLU, venda por peso na balança, grade (`VariantOfProductId`, `VariantAttributes`, `HasVariants`), kit e situação. **Não tem marca, peso, medidas, prazo nem descrição.** O comentário da classe fixa a divisão: o Estoque é dono de unidade, NCM, custo e saldo; o **Catálogo é dono do nome de venda, da foto, dos códigos de barras e do preço**. Marca, embalagem e descrição de venda são dado de venda: ficam no Catálogo.
- A variação herda do pai nome, categoria e foto (CAT-01 CA 16). Peso e medidas podem mudar por variação (tamanho P e GG); marca e descrição, não.
- `Item` (`Inventory.Domain/Item.cs:53`) tem `WarrantyMonths`, que a ficha do anúncio usa como garantia (MKT-06a); não muda aqui.
- A NF-e de saída já tem `GrossWeight` e volumes digitados na nota (`Fiscal.Application/Invoices/OutgoingInvoiceService.Issue.cs:486`); usar o peso do produto na nota fica fora (ver "Fora do escopo").
- `ProductChanged(ProductId)` (`Catalog.Contracts/CatalogContracts.cs:128`) já avisa mudança de produto; os campos novos publicam o mesmo evento.
- O Mercado Livre pede peso em **gramas inteiros** e medidas da **embalagem** em **cm**, recusa medida irreal e exige o prazo de fabricação (0 a 60 dias) no Mercado Envios 2 ([08](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §1 e §3). Descrição só em texto simples (§6).

## Glossário
- **Marca:** quem fabrica ou assina o produto. "Sem marca" é uma escolha explícita, não campo vazio.
- **Embalagem:** a caixa ou envelope em que o produto é despachado. Peso bruto em gramas; altura, largura e comprimento em centímetros.
- **Prazo de fabricação:** dias entre a venda e o produto pronto para despachar; 0 = pronto na hora.
- **Descrição de venda:** texto simples para o comprador, sem formatação.

## Critérios de aceite

### Regressão
1. **Dado** produtos existentes, **quando** a migration roda, **então** só acrescenta colunas anuláveis e a tabela de marcas vazia; nenhum produto muda de versão, nenhum evento é publicado, PDV, pedido de venda, importação de produtos e API de integração respondem igual (teste: migration sobre cópia; classes de produto, importação e PDV que tocam `Product`).

### Marca (P6-09)
2. **Dado** `catalog.edit`, **quando** abro o campo "Marca" no produto, **então** busco nas marcas da empresa por trecho sem acento, escolho uma, crio uma nova no próprio campo ("Criar a marca 'Ferrax'") ou marco **"Sem marca"**; o nome é único sem diferença de maiúsculas, acentos e espaços (409 `brand_exists` mostra a existente e oferece "Usar esta"); de 1 a 60 caracteres, sem caracteres de controle (teste: unidade das regras; integração).
3. **Dado** uma marca, **quando** a renomeio ou desativo em Catálogo → Marcas, **então** renomear é auditado e publica `ProductChanged` dos produtos dela (em lote, por página); marca com produto não é excluída, só desativada, e desativada não aparece para escolha nova mas continua nos produtos (teste: integração).
4. **Dado** uma variação de grade, **quando** leio a marca, **então** é a do pai; o campo não aparece na variação (teste: unidade).

### Peso, medidas e prazo (P6-10)
5. **Dado** o bloco "Embalagem para envio" do produto, **quando** informo peso bruto (gramas, inteiro de 1 a 1.000.000), altura, largura e comprimento (cm, até 1 casa, de 0,1 a 1.000), **então** grava; os quatro são opcionais, mas **ou todos ou nenhum** (422 no campo que falta: "Informe as quatro medidas da embalagem, ou nenhuma."); a tela aceita "kg" e converte para gramas com o valor convertido à vista ("1,25 kg = 1250 g"); números com `tabular-nums` (teste: unidade das regras; Vitest).
6. **Dado** uma variação, **quando** deixo a embalagem vazia, **então** vale a do pai ("Igual ao produto principal"); preenchida, vale a dela (teste: unidade da herança).
7. **Dado** um kit (CAT-09), **quando** abro a embalagem, **então** o campo é o do kit (a caixa do conjunto), sem somar componentes; a ajuda explica (teste: Vitest).
8. **Dado** o campo "Prazo de fabricação", **quando** informo de 0 a 365 dias inteiros, **então** grava; vazio quer dizer "não informado" (o canal recusa ausente: quem confere é a ficha do anúncio, MKT-06b); a ajuda diz que cada canal tem o seu teto (teste: unidade).
9. **Dado** medidas fora do realista (um lado menor que 1 cm com peso acima de 30 kg, ou densidade acima de 20 g/cm³), **quando** salvo, **então** a tela avisa sem bloquear: "Confira as medidas: a embalagem parece pequena para esse peso" (teste: unidade; Vitest).

### Descrição de venda (P6-11)
10. **Dado** o campo "Descrição de venda", **quando** escrevo, **então** é **texto simples**: até 5.000 caracteres (contador visível), quebras de linha preservadas, sem HTML (o texto é guardado como digitado e sempre mostrado como texto, nunca interpretado), caracteres de controle exceto quebra de linha removidos ao salvar, e espaços nas pontas cortados; a variação usa a do pai (teste: unidade da limpeza; Vitest de que `<b>` aparece como texto).
11. **[Segurança, LGPD]** **Dado** uma descrição ou nome de venda com telefone, e-mail ou link, **quando** salvo, **então** a tela avisa sem bloquear: "A descrição tem um telefone. Os canais costumam moderar anúncio com contato: tire se for publicar." A detecção é só aviso no front e na resposta da API (campo `warnings`), nunca bloqueio (teste: unidade do detector; integração do campo `warnings`).

### API, importação e acesso
12. **Dado** a API do produto (`/api/v1/catalog/products`), **quando** leio e gravo, **então** os campos novos aparecem com `catalog.view` e gravam com `catalog.edit`, com concorrência pela versão do produto (409 se mudou); a planilha de importação de produtos ganha as colunas opcionais "Marca", "Peso (g)", "Altura (cm)", "Largura (cm)", "Comprimento (cm)", "Prazo de fabricação (dias)" (a marca é criada se não existir, com a mesma regra de nome), e a descrição fica fora da planilha (texto longo) (teste: integração; teste da importação com linha inválida por coluna).
13. **[Segurança]** **Dado** marca ou produto de **outra empresa**, **quando** informo o id, **então** 404 igual ao de inexistente; sem `catalog.edit`, 403 `forbidden`; marca é cadastro auditado com antes e depois (teste: integração de IDOR).
14. **Dado** a varredura de módulos, **quando** o módulo `marketplaces` não está liberado, **então** os campos aparecem do mesmo jeito: são do Catálogo e servem a qualquer canal, ao frete e à loja própria; o bloco "Embalagem para envio" fica **recolhido** com o resumo "Não informada" para não pesar o cadastro (teste: Vitest).

### Telas, ajuda e próximo passo
15. **Dado** o cadastro do produto, **quando** abro, **então** "Marca" fica junto do nome de venda; "Embalagem para envio" e "Descrição de venda" são seções recolhíveis com resumo ("1250 g · 30 × 20 × 15 cm · pronto em 2 dias"); estados de carregando, vazio ("Nenhuma marca cadastrada. Crie a primeira no campo Marca.") e erro; a 400 px os campos empilham; `Ajuda/catalogo-produto.md` e `Ajuda/catalogo-marcas.md` (nova, tela de marcas) no mesmo commit, com `<Dica>` em "Embalagem" ("Medidas da caixa em que você despacha, não do produto") e em "Prazo de fabricação"; salvo o produto com tudo preenchido e com `marketplaces` liberado, o próximo passo oferecido é "Publicar este produto" (link para a ficha, MKT-06a) (teste: Vitest; cobertura de ajuda).

## Regras de negócio e técnicas
- **Dado de venda mora no Catálogo** (comentário de `Product`). Nada no `Item`.
- **Opcional no cadastro, exigido na publicação** (P6-10): a ficha do anúncio (06b) é quem cobra, com "Completar no produto".
- **Unidades fixas no banco:** peso em gramas (`integer`), medidas em cm (`numeric(7,1)`), prazo em dias (`smallint`). A tela converte.
- **Marca por empresa**, tabela própria, auditada, exclusão lógica; "Sem marca" é um valor (`brand_none = true` no produto), não marca cadastrada.
- **Herança da variação:** marca e descrição sempre do pai; embalagem do pai quando a variação não tem a sua.
- **Texto sempre como texto:** nenhuma rota devolve a descrição como HTML; a ajuda do canal (06c) corta e converte o que for preciso.

## O que muda
- **Tabelas (schema `catalog_products`):** `brands` (id, nome, nome normalizado único entre ativas, ativa, auditoria); colunas em `products`: `brand_id`, `brand_none`, `package_weight_g`, `package_height_cm`, `package_width_cm`, `package_length_cm`, `manufacturing_days`, `sale_description` (`text`, até 5.000).
- **Contrato:** `ISellableProducts`/`SellableProduct` ganham, no fim, `Brand`, `Package` (peso e medidas já resolvidos com a herança), `ManufacturingDays` e `SaleDescription`, para o módulo de canais ler sem tocar tabela (ADR 0006).
- **Endpoints:** marcas (`/api/v1/catalog/brands`: listar, criar, renomear, desativar); produto com os campos novos; OpenAPI e cliente gerado.
- **Permissões:** as de hoje (`catalog.view`, `catalog.edit`). Nenhuma nova.
- **Front:** campo "Marca" com busca e criação, seções "Embalagem para envio" e "Descrição de venda", tela Catálogo → Marcas, colunas novas na importação.

## Plano de testes
- **Unidade:** nome de marca (normalização, tamanho, controle); quatro medidas ou nenhuma; faixas; herança da variação; conversão kg → g; aviso de realismo; limpeza da descrição; detector de contato.
- **Integração (Testcontainers), `ProductSaleDataTests` e `BrandTests`:** criar, achar, renomear e desativar marca; marca duplicada; produto com e sem embalagem; variação herdando; importação com as colunas novas; concorrência; IDOR entre empresas; `warnings` de contato.
- **Regressão:** classes de produto, importação, PDV e pedido de venda que leem `Product`.
- **Vitest:** campos, conversão, resumo recolhido, descrição como texto, avisos, 400 px.

## Fora do escopo
- Peso do produto levado à NF-e (peso bruto e volumes da nota): próximo passo natural, história do Fiscal.
- Cotação de frete fora do canal (FRT-01).
- Descrição com formatação (loja própria).
- Fotos: **CAT-10b**.

## Riscos
- Cadastro mais pesado para quem não vende em canal: mitigado com seções recolhidas e nenhum campo obrigatório.
- Medida do produto informada no lugar da embalagem: mitigado pela dica e pelo aviso de realismo.
- Marca duplicada por grafia: mitigado pela normalização e pelo "Usar esta".

## Perguntas [PO]
- **P6-09** Marca em tabela ou texto livre? **Recomendação: tabela**, com criação no próprio campo e "Sem marca" explícito.
- **P6-10** Peso e medidas obrigatórios no cadastro? **Recomendação: não**; obrigatórios só para publicar.
- **P6-11** Descrição só em texto simples? **Recomendação: sim**, 5.000 caracteres nesta fase.

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do épico MKT-06 e da leitura pública de publicação do Mercado Livre, com o contexto conferido no código. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): aviso de contato na descrição e no nome de venda (R-16); descrição nunca devolvida como HTML; marca auditada e com IDOR testado (R-06); unidades fixas no banco (R-18). | Claude |
| 13/12/2026 | 1.0 | Implementada: tabela `brands`, colunas no produto, `/api/v1/catalog/brands`, campos na ficha, tela Catálogo → Marcas, colunas na importação, contrato `SellableProduct` estendido. "Publicar este produto" leva a Canais → Anúncios até a ficha do MKT-06a existir. | Claude |
