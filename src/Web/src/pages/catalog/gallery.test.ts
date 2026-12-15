import { describe, expect, it } from 'vitest'
import type { ProductPhotoView } from '@/api/generated/model'
import { fileError, makePrincipal, moveItem, photoAlt, photoChips, uploadPlan } from './gallery'

const photo = (over: Partial<ProductPhotoView> = {}): ProductPhotoView => ({
  id: 'p1', attachmentId: 'a1', position: 0, isPrincipal: false, fileName: 'frente.jpg', contentType: 'image/jpeg', width: 1200, height: 1200, pending: false,
  tooSmallForChannels: false, formatNotAcceptedByChannels: false, variantAttribute: null, variantValue: null, variantValueMissing: false, ...over,
})

describe('galeria de fotos do produto (CAT-10b)', () => {
  it('move uma casa pelo teclado e não sai da grade', () => {
    expect(moveItem(['a', 'b', 'c'], 1, -1)).toEqual(['b', 'a', 'c'])
    expect(moveItem(['a', 'b', 'c'], 1, 1)).toEqual(['a', 'c', 'b'])
    expect(moveItem(['a', 'b', 'c'], 0, -1)).toEqual(['a', 'b', 'c'])
    expect(moveItem(['a', 'b', 'c'], 2, 1)).toEqual(['a', 'b', 'c'])
  })

  it('tornar principal leva a foto para o começo e mantém a ordem das outras', () => {
    expect(makePrincipal(['a', 'b', 'c'], 'c')).toEqual(['c', 'a', 'b'])
  })

  it('o lote cabe na galeria e no limite da hora, ou avisa antes quantas ficam para depois (CA 2 e 13)', () => {
    expect(uploadPlan(5, 2, 20, 30)).toEqual({ send: 5, later: 0, warning: null })
    expect(uploadPlan(20, 0, 20, null).send).toBe(20)
    expect(uploadPlan(5, 17, 20, 30)).toEqual({ send: 3, later: 2, warning: 'Vão 3 de 5 fotos agora: a galeria aceita até 20 fotos. As outras 2 ficam para depois.' })
    expect(uploadPlan(20, 0, 20, 12)).toEqual({ send: 12, later: 8, warning: 'Vão 12 de 20 fotos agora: o limite de envios por hora foi alcançado. As outras 8 ficam para depois.' })
    expect(uploadPlan(2, 20, 20, 30).warning).toBe('A galeria aceita até 20 fotos. Exclua uma para enviar outra.')
    expect(uploadPlan(2, 0, 20, 0).send).toBe(0)
  })

  it('chips com texto para cada estado (CA 14)', () => {
    expect(photoChips(photo({ isPrincipal: true })).map((c) => c.text)).toEqual(['Principal'])
    expect(photoChips(photo({ pending: true, tooSmallForChannels: true, formatNotAcceptedByChannels: true })).map((c) => c.text)).toEqual([
      'Em verificação', 'Pequena para os canais (mínimo 500 px)', 'Formato não aceito por alguns canais: reenvie pela tela',
    ])
    expect(photoChips(photo({ variantAttribute: 'Cor', variantValue: 'Azul' }))).toEqual([{ tone: 'ok', text: 'Cor: Azul' }])
    expect(photoChips(photo({ variantAttribute: 'Cor', variantValue: 'Verde', variantValueMissing: true })).map((c) => c.text)).toContain('Valor não existe mais na grade')
  })

  it('erro por arquivo com o nome e o texto alternativo com a posição', () => {
    expect(fileError('praia.heic', 'Tipo não aceito.')).toBe('praia.heic: tipo não aceito.')
    expect(photoAlt('Caneca azul', 1, 7)).toBe('Caneca azul, foto 2 de 7')
  })
})
