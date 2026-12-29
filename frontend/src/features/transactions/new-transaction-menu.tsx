import { Plus } from 'lucide-react'
import { useState } from 'react'

import { Button } from '@/components/ui/button'
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from '@/components/ui/dropdown-menu'

import { CreateTransactionDialog } from './create-transaction-dialog'
import type { EntryType } from './transaction-form-schema'
import { typeInfo } from './transaction-view'

const entryTypes: EntryType[] = ['Income', 'Expense', 'Transfer']

export function NewTransactionMenu() {
  const [type, setType] = useState<EntryType | null>(null)

  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button size="sm" className="px-3 sm:px-4">
            <Plus aria-hidden />
            <span className="sr-only sm:not-sr-only">Nova movimentação</span>
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent>
          {entryTypes.map((value) => {
            const { label, icon: Icon } = typeInfo[value]
            return (
              <DropdownMenuItem key={value} onSelect={() => setType(value)}>
                <Icon aria-hidden />
                {label}
              </DropdownMenuItem>
            )
          })}
        </DropdownMenuContent>
      </DropdownMenu>
      {type && <CreateTransactionDialog type={type} onClose={() => setType(null)} />}
    </>
  )
}
