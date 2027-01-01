import { describe, expect, it } from 'vitest'
import { clean, fields, readSteps, writeSteps } from './workflow'

describe('workflow steps', () => {
  const json = JSON.stringify({ browser: 'firefox', mocks: [{ name: 'm' }], steps: [{ action: 'goto', url: 'http://localhost/' }] })

  it('edits steps without losing other properties', () => {
    const out = JSON.parse(writeSteps(json, [...readSteps(json)!, { action: 'click', selector: '#a' }]))
    expect(out.browser).toBe('firefox')
    expect(out.mocks).toHaveLength(1)
    expect(out.steps).toHaveLength(2)
  })

  it('drops fields the new action does not use', () => {
    expect(clean({ action: 'screenshot', selector: '#a', value: 'x' })).toEqual({ action: 'screenshot' })
    expect(fields('fill')).toEqual({ url: false, selector: true, value: true })
  })

  it('reports text the form cannot edit', () => {
    expect(readSteps('{ broken')).toBeNull()
    expect(readSteps('{"steps": 3}')).toBeNull()
  })
})
