import { Card, Empty, Select, Table } from 'antd'
import { useState } from 'react'
import { Bar, BarChart, CartesianGrid, Legend, Line, LineChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { Loadable, Page, Stats } from '../components/common'
import { CoverageTable } from '../features/CoverageTable'
import { useApi } from '../hooks/useApi'
import { percent, ratio, when } from '../services/format'
import type { CoverageFile, Execution, Project } from '../types'
import { t } from '../i18n'

interface Coverage {
  latest: Execution | null
  files: CoverageFile[]
  trend: { id: string; startedAt: string; line: number | null; branch: number | null }[]
}

function byModule(files: CoverageFile[]) {
  const modules = new Map<string, { module: string; covered: number; total: number }>()
  for (const f of files) {
    const m = modules.get(f.module) ?? { module: f.module, covered: 0, total: 0 }
    m.covered += f.linesCovered
    m.total += f.linesTotal
    modules.set(f.module, m)
  }
  return [...modules.values()].map((m) => ({ ...m, line: ratio(m.covered, m.total) }))
}

export function CoveragePage() {
  const projects = useApi<Project[]>('/projects')
  const [chosen, setChosen] = useState<string>()
  const id = chosen ?? projects.data?.[0]?.id
  const { data, error, loading } = useApi<Coverage>(id ? `/projects/${id}/coverage` : null)
  return (
    <Page title={t('Coverage')} extra={<Select style={{ width: 240 }} value={id} placeholder={t('Project')} onChange={setChosen} options={projects.data?.map((p) => ({ value: p.id, label: p.name }))} />}>
      <Loadable loading={loading || projects.loading} error={error ?? projects.error}>
        {() => !data?.latest ? <Empty description={t('No full run (all or regression) has measured coverage for this project. Unavailable is not zero.')} /> : (
          <>
            <Stats items={[
              { title: t('Line coverage'), value: percent(data.latest.lineCoverage) },
              { title: t('Branch coverage'), value: percent(data.latest.branchCoverage) },
              { title: t('Files'), value: data.files.length },
              { title: t('Uncovered files'), value: data.files.filter((f) => f.linesTotal > 0 && f.linesCovered === 0).length },
              { title: t('Below 50% lines'), value: data.files.filter((f) => f.linesTotal > 0 && f.linesCovered / f.linesTotal < 0.5).length },
            ]} />
            <Card title={t('Trend')} size="small">
              <ResponsiveContainer width="100%" height={240}>
                <LineChart data={data.trend.map((t) => ({ ...t, at: when(t.startedAt) }))}>
                  <CartesianGrid strokeDasharray="3 3" />
                  <XAxis dataKey="at" tick={{ fontSize: 11 }} />
                  <YAxis domain={[0, 100]} unit="%" />
                  <Tooltip />
                  <Legend />
                  {/* Runs without a measurement leave a gap rather than dropping to zero. */}
                  <Line dataKey="line" name="Line" stroke="#2f54eb" isAnimationActive={false} />
                  <Line dataKey="branch" name="Branch" stroke="#13a8a8" isAnimationActive={false} />
                </LineChart>
              </ResponsiveContainer>
            </Card>
            <Card title={t('By module')} size="small">
              <ResponsiveContainer width="100%" height={Math.max(160, byModule(data.files).length * 32)}>
                <BarChart data={byModule(data.files)} layout="vertical">
                  <XAxis type="number" domain={[0, 100]} unit="%" />
                  <YAxis type="category" dataKey="module" width={180} />
                  <Tooltip />
                  <Bar dataKey="line" name="Line coverage" fill="#2f54eb" isAnimationActive={false} />
                </BarChart>
              </ResponsiveContainer>
              <Table size="small" rowKey="module" pagination={false} dataSource={byModule(data.files)}
                columns={[{ title: t('Module'), dataIndex: 'module' }, { title: t('Lines'), render: (_, m) => `${m.covered}/${m.total}` }, { title: t('Coverage'), render: (_, m) => percent(m.line) }]} />
            </Card>
            <Card title={t('Files')} size="small"><CoverageTable files={data.files} /></Card>
          </>
        )}
      </Loadable>
    </Page>
  )
}
