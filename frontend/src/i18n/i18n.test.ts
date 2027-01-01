import { afterEach, describe, expect, it } from 'vitest'
import { setLanguage, t } from '.'
import { zhTW } from './zh-TW'

describe('translations', () => {
  afterEach(() => setLanguage('en'))

  it('switches language and fills placeholders', () => {
    expect(t('Run all')).toBe('Run all')
    setLanguage('zh-TW')
    expect(t('Run all')).toBe('全部執行')
    expect(t('Run selected ({count})', { count: 3 })).toBe('執行所選（3）')
    expect(t('text without a translation')).toBe('text without a translation')
  })

  it('keeps every placeholder of the English text', () => {
    const holes = (s: string) => (s.match(/(?<!\{)\{\w+\}(?!\})/g) ?? []).sort()
    for (const [english, chinese] of Object.entries(zhTW)) expect(holes(chinese), english).toEqual(holes(english))
  })
})
