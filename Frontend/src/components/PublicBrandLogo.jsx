import { memo } from 'react'
import { Link } from 'react-router-dom'
import PmsBrandLogo from './PmsBrandLogo'
import { useBranding } from './useBranding'

function PublicBrandLogo({
  to = '/',
  light = false,
  className = '',
  maxWidth = 112,
  maxHeight = 36,
  subtitle = 'Pharmacy Management System',
}) {
  const branding = useBranding()
  const appName = branding?.appName || 'PMS'

  return (
    <Link
      className={`pms-logo${light ? ' pms-logo--light' : ''}${className ? ` ${className}` : ''}`}
      to={to}
    >
      <PmsBrandLogo
        className="pms-logo-mark"
        alt={`${appName} logo`}
        maxWidth={maxWidth}
        maxHeight={maxHeight}
      />
      <span>
        <strong>{appName}</strong>
        {subtitle ? <small>{subtitle}</small> : null}
      </span>
    </Link>
  )
}

export default memo(PublicBrandLogo)
