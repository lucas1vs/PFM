import { Logo } from '@/components/layout/logo'
import { pageTitle, useCurrentPage } from '@/components/layout/page-handle'
import { PageOutlet } from '@/components/layout/page-outlet'
import { Card } from '@/components/ui/card'
import { useFocusOnNavigation } from '@/hooks/use-focus-on-navigation'

/** Moldura das telas de quem ainda não entrou: um cartão no centro, com o título e a descrição da rota. */
export function AuthLayout() {
  const page = useCurrentPage()
  const mainRef = useFocusOnNavigation()

  return (
    <main
      ref={mainRef}
      tabIndex={-1}
      className="mx-auto flex min-h-dvh w-full max-w-md flex-col justify-center gap-6 px-4 py-8 outline-none"
    >
      <title>{pageTitle(page)}</title>
      <div className="flex justify-center">
        <Logo />
      </div>
      <Card className="gap-6">
        <div className="flex flex-col gap-1">
          <h1 className="text-lg font-semibold">{page.title}</h1>
          {page.description && <p className="text-sm text-foreground-secondary">{page.description}</p>}
        </div>
        <PageOutlet />
      </Card>
    </main>
  )
}
