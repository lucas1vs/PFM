import { fireEvent, render, screen } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { useState } from 'react'
import { expect, it, vi } from 'vitest'

import { DateInput } from './date-input'

function setup(initial = '') {
  const onChange = vi.fn()
  function Example() {
    const [value, setValue] = useState(initial)
    return (
      <DateInput
        aria-label="Data"
        value={value}
        onChange={(next) => {
          onChange(next)
          setValue(next)
        }}
      />
    )
  }
  const { container } = render(<Example />)
  return { onChange, picker: container.querySelector<HTMLInputElement>('input[type=date]')! }
}

it('mostra dd/mm/aaaa e entrega o formato da API', async () => {
  const { onChange } = setup()
  await userEvent.type(screen.getByLabelText('Data'), '29122026')

  expect(screen.getByLabelText('Data')).toHaveValue('29/12/2026')
  expect(onChange).toHaveBeenLastCalledWith('2026-12-29')
})

it('o botão abre o calendário do navegador, e o dia escolhido vai para o campo', async () => {
  const { picker } = setup('2026-12-29')
  const showPicker = vi.fn()
  picker.showPicker = showPicker
  expect(picker).toHaveValue('2026-12-29')

  await userEvent.click(screen.getByRole('button', { name: 'Abrir calendário' }))
  expect(showPicker).toHaveBeenCalledOnce()

  fireEvent.change(picker, { target: { value: '2027-01-01' } })
  expect(screen.getByLabelText('Data')).toHaveValue('01/01/2027')
})
