import { fireEvent, render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import type { SyntheticEvent } from 'react'
import { Link, MemoryRouter } from 'react-router'
import { describe, expect, it, vi } from 'vitest'

import { Amount } from '@/components/amount'

import { Alert } from './alert'
import { Button } from './button'
import { Checkbox } from './checkbox'
import { Dialog, DialogContent, DialogDescription, DialogTitle, DialogTrigger } from './dialog'
import { Field } from './field'
import { Input } from './input'
import { Label } from './label'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from './select'

describe('Button', () => {
  it('não envia o formulário, a menos que seja do tipo submit', async () => {
    const user = userEvent.setup()
    const onSubmit = vi.fn((event: SyntheticEvent) => event.preventDefault())
    render(
      <form onSubmit={onSubmit}>
        <Button>Comum</Button>
        <Button type="submit">Salvar</Button>
      </form>,
    )

    await user.click(screen.getByRole('button', { name: 'Comum' }))
    expect(onSubmit).not.toHaveBeenCalled()
    await user.click(screen.getByRole('button', { name: 'Salvar' }))
    expect(onSubmit).toHaveBeenCalledOnce()
  })

  it('em carregamento ignora clique e Enter, sem perder o foco nem o nome', async () => {
    const user = userEvent.setup()
    const onClick = vi.fn()
    const onSubmit = vi.fn((event: SyntheticEvent) => event.preventDefault())
    render(
      <form onSubmit={onSubmit}>
        <Button type="submit" loading onClick={onClick}>
          Salvar
        </Button>
      </form>,
    )

    const button = screen.getByRole('button', { name: 'Salvar' })
    button.focus()
    await user.keyboard('{Enter}')
    fireEvent.click(button)

    expect(onClick).not.toHaveBeenCalled()
    expect(onSubmit).not.toHaveBeenCalled()
    expect(button).toHaveFocus()
    expect(button).toHaveAttribute('aria-busy', 'true')
  })

  it('com asChild vira um link de verdade', () => {
    render(
      <MemoryRouter>
        <Button asChild>
          <Link to="/contas">Ver contas</Link>
        </Button>
      </MemoryRouter>,
    )

    expect(screen.getByRole('link', { name: 'Ver contas' })).toHaveAttribute('href', '/contas')
    expect(screen.queryByRole('button')).toBeNull()
  })
})

describe('Field', () => {
  it('liga rótulo, dica e erro ao campo', () => {
    render(
      <Field label="Valor" hint="Em reais." error="Informe o valor." required>
        {(control) => <Input {...control} />}
      </Field>,
    )

    const input = screen.getByRole('textbox', { name: 'Valor' })
    expect(input).toBeInvalid()
    expect(input).toBeRequired()
    expect(input).toHaveAccessibleDescription('Em reais. Informe o valor.')
    expect(screen.getByRole('alert')).toHaveTextContent('Informe o valor.')
  })

  it('sem erro não marca o campo como inválido, e avisa que é opcional', () => {
    render(<Field label="Descrição">{(control) => <Input {...control} />}</Field>)

    const input = screen.getByRole('textbox', { name: 'Descrição (opcional)' })
    expect(input).toBeValid()
    expect(input).not.toHaveAttribute('aria-describedby')
  })
})

it('Checkbox marca pelo rótulo e pelo teclado', async () => {
  const user = userEvent.setup()
  render(
    <>
      <Checkbox id="fixa" />
      <Label htmlFor="fixa">Despesa fixa</Label>
    </>,
  )
  const checkbox = screen.getByRole('checkbox', { name: 'Despesa fixa' })

  await user.click(screen.getByText('Despesa fixa'))
  expect(checkbox).toBeChecked()

  checkbox.focus()
  await user.keyboard(' ')
  expect(checkbox).not.toBeChecked()
})

it('Select escolhe uma opção só com o teclado', async () => {
  const user = userEvent.setup()
  const onValueChange = vi.fn()
  render(
    <Select onValueChange={onValueChange}>
      <SelectTrigger aria-label="Conta">
        <SelectValue placeholder="Selecione" />
      </SelectTrigger>
      <SelectContent>
        <SelectItem value="bank">Conta corrente</SelectItem>
        <SelectItem value="wallet">Carteira</SelectItem>
      </SelectContent>
    </Select>,
  )

  await user.tab()
  await user.keyboard('{Enter}')
  expect(within(screen.getByRole('listbox')).getAllByRole('option')).toHaveLength(2)
  await user.keyboard('{ArrowDown}{Enter}')

  expect(onValueChange).toHaveBeenCalledExactlyOnceWith('wallet')
  expect(screen.getByRole('combobox', { name: 'Conta' })).toHaveTextContent('Carteira')
})

it('Dialog prende o foco, fecha com Esc e devolve o foco a quem abriu', async () => {
  const user = userEvent.setup()
  render(
    <Dialog>
      <DialogTrigger>Estornar</DialogTrigger>
      <DialogContent>
        <DialogTitle>Estornar lançamento?</DialogTitle>
        <DialogDescription>O valor volta para a conta.</DialogDescription>
      </DialogContent>
    </Dialog>,
  )

  await user.click(screen.getByRole('button', { name: 'Estornar' }))
  const dialog = screen.getByRole('dialog', { name: 'Estornar lançamento?' })
  expect(dialog).toHaveAccessibleDescription('O valor volta para a conta.')
  await user.tab()
  expect(dialog).toContainElement(document.activeElement as HTMLElement)

  await user.keyboard('{Escape}')
  expect(screen.queryByRole('dialog')).toBeNull()
  expect(screen.getByRole('button', { name: 'Estornar' })).toHaveFocus()
})

it('Alert de erro interrompe o leitor de tela; os outros não', () => {
  render(
    <>
      <Alert variant="error" title="Não foi possível salvar" />
      <Alert variant="success" title="Fatura paga" />
    </>,
  )

  expect(screen.getByRole('alert')).toHaveTextContent('Não foi possível salvar')
  expect(screen.getByRole('status')).toHaveTextContent('Fatura paga')
})

it('Amount diferencia receita e despesa sem depender da cor', () => {
  const { rerender, container } = render(<Amount kind="income" value={10} />)
  expect(container).toHaveTextContent('Receita: + R$ 10,00')

  rerender(<Amount kind="expense" value={10} />)
  expect(container).toHaveTextContent('Despesa: − R$ 10,00')
})
