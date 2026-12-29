import { Menu } from 'lucide-react'
import type { ReactNode, Ref } from 'react'

import { Button } from '@/components/ui/button'

import type { PageHandle } from './page-handle'

interface HeaderProps {
  page: PageHandle
  onOpenMenu: () => void
  actionsRef: Ref<HTMLDivElement>
  userMenu?: ReactNode
}

export function Header({ page, onOpenMenu, actionsRef, userMenu }: HeaderProps) {
  return (
    <header className="sticky top-0 z-10 flex h-header shrink-0 items-center gap-3 border-b bg-background px-4 md:px-6 lg:px-8">
      <Button variant="ghost" size="icon" className="-ml-2 lg:hidden" aria-label="Abrir menu" onClick={onOpenMenu}>
        <Menu aria-hidden />
      </Button>
      <div className="min-w-0 flex-1">
        <h1 className="truncate text-base font-semibold sm:text-lg">{page.title}</h1>
        {page.description && (
          <p className="hidden truncate text-sm text-foreground-secondary sm:block">{page.description}</p>
        )}
      </div>
      <div ref={actionsRef} className="flex items-center gap-2" />
      {userMenu}
    </header>
  )
}
