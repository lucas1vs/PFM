import type { SyntheticEvent, ReactNode } from 'react'
import type { Control, FieldValues } from 'react-hook-form'
import { useFormState } from 'react-hook-form'

import { Button } from '@/components/ui/button'
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'

import { FormError } from './form-error'

interface FormDialogProps<TInput extends FieldValues, TOutput> {
  title: string
  description: ReactNode
  submitLabel: string
  control: Control<TInput, unknown, TOutput>
  onSubmit: (event: SyntheticEvent<HTMLFormElement>) => unknown
  onClose: () => void
  children: ReactNode
}

/** Formulário num modal: título, campos, erro geral e os botões, iguais em todos os cadastros. */
export function FormDialog<TInput extends FieldValues, TOutput>({
  title,
  description,
  submitLabel,
  control,
  onSubmit,
  onClose,
  children,
}: FormDialogProps<TInput, TOutput>) {
  const { isSubmitting } = useFormState({ control })

  return (
    <Dialog open onOpenChange={onClose}>
      <DialogContent
        // Clique fora por engano não descarta o que foi digitado: para fechar, há Esc, o X e "Cancelar".
        onInteractOutside={(event) => event.preventDefault()}
      >
        <DialogHeader>
          <DialogTitle>{title}</DialogTitle>
          <DialogDescription>{description}</DialogDescription>
        </DialogHeader>
        <form noValidate className="flex flex-col gap-5" onSubmit={onSubmit}>
          <FormError control={control} />
          {children}
          <DialogFooter>
            <DialogClose asChild>
              <Button variant="secondary">Cancelar</Button>
            </DialogClose>
            <Button type="submit" loading={isSubmitting}>
              {submitLabel}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}
