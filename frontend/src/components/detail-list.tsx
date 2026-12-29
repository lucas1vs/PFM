import type { ReactNode } from 'react'

/** Pares de nome e valor de uma página de detalhes. */
export function DetailList({ children }: { children: ReactNode }) {
  return <dl className="grid gap-5 sm:grid-cols-2">{children}</dl>
}

export function Detail({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="flex min-w-0 flex-col gap-1">
      <dt className="text-sm text-foreground-secondary">{label}</dt>
      <dd className="wrap-anywhere">{children}</dd>
    </div>
  )
}
