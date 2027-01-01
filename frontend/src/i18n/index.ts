import { useSyncExternalStore } from 'react'
import { zhTW } from './zh-TW'

export type Language = 'en' | 'zh-TW'
const key = 'testforge.language'
const listeners = new Set<() => void>()

function initial(): Language {
  try {
    const saved = localStorage.getItem(key)
    if (saved === 'en' || saved === 'zh-TW') return saved
    return navigator.language.toLowerCase().startsWith('zh') ? 'zh-TW' : 'en'
  } catch {
    return 'en' // no browser storage, as in unit tests
  }
}

let language = initial()

export const getLanguage = () => language

export function setLanguage(next: Language) {
  language = next
  try {
    localStorage.setItem(key, next)
    document.documentElement.lang = next
  } catch {
    // the choice then lasts until the page is closed
  }
  listeners.forEach((l) => l())
}

/** Re-renders the caller, and everything it creates, when the language changes. */
export const useLanguage = () =>
  useSyncExternalStore((listener) => { listeners.add(listener); return () => { listeners.delete(listener) } }, getLanguage)

/** Translates English interface text; `{name}` placeholders are filled from `values`. Unknown text stays English. */
export function t(text: string, values?: Record<string, string | number>) {
  const translated = language === 'zh-TW' ? (zhTW[text] ?? text) : text
  return values ? translated.replace(/\{(\w+)\}/g, (all, name: string) => String(values[name] ?? all)) : translated
}
