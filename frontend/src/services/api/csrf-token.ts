/**
 * Guarda o token CSRF só em memória. O cookie que faz par com ele (`__Host-pfm-csrf`) é HttpOnly e fica por conta
 * do navegador. Requisições simultâneas compartilham a mesma busca.
 */
export function createCsrfTokenStore(fetchToken: () => Promise<string>) {
  let current: Promise<string> | null = null

  return {
    get(): Promise<string> {
      if (current) return current

      const pending = fetchToken()
      current = pending
      // Falha não fica guardada: a próxima requisição tenta de novo.
      pending.catch(() => {
        if (current === pending) current = null
      })
      return pending
    },

    /** O token é ligado ao usuário: precisa de outro sempre que a sessão muda (login, troca de senha, logout). */
    invalidate() {
      current = null
    },

    /** Descarta `rejected`, a menos que outra requisição já tenha trocado o token. */
    async invalidateIfCurrent(rejected: string) {
      const observed = current
      if (observed && (await observed.catch(() => null)) === rejected && current === observed) current = null
    },
  }
}
