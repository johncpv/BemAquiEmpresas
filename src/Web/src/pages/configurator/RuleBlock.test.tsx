import { fireEvent, render, screen } from '@testing-library/react'
import { useState } from 'react'
import { describe, expect, it } from 'vitest'
import type { RuleKindDescription } from '@/api/generated/model'
import { RuleBlock } from './RuleBlock'
import { RuleProvider } from './rule-context'
import type { RuleValue } from './rule-value'

const ctx = { scope: [], tables: [], searchItems: async () => [], itemLabel: () => undefined, create: async () => null, readOnly: false }
const kinds: RuleKindDescription[] = [
  { kind: 'Always', name: 'Sempre', explanation: 'Vale sempre.', example: 'sempre', fields: [], sites: [] },
  { kind: 'Simple', name: 'Conta simples', explanation: 'Uma conta.', example: '1 + 1', fields: [], sites: [] },
  { kind: 'Free', name: 'Fórmula livre', explanation: 'Texto livre.', example: 'a + b', fields: [{ name: 'formula', label: 'Fórmula', type: 'Formula', required: true }], sites: [] },
] as unknown as RuleKindDescription[]

function Harness({ initial, formula }: { initial: RuleValue; formula: string }) {
  const [value, setValue] = useState(initial)
  return <RuleProvider value={ctx}><RuleBlock title="Quanto" site="calculation" kinds={kinds} value={value} onChange={setValue} errors={{}} currentFormula={formula} /></RuleProvider>
}

describe('trocar para fórmula livre (CFG-02d CA 4)', () => {
  it('oferece voltar à regra pronta enquanto o texto gerado não foi alterado', () => {
    render(<Harness initial={{ ruleKind: 'Simple', ruleKindVersion: null, ruleParams: {} } as RuleValue} formula="1" />)
    fireEvent.click(screen.getByRole('button', { name: 'Trocar para fórmula livre' }))
    fireEvent.click(screen.getByRole('button', { name: 'Voltar para a regra pronta' }))
    expect((screen.getByRole('combobox', { name: /Tipo de regra/ }) as HTMLSelectElement).value).toBe('Simple')
  })
})
