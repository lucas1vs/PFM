import { CircleCheck, CircleX, Info, TriangleAlert } from 'lucide-react'
import { Toaster as Sonner } from 'sonner'

/** Avisos rápidos. Uso: `toast.success('Lançamento salvo.')`, com o `toast` do pacote `sonner`. */
export function Toaster() {
  return (
    <Sonner
      theme="dark"
      containerAriaLabel="Avisos"
      icons={{
        success: <CircleCheck className="size-5 text-success" aria-hidden />,
        error: <CircleX className="size-5 text-error" aria-hidden />,
        warning: <TriangleAlert className="size-5 text-warning" aria-hidden />,
        info: <Info className="size-5 text-info" aria-hidden />,
      }}
      toastOptions={{
        unstyled: true,
        classNames: {
          toast:
            'flex w-(--width) items-center gap-3 rounded-lg border bg-surface-elevated p-4 text-sm text-foreground shadow-overlay',
          title: 'font-medium',
          description: 'text-foreground-secondary!',
        },
      }}
    />
  )
}
