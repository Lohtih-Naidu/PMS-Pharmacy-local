export const DEMO_WORK_EMAIL_REGEX =
  /^[A-Za-z][A-Za-z0-9_%+-]*(?:\.[A-Za-z0-9_%+-]+)*@(?:[A-Za-z0-9](?:[A-Za-z0-9-]*[A-Za-z0-9])?\.)+[A-Za-z]{2,}$/

/**
 * Validates the Work Email Address field on the Request Your Demo form.
 * Trims leading/trailing whitespace without altering the caller's value.
 */
export function validateDemoWorkEmail(value) {
  const trimmed = String(value ?? '').trim()

  if (!trimmed) {
    return 'Work email address is required.'
  }

  if (/\s/.test(trimmed)) {
    return 'Email address must not contain spaces.'
  }

  if (/^\d/.test(trimmed)) {
    return 'Email address must start with a letter.'
  }

  if (!DEMO_WORK_EMAIL_REGEX.test(trimmed)) {
    return 'Please enter a valid email address.'
  }

  return ''
}
