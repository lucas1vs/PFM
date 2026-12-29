import { useId, type ReactNode } from 'react'

interface DemoSectionProps {
  title: string
  description?: string
  children: ReactNode
}

export function DemoSection({ title, description, children }: DemoSectionProps) {
  const id = useId()

  return (
    <section aria-labelledby={id} className="flex flex-col gap-4">
      <div className="flex flex-col gap-1">
        <h2 id={id} className="text-lg font-semibold">
          {title}
        </h2>
        {description && <p className="max-w-3xl text-sm text-foreground-secondary">{description}</p>}
      </div>
      {children}
    </section>
  )
}
