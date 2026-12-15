# PERF-01 — Reduzir o chunk principal do front

| Campo | Valor |
|---|---|
| ID | PERF-01 |
| Título | Carregar sob demanda todas as telas do backoffice e as bibliotecas pesadas, para o chunk principal sair de cerca de 4,15 MB para menos de 0,5 MB, e travar o tamanho no build do CI |
| Tamanho | M |
| Status | Done |
| Origem | Pedido do PO de 15/12/2026: a BNK-05b passou do limite do precache (4 MiB) por 2 KB e foi resolvida só com a conciliação sob demanda |
| Dependências | nenhuma |

## User story
Como **time de produto**, quero **o chunk principal do front folgado dentro do limite do precache do PWA**, para **novas telas não quebrarem o PWA do operador e o primeiro carregamento do backoffice ficar mais rápido**.

## Critérios de aceite
1. Chunk principal (`assets/index-*.js`) abaixo de 2,5 MB, sem subir `maximumFileSizeToCacheInBytes` (4 MiB) em `pwa.config.ts`.
2. Todas as telas do backoffice (`@/pages/**`, `@/platform/**`) carregam sob demanda, um chunk por tela, declaradas em `src/router-pages.ts` (`lazy` + `Suspense` com `RouteLoading`, o estado de carregando padrão em `components/ui/states.tsx`). Ficam estáticos só o shell, o login e fluxos públicos, a Início, o `ModuleGate` e os layouts dedicados.
3. Recharts e dnd-kit sem grupo fixo no `manualChunks`: ficam nos chunks das telas que os usam e o `index.html` não os pré-carrega.
4. Sem aviso `INEFFECTIVE_DYNAMIC_IMPORT`: o `StockSendCard` saiu de `ChannelHeldPage` para arquivo próprio.
5. PWA do operador (/fab) e PDV offline intactos: o precache do /fab (`assets/*.{js,css}`) continua pegando todos os chunks, inclusive os das telas; o build do /pdv é separado e não foi alterado; `check-pwa-build.mjs` continua passando.
6. `scripts/check-bundle-size.mjs` roda no `pnpm build` (e portanto no CI) e falha se o chunk principal passar de 3 MB ou se algum asset passar de 4 MiB; coberto por `check-bundle-size.test.ts`.
7. Nenhum texto de tela muda, então a ajuda não muda.

## Antes e depois

| Medida | Antes | Depois |
|---|---|---|
| Chunk principal `index-*.js` | 4.147 kB (gzip 1.036 kB) | 451 kB (gzip 135 kB) |
| Maior chunk de biblioteca | `vendor-charts` 403 kB, pré-carregado em toda abertura | `CartesianChart` 341 kB, só nas telas com gráfico |
| Chunks JS no build | 91 | 560 |
| Limite do precache (4 MiB) | 98% usado pelo principal | maior arquivo 632 kB (cliente da API gerado) |
| Guarda no CI | nenhuma | falha acima de 3 MB |

## Notas
- O precache do /fab baixa todos os chunks na instalação (total parecido com o de antes, em mais arquivos); a navegação sem rede continua coberta.
- Fora do escopo: dividir o cliente da API gerado (`bemaqui-*.js`, 632 kB, compartilhado por todas as telas) e carregar sob demanda a Início e o shell.
- O `tsc -b` precisa de mais memória que o padrão do Node localmente (`NODE_OPTIONS=--max-old-space-size=8192`).

## Deploy com a aba aberta (chunk de hash antigo)
- Com uma tela por chunk, quem está com a aba aberta durante um deploy pede um chunk que o container novo não tem mais (404, "Failed to fetch dynamically imported module").
- `src/lib/chunk-reload.ts`: o listener `vite:preloadError` (registrado no `main.tsx`) e o `lazyPage` (usado em `router-pages.ts`) recarregam a página uma única vez, com marca de tempo em `sessionStorage` (`bq:chunk-reload`); a marca vale 10 s e é limpa depois de 10 s sem erro. Na segunda falha o erro sobe para o `RouteError` (`defaultErrorComponent` do router): "O sistema foi atualizado." / "Recarregue a página para continuar." com o botão "Recarregar".
- Service worker do /fab: `skipWaiting`, `clientsClaim` e `cleanupOutdatedCaches` já estão ligados e não há cache em tempo de execução. Uma aba do /fab continua com o precache da versão antiga (index.html e chunks juntos, sem descompasso) até o novo service worker assumir; quando assume, apaga o precache antigo, e um chunk antigo que falte cai na recarga única, que já pega o index.html novo. O /pdv tem service worker próprio e não entra nisso.
