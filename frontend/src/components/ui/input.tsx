import type { ComponentProps } from 'react'

import { cn } from '@/lib/utils'

export function Input({ className, type = 'text', ...props }: ComponentProps<'input'>) {
  return (
    <input
      type={type}
      className={cn(
        'h-control w-full min-w-0 rounded-md border border-border-control bg-background px-3 text-base text-foreground transition-colors placeholder:text-foreground-muted disabled:cursor-not-allowed disabled:border-border disabled:text-foreground-disabled aria-invalid:border-error',
        className,
      )}
      {...props}
    />
  )
}
