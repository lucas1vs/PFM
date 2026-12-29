import { Check } from 'lucide-react'
import { Checkbox as CheckboxPrimitive } from 'radix-ui'
import type { ComponentProps } from 'react'

import { cn } from '@/lib/utils'

export function Checkbox({ className, ...props }: ComponentProps<typeof CheckboxPrimitive.Root>) {
  return (
    <CheckboxPrimitive.Root
      className={cn(
        'flex size-5 shrink-0 items-center justify-center rounded-sm border border-border-control bg-background text-primary-foreground transition-colors disabled:cursor-not-allowed disabled:border-border data-[state=checked]:border-primary-solid data-[state=checked]:bg-primary-solid disabled:data-[state=checked]:border-border disabled:data-[state=checked]:bg-surface-hover disabled:data-[state=checked]:text-foreground-disabled',
        className,
      )}
      {...props}
    >
      <CheckboxPrimitive.Indicator>
        <Check className="size-4" strokeWidth={3} aria-hidden />
      </CheckboxPrimitive.Indicator>
    </CheckboxPrimitive.Root>
  )
}
