import { useEffect, useState } from 'react'
import { api } from '../services/api'

interface Chunk { offset: number; text: string }

/**
 * Follows a growing server log. `plan` is called before each request; the function it returns receives the answer
 * (null when the request failed) and says after how many milliseconds to ask again, or null to stop.
 * The log is read again from the start when `path` or `restart` changes.
 */
export function useLogTail(path: string, restart: unknown, limit: number, plan: () => (chunk: Chunk | null) => number | null) {
  const [text, setText] = useState('')

  useEffect(() => {
    let cancelled = false
    let offset: number | undefined
    let timer: number | undefined
    setText('')
    const load = async () => {
      const next = plan()
      let chunk: Chunk | null = null
      try {
        chunk = await api.get<Chunk>(`${path}${offset === undefined ? '' : `?offset=${offset}`}`)
      } catch {
        // `plan` decides whether and when to try again.
      }
      if (cancelled) return
      if (chunk) {
        offset = chunk.offset
        const added = chunk.text
        if (added) setText((previous) => (previous + added).slice(-limit))
      }
      const delay = next(chunk)
      if (delay !== null) timer = window.setTimeout(load, delay)
    }
    void load()
    return () => {
      cancelled = true
      window.clearTimeout(timer)
    }
    // `plan` is intentionally not a dependency: it is a new function on every render.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [path, restart])

  return text
}
