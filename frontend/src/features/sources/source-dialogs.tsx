import { zodResolver } from '@hookform/resolvers/zod'
import { useQueryClient } from '@tanstack/react-query'
import { useForm } from 'react-hook-form'
import { toast } from 'sonner'
import { z } from 'zod'

import { ConfirmDialog } from '@/components/confirm-dialog'
import { FormDialog } from '@/components/form/form-dialog'
import { SelectField } from '@/components/form/select-field'
import { TextField } from '@/components/form/text-field'
import { useFormAction } from '@/components/form/use-form-action'
import { nameSchema } from '@/lib/name-schema'

import { sourceGroups, sourceTypes, type SourceGroup } from './source-types'
import { allSourcesKey, archiveSource, createSource, renameSource, type Source, type SourceType } from './sources-api'

const types = Object.keys(sourceTypes) as SourceType[]

const createSchema = z.object({
  name: nameSchema,
  type: z.enum(types, 'Tipo é obrigatório.'),
})

const typeGroups = (Object.keys(sourceGroups) as SourceGroup[]).map((group) => ({
  label: sourceGroups[group].title,
  options: types
    .filter((type) => sourceTypes[type].group === group)
    .map((type) => ({ value: type, label: sourceTypes[type].label })),
}))

export function CreateSourceDialog({ onClose }: { onClose: () => void }) {
  const client = useQueryClient()
  const form = useForm<z.input<typeof createSchema>, unknown, z.output<typeof createSchema>>({
    resolver: zodResolver(createSchema),
    // Sem tipo escolhido, o campo começa vazio e a validação pede um.
    defaultValues: { name: '', type: '' as SourceType },
  })

  const onSubmit = useFormAction(form, async (values) => {
    await createSource(values)
    await client.invalidateQueries({ queryKey: allSourcesKey })
    toast.success(`Fonte “${values.name}” criada.`)
    onClose()
  })

  return (
    <FormDialog
      title="Nova fonte financeira"
      description="Onde o seu dinheiro está: uma conta, a carteira ou um vale."
      submitLabel="Criar fonte"
      control={form.control}
      onSubmit={onSubmit}
      onClose={onClose}
    >
      <TextField control={form.control} name="name" label="Nome" placeholder="Ex.: Conta corrente" required />
      <SelectField
        control={form.control}
        name="type"
        label="Tipo"
        hint="Não pode ser mudado depois."
        groups={typeGroups}
        required
      />
    </FormDialog>
  )
}

const renameSchema = z.object({ name: nameSchema })

export function RenameSourceDialog({ source, onClose }: { source: Source; onClose: () => void }) {
  const client = useQueryClient()
  const form = useForm({ resolver: zodResolver(renameSchema), defaultValues: { name: source.name } })

  const onSubmit = useFormAction(form, async ({ name }) => {
    await renameSource(source.id, name)
    await client.invalidateQueries({ queryKey: allSourcesKey })
    toast.success('Fonte renomeada.')
    onClose()
  })

  return (
    <FormDialog
      title="Renomear fonte"
      description="O nome muda também nas movimentações já registradas."
      submitLabel="Salvar"
      control={form.control}
      onSubmit={onSubmit}
      onClose={onClose}
    >
      <TextField control={form.control} name="name" label="Nome" required />
    </FormDialog>
  )
}

export function ArchiveSourceDialog({ source, onClose }: { source: Source; onClose: () => void }) {
  const client = useQueryClient()

  return (
    <ConfirmDialog
      title={`Arquivar “${source.name}”?`}
      description="Ela deixa de receber movimentações novas. O histórico e o saldo continuam guardados, e você pode reativá-la depois."
      confirmLabel="Arquivar"
      onConfirm={async () => {
        await archiveSource(source.id)
        await client.invalidateQueries({ queryKey: allSourcesKey })
        toast.success(`Fonte “${source.name}” arquivada.`)
      }}
      onClose={onClose}
    />
  )
}
