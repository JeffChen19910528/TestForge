import { App as AntApp, ConfigProvider } from 'antd'
import enUSLocale from 'antd/locale/en_US'
import zhTWLocale from 'antd/locale/zh_TW'
import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter } from 'react-router-dom'
import { SignInGate } from './components/SignIn'
import { getLanguage, useLanguage } from './i18n'
import { AppLayout } from './layouts/AppLayout'

// Everything below is created here, so a language change re-renders the whole interface without losing its state.
function Root() {
  const language = useLanguage()
  return (
    <ConfigProvider locale={language === 'zh-TW' ? zhTWLocale : enUSLocale} theme={{ token: { colorPrimary: '#2f54eb', borderRadius: 6 } }}>
      <AntApp>
        <BrowserRouter>
          <SignInGate>
            <AppLayout />
          </SignInGate>
        </BrowserRouter>
      </AntApp>
    </ConfigProvider>
  )
}

document.documentElement.lang = getLanguage()
createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <Root />
  </StrictMode>,
)
