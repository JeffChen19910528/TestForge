import { Card, Empty, Table } from 'antd'
import { Link } from 'react-router-dom'
import { Loadable, Page, Stats, StatusTag } from '../components/common'
import { useApi } from '../hooks/useApi'
import { duration, percent, when } from '../services/format'
import type { Execution } from '../types'
import { t } from '../i18n'

interface Overview {
  projects: number
  tests: number
  passed: number
  failed: number
  skipped: number
  lineCoverage: number | null
  latest: Execution | null
  rows: { project: { id: string; name: string }; tests: number; latest: Execution | null }[]
}

export function OverviewPage() {
  const { data, error, loading } = useApi<Overview>('/overview', () => 5000)
  return (
    <Page title={t('Overview')}>
      <Loadable loading={loading} error={error}>
        {() => data!.projects === 0 ? (
          <Empty description={t('No projects registered yet')}><Link to="/projects">{t('Add a project')}</Link></Empty>
        ) : (
          <>
            <Stats items={[
              { title: t('Registered projects'), value: data!.projects },
              { title: t('Test cases'), value: data!.tests },
              { title: t('Passed'), value: data!.passed },
              { title: t('Failed'), value: data!.failed },
              { title: t('Skipped'), value: data!.skipped },
              { title: t('Line coverage'), value: percent(data!.lineCoverage) },
              { title: t('Latest status'), value: data!.latest ? <StatusTag status={data!.latest.state} /> : '-' },
              { title: t('Latest duration'), value: duration(data!.latest?.durationMs) },
              { title: t('Latest quality gate'), value: data!.latest ? <StatusTag status={data!.latest.gateStatus} /> : '-' },
            ]} />
            <Card title="Projects (latest execution of each)">
              <Table rowKey={(r) => r.project.id} dataSource={data!.rows} pagination={false} scroll={{ x: true }} columns={[
                { title: t('Project'), render: (_, r) => <Link to={`/projects/${r.project.id}`}>{r.project.name}</Link> },
                { title: t('Tests'), dataIndex: 'tests' },
                { title: t('Passed'), render: (_, r) => r.latest?.passed ?? '-' },
                { title: t('Failed'), render: (_, r) => (r.latest ? r.latest.failed + r.latest.timedOut + r.latest.errors : '-') },
                { title: t('Coverage'), render: (_, r) => percent(r.latest?.lineCoverage) },
                { title: t('Quality gate'), render: (_, r) => (r.latest ? <StatusTag status={r.latest.gateStatus} /> : '-') },
                { title: t('Last run'), render: (_, r) => (r.latest ? <Link to={`/executions/${r.latest.id}`}>{when(r.latest.queuedAt)}</Link> : t('never')) },
              ]} />
            </Card>
          </>
        )}
      </Loadable>
    </Page>
  )
}
