import { describe, expect, it } from 'vitest'
import { applicationMismatch, balanceAfterText, dateReasonRequired, investmentAccountName, investmentSignal, looksLikeInvestment, principalFor, redemptionMismatch } from './reconciliation'

const line = (amount: number, description: string, kind = 'Pix') => ({ amount, description, kind })

describe('resgate de aplicação (BNK-05b)', () => {
  it('reconhece a entrada que parece aplicação pelo tipo Rendimento ou pela descrição', () => {
    expect(looksLikeInvestment(line(400.8, 'Cdb Credito Banco Inter S A', 'Yield'))).toBe(true)
    expect(looksLikeInvestment(line(7.85, 'RENDIMENTO', 'Yield'))).toBe(true)
    for (const d of ['CDB CREDITO', 'Resgate automático', 'RESG. APLICAÇÃO', 'Aplicação programada', 'Aplic automatica', 'LCI 2027', 'Lca Banco', 'Poupança', 'FUNDO DI', 'Fundos de renda fixa']) {
      expect(looksLikeInvestment(line(100, d, 'Other')), d).toBe(true)
    }
  })

  it('não avisa descrição comum, e não confunde palavras que só contêm as letras', () => {
    expect(investmentSignal(line(-100, 'Resgate CDB', 'Other'))).toBe('application')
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

  it('saída que parece aplicação é application; entrada nunca, e saída nunca é resgate (BNK-05c)', () => {
    for (const d of ['APLICACAO CDB', 'Cdb Credito Banco Inter S A', 'LCI 2027', 'Lca Banco', 'Poupança', 'Aplicação automática', 'Aplic programada', 'FUNDO DI', 'Fundos de renda fixa']) {
      expect(investmentSignal(line(-1000, d, 'Other')), d).toBe('application')
    }
    for (const d of ['PIX XYZ Aplicações Industriais', 'PAGAMENTO FORNECEDOR', 'FUNDOSO LTDA', 'Fundo de Comércio Silva', 'ALCANCE MIDIA']) {
      expect(investmentSignal(line(-1000, d, 'Other')), d).toBeNull()
    }
    expect(investmentSignal(line(-1000, 'RENDIMENTO', 'Yield'))).toBeNull()
    expect(investmentSignal(line(1000, 'APLICACAO CDB', 'Other'))).toBe('redemption')
    expect(investmentSignal(line(0, 'APLICACAO CDB', 'Other'))).toBeNull()
  })

  it('o valor da aplicação precisa ser o da linha, como o servidor', () => {
    expect(applicationMismatch(-1000, 1000)).toBeNull()
    expect(applicationMismatch(-1000, 900)).toMatch(/precisa ser o valor da linha/)
    expect(applicationMismatch(-1000, 0)).toMatch(/maior que zero/)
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

  it('a dica do saldo da conta de aplicação mostra o que sobra, e só diz zero quando zera', () => {
    expect(balanceAfterText(502.65 - 400.8, 'deste resgate')).toMatch(/^a conta fica com R\$\s101,85 depois deste resgate$/)
    expect(balanceAfterText(400.8 - 400.8, 'deste resgate')).toBe('a conta fica em zero depois deste resgate')
    expect(balanceAfterText(-1, 'deste resgate')).toMatch(/negativa/)
  })

  it('o motivo da data só é exigido com data antiga ou período fechado', () => {
    expect(dateReasonRequired('2026-12-14', 3, null, '2026-12-15')).toBe(false)
    expect(dateReasonRequired('2026-12-12', 3, null, '2026-12-15')).toBe(false)
    expect(dateReasonRequired('2026-12-11', 3, null, '2026-12-15')).toBe(true)
    expect(dateReasonRequired('2026-12-14', 3, '2026-12-14', '2026-12-15')).toBe(true)
    expect(dateReasonRequired('2026-12-15', 3, '2026-12-14', '2026-12-15')).toBe(false)
  })
})
