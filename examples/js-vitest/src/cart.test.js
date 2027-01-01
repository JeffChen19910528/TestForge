import { describe, expect, it } from 'vitest'
import { shipping, subtotal } from './cart.js'

describe('cart', () => {
  it('sums line items', () => {
    expect(subtotal([{ price: 2, quantity: 3 }])).toBe(6)
  })

  it('ships large orders free', () => {
    expect(shipping(150)).toBe(0)
  })

  it('intentionally failing example', () => {
    expect(shipping(10)).toBe(0)
  })

  it.skip('skipped example', () => {})
})
