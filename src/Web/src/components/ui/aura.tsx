import { useEffect, useRef } from 'react'
import { cn } from '@/lib/utils'

const VERTEX = 'attribute vec2 p;void main(){gl_Position=vec4(p,0.,1.);}'
// Névoa em camadas (fbm) nas quatro cores do tema; `k` é a intensidade e `dim` escurece as bordas (só no tema escuro).
const FRAGMENT = `precision mediump float;uniform vec2 r;uniform float t;uniform float k;uniform float dim;uniform vec3 a;uniform vec3 e;uniform vec3 b;uniform vec3 d;
float h(vec2 p){return fract(sin(dot(p,vec2(127.1,311.7)))*43758.5453);}
float n(vec2 p){vec2 i=floor(p),f=fract(p);f=f*f*(3.-2.*f);return mix(mix(h(i),h(i+vec2(1,0)),f.x),mix(h(i+vec2(0,1)),h(i+vec2(1,1)),f.x),f.y);}
float fbm(vec2 p){float w=.5,s=0.;for(int i=0;i<4;i++){s+=w*n(p);p=p*2.03+vec2(1.7,9.2);w*=.5;}return s;}
void main(){vec2 uv=gl_FragCoord.xy/r.xy;vec2 p=uv*vec2(r.x/r.y,1.)*1.6;
vec2 q=vec2(fbm(p+t*.05),fbm(p+vec2(5.2,1.3)-t*.04));float f=fbm(p+2.2*q+vec2(t*.03,0.));
vec3 col=mix(a,e,smoothstep(.15,.55,f));col=mix(col,b,smoothstep(.45,.8,f)*.9);col=mix(col,d,smoothstep(.72,.98,f+q.x*.25)*.75);
float v=smoothstep(1.25,.25,length(uv-vec2(.32,.7)));col*=mix(1.,.45+.75*v,dim);col=mix(a,col,k);gl_FragColor=vec4(col,1.);}`

const TOKENS = ['--aura-1', '--aura-2', '--aura-3', '--aura-4'] as const
const UNIFORMS = ['a', 'e', 'b', 'd'] as const

/** Lê uma cor de token ("#rrggbb") como três números de 0 a 1 para o shader; as cores ficam só em tokens.css. */
function tokenRgb(value: string): [number, number, number] {
  const hex = value.trim().replace('#', '')
  if (hex.length !== 6) return [0, 0, 0]
  return [0, 2, 4].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255) as [number, number, number]
}

/**
 * Fundo vivo dos destaques (painel do proprietário, entrada e TV): névoa animada em WebGL nas cores do tema. É decoração
 * (aria-hidden) e nunca atrapalha o uso: sem WebGL fica o degradê do CSS; com "reduzir movimento" desenha um quadro parado; em
 * aba oculta ou fora da tela, para; desenha em baixa resolução (a névoa é ampliada pelo navegador), a no máximo 30 quadros por segundo (10 na TV, que fica ligada o dia todo), e se a máquina não der conta
 * (quadros lentos em sequência) congela no quadro atual.
 */
