import { Card, Empty, Space, Table } from 'antd'
import { Bar, BarChart, CartesianGrid, Legend, Line, LineChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { duration } from '../../services/format'
import { t } from '../../i18n'

export interface Analytics {
  pipelines: number; active: number; passed: number; failed: number; cancelled: number; total: number
  successRate: number | null; averageDurationMs: number | null
  days: { date: string; passed: number; failed: number; other: number; averageBuildMs: number | null; averageTestMs: number | null }[]
  mostFailing: { pipeline: string; job: string; failures: number; runs: number }[]
}

export function AnalyticsView({ data }: { data: Analytics }) {
  if (data.total === 0) return <Empty description={t('No runs in the last 30 days.')} />
  const seconds = data.days.map((d) => ({ date: d.date, build: d.averageBuildMs === null ? null : d.averageBuildMs / 1000, test: d.averageTestMs === null ? null : d.averageTestMs / 1000 }))
  return (
    <Space orientation="vertical" style={{ width: '100%' }}>
      <Card size="small" title="Runs per day (last 30 days)">
        <ResponsiveContainer width="100%" height={240}>
          <BarChart data={data.days}>
            <CartesianGrid strokeOpacity={0.3} vertical={false} />
            <XAxis dataKey="date" />
            <YAxis allowDecimals={false} />
            <Tooltip />
            <Legend />
            <Bar dataKey="passed" name="Passed" stackId="runs" fill="#0ca30c" maxBarSize={32} stroke="#fff" />
            <Bar dataKey="failed" name="Failed" stackId="runs" fill="#d03b3b" maxBarSize={32} stroke="#fff" />
            <Bar dataKey="other" name="Other" stackId="runs" fill="#8c8c8c" maxBarSize={32} stroke="#fff" />
          </BarChart>
        </ResponsiveContainer>
      </Card>
      <Card size="small" title="Average build and test time per run (seconds)">
        <ResponsiveContainer width="100%" height={240}>
          <LineChart data={seconds}>
            <CartesianGrid strokeOpacity={0.3} vertical={false} />
            <XAxis dataKey="date" />
            <YAxis />
            <Tooltip formatter={(v) => duration(Number(v) * 1000)} />
            <Legend />
            <Line dataKey="build" name="Build" stroke="#2a78d6" strokeWidth={2} connectNulls />
            <Line dataKey="test" name="Test" stroke="#eb6834" strokeWidth={2} connectNulls />
          </LineChart>
        </ResponsiveContainer>
      </Card>
      <Card size="small" title={t('Most often failing jobs')}>
        <Table size="small" pagination={false} rowKey={(r) => r.pipeline + r.job} dataSource={data.mostFailing}
          columns={[{ title: t('Pipeline'), dataIndex: 'pipeline' }, { title: t('Job'), dataIndex: 'job' }, { title: t('Failures'), dataIndex: 'failures' }, { title: t('Runs'), dataIndex: 'runs' }]} />
      </Card>
    </Space>
  )
}
