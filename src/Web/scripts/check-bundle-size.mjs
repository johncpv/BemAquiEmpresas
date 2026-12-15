// PERF-01: depois do build, falha se o chunk principal (o script de entrada do index.html) passar de 3 MB, ou se algum asset passar do
// limite do precache do PWA (4 MiB em pwa.config.ts). Mantém as telas em chunks próprios (src/router-pages.ts) e as bibliotecas pesadas
// só onde são usadas. Uso: node scripts/check-bundle-size.mjs [pasta do build, padrão dist]
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'

export const MAIN_CHUNK_LIMIT = 3 * 1000 * 1000
export const PRECACHE_LIMIT = 4 * 1024 * 1024

const kb = (bytes) => `${(bytes / 1000).toLocaleString('pt-BR', { maximumFractionDigits: 0 })} kB`

export function checkBundle(dist, mainLimit = MAIN_CHUNK_LIMIT) {
  const errors = []
  const indexPath = join(dist, 'index.html')
  if (!existsSync(indexPath)) return [`falta index.html em ${dist}`]
  const html = readFileSync(indexPath, 'utf8')
  const entry = html.match(/<script[^>]+type="module"[^>]+src="([^"]+\.js)"/)?.[1]
  if (!entry) return ['index.html sem script de entrada']
  const entryPath = join(dist, entry.replace(/^\//, ''))
  if (!existsSync(entryPath)) return [`falta o chunk principal ${entry}`]
  const size = statSync(entryPath).size
  if (size > mainLimit) errors.push(`o chunk principal ${entry} tem ${kb(size)} e o limite é ${kb(mainLimit)}: carregue a tela nova sob demanda (src/router-pages.ts) e deixe as bibliotecas pesadas só nos chunks que as usam`)
  const assets = join(dist, 'assets')
  if (existsSync(assets)) {
    for (const name of readdirSync(assets)) {
      if (!name.endsWith('.js') && !name.endsWith('.css')) continue
      const s = statSync(join(assets, name)).size
      if (s > PRECACHE_LIMIT) errors.push(`assets/${name} tem ${kb(s)} e passa do limite do precache do PWA (4 MiB)`)
    }
  }
  return errors
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  const dist = process.argv[2] ?? 'dist'
  const errors = checkBundle(dist)
  if (errors.length) {
    console.error(errors.join('\n'))
    process.exit(1)
  }
  console.log(`Bundle: chunk principal dentro do limite de ${kb(MAIN_CHUNK_LIMIT)}.`)
}
