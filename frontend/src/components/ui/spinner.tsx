import { LoaderCircle } from 'lucide-react'

import { cn } from '@/lib/utils'

export function Spinner({ label = 'Carregando', className }: { label?: string; className?: string }) {
  return (
    <span role="status" className={cn('block size-6 text-primary', className)}>
      <LoaderCircle className="size-full animate-spin" aria-hidden />
      <span className="sr-only">{label}</span>
    </span>
  )
}
