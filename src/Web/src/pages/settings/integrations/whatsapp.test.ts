import { describe, expect, it } from 'vitest'
import { channelState, costText, messageStatus, optOutResultText, templateName } from './whatsapp'

describe('WhatsApp pelo Conecta (ATD-06a CA 6)', () => {
  it('mostra o custo com o nome da empresa', () => {
    expect(costText('Konebras')).toBe('As mensagens são cobradas pela Meta na conta do WhatsApp que a Konebras usa no Conecta.')
  })

  it('chip da situação: ligado, pronto, sem conexão e falta autorizar', () => {
    expect(channelState({ enabled: true, ready: true, connection: 'active' })).toEqual({ tone: 'ok', text: 'Enviando pelo Conecta' })
    expect(channelState({ enabled: false, ready: true, connection: 'active' }).tone).toBe('info')
    expect(channelState({ enabled: false, ready: false, connection: 'none' }).text).toBe('Conecta não conectado')
    expect(channelState({ enabled: true, ready: false, connection: 'active' })).toEqual({ tone: 'warn', text: 'Falta autorizar o WhatsApp' })
    expect(channelState({ enabled: false, ready: false, connection: 'suspended' }).text).toBe('Conexão suspensa')
  })

  it('situação e modelo em português', () => {
    expect(messageStatus('Held')).toEqual({ text: 'Limite do dia', tone: 'warn' })
    expect(messageStatus('Failed').tone).toBe('crit')
    expect(messageStatus('Outro').text).toBe('Outro')
    expect(templateName('identity_code')).toBe('Código de verificação')
  })
})

describe('Quem pediu para sair (ATD-06a CA 11)', () => {
  it('mesma frase para o telefone novo e o repetido, e o que dizer do Conecta', () => {
    expect(optOutResultText({ optedOut: true, conecta: 'linked' })).toBe(
      'Marcado: esse telefone não recebe avisos pelo WhatsApp. Os que ainda não tinham saído foram cancelados. O Conecta fica sabendo.',
    )
    expect(optOutResultText({ optedOut: true, conecta: 'not_connected' })).toContain('a marca vale só no ERP')
    expect(optOutResultText({ optedOut: false, conecta: 'linked' })).toContain('aceitar de novo no portal')
    expect(optOutResultText({ optedOut: true, conecta: 'reauthorize' })).toContain('Autorize de novo o Conecta para ele receber estas marcas.')
    expect(optOutResultText({ optedOut: true, conecta: 'reauthorize' })).not.toContain('não está conectado')
  })
})
