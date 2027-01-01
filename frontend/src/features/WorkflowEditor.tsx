import { ArrowDownOutlined, ArrowUpOutlined, DeleteOutlined } from '@ant-design/icons'
import { Alert, Button, Input, Segmented, Select, Space } from 'antd'
import { useState } from 'react'
import { actions, clean, fields, readSteps, writeSteps, type Step } from './workflow'
import { t } from '../i18n'

export function WorkflowEditor({ value, onChange }: { value: string; onChange: (definition: string) => void }) {
  const [view, setView] = useState<'Steps' | 'JSON'>('Steps')
  const steps = readSteps(value)
  const set = (next: Step[]) => onChange(writeSteps(value, next))
  const edit = (index: number, change: Partial<Step>) => set(steps!.map((s, i) => (i === index ? clean({ ...s, ...change }) : s)))
  const move = (index: number, by: number) => {
    const next = [...steps!]
    ;[next[index], next[index + by]] = [next[index + by], next[index]]
    set(next)
  }

  return (
    <Space orientation="vertical" style={{ width: '100%' }}>
      <Segmented options={['Steps', 'JSON']} value={view} onChange={(v) => setView(v as 'Steps' | 'JSON')} />
      {view === 'JSON' || steps === null ? (
        <>
          {steps === null && <Alert type="warning" title="This is not valid workflow JSON; fix it here before editing steps." />}
          <Input.TextArea aria-label={t('Workflow JSON')} rows={20} value={value} spellCheck={false} style={{ fontFamily: 'monospace' }} onChange={(e) => onChange(e.target.value)} />
        </>
      ) : (
        <>
          {steps.map((step, i) => {
            const used = fields(step.action)
            const input = (name: 'url' | 'selector' | 'value', label: string, width: number) => (
              <Input aria-label={`Step ${i + 1} ${name}`} placeholder={label} style={{ width }} value={step[name] ?? ''} onChange={(e) => edit(i, { [name]: e.target.value })} />
            )
            return (
              <Space key={i} wrap>
                <span style={{ display: 'inline-block', width: 24 }}>{i + 1}.</span>
                <Select aria-label={`Step ${i + 1} action`} style={{ width: 160 }} value={step.action} options={actions.map((a) => ({ value: a }))} onChange={(action) => edit(i, { action })} />
                {used.url && input('url', 'http://localhost:3000/', 420)}
                {used.selector && input('selector', 'CSS or text selector', 240)}
                {used.value && input('value', 'Value', 240)}
                <Button aria-label={`Move step ${i + 1} up`} icon={<ArrowUpOutlined />} disabled={i === 0} onClick={() => move(i, -1)} />
                <Button aria-label={`Move step ${i + 1} down`} icon={<ArrowDownOutlined />} disabled={i === steps.length - 1} onClick={() => move(i, 1)} />
                <Button aria-label={`Delete step ${i + 1}`} danger icon={<DeleteOutlined />} onClick={() => set(steps.filter((_, x) => x !== i))} />
              </Space>
            )
          })}
          <Button onClick={() => set([...steps, { action: 'click', selector: '' }])}>{t('Add step')}</Button>
        </>
      )}
    </Space>
  )
}
