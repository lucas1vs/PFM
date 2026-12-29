import { useMutation } from '@tanstack/react-query'
import type { ReactNode } from 'react'

import { Alert } from '@/components/ui/alert'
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
import { errorMessage } from '@/services/api'

interface ConfirmDialogProps {
  title: string
  description: ReactNode
  confirmLabel: string
  destructive?: boolean
  /** O modal só fecha se a operação der certo; a falha aparece nele. */
  onConfirm: () => Promise<unknown>
  onClose: () => void
}

/** Pergunta antes de uma operação que não se desfaz com um clique. */
export function ConfirmDialog({
  title,
  description,
  confirmLabel,
  destructive = false,
  onConfirm,
  onClose,
}: ConfirmDialogProps) {
  const { mutate, isPending, error } = useMutation({ mutationFn: onConfirm, onSuccess: onClose })

  return (
    <Dialog open onOpenChange={onClose}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{title}</DialogTitle>
          <DialogDescription>{description}</DialogDescription>
        </DialogHeader>
        {error && <Alert variant="error" title={errorMessage(error)} />}
        <DialogFooter>
          <DialogClose asChild>
            <Button variant="secondary">Voltar</Button>
          </DialogClose>
          <Button variant={destructive ? 'destructive' : 'primary'} loading={isPending} onClick={() => mutate()}>
            {confirmLabel}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
