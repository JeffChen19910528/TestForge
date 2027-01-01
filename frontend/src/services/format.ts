export const percent = (value: number | null | undefined) => (value === null || value === undefined ? 'Unavailable' : `${value.toFixed(1)}%`)

export const duration = (ms: number | null | undefined) => {
  if (ms === null || ms === undefined) return '-'
  if (ms < 1000) return `${Math.round(ms)} ms`
  if (ms < 60_000) return `${(ms / 1000).toFixed(1)} s`
  return `${Math.floor(ms / 60_000)} m ${Math.round((ms % 60_000) / 1000)} s`
}

export const when = (value: string | null | undefined) => (value ? new Date(value).toLocaleString() : '-')

export const ratio = (covered: number, total: number) => (total === 0 ? null : (100 * covered) / total)

/** Parses "KEY=value" lines into an object. */
export const parsePairs = (text: string) =>
  Object.fromEntries(
    text.split('\n').map((l) => l.trim()).filter(Boolean).map((line) => {
      const at = line.indexOf('=')
      if (at < 1) throw new Error(`Expected KEY=value, got "${line}"`)
      return [line.slice(0, at).trim(), line.slice(at + 1)]
    }),
  )

export const formatPairs = (pairs: Record<string, string>) => Object.entries(pairs).map(([k, v]) => `${k}=${v}`).join('\n')

export function bytes(value: number): string {
  if (value < 1024) return `${value} B`
  if (value < 1024 * 1024) return `${(value / 1024).toFixed(1)} KB`
  return `${(value / 1024 / 1024).toFixed(1)} MB`
}
