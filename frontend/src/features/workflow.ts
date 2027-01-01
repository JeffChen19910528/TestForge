export const actions = ['goto', 'click', 'fill', 'check', 'uncheck', 'select', 'press', 'expectText', 'expectVisible', 'expectHidden', 'expectValue', 'expectUrl', 'expectTitle', 'screenshot'] as const
export type Action = (typeof actions)[number]

export interface Step { action: string; selector?: string; value?: string; url?: string }

const withSelector = ['click', 'fill', 'check', 'uncheck', 'select', 'press', 'expectText', 'expectVisible', 'expectHidden', 'expectValue']
const withValue = ['fill', 'select', 'press', 'expectText', 'expectValue', 'expectUrl', 'expectTitle']

export const fields = (action: string) => ({
  url: action === 'goto',
  selector: withSelector.includes(action),
  value: withValue.includes(action),
})

/** Keeps only the fields the action uses, so a changed action does not carry stale ones. */
export function clean(step: Step): Step {
  const used = fields(step.action)
  return {
    action: step.action,
    ...(used.url ? { url: step.url ?? '' } : {}),
    ...(used.selector ? { selector: step.selector ?? '' } : {}),
    ...(used.value ? { value: step.value ?? '' } : {}),
  }
}

/** The steps of a definition, or null when the text is not a workflow the form can edit. */
export function readSteps(json: string): Step[] | null {
  try {
    const steps = (JSON.parse(json) as { steps?: unknown }).steps
    return Array.isArray(steps) ? (steps as Step[]) : null
  } catch {
    return null
  }
}

/** Replaces the steps and leaves every other property of the definition as it was. */
export function writeSteps(json: string, steps: Step[]): string {
  return JSON.stringify({ ...(JSON.parse(json) as object), steps }, null, 2)
}
