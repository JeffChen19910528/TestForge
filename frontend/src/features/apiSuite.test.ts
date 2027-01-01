import { describe, expect, it } from 'vitest'
import { fromForm, toForm } from './apiSuite'

const suite = JSON.stringify({
  baseUrl: 'http://localhost', service: { command: 'x', readyUrl: 'http://localhost' },
  tests: [{ name: 'a', method: 'POST', url: '/a', body: { n: 1 }, extract: { t: '$.t' }, expect: { status: 201, maxMs: 5 } }],
})

describe('API suite form', () => {
  it('preserves fields it does not edit', () => {
    const saved = JSON.parse(fromForm(toForm(suite)))
    expect(saved.service.command).toBe('x')
    expect(saved.tests[0].extract).toEqual({ t: '$.t' })
    expect(saved.tests[0].expect).toMatchObject({ status: 201, maxMs: 5 })
    expect(saved.tests[0].body).toEqual({ n: 1 })
  })

  it('rejects invalid JSON instead of dropping it', () => {
    const form = toForm(suite)
    form.tests[0].body = '{ broken'
    expect(() => fromForm(form)).toThrow()
  })
})
