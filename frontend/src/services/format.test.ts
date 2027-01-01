import { describe, expect, it } from 'vitest'
import { duration, formatPairs, parsePairs, percent, ratio } from './format'

describe('format', () => {
  it('keeps unavailable coverage distinct from zero', () => {
    expect(percent(null)).toBe('Unavailable')
    expect(percent(0)).toBe('0.0%')
    expect(ratio(0, 0)).toBeNull()
    expect(ratio(0, 4)).toBe(0)
  })

  it('formats durations', () => {
    expect(duration(12)).toBe('12 ms')
    expect(duration(2500)).toBe('2.5 s')
    expect(duration(125_000)).toBe('2 m 5 s')
    expect(duration(null)).toBe('-')
  })

  it('round-trips KEY=value pairs, keeping = inside values', () => {
    const pairs = parsePairs('A=1\n\n B=x=y ')
    expect(pairs).toEqual({ A: '1', B: 'x=y' })
    expect(parsePairs(formatPairs(pairs))).toEqual(pairs)
    expect(() => parsePairs('novalue')).toThrow('KEY=value')
  })
})
