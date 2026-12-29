import { zodResolver } from '@hookform/resolvers/zod'
import { useId } from 'react'
import { Controller, useForm } from 'react-hook-form'
import { toast } from 'sonner'
import { z } from 'zod'

import { Button } from '@/components/ui/button'
import { Card, CardDescription, CardHeader, CardTitle } from '@/components/ui/card'
import { Checkbox } from '@/components/ui/checkbox'
import { Field } from '@/components/ui/field'
import { Input } from '@/components/ui/input'
import { Label } from '@/components/ui/label'
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select'

import { DemoSection } from '../demo-section'

const exampleSchema = z.object({
  name: z.string().trim().min(1, 'Informe o nome da conta.'),
  type: z.string().min(1, 'Escolha o tipo da conta.'),
  favorite: z.boolean(),
})

export function FormsSection() {
  return (
    <DemoSection
      title="Formulários"
      description="React Hook Form e Zod cuidam do preenchimento. As regras de negócio continuam na API, que tem a palavra final."
    >
      <div className="grid items-start gap-4 lg:grid-cols-2">
        <ExampleForm />
        <ControlStates />
      </div>
    </DemoSection>
  )
}

function ExampleForm() {
  const favoriteId = useId()
  const form = useForm({
    resolver: zodResolver(exampleSchema),
    defaultValues: { name: '', type: '', favorite: false },
  })
  const { errors } = form.formState

  return (
    <Card>
      <CardHeader>
        <CardTitle>Exemplo com validação</CardTitle>
        <CardDescription>Envie vazio para ver os erros. Nada é salvo.</CardDescription>
      </CardHeader>
      <form
        noValidate
        className="flex flex-col gap-5"
        onSubmit={form.handleSubmit(({ name }) => {
          toast.success('Exemplo enviado', { description: `A conta “${name}” passou na validação.` })
          form.reset()
        })}
      >
        <Field label="Nome da conta" required error={errors.name?.message}>
          {(control) => <Input {...control} {...form.register('name')} placeholder="Ex.: Conta corrente" />}
        </Field>
        <Field label="Tipo" required error={errors.type?.message}>
          {(control) => (
            <Controller
              control={form.control}
              name="type"
              render={({ field }) => (
                <Select value={field.value} onValueChange={field.onChange}>
                  <SelectTrigger {...control} ref={field.ref} onBlur={field.onBlur}>
                    <SelectValue placeholder="Selecione" />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="bank">Conta bancária</SelectItem>
                    <SelectItem value="wallet">Carteira</SelectItem>
                    <SelectItem value="voucher">Vale-refeição</SelectItem>
                  </SelectContent>
                </Select>
              )}
            />
          )}
        </Field>
        <div className="flex items-center gap-3">
          <Controller
            control={form.control}
            name="favorite"
            render={({ field }) => (
              <Checkbox
                id={favoriteId}
                ref={field.ref}
                checked={field.value}
                onCheckedChange={(checked) => field.onChange(checked === true)}
                onBlur={field.onBlur}
              />
            )}
          />
          <Label htmlFor={favoriteId}>Mostrar no início</Label>
        </div>
        <Button type="submit" className="self-start">
          Enviar exemplo
        </Button>
      </form>
    </Card>
  )
}

function ControlStates() {
  const checkboxId = useId()

  return (
    <Card>
      <CardHeader>
        <CardTitle>Estados dos campos</CardTitle>
      </CardHeader>
      <Field label="Descrição" hint="Aparece no extrato.">
        {(control) => <Input {...control} defaultValue="Mercado da semana" />}
      </Field>
      <Field label="Valor" required error="Informe um valor maior que zero.">
        {(control) => <Input {...control} inputMode="decimal" defaultValue="0,00" />}
      </Field>
      <Field label="Conta de origem" required>
        {(control) => <Input {...control} disabled defaultValue="Conta arquivada" />}
      </Field>
      <div className="flex flex-wrap gap-5">
        {[
          { label: 'Marcado', checked: true, disabled: false },
          { label: 'Desmarcado', checked: false, disabled: false },
          { label: 'Desabilitado', checked: true, disabled: true },
        ].map(({ label, checked, disabled }) => (
          <div key={label} className="flex items-center gap-3">
            <Checkbox id={`${checkboxId}-${label}`} defaultChecked={checked} disabled={disabled} />
            <Label htmlFor={`${checkboxId}-${label}`}>{label}</Label>
          </div>
        ))}
      </div>
    </Card>
  )
}
