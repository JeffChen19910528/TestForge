import { Alert, Button, Popconfirm, Space, Table, Typography } from 'antd'
import { useState } from 'react'
import { Loadable, useAction } from '../components/common'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import { bytes, when } from '../services/format'
import type { CleanupPlan, CleanupRun } from '../types'
import { t } from '../i18n'

export function CleanupPanel() {
  const history = useApi<CleanupRun[]>('/cleanup/history')
  const [plan, setPlan] = useState<CleanupPlan>()
  const act = useAction()
  const preview = () => act(async () => setPlan(await api.get<CleanupPlan>('/cleanup/preview')))
  const run = () => act(async () => {
    await api.post('/cleanup')
    setPlan(undefined)
    history.reload()
  }, t('Cleanup finished'))

  return (
    <Space orientation="vertical" style={{ width: '100%' }}>
      <Alert type="info" showIcon title={t('Cleanup only removes TestForge\'s own data. Project directories are never touched. Pinned runs, the newest runs and comparison baselines are kept.')} />
      <Space>
        <Button onClick={preview}>{t('Preview cleanup')}</Button>
        <Popconfirm title={t('Delete the listed data?')} onConfirm={run} disabled={!plan?.items.length}>
          <Button danger disabled={!plan?.items.length}>{t('Delete now')}</Button>
        </Popconfirm>
      </Space>
      {plan && (
        <>
          <Typography.Text>{plan.items.length === 0 ? t('Nothing is due for cleanup.') : t('{executions} execution(s) and {files} file set(s), {size}.', { executions: plan.executions, files: plan.files, size: bytes(plan.bytes) })}</Typography.Text>
          {plan.items.length > 0 && (
            <Table size="small" rowKey="path" dataSource={plan.items} columns={[
              { title: t('Type'), dataIndex: 'kind' },
              { title: t('Path'), dataIndex: 'path' },
              { title: t('Size'), render: (_, i) => bytes(i.bytes) },
              { title: t('Reason'), dataIndex: 'reason' },
            ]} />
          )}
          {plan.protected.map((p) => <Typography.Text type="secondary" key={p}>Kept: {p}</Typography.Text>)}
        </>
      )}
      <Typography.Title level={5}>{t('Cleanup log')}</Typography.Title>
      <Loadable loading={history.loading} error={history.error}>
        {() => (
          <Table size="small" rowKey="id" dataSource={history.data} expandable={{ expandedRowRender: (r) => <pre>{r.details.join('\n')}</pre> }} columns={[
            { title: t('When'), render: (_, r) => when(r.at) },
            { title: t('Trigger'), dataIndex: 'trigger' },
            { title: t('Executions'), dataIndex: 'executions' },
            { title: t('File sets'), dataIndex: 'files' },
            { title: t('Freed'), render: (_, r) => bytes(r.bytes) },
          ]} />
        )}
      </Loadable>
    </Space>
  )
}
