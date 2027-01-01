const { toFahrenheit } = require('./temperature')

describe('temperature', () => {
  test('converts freezing point', () => {
    expect(toFahrenheit(0)).toBe(32)
  })

  test('converts boiling point', () => {
    expect(toFahrenheit(100)).toBe(212)
  })

  test.skip('skipped example', () => {})
})
