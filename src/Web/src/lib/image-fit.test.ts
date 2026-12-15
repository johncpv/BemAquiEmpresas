import { describe, expect, it } from 'vitest'
import { contentBox, encodePlan, fitSize, fittedName, formatBytes, IMAGE_PRESETS } from './image-fit'

/** Imagem RGBA de teste: fundo da cor `bg` e um retângulo `fg` em [x0, x1) × [y0, y1). */
function image(w: number, h: number, bg: number[], fg: number[], x0: number, y0: number, x1: number, y1: number) {
  const data = new Uint8ClampedArray(w * h * 4)
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      const c = x >= x0 && x < x1 && y >= y0 && y < y1 ? fg : bg
      data.set(c, (y * w + x) * 4)
    }
  }
  return data
}

describe('ajuste de imagem (UX-01 CA 1)', () => {
  it('corta a margem branca em volta, com 2% de respiro', () => {
    const data = image(200, 100, [255, 255, 255, 255], [20, 40, 200, 255], 50, 30, 150, 70)
    expect(contentBox(data, 200, 100)).toEqual({ x: 46, y: 26, width: 108, height: 48 })
  })

  it('corta a margem transparente e ignora ruído quase igual ao fundo', () => {
    const data = image(100, 100, [0, 0, 0, 0], [0, 0, 0, 255], 10, 20, 30, 40)
    expect(contentBox(data, 100, 100)).toEqual({ x: 8, y: 18, width: 24, height: 24 })
    const noisy = image(100, 100, [250, 250, 250, 255], [245, 248, 250, 255], 0, 0, 100, 100)
    expect(contentBox(noisy, 100, 100)).toEqual({ x: 0, y: 0, width: 100, height: 100 })
  })

  it('reduz ao maior lado sem aumentar', () => {
    expect(fitSize(4000, 2000, 1024)).toEqual({ width: 1024, height: 512 })
    expect(fitSize(300, 120, 1024)).toEqual({ width: 300, height: 120 })
  })

  it('logo começa sem perda e cai para WebP; foto começa com perda', () => {
    expect(encodePlan('logo')[0]).toEqual({ type: 'image/png' })
    expect(encodePlan('logo').slice(1).every((s) => s.type === 'image/webp')).toBe(true)
    expect(encodePlan('photo').every((s) => s.quality !== undefined)).toBe(true)
    expect(IMAGE_PRESETS.logo).toEqual({ maxSide: 1024, maxBytes: 1024 * 1024, trim: true })
    expect(IMAGE_PRESETS.photo.trim).toBe(false)
  })

  it('foto de vitrine da galeria (CAT-10b CA 5): só JPEG, 0,85 e depois 0,7, até 2048 px e 5 MB; foto e logo não mudam', () => {
    expect(encodePlan('showcase')).toEqual([{ type: 'image/jpeg', quality: 0.85 }, { type: 'image/jpeg', quality: 0.7 }])
    expect(IMAGE_PRESETS.showcase).toEqual({ maxSide: 2048, maxBytes: 5 * 1024 * 1024, trim: false })
    expect(encodePlan('photo')[0]).toEqual({ type: 'image/webp', quality: 0.85 })
    expect(IMAGE_PRESETS.photo).toEqual({ maxSide: 2048, maxBytes: 5 * 1024 * 1024, trim: false })
    expect(fittedName('praia.png', 'image/jpeg')).toBe('praia.jpg')
  })

  it('nome do arquivo com a extensão do tipo gerado', () => {
    expect(fittedName('Logo ACME.SVG', 'image/png')).toBe('Logo ACME.png')
    expect(fittedName('foto.jpeg', 'image/webp')).toBe('foto.webp')
    expect(fittedName('<script>.png', 'image/jpeg')).toBe('script.jpg')
    expect(fittedName('.png', 'image/png')).toBe('imagem.png')
  })

  it('tamanho em KB e MB', () => {
    expect(formatBytes(1_887_437)).toBe('1,8 MB')
    expect(formatBytes(186_000)).toBe('182 KB')
  })
})
