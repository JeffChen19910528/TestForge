import { Alert, Button, Card, Col, Input, InputNumber, Row, Select, Space, Tabs } from 'antd'
import { useState } from 'react'
import { categories } from '../types'
import { fromForm, toForm, type ApiTestForm } from './apiSuite'
import { t } from '../i18n'

export function ApiSuiteEditor({ value, onChange }: { value: string; onChange: (json: string) => void }) {
  return (
    <Tabs items={[
      { key: 'form', label: t('Form'), children: <FormEditor value={value} onChange={onChange} /> },
      {
        key: 'json', label: 'JSON', children: <Input.TextArea aria-label={t('Suite JSON')} rows={22} value={value} spellCheck={false}
          style={{ fontFamily: 'monospace' }} onChange={(e) => onChange(e.target.value)} />,
      },
    ]} destroyOnHidden />
  )
}

function FormEditor({ value, onChange }: { value: string; onChange: (json: string) => void }) {
  const [state, setState] = useState(() => {
    try { return { form: toForm(value), error: '' } } catch (e) { return { form: undefined, error: (e as Error).message } }
  })
  if (!state.form) return <Alert type="error" title={t('The JSON cannot be shown as a form: {error}', { error: state.error })} />
  const form = state.form
  // Incomplete input (half-typed JSON in a field) stays on screen with an error until it parses.
  const update = (next: typeof form) => {
    try {
      onChange(fromForm(next))
      setState({ form: next, error: '' })
    } catch (e) {
      setState({ form: next, error: (e as Error).message })
    }
  }
  const test = (index: number, patch: Partial<ApiTestForm>) => update({ ...form, tests: form.tests.map((item, i) => (i === index ? { ...item, ...patch } : item)) })
  const area = (index: number, key: 'headers' | 'query' | 'body' | 'assertions', label: string, placeholder: string) => (
    <Col xs={24} md={12}>
      <div>{label}</div>
      <Input.TextArea aria-label={label} autoSize={{ minRows: 2, maxRows: 8 }} placeholder={placeholder} value={form.tests[index][key]}
        style={{ fontFamily: 'monospace' }} onChange={(e) => test(index, { [key]: e.target.value })} />
    </Col>
  )
  return (
    <Space orientation="vertical" style={{ width: '100%' }}>
      {state.error && <Alert type="error" title={t('Not saved yet: {error}', { error: state.error })} />}
      <Input addonBefore={t('Base URL')} aria-label={t('Base URL')} value={form.baseUrl} onChange={(e) => update({ ...form, baseUrl: e.target.value })} />
      {form.tests.map((item, i) => (
        <Card key={i} size="small" title={item.name || t('Request {number}', { number: i + 1 })}
          extra={<Button size="small" danger onClick={() => update({ ...form, tests: form.tests.filter((_, x) => x !== i) })}>{t('Remove')}</Button>}>
          <Row gutter={[8, 8]}>
            <Col xs={24} md={12}><Input addonBefore={t('Name')} aria-label={t('Test name')} value={item.name} onChange={(e) => test(i, { name: e.target.value })} /></Col>
            <Col xs={12} md={6}><Select aria-label={t('Category')} style={{ width: '100%' }} value={item.category} onChange={(category) => test(i, { category })} options={categories.map((c) => ({ value: c }))} /></Col>
            <Col xs={12} md={6}><InputNumber addonBefore={t('Status')} aria-label={t('Expected status')} style={{ width: '100%' }} value={item.status} onChange={(status) => test(i, { status })} /></Col>
            <Col xs={8} md={4}><Select aria-label={t('HTTP method')} style={{ width: '100%' }} value={item.method} onChange={(method) => test(i, { method })}
              options={['GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'HEAD', 'OPTIONS'].map((m) => ({ value: m }))} /></Col>
            <Col xs={16} md={20}><Input aria-label="URL" placeholder="/path or full URL; {{name}} for variables" value={item.url} onChange={(e) => test(i, { url: e.target.value })} /></Col>
            {area(i, 'headers', 'Headers (KEY=value per line)', 'Authorization=Bearer {{token}}')}
            {area(i, 'query', 'Query parameters (KEY=value per line)', 'page=1')}
            {area(i, 'body', 'Request body', '{ "name": "value" }')}
            {area(i, 'assertions', 'JSON assertions', '[{ "path": "$.id", "op": "exists" }]')}
          </Row>
        </Card>
      ))}
      <Button onClick={() => update({ ...form, tests: [...form.tests, { name: `request ${form.tests.length + 1}`, category: 'Api', method: 'GET', url: '/', headers: '', query: '', body: '', status: 200, assertions: '', rest: {} }] })}>{t('Add request')}</Button>
    </Space>
  )
}
