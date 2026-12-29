import { cva, type VariantProps } from 'class-variance-authority'
import { LoaderCircle } from 'lucide-react'
import { Slot } from 'radix-ui'
import type { ComponentProps } from 'react'

import { cn } from '@/lib/utils'

const buttonVariants = cva(
  "inline-flex shrink-0 items-center justify-center gap-2 rounded-md text-sm font-medium whitespace-nowrap transition-colors disabled:pointer-events-none disabled:bg-surface-elevated disabled:text-foreground-disabled aria-disabled:pointer-events-none aria-busy:pointer-events-none [&_svg]:shrink-0 [&_svg:not([class*='size-'])]:size-5",
  {
    variants: {
      variant: {
        primary: 'bg-primary-solid text-primary-foreground hover:bg-primary-solid-hover',
        secondary: 'border bg-surface-elevated text-foreground hover:bg-surface-hover',
        outline: 'border border-border-control text-foreground hover:bg-surface-hover',
        ghost: 'text-foreground-secondary hover:bg-surface-hover hover:text-foreground disabled:bg-transparent',
        destructive: 'border border-error text-error hover:bg-error/10',
        link: 'text-primary-hover underline-offset-4 hover:underline disabled:bg-transparent',
      },
      size: {
        default: 'h-control px-5',
        sm: 'h-control-sm px-4',
        icon: 'size-control',
      },
    },
    defaultVariants: { variant: 'primary', size: 'default' },
  },
)

interface ButtonProps extends ComponentProps<'button'>, VariantProps<typeof buttonVariants> {
  /** Aplica o visual ao elemento filho (ex.: um `<Link>`). Não combina com `loading`. */
  asChild?: boolean
  /** Mostra o indicador e ignora cliques, sem perder o foco nem mudar o texto lido. */
  loading?: boolean
}

export function Button({
  className,
  variant,
  size,
  asChild = false,
  loading = false,
  type = 'button',
  onClick,
  children,
  ...props
}: ButtonProps) {
  const classes = cn(buttonVariants({ variant, size }), className)

  if (asChild) {
    return (
      <Slot.Root className={classes} onClick={onClick} {...props}>
        {children}
      </Slot.Root>
    )
  }

  return (
    <button
      // Em carregamento o botão não envia o formulário de novo, nem com Enter.
      type={loading ? 'button' : type}
      className={classes}
      aria-busy={loading || undefined}
      aria-disabled={loading || undefined}
      onClick={loading ? undefined : onClick}
      {...props}
    >
      {loading && <LoaderCircle className="animate-spin" aria-hidden />}
      {children}
    </button>
  )
}
