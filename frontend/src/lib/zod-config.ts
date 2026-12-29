import { z } from 'zod'

// O Zod compila os schemas com `new Function`, que a CSP de produção bloqueia (script-src sem 'unsafe-eval').
// Precisa ser o primeiro import do main.tsx: vale só para o que é validado depois dele.
z.config({ jitless: true })
