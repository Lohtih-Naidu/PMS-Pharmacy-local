import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import {
  getPharmacistAssignmentStatus,
  getPharmacistProfile,
  updatePharmacistProfile,
} from '../../../config/api'
import { useToast } from '../../../components/ToastProvider'
import SettingsPageShell from './SettingsPageShell'
import {
  getPharmacistProfileDetails,
  savePharmacistProfileDetails,
} from './pharmacistSettingsStorage'

function syncStoredPharmacistUser(serverProfile) {
  if (typeof window === 'undefined' || !serverProfile || typeof serverProfile !== 'object') return
  for (const storage of [sessionStorage, localStorage]) {
    try {
      const raw = storage.getItem('pharmacistUser')
      const current = raw ? JSON.parse(raw) : {}
      const next = {
        ...current,
        name: serverProfile.name ?? current.name,
        email: serverProfile.email ?? current.email,
        phone: serverProfile.phone ?? serverProfile.mobileNumber ?? current.phone,
        mobileNumber: serverProfile.mobileNumber ?? serverProfile.phone ?? current.mobileNumber,
        pharmacyName: serverProfile.pharmacyName ?? current.pharmacyName,
        branchName: serverProfile.branchName ?? current.branchName,
      }
      storage.setItem('pharmacistUser', JSON.stringify(next))
    } catch {
      // Ignore storage errors.
    }
  }
}

function getInitials(name) {
  const clean = String(name || '').trim()
  if (!clean) return 'PH'
  const parts = clean.split(/\s+/).filter(Boolean)
  if (parts.length === 1) return parts[0].slice(0, 2).toUpperCase()
  return `${parts[0][0]}${parts[1][0]}`.toUpperCase()
}

