/**
 * Ajuste de imagem no navegador (UX-01 CA 1 e 2): lê PNG, JPG, WebP ou SVG, corta a margem vazia (logo), reduz ao maior lado do uso e comprime até
 * caber no limite do servidor. Nunca recusa por tamanho: se não couber, comprime mais e, por fim, reduz o lado. O SVG vira raster aqui (a interface
 * nunca envia SVG). As funções puras (caixa de conteúdo, tamanho alvo, plano de compressão) são testadas sem canvas.
 */

/** `showcase` (CAT-10b): foto de vitrine da galeria do produto, sempre JPEG (os canais aceitam JPG e PNG), com fundo branco onde era transparente. */
export type ImagePreset = 'logo' | 'photo' | 'showcase'

export interface PresetRules {
  maxSide: number
  maxBytes: number
  trim: boolean
}

export const IMAGE_PRESETS: Record<ImagePreset, PresetRules> = {
  logo: { maxSide: 1024, maxBytes: 1024 * 1024, trim: true },
  photo: { maxSide: 2048, maxBytes: 5 * 1024 * 1024, trim: false },
  showcase: { maxSide: 2048, maxBytes: 5 * 1024 * 1024, trim: false },
}

export const ACCEPTED_IMAGES = '.png,.jpg,.jpeg,.webp,.svg,image/png,image/jpeg,image/webp,image/svg+xml'

export const UNREADABLE_IMAGE = 'Não foi possível ler esta imagem. Envie PNG, JPG, WebP ou SVG.'

export interface Box {
  x: number
  y: number
  width: number
  height: number
}

/**
 * Caixa do conteúdo: tudo o que não é "vazio" em volta. Vazio = quase transparente (alfa < 16) ou, com o canto opaco, cor a menos de `tolerance` do
 * pixel do canto superior esquerdo. Respiro de 2% do maior lado. Imagem toda vazia: a caixa inteira.
 */
export function contentBox(data: Uint8ClampedArray, width: number, height: number, tolerance = 24): Box {
  const [r0, g0, b0, a0] = [data[0], data[1], data[2], data[3]]
  const opaqueCorner = a0 >= 240
  const empty = (i: number) => {
    const a = data[i + 3]
    if (a < 16) return true
    if (!opaqueCorner || a < 240) return false
    return Math.abs(data[i] - r0) + Math.abs(data[i + 1] - g0) + Math.abs(data[i + 2] - b0) < tolerance
  }
  let top = height, left = width, right = -1, bottom = -1
  for (let y = 0; y < height; y++) {
    for (let x = 0; x < width; x++) {
      if (empty((y * width + x) * 4)) continue
      if (x < left) left = x
      if (x > right) right = x
      if (y < top) top = y
      if (y > bottom) bottom = y
    }
  }
  if (right < 0) return { x: 0, y: 0, width, height }
  const pad = Math.round(Math.max(width, height) * 0.02)
  const x = Math.max(0, left - pad)
  const y = Math.max(0, top - pad)
  return { x, y, width: Math.min(width, right + pad + 1) - x, height: Math.min(height, bottom + pad + 1) - y }
}

/** Tamanho que cabe em `maxSide` no maior lado, sem aumentar a imagem. */
export function fitSize(width: number, height: number, maxSide: number): { width: number; height: number } {
  const scale = Math.min(1, maxSide / Math.max(width, height))
  return { width: Math.max(1, Math.round(width * scale)), height: Math.max(1, Math.round(height * scale)) }
}

export interface EncodeStep {
  type: 'image/png' | 'image/webp' | 'image/jpeg'
  quality?: number
}

/** Ordem das tentativas de compressão em cada tamanho: logo começa sem perda (PNG); foto, com perda; vitrine, só JPEG (0,85 e depois 0,7). */
export function encodePlan(preset: ImagePreset): EncodeStep[] {
  if (preset === 'showcase') return [{ type: 'image/jpeg', quality: 0.85 }, { type: 'image/jpeg', quality: 0.7 }]
  return preset === 'logo'
    ? [{ type: 'image/png' }, { type: 'image/webp', quality: 0.92 }, { type: 'image/webp', quality: 0.8 }, { type: 'image/webp', quality: 0.65 }, { type: 'image/webp', quality: 0.5 }]
    : [{ type: 'image/webp', quality: 0.85 }, { type: 'image/jpeg', quality: 0.85 }, { type: 'image/webp', quality: 0.7 }, { type: 'image/jpeg', quality: 0.7 }, { type: 'image/webp', quality: 0.55 }, { type: 'image/jpeg', quality: 0.55 }]
}

const EXTENSIONS: Record<EncodeStep['type'], string> = { 'image/png': 'png', 'image/webp': 'webp', 'image/jpeg': 'jpg' }

