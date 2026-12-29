import { cva, type VariantProps } from 'class-variance-authority'
import { CircleCheck, CircleX, Info, TriangleAlert } from 'lucide-react'
import type { ComponentProps } from 'react'

import { cn } from '@/lib/utils'

const alertVariants = cva('flex gap-3 rounded-lg border p-4 text-sm', {
  variants: {
    variant: {
      success: 'border-success/40 bg-success/10 [&>svg]:text-success',
      error: 'border-error/40 bg-error/10 [&>svg]:text-error',
      warning: 'border-warning/40 bg-warning/10 [&>svg]:text-warning',
      info: 'border-info/40 bg-info/10 [&>svg]:text-info',
    },
  },
})

const icons = { success: CircleCheck, error: CircleX, warning: TriangleAlert, info: Info }

type AlertVariant = NonNullable<VariantProps<typeof alertVariants>['variant']>

interface AlertProps extends Omit<ComponentProps<'div'>, 'title'> {
  variant: AlertVariant
  title: string
}

/** Erro interrompe o leitor de tela (`alert`); os outros esperam a vez (`status`). */
export function Alert({ variant, title, className, children, ...props }: AlertProps) {
  const Icon = icons[variant]

  return (
    <div
      role={variant === 'error' ? 'alert' : 'status'}
      className={cn(alertVariants({ variant }), className)}
      {...props}
    >
      <Icon className="size-5 shrink-0" aria-hidden />
      <div className="flex flex-col gap-1">
        <p className="font-medium text-foreground">{title}</p>
        {children && <div className="text-foreground-secondary">{children}</div>}
      </div>
    </div>
  )
}
