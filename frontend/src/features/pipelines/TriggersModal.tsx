import { Button, Descriptions, Modal, Space, Typography } from 'antd'
import { Loadable, useAction } from '../../components/common'
import { useApi } from '../../hooks/useApi'
import { api } from '../../services/api'
import { when } from '../../services/format'
import type { Definition } from './model'
import { t } from '../../i18n'

interface Status {
  triggers: Definition['triggers']
  nextRuns?: Record<string, string>
  webhook?: { url: string; secret: string }
  hooks: { repository: boolean; installed: string[]; preserved: string[] }
}

export function TriggersModal({ id, name, onClose }: { id: string; name: string; onClose: () => void }) {
  const act = useAction()
  const status = useApi<Status>(`/pipelines/${id}/triggers`)
  const change = (action: () => Promise<unknown>, done: string) => void act(async () => { await action(); status.reload() }, done)
  return (
    <Modal open width={720} title={t('Triggers of {name}', { name })} footer={null} onCancel={onClose}>
      <Loadable loading={status.loading} error={status.error}>
        {() => {
          const s = status.data!
          const on = s.triggers
          const active = [on.manual && 'manual', on.commit && 'commit', on.branch && 'new branch', on.push && 'push', on.files && 'files', on.schedule?.length && 'schedule', on.webhook && 'webhook'].filter(Boolean)
          return (
            <Space orientation="vertical" style={{ width: '100%' }}>
              <div>{t('Configured: {list}. Triggers are evaluated while TestForge is running.', { list: active.join(', ') || t('None') })}</div>
              {Object.entries(s.nextRuns ?? {}).map(([key, at]) => <div key={key}>{t('Schedule {key}: next run {when}', { key, when: when(at) })}</div>)}
              {s.webhook && (
                <Descriptions size="small" column={1} bordered>
                  <Descriptions.Item label={t('Webhook URL')}><Typography.Text copyable>{s.webhook.url}</Typography.Text></Descriptions.Item>
                  <Descriptions.Item label={t('Header X-TestForge-Webhook')}><Typography.Text copyable={{ text: s.webhook.secret }}>{t('(hidden, use copy)')}</Typography.Text></Descriptions.Item>
                </Descriptions>
              )}
              {s.webhook && <Button onClick={() => change(() => api.post(`/pipelines/${id}/webhook-secret`), t('Secret replaced'))}>{t('Replace webhook secret')}</Button>}
              <div>
                {t('Git hooks (optional, polling works without them): {state}', { state: s.hooks.repository ? s.hooks.installed.join(', ') || t('not installed') : t('not a git repository') })}
                {s.hooks.preserved.length > 0 && ` - ${t('existing hooks kept and still run: {list}', { list: s.hooks.preserved.join(', ') })}`}
              </div>
              {s.hooks.repository && (
                <Space>
                  <Button onClick={() => change(() => api.post(`/pipelines/${id}/hooks`), t('Hooks installed'))}>{t('Install hooks')}</Button>
                  <Button disabled={s.hooks.installed.length === 0} onClick={() => change(() => api.delete(`/pipelines/${id}/hooks`), t('Hooks removed'))}>{t('Remove hooks')}</Button>
                </Space>
              )}
            </Space>
          )
        }}
      </Loadable>
    </Modal>
  )
}