export default function AccountSettings() {
  const { showToast } = useToast()
  const [profile, setProfile] = useState(getPharmacistProfileDetails)
  const [mode, setMode] = useState('view')
  const [form, setForm] = useState(() => ({
    name: profile.name,
    phone: profile.phone,
  }))
  const [loadingAssignment, setLoadingAssignment] = useState(true)
  const [assignmentNote, setAssignmentNote] = useState('')
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')
  const [statusMessage, setStatusMessage] = useState('')

  useEffect(() => {
    let active = true
    Promise.allSettled([getPharmacistProfile(), getPharmacistAssignmentStatus()])
      .then(([profileRes, assignmentRes]) => {
        if (!active) return
        const serverProfile =
          profileRes.status === 'fulfilled'
            ? profileRes.value?.profile || profileRes.value?.Profile || profileRes.value?.data || profileRes.value
            : null
        const assignmentPayload =
          assignmentRes.status === 'fulfilled'
            ? assignmentRes.value?.data || assignmentRes.value
            : null

        if (serverProfile && typeof serverProfile === 'object') {
          syncStoredPharmacistUser(serverProfile)
          const saved = savePharmacistProfileDetails({
            name: serverProfile.name ?? serverProfile.Name,
            phone: serverProfile.phone ?? serverProfile.Phone ?? serverProfile.mobileNumber ?? serverProfile.MobileNumber,
          })
          setProfile({
            ...saved,
            email: serverProfile.email ?? serverProfile.Email ?? saved.email,
            role: serverProfile.role ?? serverProfile.Role ?? saved.role,
            assignedPharmacy:
              serverProfile.pharmacyName ??
              serverProfile.PharmacyName ??
              assignmentPayload?.pharmacyName ??
              assignmentPayload?.PharmacyName ??
              saved.assignedPharmacy,
            assignedBranch:
              serverProfile.branchName ??
              serverProfile.BranchName ??
              assignmentPayload?.branchName ??
              assignmentPayload?.BranchName ??
              saved.assignedBranch,
          })
          setForm({
            name: serverProfile.name ?? serverProfile.Name ?? saved.name,
            phone: serverProfile.phone ?? serverProfile.Phone ?? serverProfile.mobileNumber ?? serverProfile.MobileNumber ?? saved.phone,
          })
          setAssignmentNote('')
        } else if (assignmentPayload && typeof assignmentPayload === 'object') {
          const refreshed = getPharmacistProfileDetails()
          setProfile((prev) => ({
            ...refreshed,
            assignedPharmacy:
              assignmentPayload.pharmacyName ||
              assignmentPayload.PharmacyName ||
              assignmentPayload.pharmacy?.name ||
              refreshed.assignedPharmacy ||
              prev.assignedPharmacy,
            assignedBranch:
              assignmentPayload.branchName ||
              assignmentPayload.BranchName ||
              assignmentPayload.branchLocation ||
              assignmentPayload.branch?.name ||
              refreshed.assignedBranch ||
              prev.assignedBranch,
          }))
          setAssignmentNote('')
        } else {
          setAssignmentNote('Showing stored session assignment details.')
        }
      })
      .finally(() => {
        if (active) setLoadingAssignment(false)
      })

    const handleSync = () => {
      const next = getPharmacistProfileDetails()
      setProfile(next)
      setForm({ name: next.name, phone: next.phone })
    }
    window.addEventListener('pms:settings-updated', handleSync)
    return () => {
      active = false
      window.removeEventListener('pms:settings-updated', handleSync)
    }
  }, [])

  function openEditMode() {
    setForm({ name: profile.name, phone: profile.phone })
    setError('')
    setStatusMessage('')
    setMode('edit')
  }

  async function handleSave(event) {
    event.preventDefault()
    const cleanName = String(form.name || '').trim()
    const cleanPhone = String(form.phone || '').replace(/\D/g, '').slice(0, 15)

    if (!cleanName || cleanName.length < 2) {
      setError('Pharmacist Name must be at least 2 characters.')
      return
    }
    if (cleanPhone && (cleanPhone.length < 10 || cleanPhone.length > 15)) {
      setError('Please enter a valid 10 to 15 digit phone number, or leave it blank.')
      return
    }

    setSaving(true)
    setError('')
    setStatusMessage('')
    try {
      const response = await updatePharmacistProfile({
        name: cleanName,
        phone: cleanPhone,
      })
      const serverProfile = response?.profile || response?.Profile || response?.data || {
        name: cleanName,
        phone: cleanPhone,
      }
      syncStoredPharmacistUser(serverProfile)
      const updated = savePharmacistProfileDetails({
        name: serverProfile.name ?? serverProfile.Name ?? cleanName,
        phone: serverProfile.phone ?? serverProfile.Phone ?? cleanPhone,
      })
      setProfile((prev) => ({
        ...prev,
        ...updated,
        assignedPharmacy: serverProfile.pharmacyName ?? serverProfile.PharmacyName ?? prev.assignedPharmacy,
        assignedBranch: serverProfile.branchName ?? serverProfile.BranchName ?? prev.assignedBranch,
      }))
      setForm({ name: updated.name, phone: updated.phone })
      setMode('view')
      const msg = response?.message || response?.Message || 'Profile updated successfully.'
      setStatusMessage(msg)
      showToast(msg)
    } catch (err) {
      if (err?.status === 404 || err?.status === 405 || err?.status === 501 || !err?.status) {
        const updated = savePharmacistProfileDetails({
          name: cleanName,
          phone: cleanPhone,
        })
        setProfile(updated)
        setForm({ name: updated.name, phone: updated.phone })
        setMode('view')
        const msg = 'Display name and phone preference saved locally in this browser.'
        setStatusMessage(msg)
        showToast(msg)
      } else {
        setError(err?.message || 'Unable to update pharmacist profile.')
      }
    } finally {
      setSaving(false)
    }
  }

  return (
    <SettingsPageShell
      activeId="account"
      title="Account Settings"
      description="View your pharmacist account profile, assigned pharmacy and branch, or update local display details."
      breadcrumb="Pharmacist / Settings / Account Settings"
    >
      <section className="pharm-settings-card">
        <div className="pharm-account-hero">
          <div className="pharm-account-identity">
            <div className="pharm-account-avatar" aria-hidden="true">
              {getInitials(profile.name)}
            </div>
            <div>
              <h4>{profile.name}</h4>
              <p>
                {profile.role}
                {profile.email ? ` • ${profile.email}` : ''}
              </p>
            </div>
          </div>

          <div className="pharm-account-mode-tabs" role="tablist" aria-label="Profile mode">
            <button
              type="button"
              role="tab"
              aria-selected={mode === 'view'}
              className={mode === 'view' ? 'is-active' : ''}
              onClick={() => {
                setError('')
                setMode('view')
              }}
            >
              View Profile
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={mode === 'edit'}
              className={mode === 'edit' ? 'is-active' : ''}
              onClick={openEditMode}
            >
              Edit Profile
            </button>
          </div>
        </div>

        {loadingAssignment ? (
          <p className="pharm-settings-note" style={{ marginBottom: '12px' }} role="status">
            Refreshing branch assignment status...
          </p>
        ) : assignmentNote ? (
          <p className="pharm-settings-note" style={{ marginBottom: '12px' }}>
            {assignmentNote}
          </p>
        ) : null}

        {statusMessage ? (
          <div className="pharm-settings-feedback is-success" role="status" style={{ marginBottom: '14px' }}>
            {statusMessage}
          </div>
        ) : null}

        {mode === 'view' ? (
          <>
            <div className="pharm-info-grid">
              <div className="pharm-info-tile">
                <span>Pharmacist Name</span>
                <strong>{profile.name || 'Not provided'}</strong>
              </div>
              <div className="pharm-info-tile">
                <span>Email Address (Managed by Admin)</span>
                <strong>{profile.email || 'Not provided'}</strong>
              </div>
              <div className="pharm-info-tile">
                <span>Phone Number</span>
                <strong>{profile.phone || 'Not provided'}</strong>
              </div>
              <div className="pharm-info-tile">
                <span>Role (Managed by Admin)</span>
                <strong>{profile.role}</strong>
              </div>
              <div className="pharm-info-tile">
                <span>Assigned Pharmacy (Managed by Admin)</span>
                <strong>{profile.assignedPharmacy || 'Not Assigned'}</strong>
              </div>
              <div className="pharm-info-tile">
                <span>Assigned Branch (Managed by Admin)</span>
                <strong>{profile.assignedBranch || 'Not Assigned'}</strong>
              </div>
            </div>

            <div className="pharm-settings-actions-bar">
              <p className="pharm-settings-note">
                Email address, role, assigned pharmacy, and branch are read-only and managed by your Pharmacy Admin.
              </p>
              <div className="pharm-settings-actions-group">
                <Link to="/pharmacist/profile" className="pharm-settings-btn-secondary">
                  Open Staff Profile Card
                </Link>
                <button
                  type="button"
                  className="pharm-settings-btn-primary"
                  onClick={openEditMode}
                >
                  Edit Profile
                </button>
              </div>
            </div>
          </>
        ) : (
          <form onSubmit={handleSave} noValidate>
            <div className="pharm-settings-form-grid">
              <div className="pharm-settings-field">
                <label htmlFor="pharm-account-name">Pharmacist Name</label>
                <input
                  id="pharm-account-name"
                  type="text"
                  value={form.name}
                  onChange={(event) => {
                    setForm((prev) => ({ ...prev, name: event.target.value }))
                    if (error) setError('')
                  }}
                  placeholder="Enter your display name"
                  required
                />
              </div>

              <div className="pharm-settings-field">
                <label htmlFor="pharm-account-phone">Phone Number</label>
                <input
                  id="pharm-account-phone"
                  type="tel"
                  inputMode="numeric"
                  maxLength={15}
                  value={form.phone}
                  onChange={(event) => {
                    setForm((prev) => ({
                      ...prev,
                      phone: event.target.value.replace(/\D/g, '').slice(0, 15),
                    }))
                    if (error) setError('')
                  }}
                  placeholder="Enter 10-digit phone number"
                />
              </div>

              <div className="pharm-settings-field">
                <label htmlFor="pharm-account-email">Email Address</label>
                <input
                  id="pharm-account-email"
                  type="email"
                  value={profile.email || 'Not provided'}
                  disabled
                />
                <small>Read-only: managed by your Pharmacy Admin.</small>
              </div>

              <div className="pharm-settings-field">
                <label htmlFor="pharm-account-role">Role</label>
                <input id="pharm-account-role" type="text" value={profile.role} disabled />
                <small>Read-only: managed by your Pharmacy Admin.</small>
              </div>

              <div className="pharm-settings-field">
                <label htmlFor="pharm-account-pharmacy">Assigned Pharmacy</label>
                <input
                  id="pharm-account-pharmacy"
                  type="text"
                  value={profile.assignedPharmacy}
                  disabled
                />
                <small>Read-only: managed by your Pharmacy Admin.</small>
              </div>

              <div className="pharm-settings-field">
                <label htmlFor="pharm-account-branch">Assigned Branch</label>
                <input
                  id="pharm-account-branch"
                  type="text"
                  value={profile.assignedBranch}
                  disabled
                />
                <small>Read-only: managed by your Pharmacy Admin.</small>
              </div>
            </div>

            {error ? (
              <div className="pharm-settings-feedback is-error" role="alert" style={{ marginTop: '14px' }}>
                {error}
              </div>
            ) : null}

            <div className="pharm-settings-actions-bar">
              <p className="pharm-settings-note">
                Your name and phone number are saved to your pharmacist account; email, role, pharmacy, and branch are managed by your Pharmacy Admin.
              </p>
              <div className="pharm-settings-actions-group">
                <button
                  type="button"
                  className="pharm-settings-btn-secondary"
                  onClick={() => {
                    setError('')
                    setMode('view')
                  }}
                >
                  Cancel
                </button>
                <button type="submit" className="pharm-settings-btn-primary" disabled={saving}>
                  {saving ? 'Saving...' : 'Save Profile'}
                </button>
              </div>
            </div>
          </form>
        )}
      </section>
    </SettingsPageShell>
  )
}
