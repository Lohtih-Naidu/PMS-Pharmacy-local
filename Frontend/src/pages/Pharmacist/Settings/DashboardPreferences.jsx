import { useEffect, useState } from 'react'
import {
  getPharmacistWorkspacePreferencesApi,
  updatePharmacistWorkspacePreferencesApi,
} from '../../../config/api'
import { useToast } from '../../../components/ToastProvider'
import SettingsPageShell from './SettingsPageShell'
import {
  ITEMS_PER_PAGE_OPTIONS,
  LANDING_PAGE_OPTIONS,
  getPharmacistDashboardPreferences,
  resetPharmacistDashboardPreferences,
  savePharmacistDashboardPreferences,
} from './pharmacistSettingsStorage'

const DISPLAY_TOGGLES = [
  {
    key: 'showGreetingCard',
    label: 'Show Welcome Greeting Banner',
    description: 'Display the pharmacist welcome banner at the top of the dashboard.',
  },
  {
    key: 'showQuickActions',
    label: 'Show Quick Action Shortcuts',
    description: 'Display quick navigation cards for Dispensing, Medicines, Bills, and Returns.',
  },
  {
    key: 'autoRefreshDashboard',
    label: 'Auto-Refresh Live Queue',
    description: 'Automatically refresh pending prescriptions and alerts every 30 seconds.',
  },
  {
    key: 'highlightUrgentAlerts',
    label: 'Highlight Urgent & Expiry Alerts',
    description: 'Emphasize urgent prescriptions and near-expiry medicine notices on the dashboard.',
  },
]

const DENSITY_OPTIONS = [
  {
    value: 'comfortable',
    label: 'Comfortable',
    description: 'Standard row spacing for easier scanning.',
  },
  {
    value: 'compact',
    label: 'Compact',
    description: 'Tighter row padding to fit more table rows on screen.',
  },
]