/** Nome do arquivo ajustado: o nome original (sem extensão) com a extensão do tipo gerado; o servidor confere extensão e conteúdo juntos. */
export function fittedName(original: string, type: EncodeStep['type']) {
  const base = (original.replace(/\.[^./\\]+$/, '') || 'imagem').replace(/[^\p{L}\p{N} _.-]/gu, '').trim() || 'imagem'
  return `${base}.${EXTENSIONS[type]}`
}

export interface FittedImage {
  file: File
  url: string
  width: number
  height: number
  originalBytes: number
  originalWidth: number
  originalHeight: number
}

function isSvg(file: File) {
  return file.type === 'image/svg+xml' || /\.svg$/i.test(file.name)
}

async function decode(file: File): Promise<{ source: CanvasImageSource; width: number; height: number; release: () => void }> {
  const url = URL.createObjectURL(file)
  try {
    const img = new Image()
    img.decoding = 'async'
    img.src = url
    await img.decode()
    // SVG sem largura/altura intrínsecas: desenha no tamanho máximo do uso.
    const width = img.naturalWidth || 1024
    const height = img.naturalHeight || 1024
    return { source: img, width, height, release: () => URL.revokeObjectURL(url) }
  } catch {
    URL.revokeObjectURL(url)
    throw new Error(UNREADABLE_IMAGE)
  }
}

function canvas(width: number, height: number) {
  const c = document.createElement('canvas')
  c.width = width
  c.height = height
  const ctx = c.getContext('2d')
  if (!ctx) throw new Error(UNREADABLE_IMAGE)
  return { c, ctx }
}

function toBlob(c: HTMLCanvasElement, step: EncodeStep) {
  return new Promise<Blob | null>((resolve) => c.toBlob(resolve, step.type, step.quality))
}

/** Lê, corta, reduz e comprime. Erro só quando o navegador não consegue ler a imagem. */
export async function fitImage(file: File, preset: ImagePreset): Promise<FittedImage> {
  const rules = IMAGE_PRESETS[preset]
  if (!/^image\//.test(file.type) && !/\.(png|jpe?g|webp|svg)$/i.test(file.name)) throw new Error(UNREADABLE_IMAGE)
  const image = await decode(file)
  try {
    // SVG: desenha já no maior lado do uso (vetor não perde qualidade); raster: no tamanho original, até 4096 px para o corte.
    const work = isSvg(file)
      ? scaleUp(image.width, image.height, rules.maxSide)
      : fitSize(image.width, image.height, Math.max(rules.maxSide, 4096))
    const base = canvas(work.width, work.height)
    base.ctx.drawImage(image.source, 0, 0, work.width, work.height)
    let box: Box = { x: 0, y: 0, width: work.width, height: work.height }
    if (rules.trim) box = contentBox(base.ctx.getImageData(0, 0, work.width, work.height).data, work.width, work.height)

    let side = rules.maxSide
    for (let round = 0; round < 12; round++) {
      const target = fitSize(box.width, box.height, side)
      const out = canvas(target.width, target.height)
      if (preset !== 'logo') {
        // Foto sem transparência: fundo branco, para o JPEG não ficar preto onde era transparente.
        out.ctx.fillStyle = 'white'
        out.ctx.fillRect(0, 0, target.width, target.height)
      }
      out.ctx.imageSmoothingQuality = 'high'
      out.ctx.drawImage(base.c, box.x, box.y, box.width, box.height, 0, 0, target.width, target.height)
      for (const step of encodePlan(preset)) {
        const blob = await toBlob(out.c, step)
        // Navegador que não gera WebP devolve PNG: só vale o tipo pedido.
        if (!blob || blob.type !== step.type || blob.size > rules.maxBytes) continue
        const fitted = new File([blob], fittedName(file.name, step.type), { type: step.type })
        return { file: fitted, url: URL.createObjectURL(fitted), width: target.width, height: target.height, originalBytes: file.size, originalWidth: image.width, originalHeight: image.height }
      }
      side = Math.max(64, Math.floor(Math.max(target.width, target.height) * 0.85))
    }
    throw new Error(UNREADABLE_IMAGE)
  } finally {
    image.release()
  }
}

/** SVG pequeno (ex.: 120 × 40) é desenhado no maior lado do uso, para o raster sair nítido. */
function scaleUp(width: number, height: number, maxSide: number) {
  const scale = maxSide / Math.max(width, height)
  return { width: Math.max(1, Math.round(width * scale)), height: Math.max(1, Math.round(height * scale)) }
}

/** "1,8 MB" / "182 KB". */
export function formatBytes(bytes: number) {
  if (bytes >= 1024 * 1024) return `${(bytes / 1024 / 1024).toLocaleString('pt-BR', { maximumFractionDigits: 1 })} MB`
  return `${Math.max(1, Math.round(bytes / 1024)).toLocaleString('pt-BR')} KB`
}
