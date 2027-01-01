export function subtotal(items) {
  return items.reduce((sum, item) => sum + item.price * item.quantity, 0)
}

export function shipping(amount) {
  return amount >= 100 ? 0 : 8
}
