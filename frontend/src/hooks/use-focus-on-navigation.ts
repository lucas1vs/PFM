import { useEffect, useRef } from 'react'
import { useLocation } from 'react-router'

/** Ao trocar de página, leva o foco para o conteúdo, para o leitor de tela e o teclado continuarem dali. */
export function useFocusOnNavigation() {
  const { pathname } = useLocation()
  const mainRef = useRef<HTMLElement>(null)
  const previousPath = useRef(pathname)

  useEffect(() => {
    if (previousPath.current === pathname) return
    previousPath.current = pathname
    mainRef.current?.focus({ preventScroll: true })
  }, [pathname])

  return mainRef
}
