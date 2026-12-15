import { describe, expect, it } from 'vitest'
import { investmentAccountName, investmentSignal, looksLikeInvestment, principalFor, redemptionMismatch } from './reconciliation'

const line = (amount: number, description: string, kind = 'Pix') => ({ amount, description, kind })

describe('resgate de aplicação (BNK-05b)', () => {
  it('reconhece a entrada que parece aplicação pelo tipo Rendimento ou pela descrição', () => {
    expect(looksLikeInvestment(line(400.8, 'Cdb Credito Banco Inter S A', 'Yield'))).toBe(true)
    expect(looksLikeInvestment(line(7.85, 'RENDIMENTO', 'Yield'))).toBe(true)
    for (const d of ['CDB CREDITO', 'Resgate automático', 'RESG. APLICAÇÃO', 'Aplicação programada', 'Aplic automatica', 'LCI 2027', 'Lca Banco', 'Poupança', 'FUNDO DI', 'Fundos de renda fixa']) {
      expect(looksLikeInvestment(line(100, d, 'Other')), d).toBe(true)
    }
  })

  it('não avisa saída nem descrição comum, e não confunde palavras que só contêm as letras', () => {
    expect(looksLikeInvestment(line(-472.37, 'Aplicação CDB', 'Other'))).toBe(false)
    for (const d of ['Pix Ttrs Servicos', 'PAGAMENTO FATURA', 'LOCACAO DE EQUIPAMENTO', 'ALCANCE MIDIA', 'FUNDOSO LTDA', 'PIX XYZ Aplicações Industriais', 'Fundo de Comércio Silva']) {
      expect(looksLikeInvestment(line(100, d)), d).toBe(false)
    }
  })

  it('só o tipo Rendimento, sem palavra de resgate, é rendimento; com a palavra, resgate', () => {
    expect(investmentSignal(line(7.85, 'RENDIMENTO', 'Yield'))).toBe('yield')
    expect(investmentSignal(line(400.8, 'Cdb Credito Banco Inter S A', 'Yield'))).toBe('redemption')
    expect(investmentSignal(line(10, 'APLICACAO', 'Yield'))).toBe('redemption')
    expect(investmentSignal(line(10, 'PIX XYZ APLICACOES', 'Pix'))).toBeNull()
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
