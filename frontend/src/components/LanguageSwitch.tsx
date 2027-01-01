import { Select } from 'antd'
import { setLanguage, useLanguage } from '../i18n'

export function LanguageSwitch() {
  const language = useLanguage()
  return (
    <Select aria-label="Language" value={language} onChange={setLanguage} style={{ width: '100%', maxWidth: 160 }} popupMatchSelectWidth={false}
      options={[{ value: 'en', label: 'English' }, { value: 'zh-TW', label: '繁體中文' }]} />
  )
}
