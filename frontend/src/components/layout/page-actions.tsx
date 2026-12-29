import { createContext, use, type ReactNode } from 'react'
import { createPortal } from 'react-dom'

/** Elemento do cabeçalho que recebe as ações da página; `null` até o cabeçalho ser montado. */
export const PageActionsSlot = createContext<HTMLElement | null>(null)

/** Mostra as ações da página (ex.: "Novo lançamento") no cabeçalho, sem que ele conheça as páginas. */
export function PageActions({ children }: { children: ReactNode }) {
  const slot = use(PageActionsSlot)
  return slot && createPortal(children, slot)
}
