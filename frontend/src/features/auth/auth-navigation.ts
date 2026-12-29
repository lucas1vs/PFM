import { useLocation } from 'react-router'
import { z } from 'zod'

/**
 * O que uma tela de autenticação passa para a seguinte. Vai no estado da navegação, e não na URL, para o e-mail não
 * aparecer no histórico. Senha e código nunca passam por aqui.
 */
const authStateSchema = z
  .object({
    /** Página pedida antes do login. "//outro.site" não passa: o navegador o leria como outro endereço. */
    from: z.string().regex(/^\/(?!\/)/),
    email: z.string(),
    /** Resultado da tela anterior. */
    notice: z.string(),
    /** A senha já foi aceita, e falta o código. */
    pendingLogin: z.boolean(),
  })
  .partial()
  .catch({})

export type AuthState = z.infer<typeof authStateSchema>

export function useAuthState(): AuthState {
  return authStateSchema.parse(useLocation().state ?? {})
}
