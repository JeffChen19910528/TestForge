import { Alert, Card, Space } from 'antd'
import { Link } from 'react-router-dom'
import type { ItemRef, Regression } from '../types'
import { t } from '../i18n'

export function RegressionView({ regression }: { regression: Regression }) {
  const groups: [string, ItemRef[]][] = [
    ['Newly failing', regression.newFailures], ['Fixed', regression.fixed], ['Newly skipped', regression.newSkipped],
    ['New infrastructure errors', regression.newInfrastructureErrors], ['Significantly slower', regression.slower],
  ]
  const delta = (v: number | null) => (v === null ? t('not comparable') : t('{value} points', { value: `${v >= 0 ? '+' : ''}${v.toFixed(1)}` }))
  return (
    <Space orientation="vertical" style={{ width: '100%' }}>
      {regression.limitations.map((l) => <Alert key={l} type="warning" showIcon title={l} />)}
      {regression.baselineId && <div>{t('Baseline:')} <Link to={`/executions/${regression.baselineId}`}>{regression.baselineId}</Link></div>}
      <div>{t('Line coverage: {line}; branch coverage: {branch}', { line: delta(regression.lineCoverageDelta), branch: delta(regression.branchCoverageDelta) })}</div>
      {groups.map(([title, list]) => (
        <Card key={title} size="small" title={`${t(title as string)} (${list.length})`}>
          {list.length === 0 ? t('None') : list.map((r) => <div key={r.framework + r.target + r.key}>[{r.framework}] {r.key} {r.detail && `- ${r.detail}`}</div>)}
        </Card>
      ))}
    </Space>
  )
}
