import { z } from 'zod'

// O Zod compila os schemas com `new Function`, que a CSP de produção bloqueia (script-src sem 'unsafe-eval').
// Vale só para o que é validado depois: é o primeiro import do main.tsx e de quem valida já ao ser carregado (env.ts).
z.config({ jitless: true })
