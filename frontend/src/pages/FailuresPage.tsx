import { Alert, Card, Col, Row, Space, Table } from 'antd'
import { Link } from 'react-router-dom'
import { Loadable, Output, Page, StatusTag } from '../components/common'
import { useApi } from '../hooks/useApi'
import { when } from '../services/format'
import type { ExecutionItem } from '../types'
import { t } from '../i18n'

interface Failures {
  failures: { item: ExecutionItem & { executionId: string }; project: string; failureCount: number; executions: number }[]
  groups: { dimension: string; value: string; count: number }[]
  flaky: { testId: string; key: string; framework: string; executions: number; passes: number; failures: number; failureRate: number; retried: number; transitions: number }[]
  window: number
}

export function FailuresPage() {
  const { data, error, loading } = useApi<Failures>('/failures')
  return (
    <Page title={t('Failure center')}>
      <Loadable loading={loading} error={error}>
        {() => (
          <>
            <Row gutter={[12, 12]}>
              {['Project', 'Framework', 'Category', 'Error type', 'Exception type', 'Source'].map((dimension) => (
                <Col xs={24} md={12} xl={8} key={dimension}>
                  <Card size="small" title={`By ${dimension.toLowerCase()}`}>
                    {data!.groups.filter((g) => g.dimension === dimension).slice(0, 6).map((g) => <div key={g.value} style={{ display: 'flex', justifyContent: 'space-between', gap: 8 }}><span>{g.value}</span><b>{g.count}</b></div>)}
                    {data!.groups.length === 0 && 'No failures'}
                  </Card>
                </Col>
              ))}
            </Row>
            <Card title={t('Currently failing tests ({count})', { count: data!.failures.length })} size="small">
              <Table size="small" rowKey={(r) => r.item.id} dataSource={data!.failures} scroll={{ x: true }} columns={[
                { title: t('Status'), render: (_, r) => <StatusTag status={r.item.status} /> },
                { title: t('Test'), render: (_, r) => <Link to={`/executions/${r.item.executionId}`}>{r.item.name}</Link> },
                { title: t('Project'), dataIndex: 'project' },
                { title: t('Framework'), render: (_, r) => r.item.framework },
                { title: t('Failed'), render: (_, r) => t('{failed} of {runs} runs', { failed: r.failureCount, runs: r.executions }) },
                { title: t('Last seen'), render: (_, r) => when(r.item.startedAt) },
              ]} expandable={{
                expandedRowRender: (r) => (
                  <Space orientation="vertical" style={{ width: '100%' }}>
                    <Alert type="error" title={<span style={{ whiteSpace: 'pre-wrap' }}>{r.item.errorMessage}</span>} />
                    {r.item.stackTrace && <Output text={r.item.stackTrace} />}
                  </Space>
                ),
              }} />
            </Card>
            <Card title={t('Flaky tests (last {window} results)', { window: data!.window })} size="small">
              <Table size="small" rowKey="testId" dataSource={data!.flaky} scroll={{ x: true }} locale={{ emptyText: t('No flaky tests detected') }} columns={[
                { title: t('Test'), dataIndex: 'key' }, { title: t('Framework'), dataIndex: 'framework' }, { title: t('Runs'), dataIndex: 'executions' },
                { title: t('Passed'), dataIndex: 'passes' }, { title: t('Failed'), dataIndex: 'failures' },
                { title: t('Failure rate'), render: (_, f) => `${Math.round(f.failureRate * 100)}%` },
                { title: t('Passed on retry'), dataIndex: 'retried' }, { title: t('Status changes'), dataIndex: 'transitions' },
              ]} />
            </Card>
          </>
        )}
      </Loadable>
    </Page>
  )
}
