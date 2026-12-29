import type { ComponentProps } from 'react'

import { cn } from '@/lib/utils'

/** Reserva o espaço do conteúdo enquanto carrega. Quem anuncia o carregamento é o contêiner (`role="status"`). */
export function Skeleton({ className, ...props }: ComponentProps<'div'>) {
  return <div aria-hidden className={cn('animate-pulse rounded-md bg-surface-hover', className)} {...props} />
}
