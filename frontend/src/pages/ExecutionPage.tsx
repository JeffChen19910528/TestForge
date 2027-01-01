import { DownloadOutlined, StopOutlined } from '@ant-design/icons'
import { Alert, Button, Card, Descriptions, Progress, Space, Table, Tabs } from 'antd'
import { useEffect, useRef, useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { Loadable, Output, Page, Stats, StatusTag, useAction } from '../components/common'
import { CoverageTable } from '../features/CoverageTable'
import { RegressionView } from '../features/RegressionView'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import { download } from '../services/session'
import { duration, percent, when } from '../services/format'
import type { ExecutionDetail, ExecutionItem } from '../types'
import { t } from '../i18n'

const active = (state?: string) => state === 'Queued' || state === 'Running'

export function ExecutionPage() {
  const { id } = useParams()
  const { data, error, loading } = useApi<ExecutionDetail>(`/executions/${id}`, (d) => (active(d.execution.state) ? 1500 : null))
  const act = useAction()
  const execution = data?.execution

  return (
    <Loadable loading={loading} error={error}>
      {() => (
        <Page
          title={<Space wrap><Link to={`/projects/${data!.project.id}`}>{data!.project.name}</Link><span>{t('{name} run', { name: execution!.mode })}</span><StatusTag status={execution!.state} /></Space>}
          extra={active(execution!.state)
            ? <Button danger icon={<StopOutlined />} onClick={() => act(() => api.post(`/executions/${id}/cancel`), t('Cancellation requested'))}>{t('Cancel execution')}</Button>
            : ['html', 'json', 'xml', 'csv'].map((f) => <Button key={f} icon={<DownloadOutlined />} onClick={() => void act(() => download(`/executions/${id}/report/${f}`, `report.${f}`))}>{f.toUpperCase()}</Button>)}
        >
          {active(execution!.state) && <Progress percent={100} status="active" showInfo={false} />}
          {execution!.warnings.map((w) => <Alert key={w} type="warning" showIcon title={w} />)}
          <Stats items={[
            { title: t('Total'), value: execution!.total },
            { title: t('Passed'), value: execution!.passed },
            { title: t('Failed'), value: execution!.failed },
            { title: t('Skipped'), value: execution!.skipped },
            { title: t('Errors / timeouts'), value: `${execution!.errors} / ${execution!.timedOut}` },
            { title: t('Flaky'), value: execution!.flaky },
            { title: t('Line coverage'), value: percent(execution!.lineCoverage) },
            { title: t('Branch coverage'), value: percent(execution!.branchCoverage) },
            { title: t('Duration'), value: duration(active(execution!.state) ? null : execution!.durationMs) },
            { title: t('Quality gate'), value: <StatusTag status={execution!.gateStatus} /> },
          ]} />
          <Tabs key={active(execution!.state) ? 'live' : 'done'} defaultActiveKey={active(execution!.state) ? 'log' : 'results'} items={[
            { key: 'results', label: t('Results ({count})', { count: data!.items.length }), children: <Results items={data!.items} /> },
            { key: 'log', label: t('Log'), children: <LiveLog id={id!} live={active(execution!.state)} /> },
            { key: 'gate', label: t('Quality gate'), children: <Table rowKey="rule" pagination={false} dataSource={execution!.gateRules} columns={[{ title: t('Rule'), dataIndex: 'rule' }, { title: t('Status'), render: (_, r) => <StatusTag status={r.status} /> }, { title: t('Detail'), dataIndex: 'detail' }]} /> },
            { key: 'regression', label: t('Regression'), children: <RegressionView regression={data!.regression} /> },
            { key: 'coverage', label: t('Coverage'), children: <CoverageTable files={data!.coverage} /> },
            {
              key: 'env', label: t('Environment & artifacts'), children: (
                <Space orientation="vertical" style={{ width: '100%' }}>
                  <Descriptions bordered column={1} size="small" items={[
                    { key: 'id', label: t('Execution ID'), children: id },
                    { key: 'at', label: t('Queued'), children: when(execution!.queuedAt) },
                    ...Object.entries(execution!.environment).map(([key, value]) => ({ key, label: key, children: value })),
                  ]} />
                  <Card size="small" title={t('Artifacts')}>
                    {data!.artifacts.length === 0 ? t('None') : data!.artifacts.map((a) => (
                      <div key={a.id}><Button type="link" size="small" onClick={() => void act(() => download(`/artifacts/${a.id}`, a.name))}>{a.relativePath}</Button> ({Math.ceil(a.size / 1024)} KB)</div>
                    ))}
                  </Card>
                </Space>
              ),
            },
          ]} />
        </Page>
      )}
    </Loadable>
  )
}

function Results({ items }: { items: ExecutionItem[] }) {
  const values = (pick: (i: ExecutionItem) => string) => [...new Set(items.map(pick))].map((v) => ({ text: v, value: v }))
  return (
    <Table rowKey="id" size="small" dataSource={items} scroll={{ x: true }} pagination={{ pageSize: 50, hideOnSinglePage: true }}
      columns={[
        { title: t('Status'), filters: values((i) => i.status), onFilter: (v, i) => i.status === v, render: (_, i) => <Space size={4}><StatusTag status={i.status} />{i.flaky && <StatusTag status="Warning" />}{i.flaky && t('flaky')}</Space> },
        { title: t('Test'), render: (_, i) => i.name, sorter: (a, b) => a.name.localeCompare(b.name) },
        { title: t('Suite'), dataIndex: 'suite' },
        { title: t('Framework'), dataIndex: 'framework', filters: values((i) => i.framework), onFilter: (v, i) => i.framework === v },
        { title: t('Category'), dataIndex: 'category', filters: values((i) => i.category), onFilter: (v, i) => i.category === v },
        { title: t('Duration'), sorter: (a, b) => a.durationMs - b.durationMs, render: (_, i) => duration(i.durationMs) },
      ]}
      expandable={{
        expandedRowRender: (i) => (
          <Space orientation="vertical" style={{ width: '100%' }}>
            {i.errorMessage && <Alert type="error" title={<span style={{ whiteSpace: 'pre-wrap' }}>{i.errorMessage}</span>} />}
            {i.sourceFile && <div>{t('Source:')} {i.sourceFile}{i.sourceLine ? `:${i.sourceLine}` : ''}</div>}
            {i.stackTrace && <><b>{t('Stack trace')}</b><Output text={i.stackTrace} /></>}
            {i.stdOut && <><b>{t('Standard output')}</b><Output text={i.stdOut} /></>}
            {i.stdErr && <><b>{t('Standard error')}</b><Output text={i.stdErr} /></>}
            {i.attempts.length > 1 && <div>{t('Attempts: {list}', { list: i.attempts.map((a) => `#${a.number} ${t(a.status)}`).join(', ') })}</div>}
          </Space>
        ),
      }}
    />
  )
}

function LiveLog({ id, live }: { id: string; live: boolean }) {
  const [text, setText] = useState('')
  const offset = useRef<number>(undefined)
  const box = useRef<HTMLDivElement>(null)
  useEffect(() => {
    let cancelled = false
    let timer: number | undefined
    offset.current = undefined
    setText('')
    const poll = async () => {
      try {
        const chunk = await api.get<{ offset: number; text: string }>(`/executions/${id}/log${offset.current === undefined ? '' : `?offset=${offset.current}`}`)
        if (cancelled) return
        offset.current = chunk.offset
        if (chunk.text) setText((t) => (t + chunk.text).slice(-500_000))
      } catch {
        // The next poll retries; the page itself reports a server that is gone.
      }
      if (live && !cancelled) timer = window.setTimeout(poll, 1000)
    }
    void poll()
    return () => { cancelled = true; window.clearTimeout(timer) }
  }, [id, live])
  useEffect(() => {
    const pre = box.current?.firstElementChild
    if (pre && live) pre.scrollTop = pre.scrollHeight
  }, [text, live])
  return <div ref={box}><Output text={text || t('No log output yet.')} height={520} /></div>
}