export default function DashboardPreferences() {
  const { showToast } = useToast()
  const [prefs, setPrefs] = useState(getPharmacistDashboardPreferences)
  const [saving, setSaving] = useState(false)
  const [statusMessage, setStatusMessage] = useState('')

  useEffect(() => {
    let active = true
    getPharmacistWorkspacePreferencesApi()
      .then((res) => {
        if (!active || !res) return
        const p = res?.preferences || res?.Preferences || res?.data || res
        if (p && typeof p === 'object') {
          const synced = savePharmacistDashboardPreferences({
            defaultLandingPage: p.defaultLandingPage ?? p.DefaultLandingPage,
            tableDensity: p.tableDensity ?? p.TableDensity,
            itemsPerPage: p.itemsPerPage ?? p.ItemsPerPage,
            showGreetingCard: p.showGreetingCard ?? p.ShowGreetingCard,
            showQuickActions: p.showQuickActions ?? p.ShowQuickActions,
            autoRefreshDashboard: p.autoRefreshDashboard ?? p.AutoRefreshDashboard,
            highlightUrgentAlerts: p.highlightUrgentAlerts ?? p.HighlightUrgentAlerts,
          })
          setPrefs(synced)
        }
      })
      .catch(() => {})
    return () => {
      active = false
    }
  }, [])

  async function handleSave(event) {
    event.preventDefault()
    setSaving(true)
    try {
      const saved = savePharmacistDashboardPreferences(prefs)
      setPrefs(saved)
      await updatePharmacistWorkspacePreferencesApi(saved).catch(() => {})
      const msg = 'Dashboard preferences saved and applied.'
      setStatusMessage(msg)
      showToast(msg)
    } finally {
      setSaving(false)
    }
  }

  async function handleReset() {
    const defaults = resetPharmacistDashboardPreferences()
    setPrefs(defaults)
    await updatePharmacistWorkspacePreferencesApi(defaults).catch(() => {})
    const msg = 'Dashboard preferences reset to defaults.'
    setStatusMessage(msg)
    showToast(msg)
  }

  return (
    <SettingsPageShell
      activeId="preferences"
      title="Dashboard Preferences"
      description="Configure your default landing page, table density, items per page, and dashboard display widgets."
      breadcrumb="Pharmacist / Settings / Dashboard Preferences"
    >
      <form className="pharm-settings-card" onSubmit={handleSave}>
        <div className="pharm-settings-card-header">
          <div>
            <h3>Workspace &amp; Table Layout</h3>
            <p>Tailor how your Pharmacist Console opens and displays paginated tables.</p>
          </div>
        </div>

        <div className="pharm-settings-form-grid">
          <div className="pharm-settings-field">
            <label htmlFor="pharm-pref-landing">Default Landing Page</label>
            <select
              id="pharm-pref-landing"
              value={prefs.defaultLandingPage}
              onChange={(event) => {
                setStatusMessage('')
                setPrefs((prev) => ({ ...prev, defaultLandingPage: event.target.value }))
              }}
            >
              {LANDING_PAGE_OPTIONS.map((option) => (
                <option key={option.value} value={option.value}>
                  {option.label}
                </option>
              ))}
            </select>
            <small>Screen opened automatically after signing in as a pharmacist.</small>
          </div>

          <div className="pharm-settings-field">
            <label htmlFor="pharm-pref-page-size">Items Per Page</label>
            <select
              id="pharm-pref-page-size"
              value={prefs.itemsPerPage}
              onChange={(event) => {
                setStatusMessage('')
                setPrefs((prev) => ({ ...prev, itemsPerPage: Number(event.target.value) }))
              }}
            >
              {ITEMS_PER_PAGE_OPTIONS.map((size) => (
                <option key={size} value={size}>
                  {size} items per page
                </option>
              ))}
            </select>
            <small>Applied to paginated pharmacist lists (Medicines &amp; Return History).</small>
          </div>
        </div>

        <div className="pharm-settings-field" style={{ marginTop: '18px' }}>
          <label id="pharm-pref-density-label">Table Density</label>
          <div
            className="pharm-option-cards"
            role="radiogroup"
            aria-labelledby="pharm-pref-density-label"
          >
            {DENSITY_OPTIONS.map((option) => {
              const isSelected = prefs.tableDensity === option.value
              const inputId = `pharm-density-${option.value}`
              return (
                <label
                  key={option.value}
                  htmlFor={inputId}
                  className={`pharm-option-card${isSelected ? ' is-selected' : ''}`}
                >
                  <div>
                    <strong style={{ display: 'block', fontSize: '14px' }}>{option.label}</strong>
                    <small style={{ color: 'var(--pms-muted, #5e7983)', fontSize: '12px' }}>
                      {option.description}
                    </small>
                  </div>
                  <input
                    id={inputId}
                    type="radio"
                    name="pharmacist-table-density"
                    value={option.value}
                    checked={isSelected}
                    onChange={() => {
                      setStatusMessage('')
                      setPrefs((prev) => ({ ...prev, tableDensity: option.value }))
                    }}
                  />
                </label>
              )
            })}
          </div>
        </div>

        <div className="pharm-settings-card-header" style={{ marginTop: '24px' }}>
          <div>
            <h3>Dashboard Display Preferences</h3>
            <p>Choose which sections and live behaviors appear on your Pharmacist Dashboard.</p>
          </div>
        </div>

        <div className="pharm-settings-toggle-list">
          {DISPLAY_TOGGLES.map((toggle) => {
            const inputId = `pharm-pref-${toggle.key}`
            return (
              <div key={toggle.key} className="pharm-settings-toggle-row">
                <div className="pharm-settings-toggle-copy">
                  <label htmlFor={inputId}>{toggle.label}</label>
                  <p>{toggle.description}</p>
                </div>
                <label className="pharm-switch">
                  <input
                    id={inputId}
                    type="checkbox"
                    checked={Boolean(prefs[toggle.key])}
                    onChange={() => {
                      setStatusMessage('')
                      setPrefs((prev) => ({ ...prev, [toggle.key]: !prev[toggle.key] }))
                    }}
                  />
                  <span className="pharm-switch-slider" />
                </label>
              </div>
            )
          })}
        </div>

        {statusMessage ? (
          <div className="pharm-settings-feedback is-success" role="status" style={{ marginTop: '14px' }}>
            {statusMessage}
          </div>
        ) : null}

        <div className="pharm-settings-actions-bar">
          <p className="pharm-settings-note">
            Dashboard preferences are saved to your pharmacist account and synced across sessions.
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