export function Aura({ intensity = 1, fps = 30, className }: { intensity?: number; fps?: number; className?: string }) {
  const ref = useRef<HTMLCanvasElement>(null)
  useEffect(() => {
    const canvas = ref.current
    if (!canvas) return
    let gl: WebGLRenderingContext | null = null
    try {
      gl = canvas.getContext('webgl', { antialias: false, alpha: false, powerPreference: 'low-power' })
    } catch {
      gl = null
    }
    if (!gl) return
    const ctx = gl
    const shader = (type: number, source: string) => {
      const s = ctx.createShader(type)!
      ctx.shaderSource(s, source)
      ctx.compileShader(s)
      return s
    }
    const program = ctx.createProgram()!
    ctx.attachShader(program, shader(ctx.VERTEX_SHADER, VERTEX))
    ctx.attachShader(program, shader(ctx.FRAGMENT_SHADER, FRAGMENT))
    ctx.linkProgram(program)
    if (!ctx.getProgramParameter(program, ctx.LINK_STATUS)) return
    ctx.useProgram(program)
    ctx.bindBuffer(ctx.ARRAY_BUFFER, ctx.createBuffer())
    ctx.bufferData(ctx.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), ctx.STATIC_DRAW)
    const position = ctx.getAttribLocation(program, 'p')
    ctx.enableVertexAttribArray(position)
    ctx.vertexAttribPointer(position, 2, ctx.FLOAT, false, 0, 0)
    const uniform = (name: string) => ctx.getUniformLocation(program, name)
    const size = uniform('r'), time = uniform('t'), dim = uniform('dim')
    ctx.uniform1f(uniform('k'), intensity)

    const paint = () => {
      const style = getComputedStyle(canvas)
      TOKENS.forEach((token, i) => ctx.uniform3fv(uniform(UNIFORMS[i]), tokenRgb(style.getPropertyValue(token))))
      ctx.uniform1f(dim, Number(style.getPropertyValue('--aura-dim')) || 0)
    }
    paint()

    const motion = window.matchMedia('(prefers-reduced-motion: reduce)')
    const interval = 1000 / fps
    let still = motion.matches, visible = true, frame = 0, timer = 0, last = 0, slow = 0
    const started = performance.now()
    const fit = () => {
      // A névoa não tem detalhe fino: desenha com no máximo 480 px de largura e o navegador amplia suave. Custa pouco em qualquer máquina.
      const scale = Math.min(0.5, 480 / Math.max(canvas.clientWidth, 1))
      const w = Math.max(1, Math.floor(canvas.clientWidth * scale)), h = Math.max(1, Math.min(900, Math.floor(canvas.clientHeight * scale)))
      if (canvas.width !== w || canvas.height !== h) {
        canvas.width = w
        canvas.height = h
        ctx.viewport(0, 0, w, h)
      }
    }
    const draw = (now: number) => {
      fit()
      ctx.uniform2f(size, canvas.width, canvas.height)
      ctx.uniform1f(time, still ? 12 : 12 + (now - started) / 1000)
      ctx.drawArrays(ctx.TRIANGLES, 0, 3)
    }
    // Um quadro a cada `interval` ms: o temporizador espera e o requestAnimationFrame desenha (em aba oculta ele nem dispara).
    const loop = (now: number) => {
      frame = 0
      if (still || !visible || document.hidden) return
      // Máquina fraca: 20 quadros seguidos com mais de 80 ms de atraso e o fundo fica parado.
      slow = last && now - last > interval + 80 ? slow + 1 : 0
      if (slow > 20) still = true
      last = now
      draw(now)
      wake()
    }
    const wake = () => {
      if (timer || frame || still || !visible || document.hidden) return
      timer = window.setTimeout(() => {
        timer = 0
        frame = requestAnimationFrame(loop)
      }, interval)
    }
    const rest = () => {
      last = 0
      wake()
    }
    const redraw = () => {
      paint()
      requestAnimationFrame(draw)
    }
    requestAnimationFrame(draw)
    wake()

    const observer = 'IntersectionObserver' in window ? new IntersectionObserver((entries) => { visible = entries[0].isIntersecting; rest() }) : null
    observer?.observe(canvas)
    const theme = new MutationObserver(redraw)
    theme.observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme', 'class'] })
    const scheme = window.matchMedia('(prefers-color-scheme: dark)')
    const onMotion = () => { still = motion.matches; redraw(); wake() }
    scheme.addEventListener('change', redraw)
    motion.addEventListener('change', onMotion)
    document.addEventListener('visibilitychange', rest)
    window.addEventListener('resize', redraw)
    return () => {
      cancelAnimationFrame(frame)
      window.clearTimeout(timer)
      observer?.disconnect()
      theme.disconnect()
      scheme.removeEventListener('change', redraw)
      motion.removeEventListener('change', onMotion)
      document.removeEventListener('visibilitychange', rest)
      window.removeEventListener('resize', redraw)
    }
  }, [intensity, fps])
  return <canvas ref={ref} aria-hidden="true" className={cn('aura-canvas pointer-events-none block h-full w-full', className)} />
}
