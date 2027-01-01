import { Alert, App, Card, Col, Row, Spin, Statistic, Tag, Typography } from 'antd'
import type { ReactNode } from 'react'
import { useCallback } from 'react'
import { t } from '../i18n'

const colors: Record<string, string> = {
  Passed: 'success', Failed: 'error', InfrastructureError: 'volcano', TimedOut: 'orange', Skipped: 'gold',
  Warning: 'gold', NotEvaluated: 'default', NotRun: 'default', Cancelled: 'default', Running: 'processing', Queued: 'processing',
  Completed: 'blue', Faulted: 'error',
}

export const StatusTag = ({ status }: { status: string }) => <Tag color={colors[status] ?? 'default'}>{t(status)}</Tag>

export function Page({ title, extra, children }: { title: ReactNode; extra?: ReactNode; children: ReactNode }) {
  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: 16 }}>
      <div style={{ display: 'flex', justifyContent: 'space-between', flexWrap: 'wrap', gap: 8, alignItems: 'center' }}>
        <Typography.Title level={3} style={{ margin: 0 }}>{title}</Typography.Title>
        <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>{extra}</div>
      </div>
      {children}
    </div>
  )
}

export function Loadable({ loading, error, children }: { loading: boolean; error?: string; children: () => ReactNode }) {
  if (error) return <Alert type="error" showIcon title={error} />
  if (loading) return <Spin size="large" style={{ display: 'block', margin: 48 }} />
  return <>{children()}</>
}

export function Stats({ items }: { items: { title: string; value: ReactNode }[] }) {
  return (
    <Row gutter={[12, 12]}>
      {items.map((item) => (
        <Col key={item.title} xs={12} md={6} xl={4}>
          <Card size="small">
            <Statistic title={item.title} valueRender={() => <span>{item.value}</span>} value={0} />
          </Card>
        </Col>
      ))}
    </Row>
  )
}

export const Output = ({ text, height = 320 }: { text: string; height?: number }) => (
  <pre style={{ background: '#101521', color: '#d6deeb', padding: 12, borderRadius: 6, maxHeight: height, overflow: 'auto', whiteSpace: 'pre-wrap', margin: 0, fontSize: 12 }}>{text}</pre>
)

/** Runs an action and reports failures; resolves to false when it failed. */
export function useAction() {
  const { message } = App.useApp()
  return useCallback(async (action: () => Promise<unknown>, success?: string) => {
    try {
      await action()
      if (success) void message.success(success)
      return true
    } catch (e) {
      void message.error((e as Error).message, 6)
      return false
    }
  }, [message])
}
