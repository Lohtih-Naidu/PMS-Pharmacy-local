import { memo, useEffect, useRef, useState } from 'react'
import { useBranding } from './useBranding'
import {
  LOGO_META_STORAGE_KEY,
  LOGO_UPDATED_EVENT,
  analyzeImageContentBounds,
  computeLogoLayout,
  loadAppLogo,
  readStoredLogoMeta,
} from '../services/appLogoStorage'
import './PmsBrandLogo.css'

export function DefaultPmsLogoIcon() {
  return (
    <svg
      viewBox="0 0 24 24"
      width="22"
      height="22"
      fill="none"
      stroke="currentColor"
      strokeWidth="2.5"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
    >
      <path d="M22 12h-4l-3 9L9 3l-3 9H2" />
    </svg>
  )
}

function StandalonePmsBrandLogo({
  className,
  alt,
  maxWidth,
  maxHeight,
  isCompact,
  wrapperRef,
  fallback,
}) {
  const [logoState, setLogoState] = useState({
    url: '',
    fileName: '',
    width: 0,
    height: 0,
    failed: false,
  })
  const [metricsState, setMetricsState] = useState({ url: '', data: null })

  useEffect(() => {
    let active = true
    let activeObjectUrl = ''

    async function refreshLogo() {
      const meta = readStoredLogoMeta()
      const record = await loadAppLogo()
      if (!active) return

      if (activeObjectUrl) {
        URL.revokeObjectURL(activeObjectUrl)
        activeObjectUrl = ''
      }

      if (record?.blob && meta?.hasCustomLogo !== false) {
        activeObjectUrl = URL.createObjectURL(record.blob)
        setLogoState({
          url: activeObjectUrl,
          fileName: record.fileName || meta?.fileName || alt,
          width: Number(record.width || meta?.width || 0),
          height: Number(record.height || meta?.height || 0),
          failed: false,
        })
      } else {
        setLogoState({ url: '', fileName: '', width: 0, height: 0, failed: false })
      }
    }

    refreshLogo()

    const handleLogoChanged = () => refreshLogo()
    const handleStorage = (event) => {
      if (event?.key && event.key !== LOGO_META_STORAGE_KEY) return
      refreshLogo()
    }

    window.addEventListener(LOGO_UPDATED_EVENT, handleLogoChanged)
    window.addEventListener('storage', handleStorage)

    return () => {
      active = false
      window.removeEventListener(LOGO_UPDATED_EVENT, handleLogoChanged)
      window.removeEventListener('storage', handleStorage)
      if (activeObjectUrl) {
        URL.revokeObjectURL(activeObjectUrl)
      }
    }
  }, [alt])

  const showCustom = Boolean(logoState.url) && !logoState.failed
  const activeMetrics =
    metricsState.url === logoState.url && metricsState.data
      ? metricsState.data
      : { naturalWidth: logoState.width, naturalHeight: logoState.height }
  const resolvedMaxWidth = maxWidth ?? (isCompact ? 50 : 110)
  const resolvedMaxHeight = maxHeight ?? (isCompact ? 40 : 44)
  const layout = showCustom
    ? computeLogoLayout(activeMetrics, { maxWidth: resolvedMaxWidth, maxHeight: resolvedMaxHeight })
    : null

  return (
    <span
      ref={wrapperRef}
      className={`${className}${showCustom ? ' has-custom-logo' : ''}`}
      style={layout ? layout.containerStyle : undefined}
    >
      {showCustom ? (
        <img
          src={logoState.url}
          alt={logoState.fileName || alt}
          className="pms-brand-logo-img"
          style={layout.imgStyle}
          onLoad={(event) => {
            const bounds = analyzeImageContentBounds(event.currentTarget, {
              fallbackWidth: logoState.width,
              fallbackHeight: logoState.height,
            })
            setMetricsState({ url: logoState.url, data: bounds })
          }}
          onError={() => setLogoState((prev) => ({ ...prev, failed: true }))}
        />
      ) : (
        fallback || <DefaultPmsLogoIcon />
      )}
    </span>
  )
}

function PmsBrandLogo({
  className = 'super-admin-brand-mark',
  alt = 'Application logo',
  maxWidth,
  maxHeight,
  compactMaxWidth = 50,
  compactMaxHeight = 40,
  expandedMaxWidth = 110,
  expandedMaxHeight = 44,
  fallback = null,
}) {
  const wrapperRef = useRef(null)
  const branding = useBranding()
  const [isCompact, setIsCompact] = useState(false)
  const hasExplicitBounds = Number.isFinite(maxWidth) && Number.isFinite(maxHeight)

  useEffect(() => {
    if (hasExplicitBounds) return undefined
    const el = wrapperRef.current
    if (!el || typeof window === 'undefined') return undefined

    const sidebar = el.closest('.super-admin-sidebar, .branch-admin-sidebar, .pharmacist-sidebar, aside')
    const shell = el.closest(
      '.super-admin-shell, .admins-page-shell, .profile-super-admin-shell, .branch-admin-page, .pharmacist-page'
    )

    const syncCompactState = () => {
      const collapsedClass = Boolean(shell?.classList.contains('sidebar-collapsed'))
      const narrowSidebar = Boolean(sidebar && sidebar.clientWidth > 0 && sidebar.clientWidth <= 120)
      setIsCompact(collapsedClass || narrowSidebar)
    }

    syncCompactState()

    let resizeObserver
    if (sidebar && typeof ResizeObserver !== 'undefined') {
      resizeObserver = new ResizeObserver(syncCompactState)
      resizeObserver.observe(sidebar)
    }

    let mutationObserver
    if (shell && typeof MutationObserver !== 'undefined') {
      mutationObserver = new MutationObserver(syncCompactState)
      mutationObserver.observe(shell, { attributes: true, attributeFilter: ['class'] })
    }

    window.addEventListener('resize', syncCompactState)

    return () => {
      resizeObserver?.disconnect()
      mutationObserver?.disconnect()
      window.removeEventListener('resize', syncCompactState)
    }
  }, [hasExplicitBounds])

  if (!branding) {
    return (
      <StandalonePmsBrandLogo
        className={className}
        alt={alt}
        maxWidth={maxWidth}
        maxHeight={maxHeight}
        isCompact={isCompact}
        wrapperRef={wrapperRef}
        fallback={fallback}
      />
    )
  }

  const showCustom = branding.hasCustomLogo
  const resolvedMaxWidth = Number.isFinite(maxWidth)
    ? maxWidth
    : (isCompact ? compactMaxWidth : expandedMaxWidth)
  const resolvedMaxHeight = Number.isFinite(maxHeight)
    ? maxHeight
    : (isCompact ? compactMaxHeight : expandedMaxHeight)

  const layout = showCustom
    ? computeLogoLayout(branding.activeMetrics, {
        maxWidth: resolvedMaxWidth,
        maxHeight: resolvedMaxHeight,
      })
    : null

  return (
    <span
      ref={wrapperRef}
      className={`${className}${showCustom ? ' has-custom-logo' : ''}`}
      style={layout ? layout.containerStyle : undefined}
    >
      {showCustom ? (
        <img
          src={branding.logoUrl}
          alt={branding.fileName || alt}
          className="pms-brand-logo-img"
          style={layout.imgStyle}
          onLoad={(event) => branding.recordLogoImageLoad(branding.logoUrl, event.currentTarget)}
          onError={() => branding.markLogoFailed(branding.logoUrl)}
        />
      ) : (
        fallback || <DefaultPmsLogoIcon />
      )}
    </span>
  )
}

export default memo(PmsBrandLogo)
