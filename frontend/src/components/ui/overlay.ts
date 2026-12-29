import { useRef } from 'react'

/** Fundo escurecido comum ao modal e à gaveta. */
export const overlayClass =
  'fixed inset-0 z-40 bg-overlay data-[state=closed]:animate-out data-[state=closed]:fade-out-0 data-[state=open]:animate-in data-[state=open]:fade-in-0'

/**
 * O Radix só devolve o foco a um `DialogTrigger`. Aqui o foco volta para o elemento que abriu, também quando a
 * abertura é por estado (`open`). Se algo já levou o foco para outro lugar (ex.: a troca de página), fica onde está.
 */
export function useRestoreFocus() {
  const opener = useRef<Element | null>(null)

  return {
    onOpenAutoFocus: () => {
      opener.current = document.activeElement
    },
    onCloseAutoFocus: (event: Event) => {
      event.preventDefault()
      const focusIsLost = document.activeElement === null || document.activeElement === document.body
      if (focusIsLost && opener.current instanceof HTMLElement) opener.current.focus()
    },
  }
}
