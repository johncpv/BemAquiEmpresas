import { fireEvent, render, screen, waitFor } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { OutgoingInvoiceView } from '@/api/generated/model'
import { OutsideActions } from './OutgoingInvoiceEvents'
import { EVENT_TEXTS } from './outgoing-invoices'

const api = vi.hoisted(() => ({ undoOutsideOutgoingInvoice: vi.fn(async () => ({ id: 'n1', status: 'Cancelled' })) }))
vi.mock('@/api/generated/bemaqui', () => api)

function invoice(canUndoOutside: boolean): OutgoingInvoiceView {
  return { id: 'n1', series: 1, number: 42, status: 'Authorized', issuedOutside: true, version: 7, actions: { canUndoOutside } } as unknown as OutgoingInvoiceView
}

describe('nota informada por fora (VND-02b-2, M3)', () => {
  it('sem aprovar no Fiscal, só o aviso; sem "Desfazer registro"', () => {
    render(<OutsideActions invoice={invoice(false)} onDone={vi.fn()} />)
    expect(screen.getByRole('note').textContent).toBe(EVENT_TEXTS.outside)
    expect(screen.queryByRole('button', { name: 'Desfazer registro' })).toBeNull()
  })

  it('"Desfazer registro" exige o motivo de 15 caracteres e manda a versão', async () => {
    const onDone = vi.fn(async () => undefined)
    render(<OutsideActions invoice={invoice(true)} onDone={onDone} />)
    fireEvent.click(screen.getByRole('button', { name: 'Desfazer registro' }))
    const confirm = () => screen.getAllByRole('button', { name: 'Desfazer registro' }).at(-1) as HTMLButtonElement
    fireEvent.change(screen.getByRole('textbox', { name: 'Motivo' }), { target: { value: 'curto' } })
    expect(confirm().disabled).toBe(true)
    fireEvent.change(screen.getByRole('textbox', { name: 'Motivo' }), { target: { value: 'Chave de outro pedido, registrada por engano' } })
    fireEvent.click(confirm())
    await waitFor(() => expect(api.undoOutsideOutgoingInvoice).toHaveBeenCalledWith('n1', { reason: 'Chave de outro pedido, registrada por engano', version: 7 }))
    expect(onDone).toHaveBeenCalled()
  })
})
