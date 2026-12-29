import { useEffect, useRef, useState } from 'react'
import { Outlet, ScrollRestoration, useLocation, useMatches } from 'react-router'

import { Sheet, SheetContent, SheetDescription, SheetTitle } from '@/components/ui/sheet'
import { useMediaQuery } from '@/hooks/use-media-query'

import { Header } from './header'
import { PageActionsSlot } from './page-actions'
import type { PageHandle } from './page-handle'
import { SidebarContent } from './sidebar-content'

/** Igual ao breakpoint `lg` do Tailwind: a partir dele a barra lateral é fixa. */
const DESKTOP_QUERY = '(min-width: 64rem)'

export function AppLayout({ showDesignSystem }: { showDesignSystem: boolean }) {
  const [menuOpen, setMenuOpen] = useState(false)
  const [actionsSlot, setActionsSlot] = useState<HTMLElement | null>(null)
  const isDesktop = useMediaQuery(DESKTOP_QUERY)
  const page = useCurrentPage()
  const mainRef = useFocusOnNavigation()

  return (
    <div className="flex min-h-dvh">
      <title>{page.title === '' ? 'PFM' : `${page.title} · PFM`}</title>
      <a
        href="#conteudo"
        className="fixed top-2 left-2 z-50 -translate-y-16 rounded-md bg-primary-solid px-4 py-2 text-sm font-medium text-primary-foreground focus:translate-y-0"
      >
        Pular para o conteúdo
      </a>

      {isDesktop ? (
        <aside className="sticky top-0 h-dvh w-sidebar shrink-0 border-r bg-surface">
          <SidebarContent showDesignSystem={showDesignSystem} />
        </aside>
      ) : (
        <Sheet open={menuOpen} onOpenChange={setMenuOpen}>
          <SheetContent>
            <SheetTitle className="sr-only">Menu</SheetTitle>
            <SheetDescription className="sr-only">Páginas do PFM</SheetDescription>
            <SidebarContent showDesignSystem={showDesignSystem} onNavigate={() => setMenuOpen(false)} />
          </SheetContent>
        </Sheet>
      )}

      <div className="flex min-w-0 flex-1 flex-col">
        <Header page={page} onOpenMenu={() => setMenuOpen(true)} actionsRef={setActionsSlot} />
        <main id="conteudo" ref={mainRef} tabIndex={-1} className="flex-1 p-4 outline-none md:p-6 lg:p-8">
          <div className="mx-auto w-full max-w-content">
            <PageActionsSlot value={actionsSlot}>
              <Outlet />
            </PageActionsSlot>
          </div>
        </main>
      </div>
      <ScrollRestoration />
    </div>
  )
}

/** Título e descrição da rota mais específica que tiver `handle`. */
function useCurrentPage(): PageHandle {
  const handle = useMatches().findLast((match) => match.handle !== undefined)?.handle as PageHandle | undefined
  return handle ?? { title: '' }
}

/** Ao trocar de página, leva o foco para o conteúdo, para o leitor de tela e o teclado continuarem dali. */
function useFocusOnNavigation() {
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
