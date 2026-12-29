export function Logo() {
  return (
    <span className="flex items-center gap-3">
      <span className="flex size-8 items-center justify-center rounded-md bg-primary-solid text-primary-foreground">
        <svg
          viewBox="0 0 32 32"
          className="size-7"
          fill="none"
          stroke="currentColor"
          strokeWidth="3.5"
          strokeLinecap="round"
          aria-hidden
        >
          <path d="M9 22v-5M16 22V13M23 22V9" />
        </svg>
      </span>
      <span className="text-lg font-bold">PFM</span>
    </span>
  )
}
