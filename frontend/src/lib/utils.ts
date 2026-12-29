import { clsx, type ClassValue } from 'clsx'
import { extendTailwindMerge } from 'tailwind-merge'

/** O tailwind-merge precisa conhecer as medidas próprias do PFM para resolver conflitos (ex.: h-control e h-10). */
const twMerge = extendTailwindMerge({
  extend: { theme: { spacing: ['sidebar', 'header', 'control', 'control-sm'], container: ['content'] } },
})

/** Junta classes condicionais; em conflito, vale a última. */
export function cn(...inputs: ClassValue[]) {
  return twMerge(clsx(inputs))
}
