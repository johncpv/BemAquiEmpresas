import type { ReactNode } from 'react'
import { useId } from 'react'
import { Area, CartesianGrid, ComposedChart, Line, ReferenceLine, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { ChartFrame, type ChartFrameState, type ChartLegendItem } from './chart-frame'

/**
 * Série do gráfico (FND-09e CA 11, FIN-07 CA 12): nunca só pela cor. Realizado em traço contínuo; projetado tracejado;
 * base tracejado fino; ajustado tracejado grosso com marcador. Cada série termina com o rótulo direto.
 */
export interface ChartSeries {
  key: string
  label: string
  kind?: 'actual' | 'projected' | 'base' | 'adjusted'
  /** Token da cor (1 a 6, --chart-n); sem ele, a ordem da série. */
  color?: number
}

interface ChartProps<T extends Record<string, unknown>> {
  /** Nome do gráfico, também a legenda da tabela equivalente. */
  title: string
  data: T[]
  xKey: keyof T & string
  series: ChartSeries[]
  /** Formata o valor (ex.: dinheiro) no eixo, na dica e na tabela. */
  format?: (value: number) => string
  height?: number
  /** Cabeçalho da primeira coluna da tabela (ex.: "Dia"). */
  xLabel?: string
  /** Marcas verticais no eixo x (ex.: "Hoje" e o dia de menor saldo), com o rótulo no topo. */
  references?: { x: string; label: string }[]
  /**
   * Marcas horizontais no eixo y (ex.: "Saldo zero", meta, capacidade). `extend`: o eixo sempre mostra a marca, mesmo com os valores
   * abaixo dela (PLN-04: "Capacidade (100%)"); `legend`: a marca também aparece na legenda.
   */
  yReferences?: { y: number; label: string; extend?: boolean; legend?: boolean }[]
  /** Rótulo direto do valor em cada ponto, no lugar do nome da série no último ponto (PLN-04: o percentual de cada semana). */
  valueLabels?: boolean
  /** Resumo textual acima do gráfico (FIN-07 CA 11). */
  summary?: ReactNode
  state?: ChartFrameState
  onRetry?: () => void
  emptyTitle?: string
  /** A tabela já aberta (no celular, REC-01f CA 8). */
  defaultTableOpen?: boolean
  /** Sem o título próprio (o bloco em volta já dá o nome ao gráfico). */
  bare?: boolean
}

/** Traço de cada tipo de série. */
const SERIES_STROKE: Record<NonNullable<ChartSeries['kind']>, { dash?: string; width: number; marker: boolean }> = {
  actual: { width: 2.5, marker: false },
  projected: { dash: '6 5', width: 2, marker: false },
  base: { dash: '5 5', width: 1.8, marker: false },
  adjusted: { width: 3, marker: false },
}

/** A série principal (realizado e ajustado) usa a cor de destaque; base e projetado, a tinta do texto, tracejada; as demais, as cores de série. */
const accent = (s: ChartSeries) => s.kind === 'adjusted' || s.kind === 'actual'
const color = (s: ChartSeries, i: number) => (accent(s) ? 'var(--glow)' : s.kind === 'base' || s.kind === 'projected' ? 'var(--foreground)' : `var(--chart-${s.color ?? (i % 6) + 1})`)

/**
 * Gráfico de linhas com Recharts (FND-09e CA 11) desenhado dentro do `ChartFrame` (FIN-07 CA 11): cores só dos tokens
 * --chart-1 a --chart-6, tipo de série pelo traço, rótulo direto no último ponto, referências em x e em y e a tabela
 * equivalente, acessível por teclado, ligada ao gráfico por aria-describedby.
 */
export function Chart<T extends Record<string, unknown>>({ title, data, xKey, series, format = (v) => v.toLocaleString('pt-BR'), height = 260, xLabel = 'Período', references = [], yReferences = [], valueLabels = false, summary, state = 'ready', onRetry, emptyTitle, defaultTableOpen, bare }: ChartProps<T>) {
  const lead = series.find(accent) ?? series[0]
  const gradientId = useId()
  const value = (v: unknown) => (typeof v === 'number' ? format(v) : '—')
  const last = Object.fromEntries(series.map((s) => [s.key, data.reduce((at, row, i) => (typeof row[s.key] === 'number' ? i : at), -1)]))
  // Rótulos diretos: os que terminam no mesmo ponto com valores próximos se afastam na vertical, para não encavalar.
  const numbers = data.flatMap((row) => series.map((s) => row[s.key]).filter((v): v is number => typeof v === 'number'))
  const span = numbers.length ? Math.max(...numbers) - Math.min(...numbers) || 1 : 1
  const ends = series.map((s) => ({ key: s.key, at: last[s.key], v: last[s.key] >= 0 ? (data[last[s.key]][s.key] as number) : 0 })).sort((a, b) => b.v - a.v)
  const labelDy: Record<string, number> = {}
  ends.forEach((e, i) => {
    const above = ends.slice(0, i).filter((o) => o.at === e.at && Math.abs(o.v - e.v) / span < 0.08)
    labelDy[e.key] = 4 + above.length * 15
  })
  const legend: ChartLegendItem[] = series.map((s, i): ChartLegendItem => {
    const stroke = SERIES_STROKE[s.kind ?? 'actual']
    return { key: s.key, label: s.label + (s.kind === 'projected' && !/projet/i.test(s.label) ? ' (projetado)' : ''), color: color(s, i), dash: stroke.dash, width: stroke.width, marker: stroke.marker }
  }).concat(yReferences.filter((r) => r.legend).map((r) => ({ key: `ref-${r.label}`, label: r.label, color: 'var(--muted-foreground)', width: 1.5 })))
  const table = { xLabel, columns: series.map((s) => ({ key: s.key, label: s.label })), rows: data.map((row) => ({ x: String(row[xKey]), values: Object.fromEntries(series.map((s) => [s.key, value(row[s.key])])) })) }
  return (
    <ChartFrame title={title} bare={bare} summary={summary} legend={legend} table={table} state={state === 'ready' && data.length === 0 ? 'empty' : state} onRetry={onRetry} emptyTitle={emptyTitle} height={height} defaultTableOpen={defaultTableOpen}>
      {() => (
        <ResponsiveContainer width="100%" height="100%">
          <ComposedChart data={data} margin={{ top: 12, right: 84, bottom: 0, left: 8 }}>
            <defs>
              <linearGradient id={gradientId} x1="0" y1="0" x2="0" y2="1">
                <stop offset="0%" stopColor={lead ? color(lead, series.indexOf(lead)) : 'var(--chart-1)'} stopOpacity={0.3} />
                <stop offset="100%" stopColor={lead ? color(lead, series.indexOf(lead)) : 'var(--chart-1)'} stopOpacity={0} />
              </linearGradient>
            </defs>
            <CartesianGrid stroke="var(--border)" vertical={false} />
            <XAxis dataKey={xKey as never} axisLine={false} tickLine={false} tickMargin={10} tick={{ fontSize: 12, fill: 'var(--muted-foreground)' }} />
            <YAxis axisLine={false} tickLine={false} tick={{ fontSize: 12, fill: 'var(--muted-foreground)' }} tickFormatter={(v: number) => format(v)} width={88} />
            <Tooltip formatter={(v) => value(v)} cursor={{ stroke: 'var(--input)', strokeWidth: 1 }} contentStyle={{ background: 'var(--popover)', border: '1px solid var(--border)', borderRadius: 12, boxShadow: 'var(--shadow-card)', color: 'var(--popover-foreground)' }} />
            {lead && !valueLabels ? <Area type="monotone" dataKey={lead.key} stroke="none" fill={`url(#${gradientId})`} isAnimationActive={false} legendType="none" tooltipType="none" activeDot={false} /> : null}
            {references.map((r) => <ReferenceLine key={r.label} x={r.x} stroke="var(--muted-foreground)" strokeDasharray="2 2" label={{ value: r.label, position: 'insideTopLeft', fill: 'var(--muted-foreground)', fontSize: 11 }} />)}
            {yReferences.map((r) => <ReferenceLine key={r.label} y={r.y} stroke="var(--muted-foreground)" ifOverflow={r.extend ? 'extendDomain' : undefined} label={{ value: r.label, position: 'insideBottomLeft', fill: 'var(--muted-foreground)', fontSize: 11 }} />)}
            {series.map((s, i) => {
              const stroke = SERIES_STROKE[s.kind ?? 'actual']
              return (
                <Line key={s.key} type="monotone" dataKey={s.key} name={s.label} stroke={color(s, i)} strokeWidth={stroke.width} strokeDasharray={stroke.dash} strokeLinecap="round" isAnimationActive={false} style={accent(s) ? { filter: 'drop-shadow(0 0 6px var(--glow))' } : undefined}
                  dot={valueLabels ? { r: 3.5, fill: color(s, i), stroke: 'var(--card)', strokeWidth: 2 } : (p: { cx?: number; cy?: number; index?: number }) => (accent(s) && p.index === last[s.key] ? <circle key={`${s.key}-fim`} className="recharts-dot recharts-line-dot" cx={p.cx} cy={p.cy} r={5} fill={color(s, i)} stroke="var(--card)" strokeWidth={3} /> : <g key={`${s.key}-p${p.index}`} />)}
                  activeDot={{ r: 5, stroke: 'var(--card)', strokeWidth: 2 }}
                  label={(p: { x?: number | string; y?: number | string; index?: number; value?: unknown }) =>
                    valueLabels ? <text key={`${s.key}-${p.index}`} x={Number(p.x)} y={Number(p.y)} dy={-8} textAnchor="middle" fontSize={11} fontWeight={600} fill="var(--foreground)" data-value-label={s.key}>{value(p.value)}</text>
                    : p.index === last[s.key] ? <text key={`${s.key}-rotulo`} x={Number(p.x) + (last[s.key] < data.length - 1 ? -8 : 8)} y={Number(p.y)} dy={last[s.key] < data.length - 1 ? -10 : labelDy[s.key]} textAnchor={last[s.key] < data.length - 1 ? 'end' : 'start'} fontSize={12} fontWeight={600} fill="var(--foreground)" data-series-label={s.key}>{s.label}</text> : <g key={`${s.key}-${p.index}`} />} />
              )
            })}
          </ComposedChart>
        </ResponsiveContainer>
      )}
    </ChartFrame>
  )
}
