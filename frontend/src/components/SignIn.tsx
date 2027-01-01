import { Alert, Button, Card, Input, Spin, Typography } from 'antd'
import { useEffect, useState, type ReactNode } from 'react'
import { session, signedOut } from '../services/session'
import { t } from '../i18n'
import { LanguageSwitch } from './LanguageSwitch'

export function SignInGate({ children }: { children: ReactNode }) {
  const [state, setState] = useState<'checking' | 'in' | 'out'>('checking')
  const [value, setValue] = useState('')
  const [failed, setFailed] = useState(false)

  useEffect(() => {
    const out = () => setState('out')
    window.addEventListener(signedOut, out)
    void session.consumeCode().finally(() => setState(session.get() ? 'in' : 'out'))
    return () => window.removeEventListener(signedOut, out)
  }, [])

  if (state === 'checking') return <Spin size="large" style={{ display: 'block', margin: 48 }} />
  if (state === 'in') return <>{children}</>

  const submit = async () => {
    const ok = await session.signIn(value.trim())
    setFailed(!ok)
    if (ok) setState('in')
  }
  return (
    <Card title={t('Sign in to TestForge')} style={{ maxWidth: 520, margin: '15vh auto' }}>
      <Typography.Paragraph>
        {t('Run')} <Typography.Text code>testforge open</Typography.Text> {t('to sign in automatically, or paste the output of')}{' '}
        <Typography.Text code>testforge token</Typography.Text> {t('below. This keeps other accounts on this computer out.')}
      </Typography.Paragraph>
      {failed && <Alert type="error" showIcon title={t('The token was not accepted.')} style={{ marginBottom: 12 }} />}
      <Input.Password aria-label={t('API token')} placeholder={t('API token')} value={value} onChange={(e) => setValue(e.target.value)} onPressEnter={() => void submit()} />
      <Button type="primary" style={{ marginTop: 12 }} onClick={() => void submit()} disabled={!value.trim()}>{t('Sign in')}</Button>
      <div style={{ marginTop: 16 }}><LanguageSwitch /></div>
    </Card>
  )
}
