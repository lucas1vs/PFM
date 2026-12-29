import { NavLink } from 'react-router'

import { cn } from '@/lib/utils'

import type { NavigationItem } from './navigation'

const itemClass = 'flex h-control-sm items-center gap-3 rounded-md px-3 text-sm font-medium'

interface NavItemProps {
  item: NavigationItem
  onNavigate?: () => void
}

export function NavItem({ item: { label, icon: Icon, to }, onNavigate }: NavItemProps) {
  if (to === undefined) {
    return (
      <span className={cn(itemClass, 'text-foreground-secondary')}>
        <Icon className="size-5 shrink-0" aria-hidden />
        {label} <span className="ml-auto text-xs font-normal">Em breve</span>
      </span>
    )
  }

  return (
    <NavLink
      to={to}
      end={to === '/'}
      onClick={onNavigate}
      className={({ isActive }) =>
        cn(
          itemClass,
          'relative transition-colors',
          isActive
            ? 'bg-surface-hover text-foreground before:absolute before:inset-y-2 before:left-0 before:w-1 before:rounded-full before:bg-primary'
            : 'text-foreground-secondary hover:bg-surface-hover hover:text-foreground',
        )
      }
    >
      <Icon className="size-5 shrink-0" aria-hidden />
      {label}
    </NavLink>
  )
}
