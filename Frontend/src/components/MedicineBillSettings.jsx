import { DEFAULT_BILL_TEMPLATE } from './medicineBillTemplate'


export default function MedicineBillSettings({ value, onChange }) {
  const config = { ...DEFAULT_BILL_TEMPLATE, ...value }
  const change = (key, next) => onChange({ ...config, [key]: next })
  return <fieldset className="settings-section-card">
    <legend>Medicine bill template</legend>
    <p>Applied to pharmacist receipts after verified full payment. Bill IDs and tax amounts always come from the backend. Pharmacy identity, GSTIN and licence use Pharmacy Information.</p>
    <div className="settings-form-grid">
      <label className="settings-form-group">Template<select value={config.template} onChange={e => change('template', e.target.value)}><option value="classic">Classic A4</option><option value="compact">Compact receipt</option></select></label>
      <label className="settings-form-group">Bill heading<input maxLength={80} value={config.title} onChange={e => change('title', e.target.value)} /></label>
      <label className="settings-form-group">Logo URL (HTTPS)<input type="url" pattern="https://.*" value={config.logoUrl} onChange={e => change('logoUrl', e.target.value)} placeholder="https://example.com/logo.png" /></label>
      <label className="settings-form-group">Footer<input maxLength={200} value={config.footer} onChange={e => change('footer', e.target.value)} /></label>
      <label className="settings-form-group">Terms / return policy<textarea maxLength={1000} value={config.terms} onChange={e => change('terms', e.target.value)} /></label>
    </div>
    {Object.entries({ showPatientContact: 'Patient contact and address', showGender: 'Patient age and gender', showBatch: 'Batch, expiry and HSN', showGst: 'GST breakdown' }).map(([key, label]) => <label key={key} style={{ display: 'block', margin: '10px 0' }}><input type="checkbox" checked={config[key]} onChange={e => change(key, e.target.checked)} /> {label}</label>)}
    <p>Preview: <strong>{config.title || 'Medicine Bill'}</strong> · {config.template === 'compact' ? 'Compact receipt' : 'Classic A4'} · Backend bill ID · Patient · Medicines · Total · Payment details</p>
    <small>Backend integration is required to preserve this template on issued invoices and apply it to downloaded PDFs.</small>
  </fieldset>
}
