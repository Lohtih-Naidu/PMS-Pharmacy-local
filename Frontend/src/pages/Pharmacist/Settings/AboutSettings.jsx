import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import { getPharmacistProfile } from '../../../config/api'
import { LANGUAGES, useLanguage } from '../../../i18n/language'
import { getStoredColorMode, getStoredTheme, resolveColorMode, PMS_THEMES } from '../../../components/themeManager'
import SettingsPageShell from './SettingsPageShell'
import {
  getAppBrandAndVersionInfo,
  getPharmacistProfileDetails,
} from './pharmacistSettingsStorage'

export default function AboutSettings() {
  const language = useLanguage()
  const [brand, setBrand] = useState(getAppBrandAndVersionInfo)
  const [profile, setProfile] = useState(getPharmacistProfileDetails)

  useEffect(() => {
    let active = true
    getPharmacistProfile()
      .then((res) => {
        if (!active || !res) return
        const p = res?.profile || res?.Profile || res?.data || res
        if (p && typeof p === 'object') {
          setProfile((prev) => ({
            ...prev,
            role: p.role ?? p.Role ?? prev.role,
            assignedPharmacy: p.pharmacyName ?? p.PharmacyName ?? prev.assignedPharmacy,
            assignedBranch: p.branchName ?? p.BranchName ?? prev.assignedBranch,
          }))
          const supportEmail = p.supportEmail ?? p.SupportEmail
          const supportPhone = p.supportPhone ?? p.SupportPhone
          if (supportEmail || supportPhone) {
            setBrand((prev) => ({
              ...prev,
              supportEmail: prev.supportEmail || supportEmail || '',
              supportPhone: prev.supportPhone || supportPhone || '',
            }))
          }
        }
      })
      .catch(() => {})
    return () => {
      active = false
    }
  }, [])
  const activeColorMode = getStoredColorMode()
  const resolvedMode = resolveColorMode(activeColorMode)
  const themeId = getStoredTheme()
  const themeName =
    PMS_THEMES.find((item) => item.id === themeId)?.name ||
    (themeId === 'custom' ? 'Custom Theme' : 'Teal Breeze')
  const languageLabel = LANGUAGES.find((item) => item.value === language)?.label || language
  const hasSupportContact = Boolean(brand.supportEmail || brand.supportPhone)

  return (
    <SettingsPageShell
      activeId="about"
      title="About & Application Information"
      description="Review application details, Pharmacist Console configuration, and available support contacts."
      breadcrumb="Pharmacist / Settings / About & Application Information"
    >
      <section className="pharm-settings-card">
        <div className="pharm-settings-card-header">
          <div>
            <h3>Application Information</h3>
            <p>Core identity and runtime details for the active Pharmacy Management System.</p>
          </div>
        </div>

        <div className="pharm-info-grid">
          <div className="pharm-info-tile">
            <span>Application Name</span>
            <strong>{brand.appName || 'PMS'}</strong>
          </div>
          {brand.appVersion ? (
            <div className="pharm-info-tile">
              <span>Application Version</span>
              <strong>{brand.appVersion}</strong>
            </div>
          ) : null}
          <div className="pharm-info-tile">
            <span>Console Module</span>
            <strong>Pharmacist Console</strong>
          </div>
          <div className="pharm-info-tile">
            <span>Display Language</span>
            <strong>{languageLabel}</strong>
          </div>
        </div>
      </section>

      <section className="pharm-settings-card">
        <div className="pharm-settings-card-header">
          <div>
            <h3>Pharmacist Dashboard Information</h3>
            <p>Current branch assignment and active workspace environment.</p>
          </div>
        </div>

        <div className="pharm-info-grid">
          <div className="pharm-info-tile">
            <span>Signed-In Role</span>
            <strong>{profile.role}</strong>
          </div>
          <div className="pharm-info-tile">
            <span>Assigned Pharmacy</span>
            <strong>{profile.assignedPharmacy}</strong>
          </div>
          <div className="pharm-info-tile">
            <span>Assigned Branch</span>
            <strong>{profile.assignedBranch}</strong>
          </div>
          <div className="pharm-info-tile">
            <span>Active Theme</span>
            <strong>
              {themeName} ({resolvedMode === 'dark' ? 'Dark' : 'Light'})
            </strong>
          </div>
        </div>
      </section>

      <section className="pharm-settings-card">
        <div className="pharm-settings-card-header">
          <div>
            <h3>Support Information</h3>
            <p>Support contact details available from your pharmacy configuration.</p>
          </div>
        </div>

        {hasSupportContact ? (
          <div className="pharm-info-grid">
            {brand.supportEmail ? (
              <div className="pharm-info-tile">
                <span>Support Email</span>
                <strong>{brand.supportEmail}</strong>
              </div>
            ) : null}
            {brand.supportPhone ? (
              <div className="pharm-info-tile">
                <span>Support Phone</span>
                <strong>{brand.supportPhone}</strong>
              </div>
            ) : null}
          </div>
        ) : (
          <p className="pharm-settings-note">
            No support email or phone is configured in pharmacy settings. Please contact your Pharmacy Admin for account, branch, or access assistance.
          </p>
        )}

        <div className="pharm-settings-actions-bar">
          <p className="pharm-settings-note">
            Need to review branch announcements or return to active operations?
          </p>
          <div className="pharm-settings-actions-group">
            <Link to="/pharmacist/notifications" className="pharm-settings-btn-secondary">
              View Notifications
            </Link>
            <Link to="/pharmacist/dashboard" className="pharm-settings-btn-primary">
              Go to Dashboard
            </Link>
          </div>
        </div>
      </section>
    </SettingsPageShell>
  )
}
