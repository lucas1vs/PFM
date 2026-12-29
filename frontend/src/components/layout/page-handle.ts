import { useMatches } from 'react-router'

/** `handle` de cada rota: o que o cabeçalho mostra da página aberta. */
export interface PageHandle {
  title: string
  description?: string
}

/** Título e descrição da rota mais específica que tiver `handle`. */
export function useCurrentPage(): PageHandle {
  const handle = useMatches().findLast((match) => match.handle !== undefined)?.handle as PageHandle | undefined
  return handle ?? { title: '' }
}

/** Título da aba do navegador. */
export function pageTitle({ title }: PageHandle) {
  return title === '' ? 'PFM' : `${title} · PFM`
}
