import { describe, expect, it } from 'vitest'
import { investmentAccountName, looksLikeInvestment, principalFor, redemptionMismatch } from './reconciliation'

const line = (amount: number, description: string, kind = 'Pix') => ({ amount, description, kind })

describe('resgate de aplicação (BNK-05b)', () => {
  it('reconhece a entrada que parece aplicação pelo tipo Rendimento ou pela descrição', () => {
    expect(looksLikeInvestment(line(400.8, 'Cdb Credito Banco Inter S A', 'Yield'))).toBe(true)
    expect(looksLikeInvestment(line(7.85, 'RENDIMENTO', 'Yield'))).toBe(true)
    for (const d of ['CDB CREDITO', 'Resgate automático', 'RESG. APLICAÇÃO', 'Aplicação programada', 'LCI 2027', 'Lca Banco', 'Poupança', 'FUNDO DI', 'Fundos de renda fixa']) {
      expect(looksLikeInvestment(line(100, d, 'Other')), d).toBe(true)
    }
  })

  it('não avisa saída nem descrição comum, e não confunde palavras que só contêm as letras', () => {
    expect(looksLikeInvestment(line(-472.37, 'Aplicação CDB', 'Other'))).toBe(false)
    for (const d of ['Pix Ttrs Servicos', 'PAGAMENTO FATURA', 'LOCACAO DE EQUIPAMENTO', 'ALCANCE MIDIA', 'FUNDOSO LTDA']) {
      expect(looksLikeInvestment(line(100, d)), d).toBe(false)
    }
  })

  it('a soma precisa bater com a linha, como o servidor', () => {
    expect(redemptionMismatch(400.8, 400, 0.8)).toBeNull()
    expect(redemptionMismatch(400.8, 400.8, 0)).toBeNull()
    expect(redemptionMismatch(400.8, 400, 1)).toMatch(/^O valor aplicado mais o rendimento \(R\$\s401,00\) precisa ser o valor da linha \(R\$\s400,80\)\.$/)
    expect(redemptionMismatch(0.8, 0, 0.8)).toMatch(/maior que zero/)
    expect(redemptionMismatch(10, 11, -1)).toMatch(/negativo/)
  })

  it('o valor aplicado acompanha o rendimento informado, e o nome da conta nova vem da conta', () => {
    expect(principalFor(400.8, 0.8)).toBe(400)
    expect(principalFor(101.85, 0)).toBe(101.85)
    expect(investmentAccountName(' Inter ')).toBe('Conta de aplicação Inter')
  })
})
