import { Button, DatePicker, Modal, Select, Space, Switch, Table } from 'antd'
import { useState } from 'react'
import { Link } from 'react-router-dom'
import { Loadable, Page, StatusTag, useAction } from '../components/common'
import { RegressionView } from '../features/RegressionView'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import { download } from '../services/session'
import { duration, percent, when } from '../services/format'
import type { Execution, Project, Regression } from '../types'
import { t } from '../i18n'

type Row = { execution: Execution; project: string }

export function HistoryPage() {
  const projects = useApi<Project[]>('/projects')
  const [query, setQuery] = useState<{ projectId?: string; from?: string; to?: string }>({})
  const search = new URLSearchParams(Object.entries(query).filter(([, v]) => v) as [string, string][]).toString()
  const { data, error, loading, reload } = useApi<Row[]>(`/executions${search ? `?${search}` : ''}`, (rows) => (rows.some((r) => r.execution.state === 'Running' || r.execution.state === 'Queued') ? 2000 : null))
  const [selected, setSelected] = useState<string[]>([])
  const [comparison, setComparison] = useState<Regression>()
  const act = useAction()

  const compare = () => act(async () => {
    const [a, b] = selected.map((id) => data!.find((r) => r.execution.id === id)!.execution).sort((x, y) => y.queuedAt.localeCompare(x.queuedAt))
    setComparison(await api.get<Regression>(`/executions/${a.id}/compare/${b.id}`))
  })

  return (
    <Page title={t('Executions')}>
      <Space wrap>
        <Select allowClear placeholder={t('All projects')} style={{ width: 240 }} options={projects.data?.map((p) => ({ value: p.id, label: p.name }))}
          onChange={(projectId) => setQuery((q) => ({ ...q, projectId }))} />
        <DatePicker.RangePicker onChange={(range) => setQuery((q) => ({ ...q, from: range?.[0]?.startOf('day').toISOString(), to: range?.[1]?.endOf('day').toISOString() }))} />
        <Button disabled={selected.length !== 2} onClick={compare}>{t('Compare selected ({count}/2)', { count: selected.length })}</Button>
      </Space>
      <Loadable loading={loading} error={error}>
        {() => (
          <Table rowKey={(r) => r.execution.id} dataSource={data} scroll={{ x: true }}
            rowSelection={{ selectedRowKeys: selected, onChange: (keys) => setSelected(keys.slice(-2) as string[]), hideSelectAll: true }}
            columns={[
              { title: t('Queued'), render: (_, r) => <Link to={`/executions/${r.execution.id}`}>{when(r.execution.queuedAt)}</Link> },
              { title: t('Project'), dataIndex: 'project' },
              { title: t('Mode'), render: (_, r) => r.execution.mode },
              { title: t('State'), render: (_, r) => <StatusTag status={r.execution.state} /> },
              { title: t('Passed'), render: (_, r) => r.execution.passed },
              { title: t('Failed'), render: (_, r) => r.execution.failed + r.execution.timedOut + r.execution.errors },
              { title: t('Skipped'), render: (_, r) => r.execution.skipped },
              { title: t('Coverage'), render: (_, r) => percent(r.execution.lineCoverage) },
              { title: t('Duration'), render: (_, r) => duration(r.execution.durationMs) },
              { title: t('Gate'), render: (_, r) => <StatusTag status={r.execution.gateStatus} /> },
              {
                title: t('Keep'), render: (_, r) => (
                  <Switch size="small" aria-label={t('Pin execution')} checked={r.execution.pinned}
                    onChange={(pinned) => act(async () => { await api.patch(`/executions/${r.execution.id}`, { pinned }); reload() })} />
                ),
              },
              { title: t('Export'), render: (_, r) => <Button type="link" size="small" onClick={() => void act(() => download(`/executions/${r.execution.id}/report/html`, 'report.html'))}>HTML</Button> },
            ]} />
        )}
      </Loadable>
      <Modal title={t('Comparison (newer against older)')} open={comparison !== undefined} onCancel={() => setComparison(undefined)} footer={null} width={800}>
        {comparison && <RegressionView regression={comparison} />}
      </Modal>
    </Page>
  )
}
