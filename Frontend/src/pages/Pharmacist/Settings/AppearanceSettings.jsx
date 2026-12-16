import { useEffect, useState } from 'react'
import {
  getPharmacistWorkspacePreferencesApi,
  updatePharmacistWorkspacePreferencesApi,
} from '../../../config/api'
import { useToast } from '../../../components/ToastProvider'
import {
  PMS_THEMES,
  getStoredColorMode,
  getStoredCustomColor,
  getStoredTheme,
  resolveColorMode,
  saveColorModePreference,
  saveThemePreference,
  supportsSystemColorScheme,
} from '../../../components/themeManager'
import SettingsPageShell from './SettingsPageShell'

const COLOR_MODES = [
  {
    id: 'light',
    title: 'Light Mode',
    description: 'Bright clinical white cards with crisp teal accents for daytime shifts.',
  },
  {
    id: 'dark',
    title: 'Dark Mode',
    description: 'Low-glare dark surfaces designed for comfortable low-light viewing.',
  },
  {
    id: 'system',
    title: 'System Default',
    description: 'Automatically matches your device operating system appearance preference.',
  },
]

export default function AppearanceSettings() {
  const { showToast } = useToast()
  const systemSupported = supportsSystemColorScheme()
  const [colorMode, setColorMode] = useState(getStoredColorMode)
  const [selectedTheme, setSelectedTheme] = useState(getStoredTheme)
  const [customColor, setCustomColor] = useState(getStoredCustomColor)

  useEffect(() => {
    let active = true
    getPharmacistWorkspacePreferencesApi()
      .then((res) => {
        if (!active || !res) return
        const p = res?.preferences || res?.Preferences || res?.data || res
        if (p && typeof p === 'object') {
          const mode = p.colorMode ?? p.ColorMode
          const themeId = p.themeId ?? p.ThemeId
          if (mode) {
            setColorMode(mode)
            saveColorModePreference(mode)
          }
          if (themeId) {
            setSelectedTheme(themeId)
            saveThemePreference(themeId)
          }
        }
      })
      .catch(() => {})

    function syncTheme() {
      setColorMode(getStoredColorMode())
      setSelectedTheme(getStoredTheme())
      setCustomColor(getStoredCustomColor())
    }
    window.addEventListener('pms:theme-changed', syncTheme)
    window.addEventListener('storage', syncTheme)
    return () => {
      active = false
      window.removeEventListener('pms:theme-changed', syncTheme)
      window.removeEventListener('storage', syncTheme)
    }
  }, [])

  const resolvedMode = resolveColorMode(colorMode)
  const activePreset = PMS_THEMES.find((item) => item.id === selectedTheme) || PMS_THEMES[6]
  const previewAccent = selectedTheme === 'custom' ? customColor : activePreset.accent
  const previewStrong = selectedTheme === 'custom' ? customColor : activePreset.strong
  const isDarkPreview = resolvedMode === 'dark'

  const previewTokens = isDarkPreview
    ? {
        bg: '#0b1520',
        sidebar: '#0f1c29',
        surface: '#122130',
        border: '#23384c',
        text: '#e6f1f5',
        muted: '#94aab8',
      }
    : {
        bg: activePreset.page,
        sidebar: activePreset.sidebar,
        surface: activePreset.surface,
        border: activePreset.border,
        text: activePreset.text,
        muted: activePreset.muted,
      }

  function handleSelectMode(mode) {
    setColorMode(mode)
    saveColorModePreference(mode)
    updatePharmacistWorkspacePreferencesApi({ colorMode: mode }).catch(() => {})
    const label = COLOR_MODES.find((item) => item.id === mode)?.title || mode
    showToast(`Appearance mode updated to ${label}.`)
  }

  function handleSelectPalette(themeId) {
    setSelectedTheme(themeId)
    saveThemePreference(themeId)
    updatePharmacistWorkspacePreferencesApi({ themeId }).catch(() => {})
    const themeName = PMS_THEMES.find((item) => item.id === themeId)?.name || themeId
    showToast(`Theme palette updated to ${themeName}.`)
  }

  function handleResetAppearance() {
    setColorMode('light')
    setSelectedTheme('teal')
    saveColorModePreference('light')
    saveThemePreference('teal')
    updatePharmacistWorkspacePreferencesApi({ colorMode: 'light', themeId: 'teal' }).catch(() => {})
    showToast('Appearance reset to default Teal Breeze (Light Mode).')
  }

  const availableModes = systemSupported
    ? COLOR_MODES
    : COLOR_MODES.filter((item) => item.id !== 'system')

  return (
    <SettingsPageShell
      activeId="appearance"
      title="Appearance"
      description="Customize Light Mode, Dark Mode, System Default, and preview your Pharmacist Console color theme."
      breadcrumb="Pharmacist / Settings / Appearance"
    >
      <section className="pharm-settings-card">
        <div className="pharm-settings-card-header">
          <div>
            <h3>Display Mode</h3>
            <p>
              Current active appearance:{' '}
              <strong>{resolvedMode === 'dark' ? 'Dark' : 'Light'}</strong>
              {colorMode === 'system' ? ' (following System Default)' : ''}.
            </p>
          </div>
          <button
            type="button"
            className="pharm-settings-btn-secondary"
            onClick={handleResetAppearance}
          >
            Reset to Default
          </button>
        </div>

        <div className="pharm-appearance-modes" role="radiogroup" aria-label="Appearance mode">
          {availableModes.map((mode) => {
            const isSelected = colorMode === mode.id
            return (
              <button
                key={mode.id}
                type="button"
                role="radio"
                aria-checked={isSelected}
                className={`pharm-mode-option${isSelected ? ' is-selected' : ''}`}
                onClick={() => handleSelectMode(mode.id)}
              >
                <div className="pharm-mode-option-head">
                  <strong>{mode.title}</strong>
                  {isSelected ? <span className="pharm-mode-check" aria-hidden="true">✓</span> : null}
                </div>
                <small>{mode.description}</small>
              </button>
            )
          })}
        </div>
      </section>

      <section className="pharm-settings-card">
        <div className="pharm-settings-card-header">
          <div>
            <h3>Console Color Theme</h3>
            <p>Synced with the topbar theme selector across the application.</p>
          </div>
        </div>

        <div className="pharm-palette-grid" role="radiogroup" aria-label="Theme color presets">
          {PMS_THEMES.map((theme) => {
            const isSelected = selectedTheme === theme.id
            return (
              <button
                key={theme.id}
                type="button"
                role="radio"
                aria-checked={isSelected}
                className={`pharm-palette-chip${isSelected ? ' is-selected' : ''}`}
                onClick={() => handleSelectPalette(theme.id)}
              >
                <span
                  className="pharm-palette-swatch"
                  style={{ background: `linear-gradient(135deg, ${theme.accent} 0 50%, ${theme.strong} 50%)` }}
                />
                <span>{theme.name}</span>
              </button>
            )
          })}
        </div>
      </section>

      <section className="pharm-settings-card">
        <div className="pharm-settings-card-header">
          <div>
            <h3>Theme Preview</h3>
            <p>Live preview of how cards, sidebar navigation, and buttons appear in your console.</p>
          </div>
        </div>

        <div
          className="pharm-theme-preview-box"
          style={{
            background: previewTokens.bg,
            borderColor: previewTokens.border,
            color: previewTokens.text,
          }}
        >
          <div
            className="pharm-theme-preview-sidebar"
            style={{
              background: previewTokens.sidebar,
              borderColor: previewTokens.border,
            }}
          >
            <div
              className="pharm-theme-preview-nav-item"
              style={{
                background: `linear-gradient(135deg, ${previewAccent}, ${previewStrong})`,
                color: '#ffffff',
              }}
            >
              Dashboard
            </div>
            <div className="pharm-theme-preview-nav-item" style={{ color: previewTokens.text }}>
              Dispensing
            </div>
            <div className="pharm-theme-preview-nav-item" style={{ color: previewTokens.muted }}>
              Settings
            </div>
          </div>

          <div className="pharm-theme-preview-main">
            <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', gap: '8px' }}>
              <strong style={{ fontSize: '13.5px', color: previewTokens.text }}>
                Pharmacist Console Preview
              </strong>
              <span
                style={{
                  padding: '3px 9px',
                  borderRadius: '999px',
                  fontSize: '11px',
                  fontWeight: 700,
                  color: '#ffffff',
                  background: `linear-gradient(135deg, ${previewAccent}, ${previewStrong})`,
                }}
              >
                {activePreset.name} · {resolvedMode === 'dark' ? 'Dark' : 'Light'}
              </span>
            </div>

            <div className="pharm-theme-preview-cards">
              <div
                className="pharm-theme-preview-mini-card"
                style={{ background: previewTokens.surface, borderColor: previewTokens.border }}
              >
                <small style={{ color: previewTokens.muted, display: 'block', fontSize: '11px' }}>
                  Pending Prescriptions
                </small>
                <strong style={{ fontSize: '18px', color: previewTokens.text }}>14</strong>
              </div>
              <div
                className="pharm-theme-preview-mini-card"
                style={{ background: previewTokens.surface, borderColor: previewTokens.border }}
              >
                <small style={{ color: previewTokens.muted, display: 'block', fontSize: '11px' }}>
                  Dispensed Today
                </small>
                <strong style={{ fontSize: '18px', color: previewStrong }}>32</strong>
              </div>
            </div>
          </div>
        </div>
      </section>
    </SettingsPageShell>
  )
}
