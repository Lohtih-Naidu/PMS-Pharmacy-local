import { useEffect, useState } from 'react'
import {
  getPharmacistWorkspacePreferencesApi,
  updatePharmacistWorkspacePreferencesApi,
} from '../../../config/api'
import { useToast } from '../../../components/ToastProvider'
import { LANGUAGES, setLanguage, useLanguage } from '../../../i18n/language'
import SettingsPageShell from './SettingsPageShell'

export default function LanguageSettings() {
  const { showToast } = useToast()
  const activeLanguage = useLanguage()
  const [selectedLanguage, setSelectedLanguage] = useState(activeLanguage)
  const [statusMessage, setStatusMessage] = useState('')

  useEffect(() => {
    let active = true
    getPharmacistWorkspacePreferencesApi()
      .then((res) => {
        if (!active || !res) return
        const p = res?.preferences || res?.Preferences || res?.data || res
        const serverLang = p?.language ?? p?.Language
        if (serverLang === 'en' || serverLang === 'te') {
          setSelectedLanguage(serverLang)
          setLanguage(serverLang)
        }
      })
      .catch(() => {})
    return () => {
      active = false
    }
  }, [])

  function handleSave(event) {
    event.preventDefault()
    setLanguage(selectedLanguage)
    updatePharmacistWorkspacePreferencesApi({ language: selectedLanguage }).catch(() => {})
    const chosen = LANGUAGES.find((item) => item.value === selectedLanguage)
    const msg = `Language preference saved: ${chosen ? chosen.label : selectedLanguage}.`
    setStatusMessage(msg)
    showToast(msg)
  }

  return (
    <SettingsPageShell
      activeId="language"
      title="Language"
      description="Select one of the supported display languages for your Pharmacist Console."
      breadcrumb="Pharmacist / Settings / Language"
    >
      <form className="pharm-settings-card" onSubmit={handleSave}>
        <div className="pharm-settings-card-header">
          <div>
            <h3>Display Language</h3>
            <p>
              Currently active:{' '}
              <strong>
                {LANGUAGES.find((item) => item.value === activeLanguage)?.label || activeLanguage}
              </strong>
            </p>
          </div>
        </div>

        <div className="pharm-settings-form-grid">
          <div className="pharm-settings-field">
            <label htmlFor="pharm-lang-select">Select Display Language</label>
            <select
              id="pharm-lang-select"
              value={selectedLanguage}
              onChange={(event) => {
                setSelectedLanguage(event.target.value)
                if (statusMessage) setStatusMessage('')
              }}
            >
              {LANGUAGES.map((option) => (
                <option key={option.value} value={option.value} lang={option.value} translate="no">
                  {option.label}
                </option>
              ))}
            </select>
            <small>
              Only English and Telugu UI label translations are supported in this application.
            </small>
          </div>
        </div>

        <div className="pharm-option-cards" style={{ marginTop: '16px' }} aria-label="Supported languages overview">
          {LANGUAGES.map((option) => {
            const isSelected = selectedLanguage === option.value
            return (
              <div
                key={option.value}
                className={`pharm-option-card${isSelected ? ' is-selected' : ''}`}
                onClick={() => {
                  setSelectedLanguage(option.value)
                  if (statusMessage) setStatusMessage('')
                }}
                role="button"
                tabIndex={0}
                onKeyDown={(event) => {
                  if (event.key === 'Enter' || event.key === ' ') {
                    event.preventDefault()
                    setSelectedLanguage(option.value)
                  }
                }}
              >
                <div>
                  <strong lang={option.value} translate="no" style={{ display: 'block', fontSize: '15px' }}>
                    {option.label}
                  </strong>
                  <small style={{ color: 'var(--pms-muted, #5e7983)', fontSize: '12px' }}>
                    {option.value === 'en'
                      ? 'Default console language (English)'
                      : 'Supported UI translation (Telugu)'}
                  </small>
                </div>
                <span className="pharm-mode-check" style={{ opacity: isSelected ? 1 : 0.2 }} aria-hidden="true">
                  ✓
                </span>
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
            Applies to UI labels and navigation; patient names, medicine records, and entered values remain untranslated.
          </p>
          <div className="pharm-settings-actions-group">
            <button type="submit" className="pharm-settings-btn-primary">
              Save Language Preference
            </button>
          </div>
        </div>
      </form>
    </SettingsPageShell>
  )
}
