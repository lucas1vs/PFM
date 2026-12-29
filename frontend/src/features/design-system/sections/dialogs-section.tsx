import { useState } from 'react'

import { Button } from '@/components/ui/button'
import { Card } from '@/components/ui/card'
import {
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from '@/components/ui/dialog'

import { DemoSection } from '../demo-section'

export function DialogsSection() {
  const [open, setOpen] = useState(false)

  return (
    <DemoSection
      title="Modais"
      description="Para confirmar o que não dá para desfazer ou para uma tarefa curta. O botão repete a ação do título."
    >
      <Card className="items-start">
        <Button variant="secondary" onClick={() => setOpen(true)}>
          Abrir modal
        </Button>
        <ExampleDialog open={open} onOpenChange={setOpen} />
      </Card>
    </DemoSection>
  )
}

interface ExampleDialogProps {
  open: boolean
  onOpenChange: (open: boolean) => void
}

export function ExampleDialog({ open, onOpenChange }: ExampleDialogProps) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>Estornar lançamento?</DialogTitle>
          <DialogDescription>
            O valor de R$ 348,90 volta para a Conta corrente. O lançamento original continua no histórico.
          </DialogDescription>
        </DialogHeader>
        <DialogFooter>
          <DialogClose asChild>
            <Button variant="ghost">Cancelar</Button>
          </DialogClose>
          <DialogClose asChild>
            <Button variant="destructive">Estornar</Button>
          </DialogClose>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}
