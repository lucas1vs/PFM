import { useState } from 'react'

import { PageActions } from '@/components/layout/page-actions'
import { Button } from '@/components/ui/button'

import { ButtonsSection } from './sections/buttons-section'
import { CardsSection } from './sections/cards-section'
import { ColorsSection } from './sections/colors-section'
import { DialogsSection, ExampleDialog } from './sections/dialogs-section'
import { FeedbackSection } from './sections/feedback-section'
import { FormsSection } from './sections/forms-section'
import { IndicatorsSection } from './sections/indicators-section'
import { NavigationSection } from './sections/navigation-section'
import { StatesSection } from './sections/states-section'
import { TypographySection } from './sections/typography-section'

/** Página interna: mostra os componentes reais, com dados de exemplo. É a referência visual das próximas entregas. */
export function DesignSystemPage() {
  const [dialogOpen, setDialogOpen] = useState(false)

  return (
    <div className="flex flex-col gap-10">
      <PageActions>
        <Button size="sm" variant="secondary" className="hidden sm:inline-flex" onClick={() => setDialogOpen(true)}>
          Ação da página
        </Button>
      </PageActions>
      <ExampleDialog open={dialogOpen} onOpenChange={setDialogOpen} />

      <ColorsSection />
      <TypographySection />
      <ButtonsSection />
      <FormsSection />
      <IndicatorsSection />
      <CardsSection />
      <DialogsSection />
      <FeedbackSection />
      <StatesSection />
      <NavigationSection />
    </div>
  )
}
