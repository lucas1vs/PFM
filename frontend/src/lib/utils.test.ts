import { expect, it } from 'vitest'

import { cn } from './utils'

it('a última classe vence também com as medidas próprias do PFM', () => {
  expect(cn('h-control px-5', 'h-10')).toBe('px-5 h-10')
  expect(cn('size-5', 'size-control')).toBe('size-control')
  expect(cn('text-sm text-foreground', 'text-foreground-secondary')).toBe('text-sm text-foreground-secondary')
})
