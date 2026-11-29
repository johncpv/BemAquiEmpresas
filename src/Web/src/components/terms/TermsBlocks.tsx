import type { TermsBlock } from '@/api/generated/model'

/**
 * Texto de termos já montado (COM-10a): títulos, cláusulas numeradas, listas e negrito desenhados como texto React. Nunca HTML
 * (sem dangerouslySetInnerHTML): o que vier no texto aparece como texto.
 */
export function TermsBlocks({ blocks, className }: { blocks: readonly TermsBlock[]; className?: string }) {
  return (
    <div className={['space-y-1.5 text-sm leading-relaxed', className].filter(Boolean).join(' ')}>
      {blocks.map((block, i) => {
        const spans = block.spans.map((s, j) => (s.bold ? <strong key={j} className="font-semibold">{s.text}</strong> : <span key={j}>{s.text}</span>))
        switch (block.kind) {
          case 'Title':
            return <p key={i} className="pt-1 text-base font-semibold">{spans}</p>
          case 'Clause':
            return <p key={i} className="pt-1 font-semibold"><span className="tabular-nums">{block.number}. </span>{spans}</p>
          case 'Bullet':
            return <p key={i} className="flex gap-2 pl-3"><span aria-hidden="true">•</span><span>{spans}</span></p>
          case 'Numbered':
            return <p key={i} className="flex gap-2 pl-3"><span className="tabular-nums">{block.number}.</span><span>{spans}</span></p>
          default:
            return <p key={i}>{spans}</p>
        }
      })}
    </div>
  )
}
