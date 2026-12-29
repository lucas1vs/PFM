import { readFileSync } from 'node:fs'

import { describe, expect, it } from 'vitest'

const css = readFileSync('src/styles/tokens.css', 'utf8')
const tokens = new Map([...css.matchAll(/--pfm-([\w-]+):\s*([^;]+);/g)].map(([, name, value]) => [name!, value!]))

function resolve(name: string): string {
  const value = tokens.get(name)
  if (!value) throw new Error(`Token --pfm-${name} não existe.`)
  const reference = /^var\(--pfm-([\w-]+)\)$/.exec(value)
  return reference ? resolve(reference[1]!) : value.toUpperCase()
}

/** Contraste da WCAG 2: (mais claro + 0,05) / (mais escuro + 0,05). */
function contrast(a: string, b: string) {
  const luminance = (hex: string) => {
    const [r, g, b] = [1, 3, 5].map((start) => {
      const channel = Number.parseInt(hex.slice(start, start + 2), 16) / 255
      return channel <= 0.04045 ? channel / 12.92 : ((channel + 0.055) / 1.055) ** 2.4
    }) as [number, number, number]
    return 0.2126 * r + 0.7152 * g + 0.0722 * b
  }
  const [lighter, darker] = [luminance(resolve(a)), luminance(resolve(b))].sort((x, y) => y - x) as [number, number]
  return (lighter + 0.05) / (darker + 0.05)
}

describe('tokens do Design System', () => {
  it('seguem a paleta oficial do PFM', () => {
    const palette = {
      background: '#0B1220',
      surface: '#111C2E',
      'surface-elevated': '#172338',
      'surface-hover': '#1D2B42',
      border: '#26364D',
      primary: '#3B82F6',
      'primary-hover': '#60A5FA',
      'text-primary': '#F1F5F9',
      'text-secondary': '#A8B4C7',
      'text-muted': '#718096',
      'text-disabled': '#526176',
      'text-on-primary': '#FFFFFF',
      success: '#22C55E',
      income: '#22C55E',
      expense: '#F87171',
      error: '#F87171',
      warning: '#FBBF24',
      info: '#38BDF8',
    }

    expect(Object.fromEntries(Object.keys(palette).map((name) => [name, resolve(name)]))).toEqual(palette)
  })

  const surfaces = ['background', 'surface', 'surface-elevated', 'surface-hover']
  const texts = ['text-primary', 'text-secondary', 'primary-hover', 'success', 'error', 'warning', 'info']
  const pairs = [
    ...texts.flatMap((text) => surfaces.map((surface) => [text, surface] as const)),
    ['text-on-primary', 'primary-solid'] as const,
    ['text-on-primary', 'primary-solid-hover'] as const,
    ['text-muted', 'background'] as const,
  ]

  it.each(pairs)('%s sobre %s é legível (4,5:1)', (text, surface) => {
    expect(contrast(text, surface)).toBeGreaterThanOrEqual(4.5)
  })

  it.each(['background', 'surface', 'surface-elevated'])(
    'o contorno dos campos é visível sobre %s (3:1)',
    (surface) => {
      expect(contrast('border-control', surface)).toBeGreaterThanOrEqual(3)
    },
  )
})
