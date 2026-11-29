// Tema antes da primeira pintura, sem flash (FND-09a CA 8). Mesma chave de src/theme/theme.ts.
// Arquivo próprio (e não script inline) porque a CSP só permite script-src 'self'.
try { var t = localStorage.getItem("bq-theme"); if (t === "light" || t === "dark") document.documentElement.setAttribute("data-theme", t) } catch (e) {}
