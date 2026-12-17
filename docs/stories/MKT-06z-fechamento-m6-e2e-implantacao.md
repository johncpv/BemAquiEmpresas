# MKT-06z — Fechamento do M6: homologação com usuários de teste, E2E por fluxo e implantação

| Campo | Valor |
|---|---|
| ID | MKT-06z |
| Título | Fechamento da entrega M6: as 12 histórias conferidas, a publicação homologada no Mercado Livre com usuários de teste (**um no modelo antigo e um habilitado no modelo novo**), os números "não documentado" do 08 medidos, um E2E por fluxo principal com o conector de teste, a rodada completa do CI verde e a implantação com piloto e volta atrás |
| Tamanho | P |
| Entrega | M6 — Publicar anúncio (fechamento; depois dele, o MKT-01z fecha a frente C) |
| Status | Draft (revisada em 12/12/2026) |
| Requisitos | [M6](../integracoes/marketplaces/09-publicar-anuncio.md) §4 e §7.6 · [achados de publicação](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §10 · [MKT-01z](MKT-01z-homologacao-e2e-implantacao.md) (padrão de fechamento) · `CLAUDE.md` (E2E por feature) |
| Dependências | CAT-10a, CAT-10b, MKT-06a a 06g, 06h1, 06h2, 06i · aplicativo cadastrado e usuários de teste (D-01, MKT-000b) · habilitação do usuário de teste no modelo novo (formulário do canal, ativação a cada 15 dias) |
| Bloqueia | Deploy de homologação e produção do M6; MKT-01z |
| Repositórios | ERP |
| Ordem | 12 do M6 (última) |

> **Regra do repositório.** E2E é por feature: este é o único lugar do M6 que escreve e roda Playwright. A rodada completa do CI (`workflow_dispatch`: E2E e carga) precisa estar verde antes do deploy de homologação.

## User story
Como **PO do BemAqui**, quero **a publicação de anúncio provada de ponta a ponta e implantada com um piloto que se possa desfazer**, para **ligar a publicação para lojistas reais sem risco para a reputação da conta deles no canal**.

## Contexto (conferido no código em 12/12/2026)
- E2E moram em `src/Web/e2e/*.spec.ts` e rodam só na rodada completa (`.github/workflows/ci.yml`); usam o **conector de teste** (MKT-00a), nunca o canal real.
- O Mercado Livre **não tem sandbox**: usuários de teste publicam em produção, só entre si; o modelo novo exige pedir a habilitação dos usuários de teste por formulário ([08](../integracoes/marketplaces/08-achados-publicacao-mercado-livre.md) §8; [07](../integracoes/marketplaces/07-achados-mercado-livre.md) §4).
- Ficaram sem número oficial (08 §10): tamanho máximo da descrição, criação com quantidade zero fora do Full, custos por vender, limite de publicações por dia, lote e taxa das chamadas de publicação, tempo da revisão, cota do `validate`, resposta a dois `POST /items` iguais, caminho do vendedor de teste no modelo novo.

## Critérios de aceite
1. **Dado** as 12 histórias do M6, **quando** o fechamento começa, **então** cada uma está concluída no backlog, com o Change Log em dia e as perguntas [PO] respondidas ou com a premissa registrada em `duvidas.md` (teste: revisão do backlog e das histórias).
2. **Dado** um vendedor de teste no **modelo antigo** e um **habilitado no modelo novo**, **quando** a homologação roda o roteiro (publicar simples; publicar com variações; publicar em lote de 5; editar descrição e fotos; pausar, reativar e encerrar; provocar uma moderação com título com "estoque"), **então** cada passo é registrado com data, resultado e a resposta gravada **saneada** (sem dado pessoal, sem token), que passa a ser a base dos testes de contrato das 06h1 e 06h2 no lugar das respostas montadas (teste: varredura de dado real nas respostas gravadas).
3. **Dado** os números "não documentado" do 08 §10, **quando** a homologação mede, **então** cada um vai para o 08 e para `MercadoLivreLimits` com a fonte "medido com usuário de teste em {data}"; o que não der para medir fica com o valor prudente e a marca (teste: unidade da tabela de limites).
4. **Dado** a conferência sem duplicar (06d CA 7), **quando** a homologação força uma criação sem resposta (tempo limite curto no ambiente de homologação), **então** registra quanto tempo o canal leva para achar o anúncio pelo SKU e ajusta os intervalos da conferência se preciso (teste: registro da medição).
5. **Dado** os fluxos principais, **quando** o E2E roda com o conector de teste, **então** há um spec por fluxo: (a) cadastrar marca, embalagem, descrição e fotos no produto e publicar um anúncio simples até "Publicado"; (b) publicar com variações nos dois formatos; (c) publicar em lote com uma ficha "Sugerida: confira" e um lote retido aprovado por outra pessoa; (d) "Reprovado pelo canal" corrigido e reenviado; (e) "Alterado no canal" com "Trazer para a ficha"; (f) encerrar com 2FA; (g) criação incerta indo a "Conferindo no canal" e achada (teste: `src/Web/e2e/canais-publicar-*.spec.ts`).
6. **Dado** a rodada completa do CI, **quando** é disparada, **então** E2E e carga ficam verdes antes do deploy de homologação; a carga inclui uma grade de lote com 200 fichas e a fila com publicação e pedidos de duas empresas, conferindo o critério de latência de pedido e estoque (teste: rodada completa; `[Trait(LoadTest.Trait, LoadTest.Value)]`).
7. **Dado** o roteiro de implantação, **quando** o M6 vai a produção, **então**: a ação `marketplaces.publish` nasce só com o Proprietário; o piloto é **um lojista**, com uma conta, que publica primeiro **um** anúncio acompanhado, depois um lote pequeno (até 10); o resumo diário aos Proprietários está ligado; a volta atrás é tirar a ação dos grupos e, se preciso, pausar os anúncios do lote pelo ERP (a publicação não tem efeito financeiro nem fiscal a desfazer); o dump do banco antes do deploy, como em toda implantação (teste: roteiro revisado no PR).
8. **Dado** a ajuda, **quando** o M6 fecha, **então** `Ajuda/canais-ficha-do-anuncio.md`, `Ajuda/canais-publicar-varios.md`, `Ajuda/canais-anuncios.md`, `Ajuda/catalogo-produto.md` e `Ajuda/catalogo-marcas.md` estão completas, com exemplo concreto (um produto real de ferragem com duas cores, do cadastro ao anúncio publicado, em árvore e linha do tempo), e o teste de cobertura de ajuda passa (teste: cobertura de ajuda).

## Fora do escopo
- Anúncio de catálogo (P6-03), vender sob encomenda (P6-08): pendências registradas.
- Outros canais (MKT-02 em diante): cada épico traz o seu conector de publicação sobre o mesmo núcleo.

## Riscos
- Habilitação do usuário de teste no modelo novo demorando (ativação a cada 15 dias): pedir no início do M6, não no fim.
- Publicação de teste visível em produção do canal: só entre usuários de teste, encerrada ao fim de cada roteiro.

## Pendências herdadas da MKT-06g (conferência das correções, 17/12/2026)

- **Médio — teto por envio só vale no lote.** `NothingFits` (ListingBatchService ~745) recusa no lote a ficha de grade que passa do teto por envio, mas o "Publicar" da ficha sozinha, o Retry e o RetryMissing (`CheckSingleAsync` ~134) não conferem esse teto. Decidir se vale para a ficha sozinha; quando o peso passa do teto, tirar "publique amanhã" da mensagem (amanhã não resolve).
- **Médio — dia de resumo perdido não é recuperado.** O job das 00:05 (ListingBatchJobs ~71) só olha "ontem": se a VPS ficar fora um dia inteiro, aquele resumo não sai. No dia do deploy da 06g as publicações de 23:50–23:59 ficaram fora uma vez. Cobrir de `PublishDigestOn + 1` até ontem.
- **Médio — a tela conta fichas, o teto conta anúncios.** `ButtonLabel`, `Now`/`Later` e "Pedir aprovação de N" contam fichas; a ajuda diz que os tetos contam anúncios. Mostrar anúncios (ou os dois).
- **Baixo:** dois "Retomar" simultâneos disparam dois jobs (`SaveProgressAsync` ~1046 grava por último; a próxima rodada corrige); `PlanAsync` duplicado em `WeightAsync` (junto da B3); a marca do resumo às 00:05 pode dar 409 de xmin em quem publica nessa hora; `SentInWindowAsync` não filtra `Selected`/`Failed` (conta a mais que o resumo); faltam testes de pausa acima de 200 e de RetryMissing concorrente.
- Já registradas no Change Log da 06g: B3 (desempenho dos retidos), B4 (aprovação sem 2FA), B5 ("aprovar alguns").

## Pendências herdadas da MKT-06h2 (revisão de segurança de 17/12/2026)
Conferir com o usuário de teste e corrigir aqui, com teste de contrato sobre a resposta gravada:
- **B6, edição parcial:** a edição faz até quatro escritas em sequência (PUT do anúncio, troca do tipo, descrição); se uma falha depois de outra aceita, o anúncio fica com parte da mudança e a ficha diz "recusado". Registrar no anúncio o que já foi aceito e reenviar só o resto.
- **B8, aviso de qualidade:** o aviso de campo ignorado e as etiquetas de qualidade são reconhecidos por palavras do texto do canal (`ignor`, `poor_quality_*`); confirmar o formato real de `warnings[]` e das etiquetas e trocar a busca por texto pelos códigos.
- **B9, causa em inglês:** causa fora da tabela `KnownCauses` mostra a mensagem do canal (em inglês), limpa e cortada. Ampliar a tabela com as causas que a homologação encontrar e, para as restantes, usar uma mensagem neutra em PT-BR com o código.
- **B10, cota só por constantes:** a cota declarada das escritas (`ValidateListingCalls`, `UpdateListingCalls`, `SetListingStatusCalls`, `FindListingsCalls`) é conferida contra as chamadas reais só nos testes de contrato; medir na homologação se `POST /items/validate` consome a mesma cota e, se o canal mandar cabeçalho de cota, ler dele.
- **M2, a confirmar:** a procura pelo SKU ordena os achados pelo número do anúncio (o canal numera em sequência) antes do corte de 20 do lote. Confirmar o parâmetro de ordenação aceito por `GET /users/{id}/items/search` (ex.: `orders=start_time_desc`) e a ordem padrão; com mais de 50 anúncios do mesmo SKU, a primeira página pode não trazer o recém-criado. Confirmar também se o anúncio com variações guarda o `SELLER_SKU` no pai ou só nas variações (hoje o pai sem SKU vale pelo SKU de uma variação igual ao procurado).
- **M4, a confirmar:** os códigos de causa que dizem "o formato da sua conta mudou" (`ShapeCauseCodes`) são os prováveis; gravar a recusa real dos dois modelos e ajustar a lista.

## Pendências herdadas da MKT-06i (revisão de segurança de 17/12/2026)
- **L1, categoria pedida pelo GET:** abrir a prévia da adoção (GET) pode pedir a leitura da categoria ao job de plataforma (a mesma exceção já aceita na 06e). Conferir na homologação o volume desses pedidos e, se pesar, levar o pedido para a leitura do anúncio (POST).
- **L2, releitura sem intervalo mínimo:** "Adotar anúncio" de novo com a linha aberta reaproveita a linha e põe outra leitura na fila (coalescida pela chave do anúncio), sem intervalo mínimo entre releituras. Medir na homologação e, se preciso, segurar a releitura por alguns minutos com a mensagem do tempo.
- **L4, IsNew no desfazer:** "Desfazer adoção" decide se a ficha ainda não foi editada pela marca da ficha (`IsNew`/`CanUndoAdoption`); conferir se mudanças feitas por outras telas (fotos, ficha técnica, preço) contam como edição e cobrir os casos com teste.

## Perguntas [PO]
- Nenhuma nova. Depende da D-01 (aplicativo e usuários de teste).

## Change Log
| Data | Versão | Descrição | Autor |
|---|---|---|---|
| 12/12/2026 | 0.1 | História escrita a partir do plano do M6, no padrão da MKT-01z. | Claude |
| 12/12/2026 | 0.2 | Revisão adversarial do M6 (09 §7): medição da conferência sem duplicar (R-05); carga com duas empresas na fila (R-08); piloto com um anúncio antes do lote e volta atrás sem efeito financeiro (R-04); respostas gravadas saneadas. | Claude |
| 17/12/2026 | 0.3 | Pendências da revisão de segurança da MKT-06h2 (B6, B8, B9, B10 e as confirmações de M2 e M4). | Claude |
| 17/12/2026 | 0.4 | Pendências da revisão de segurança da MKT-06i (L1, L2 e L4). | Claude |
