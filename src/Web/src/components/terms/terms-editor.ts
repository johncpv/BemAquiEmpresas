/** Marcação dos termos (COM-10a): o que cada botão da barra faz no texto. O servidor é quem valida; aqui só se insere. */
export type TermsAction = 'title' | 'clause' | 'bold' | 'bullet' | 'numbered'

export interface TextEdit {
  text: string
  /** Cursor (início e fim da seleção) depois da edição. */
  start: number
  end: number
}

const LINE_PREFIX: Record<Exclude<TermsAction, 'bold'>, string> = { title: '# ', clause: '## ', bullet: '- ', numbered: '1. ' }

/** Aplica a marcação na seleção: negrito envolve com **; os demais trocam o começo da linha (tirando outra marcação de linha que houver). */
export function applyTermsAction(text: string, start: number, end: number, action: TermsAction): TextEdit {
  if (action === 'bold') {
    const selected = text.slice(start, end) || 'texto'
    const next = `${text.slice(0, start)}**${selected}**${text.slice(end)}`
    return { text: next, start: start + 2, end: start + 2 + selected.length }
  }
  const lineStart = text.lastIndexOf('\n', start - 1) + 1
  const lineEndIndex = text.indexOf('\n', end)
  const lineEnd = lineEndIndex === -1 ? text.length : lineEndIndex
  const prefix = LINE_PREFIX[action]
  const lines = text.slice(lineStart, lineEnd).split('\n').map((line, i) => {
    const bare = line.replace(/^(#{1,2} |- |\d{1,3}[.)] )/, '')
    return action === 'numbered' ? `${i + 1}. ${bare}` : prefix + bare
  })
  const block = lines.join('\n')
  const next = text.slice(0, lineStart) + block + text.slice(lineEnd)
  return { text: next, start: lineStart + block.length, end: lineStart + block.length }
}

/** Insere o campo automático no cursor (substitui a seleção). */
export function insertField(text: string, start: number, end: number, code: string): TextEdit {
  const token = `{${code}}`
  const next = text.slice(0, start) + token + text.slice(end)
  return { text: next, start: start + token.length, end: start + token.length }
}

export const TERMS_DICAS = {
  campos: 'Clique num campo para colocá-lo no texto. No documento, ele vira o dado real (nome do cliente, valor, marcos). Campo fora desta lista é recusado.',
  clausula: 'Cláusula vira um título numerado sozinho (1., 2., 3.). Se você apagar ou mover uma, a numeração se ajusta.',
  congelado: 'Na aprovação, o texto é montado com os dados daquele dia e não muda mais, mesmo que o modelo ou o cadastro do cliente mudem. Mudança só por aditivo.',
}
