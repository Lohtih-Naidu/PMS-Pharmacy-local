import QRCode from 'qrcode'

export async function preparePaymentQr(response) {
  if (response.expiresAt && new Date(response.expiresAt).getTime() <= Date.now()) throw new Error('This checkout has expired. Verify its status before requesting another QR.')
  let image = response.qrImageUrl
  if (typeof image === 'string' && /^iVBORw0KGgo[A-Za-z0-9+/=\s]+$/.test(image)) image = `data:image/png;base64,${image.replace(/\s/g, '')}`
  if (typeof image === 'string' && (/^https:\/\//i.test(image) || /^data:image\/(png|jpeg|webp);base64,[A-Za-z0-9+/=]+$/.test(image))) {
    return { ...response, qrImageUrl: image }
  }
  if (/^https:\/\//i.test(response.paymentUrl || '')) {
    // Encode the exact server-issued checkout locally; no patient/payment data
    // is sent to a third-party QR-image service.
    const qrImageUrl = await QRCode.toDataURL(response.paymentUrl, { width: 320, margin: 4, errorCorrectionLevel: 'M' })
    return { ...response, qrImageUrl, checkoutType: 'hosted_link_qr' }
  }
  throw new Error('Cashfree did not return a usable QR image or secure checkout URL.')
}
