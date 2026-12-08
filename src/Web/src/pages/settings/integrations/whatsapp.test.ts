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
  it('diz o que mudou e se o Conecta ficou sabendo', () => {
    expect(optOutResultText({ optedOut: true, changed: true, conectaNotified: true })).toBe(
      'Marcado: pediu para sair. Os avisos que ainda não saíram foram cancelados. O Conecta foi avisado.',
    )
    expect(optOutResultText({ optedOut: true, changed: true, conectaNotified: false })).toContain('a marca vale só no ERP')
    expect(optOutResultText({ optedOut: false, changed: true, conectaNotified: true })).toContain('aceitar de novo no portal')
    expect(optOutResultText({ optedOut: true, changed: false, conectaNotified: false })).toBe('Esse telefone já estava marcado como fora dos avisos.')
    expect(optOutResultText({ optedOut: false, changed: false, conectaNotified: false })).toBe('Esse telefone não estava marcado como fora dos avisos.')
  })
})
