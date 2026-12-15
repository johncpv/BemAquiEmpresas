import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { afterEach, describe, expect, it } from 'vitest'
// @ts-expect-error módulo .mjs sem tipos
import { checkBundle } from './check-bundle-size.mjs'

let dir = ''
afterEach(() => dir && rmSync(dir, { recursive: true, force: true }))

function build(mainBytes: number, extra: Record<string, number> = {}) {
  dir = mkdtempSync(join(tmpdir(), 'bq-bundle-'))
  mkdirSync(join(dir, 'assets'))
  writeFileSync(join(dir, 'index.html'), '<html><head><script type="module" crossorigin src="/assets/index-abc.js"></script></head></html>')
  writeFileSync(join(dir, 'assets', 'index-abc.js'), Buffer.alloc(mainBytes))
  for (const [name, bytes] of Object.entries(extra)) writeFileSync(join(dir, 'assets', name), Buffer.alloc(bytes))
  return dir
}

describe('tamanho do bundle (PERF-01)', () => {
  it('aceita o chunk principal dentro do limite', () => expect(checkBundle(build(500_000))).toEqual([]))
  it('falha quando o chunk principal passa de 3 MB', () => expect(checkBundle(build(3_100_000))).toHaveLength(1))
  it('falha quando um asset passa do limite do precache', () => expect(checkBundle(build(1000, { 'big-x.js': 4 * 1024 * 1024 + 1 }))).toHaveLength(1))
})
