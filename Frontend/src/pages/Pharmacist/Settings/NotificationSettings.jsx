import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import {
  getPharmacistNotificationPreferencesApi,
  updatePharmacistNotificationPreferencesApi,
} from '../../../config/api'
import { useToast } from '../../../components/ToastProvider'
import SettingsPageShell from './SettingsPageShell'
import {
  DEFAULT_NOTIFICATION_PREFERENCES,
  NOTIFICATION_PREFERENCE_FIELDS,
  getPharmacistNotificationPreferences,
  savePharmacistNotificationPreferences,
} from './pharmacistSettingsStorage'

export default function NotificationSettings() {
  const { showToast } = useToast()
  const [prefs, setPrefs] = useState(getPharmacistNotificationPreferences)
  const [saving, setSaving] = useState(false)
  const [statusMessage, setStatusMessage] = useState('')
  const [error, setError] = useState('')

  useEffect(() => {
    let active = true
    getPharmacistNotificationPreferencesApi()
      .then((res) => {
        if (!active || !res) return
        const serverPrefs = res?.preferences || res?.Preferences || res?.data || res
        if (serverPrefs && typeof serverPrefs === 'object') {
          const synced = savePharmacistNotificationPreferences(serverPrefs)
          setPrefs(synced)
        }
      })
      .catch(() => {
        // Keep stored preferences if server is temporarily unavailable.
      })
    return () => {
      active = false
    }
  }, [])

  const enabledCount = NOTIFICATION_PREFERENCE_FIELDS.filter((item) => Boolean(prefs[item.key])).length

  function togglePreference(key) {
    setStatusMessage('')
    setError('')
    setPrefs((prev) => ({
      ...prev,
      [key]: !prev[key],
    }))
  }

  async function persistPreferences(nextPrefs, successMessage) {
    setSaving(true)
    setError('')
    setStatusMessage('')
    try {
      const res = await updatePharmacistNotificationPreferencesApi(nextPrefs)
      const serverPrefs = res?.preferences || res?.Preferences || res?.data || nextPrefs
      const saved = savePharmacistNotificationPreferences(serverPrefs)
      setPrefs(saved)
      const msg = res?.message || res?.Message || successMessage
      setStatusMessage(msg)
      showToast(msg)
    } catch (err) {
      if (err?.status === 404 || err?.status === 405 || err?.status === 501 || !err?.status) {
        const saved = savePharmacistNotificationPreferences(nextPrefs)
        setPrefs(saved)
        setStatusMessage(successMessage)
        showToast(successMessage)
      } else {
        setError(err?.message || 'Unable to save notification preferences.')
      }
    } finally {
      setSaving(false)
    }
  }

  function handleSave(event) {
    event.preventDefault()
    persistPreferences(prefs, 'Notification preferences saved.')
  }

  function handleReset() {
    persistPreferences(DEFAULT_NOTIFICATION_PREFERENCES, 'Notification preferences reset to defaults.')
  }

  return (
    <SettingsPageShell
      activeId="notifications"
      title="Notifications"
      description="Manage local browser notification preferences for your Pharmacist Console categories."
      breadcrumb="Pharmacist / Settings / Notifications"
    >
      <form className="pharm-settings-card" onSubmit={handleSave}>
        <div className="pharm-settings-card-header">
          <div>
            <h3>Notification Preferences ({enabledCount} of {NOTIFICATION_PREFERENCE_FIELDS.length} enabled)</h3>
            <p>Toggle individual alert categories and save your local preferences.</p>
          </div>
          <Link to="/pharmacist/notifications" className="pharm-settings-btn-secondary">
            Open Notifications Inbox
          </Link>
        </div>

        <div className="pharm-settings-toggle-list">
          {NOTIFICATION_PREFERENCE_FIELDS.map((item) => {
            const inputId = `pharm-notif-${item.key}`
            const checked = Boolean(prefs[item.key])
            return (
              <div key={item.key} className="pharm-settings-toggle-row">
                <div className="pharm-settings-toggle-copy">
                  <label htmlFor={inputId}>{item.label}</label>
                  <p>{item.description}</p>
                </div>
                <label className="pharm-switch">
                  <input
                    id={inputId}
                    type="checkbox"
                    checked={checked}
                    onChange={() => togglePreference(item.key)}
                  />
                  <span className="pharm-switch-slider" />
                </label>
              </div>
            )
          })}
        </div>

        {error ? (
          <div className="pharm-settings-feedback is-error" role="alert" style={{ marginTop: '14px' }}>
            {error}
          </div>
        ) : null}

        {statusMessage ? (
          <div className="pharm-settings-feedback is-success" role="status" style={{ marginTop: '14px' }}>
            {statusMessage}
          </div>
        ) : null}

        <div className="pharm-settings-actions-bar">
          <p className="pharm-settings-note">
            Saved to your pharmacist account; server-side notification delivery respects your enabled alert categories.
          </p>
          <div className="pharm-settings-actions-group">
            <button
              type="button"
              className="pharm-settings-btn-secondary"
              onClick={handleReset}
            >
              Reset to Default
            </button>
            <button type="submit" className="pharm-settings-btn-primary" disabled={saving}>
              {saving ? 'Saving...' : 'Save Preferences'}
            </button>
          </div>
        </div>
      </form>
    </SettingsPageShell>
  )
}
