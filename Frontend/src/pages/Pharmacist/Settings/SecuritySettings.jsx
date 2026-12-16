import { useEffect, useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import {
  FaCheckCircle,
  FaKey,
  FaLock,
  FaShieldAlt,
  FaSignOutAlt,
  FaUserShield,
} from 'react-icons/fa'
import ChangePasswordForm from '../../../components/ChangePasswordForm'
import { clearApiCaches, getPharmacistProfile, logoutPharmacist, readStoredToken } from '../../../config/api'
import SettingsPageShell from './SettingsPageShell'
import { getPharmacistProfileDetails } from './pharmacistSettingsStorage'

export default function SecuritySettings() {
  const navigate = useNavigate()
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
            name: p.name ?? p.Name ?? prev.name,
            email: p.email ?? p.Email ?? prev.email,
            role: p.role ?? p.Role ?? prev.role,
            assignedBranch: p.branchName ?? p.BranchName ?? prev.assignedBranch,
          }))
        }
      })
      .catch(() => {})
    return () => {
      active = false
    }
  }, [])

  function handleSignOut() {
    const token = readStoredToken('pharmacistToken')
    if (token) {
      logoutPharmacist(token).catch(() => {})
    }
    for (const key of [
      'pharmacistToken',
      'pharmacistUser',
      'pharmacistAssignment',
      'workingBranchId',
      'workingPharmacyId',
      'workingPharmacyName',
    ]) {
      sessionStorage.removeItem(key)
      localStorage.removeItem(key)
    }
    clearApiCaches()
    window.dispatchEvent(new CustomEvent('pms:auth-logout', { detail: { roleType: 'pharmacist' } }))
    navigate('/login', { replace: true })
  }

  return (
    <SettingsPageShell
      activeId="security"
      title="Security Settings"
      breadcrumb="Pharmacist / Settings / Security Settings"
      hideLayoutHeading={true}
      hideSectionIntro={true}
      customHeader={(headerAction) => (
        <section className="reference-heading-card admin-heading-card pharm-security-page-header">
          <div className="reference-heading-accent" />
          <div className="pharm-security-header-icon" aria-hidden="true">
            <FaShieldAlt size={20} />
          </div>
          <div className="admin-heading-text-wrap">
            <div className="pharm-security-title-row">
              <h1>Security Settings</h1>
              <span className="pharm-security-status-pill">
                <FaLock size={11} />
                <span>Encrypted Vault</span>
              </span>
            </div>
            <p>
              Manage your pharmacist login password, strength requirements, and active session security.
            </p>
          </div>
          <div className="admin-heading-action">{headerAction}</div>
        </section>
      )}
    >
      <div className="pharm-security-grid">
        <section className="pharm-settings-card pharm-security-card" aria-labelledby="pharm-change-password-heading">
          <div className="pharm-security-card-head">
            <div className="pharm-security-card-icon">
              <FaKey size={17} />
            </div>
            <div>
              <h3 id="pharm-change-password-heading">Change Password</h3>
              <p>Keep your pharmacist account protected with a strong, unique password.</p>
            </div>
          </div>

          <ChangePasswordForm
            roleType="pharmacist"
            variant="settings"
            submitLabel="Save Password"
            submittingLabel="Saving Password..."
            showHeader={false}
            showStrengthIndicator={true}
          />
        </section>

        <aside className="pharm-security-side">
          <section className="pharm-settings-card pharm-security-card" aria-labelledby="pharm-security-status-heading">
            <div className="pharm-security-card-head">
              <div className="pharm-security-card-icon is-emerald">
                <FaUserShield size={17} />
              </div>
              <div>
                <h3 id="pharm-security-status-heading">Account Protection</h3>
                <p>Current credential and role access summary.</p>
              </div>
            </div>

            <div className="pharm-security-meta-list">
              <div className="pharm-security-meta-row">
                <span>Signed-in Account</span>
                <strong>{profile.email || profile.name}</strong>
              </div>
              <div className="pharm-security-meta-row">
                <span>Console Role</span>
                <strong>{profile.role}</strong>
              </div>
              <div className="pharm-security-meta-row">
                <span>Assigned Branch</span>
                <strong>{profile.assignedBranch}</strong>
              </div>
              <div className="pharm-security-meta-row">
                <span>Password Protection</span>
                <span className="pharm-security-active-badge">
                  <FaCheckCircle size={12} />
                  <span>Active</span>
                </span>
              </div>
            </div>
          </section>

          <section className="pharm-settings-card pharm-security-card" aria-labelledby="pharm-security-session-heading">
            <div className="pharm-security-card-head">
              <div className="pharm-security-card-icon is-amber">
                <FaLock size={16} />
              </div>
              <div>
                <h3 id="pharm-security-session-heading">Session &amp; Best Practices</h3>
                <p>Recommended security habits for shared pharmacy counters.</p>
              </div>
            </div>

            <ul className="pharm-security-tips">
              <li>Never share your pharmacist login password across counter staff.</li>
              <li>Use a unique combination of letters, numbers, and symbols.</li>
              <li>Sign out whenever leaving an unattended dispensing terminal.</li>
            </ul>

            <div className="pharm-security-side-actions">
              <Link to="/pharmacist/settings/account" className="pharm-settings-btn-secondary">
                Account Settings
              </Link>
              <button
                type="button"
                className="pharm-security-signout-btn"
                onClick={handleSignOut}
              >
                <FaSignOutAlt size={14} />
                <span>Sign Out</span>
              </button>
            </div>
          </section>
        </aside>
      </div>
    </SettingsPageShell>
  )
}
