import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { BrandingContext } from './useBranding'
import {
  LOGO_META_STORAGE_KEY,
  LOGO_UPDATED_EVENT,
  analyzeImageContentBounds,
  loadAppLogo,
  readStoredLogoMeta,
  revalidateAppLogo,
} from '../services/appLogoStorage'

function readStoredAppName() {
  try {
    const direct = localStorage.getItem('pms_app_name') || sessionStorage.getItem('pms_app_name')
    if (direct && String(direct).trim()) return String(direct).trim()
    const raw = localStorage.getItem('pms_system_settings') || sessionStorage.getItem('pms_system_settings')
    if (raw) {
      const parsed = JSON.parse(raw)
      if (parsed?.appName && String(parsed.appName).trim()) {
        return String(parsed.appName).trim()
      }
    }
  } catch {
    // Ignore storage read failures
  }
  return 'PMS'
}

const emptyLogoState = {
  url: '',
  fileName: '',
  mimeType: '',
  size: 0,
  width: 0,
  height: 0,
  updatedAt: '',
  version: '',
  loading: true,
  failed: false,
}

export function BrandingProvider({ children }) {
  const [logoState, setLogoState] = useState(emptyLogoState)
  const [metricsState, setMetricsState] = useState({ url: '', data: null })
  const [appName, setAppName] = useState(readStoredAppName)

  const objectUrlRef = useRef('')
  const pendingRevokeRef = useRef(null)
  const lastRevalidateAtRef = useRef(0)

  const applyRecord = useCallback((record) => {
    const meta = readStoredLogoMeta()
    if (record?.blob && meta?.hasCustomLogo !== false) {
      const nextUrl = URL.createObjectURL(record.blob)
      const previousUrl = objectUrlRef.current
      objectUrlRef.current = nextUrl
      if (previousUrl && previousUrl !== nextUrl) {
        // Defer revocation briefly so in-flight <img> elements cleanly swap to nextUrl first.
        const timer = window.setTimeout(() => {
          try { URL.revokeObjectURL(previousUrl) } catch { /* ignore revoke failure */ }
        }, 200)
        pendingRevokeRef.current = timer
      }
      setLogoState({
        url: nextUrl,
        fileName: record.fileName || meta?.fileName || 'custom-logo',
        mimeType: record.mimeType || meta?.mimeType || '',
        size: Number(record.size || meta?.size || record.blob?.size || 0),
        width: Number(record.width || meta?.width || 0),
        height: Number(record.height || meta?.height || 0),
        updatedAt: record.updatedAt || meta?.updatedAt || '',
        version: record.signature || meta?.version || record.updatedAt || '',
        loading: false,
        failed: false,
      })
      return
    }

    const previousUrl = objectUrlRef.current
    objectUrlRef.current = ''
    if (previousUrl) {
      try { URL.revokeObjectURL(previousUrl) } catch { /* ignore revoke failure */ }
    }
    setLogoState({
      ...emptyLogoState,
      loading: false,
    })
  }, [])

  const syncLogoFromStorage = useCallback(async ({ revalidate = false } = {}) => {
    try {
      const record = await loadAppLogo()
      applyRecord(record)

      if (revalidate) {
        lastRevalidateAtRef.current = Date.now()
        await revalidateAppLogo()
      }
    } catch {
      setLogoState((prev) => ({ ...prev, loading: false }))
    }
  }, [applyRecord])

  useEffect(() => {
    let active = true
    ;(async () => {
      await syncLogoFromStorage({ revalidate: true })
    })()

    function handleLogoChanged() {
      if (active) syncLogoFromStorage({ revalidate: false })
    }

    function handleAppNameChanged(event) {
      if (!active) return
      const updated = event?.detail?.appName !== undefined
        ? event.detail.appName
        : (typeof event?.detail === 'string' ? event.detail : '')
      if (typeof updated === 'string' && updated.trim()) {
        setAppName(updated.trim())
      } else {
        setAppName(readStoredAppName())
      }
    }

    function handleStorage(event) {
      if (!active) return
      if (!event?.key || event.key === LOGO_META_STORAGE_KEY) {
        syncLogoFromStorage({ revalidate: false })
      }
      if (!event?.key || event.key === 'pms_app_name' || event.key === 'pms_system_settings') {
        setAppName(readStoredAppName())
      }
    }

    function handleVisibilityChange() {
      if (!active || document.visibilityState !== 'visible') return
      if (Date.now() - lastRevalidateAtRef.current < 5000) return
      lastRevalidateAtRef.current = Date.now()
      revalidateAppLogo().catch(() => {})
    }

    window.addEventListener(LOGO_UPDATED_EVENT, handleLogoChanged)
    window.addEventListener('pms:settings-updated', handleAppNameChanged)
    window.addEventListener('pms:appname-changed', handleAppNameChanged)
    window.addEventListener('storage', handleStorage)
    document.addEventListener('visibilitychange', handleVisibilityChange)

    return () => {
      active = false
      window.removeEventListener(LOGO_UPDATED_EVENT, handleLogoChanged)
      window.removeEventListener('pms:settings-updated', handleAppNameChanged)
      window.removeEventListener('pms:appname-changed', handleAppNameChanged)
      window.removeEventListener('storage', handleStorage)
      document.removeEventListener('visibilitychange', handleVisibilityChange)
      if (pendingRevokeRef.current) {
        window.clearTimeout(pendingRevokeRef.current)
      }
      if (objectUrlRef.current) {
        try { URL.revokeObjectURL(objectUrlRef.current) } catch { /* ignore revoke failure */ }
        objectUrlRef.current = ''
      }
    }
  }, [applyRecord, syncLogoFromStorage])

  const markLogoFailed = useCallback((failedUrl) => {
    setLogoState((prev) => {
      if (!prev.url || (failedUrl && prev.url !== failedUrl)) return prev
      return { ...prev, failed: true }
    })
  }, [])

  const recordLogoImageLoad = useCallback((url, imgElement) => {
    if (!url || !imgElement) return
    setMetricsState((prev) => {
      if (prev.url === url && prev.data) return prev
      const bounds = analyzeImageContentBounds(imgElement, {
        fallbackWidth: logoState.width,
        fallbackHeight: logoState.height,
      })
      return { url, data: bounds }
    })
  }, [logoState.height, logoState.width])

  const refreshBranding = useCallback(
    () => syncLogoFromStorage({ revalidate: true }),
    [syncLogoFromStorage]
  )

  const value = useMemo(() => {
    const hasCustomLogo = Boolean(logoState.url) && !logoState.failed
    const activeMetrics =
      metricsState.url === logoState.url && metricsState.data
        ? metricsState.data
        : { naturalWidth: logoState.width, naturalHeight: logoState.height }

    return {
      logoUrl: logoState.url,
      fileName: logoState.fileName,
      mimeType: logoState.mimeType,
      size: logoState.size,
      width: logoState.width,
      height: logoState.height,
      updatedAt: logoState.updatedAt,
      version: logoState.version,
      loading: logoState.loading,
      failed: logoState.failed,
      hasCustomLogo,
      activeMetrics,
      appName,
      markLogoFailed,
      recordLogoImageLoad,
      refreshBranding,
    }
  }, [appName, logoState, markLogoFailed, metricsState, recordLogoImageLoad, refreshBranding])

  return (
    <BrandingContext.Provider value={value}>
      {children}
    </BrandingContext.Provider>
  )
}
