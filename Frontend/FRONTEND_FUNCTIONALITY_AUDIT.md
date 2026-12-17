# Complete Frontend Functionality Audit — PMS (`Frontend/`)

**Audit Scope:** `c:\Users\ADMIN\OneDrive\Pictures\PMS-Pharmacy-local\Frontend\`  
**Audit Date:** 2026-12-16  
**Notice on Project Scope:** Although the audit prompt template referenced CMS clinical workflows (`Doctor`, `Receptionist`, `Lab Technician`, appointments, consultations, laboratory), dynamic project inspection confirmed this repository is **PMS (Pharmacy Management System)** supporting three active application roles (`Super Admin`, `Pharmacy Admin`, and `Pharmacist`) plus public onboarding/authentication flows. All existing modules were inventoried and audited dynamically; absent CMS clinical/lab modules are recorded as **Not Applicable / Absent in Repository**.

---

## 1. Complete Module Inventory, Pages, and Routes

| Area / Role | Route(s) | Page / Entry Component | Audit Verification Basis |
| --- | --- | --- | --- |
| **Public / Marketing** | `/` | `Frontend/src/pages/PmsLanding.jsx` | Browser E2E (Chrome & Edge) + Static |
| **Public / Demo Request** | `/request-demo` | `Frontend/src/pages/DemoRequest.jsx` | Browser E2E (`demoEmailValidation.test.mjs`, Chrome & Edge) |
| **Public / Plan Checkout & Inquiry** | `/plan-inquiry`, `/subscribe`, `/contact` | `Frontend/src/pages/PlanInquiry.jsx` | Browser E2E (Chrome & Edge) + Static |
| **Public / Invitation Acceptance** | `/accept-invitation`, `/invitation/accept` | `Frontend/src/pages/AcceptInvitation.jsx` | Browser E2E (Chrome & Edge) + Static |
| **Authentication & Recovery** | `/login`, `/forgot-password`, `/verify-otp`, `/reset-password` | `Login.jsx`, `ForgotPassword.jsx`, `VerifyOTP.jsx`, `ResetPassword.jsx` | Browser E2E (Chrome & Edge) + Static |
| **Super Admin — Dashboard** | `/super-admin/dashboard`, `/superadmin/dashboard` | `Frontend/src/pages/Super Admin/SuperAdminDashboard.jsx` | Browser E2E (Chrome & Edge) + Static |
| **Super Admin — Admins** | `/super-admin/admins` | `Frontend/src/pages/Super Admin/Admins.jsx` | Unit (`adminsManagement.test.mjs`) + Static |
| **Super Admin — Users & Permissions** | `/super-admin/users-permissions`, `/super-admin/roles`, `/superadmin/roles` | `Frontend/src/pages/Super Admin/UsersPermissions.jsx` | Static Review |
| **Super Admin — Subscription Plans & Requests** | `/super-admin/subscription-plans`, `/super-admin/plans`, `/superadmin/plans` | `Frontend/src/pages/Super Admin/SubscriptionPlans.jsx` | Unit (`subscriptionIntegration.test.mjs`) + Static |
| **Super Admin — Medicines (Broken/Legacy)** | `/super-admin/medicines` | `Frontend/src/pages/Super Admin/Medicines.jsx` | Static Review |
| **Super Admin — System Settings & Cashfree** | `/super-admin/system-settings`, `/superadmin/settings` | `Frontend/src/pages/Super Admin/SystemSettings.jsx` | Browser E2E (`systemSettingsLogo.test.mjs`, Chrome & Edge) |
| **Super Admin — Revenue Reports** | `/super-admin/reports` | `Frontend/src/pages/Super Admin/Reports.jsx` | Unit (`reports.test.mjs`, `auditVerification.test.mjs`) + Static |
| **Super Admin — Audit Logs** | `/super-admin/audit-logs`, `/super-admin/activity-logs` | `Frontend/src/pages/Super Admin/Audit Logs.jsx` | Unit (`auditLogs.test.mjs`) + Browser E2E (Chrome & Edge) |
| **Super Admin — Notifications** | `/super-admin/notifications` | `Frontend/src/pages/Super Admin/Notifications.jsx` | Unit (`notifications.test.mjs`, `unreadNotificationFix.test.mjs`) + Static |
| **Super Admin — Profile & Password** | `/profile`, `/change-password`, `/super-admin/profile`, `/super-admin/change-password` | `Frontend/src/pages/Super Admin/SuperAdminProfile.jsx` | Static Review |
| **Super Admin — Unrouted Legacy Pages** | _(redirected to `/super-admin/dashboard`)_ | `Clinics.jsx`, `Branches.jsx`, `SuperAdminModulePage.jsx` | Static Review |
| **Admin — Dashboard** | `/admin/dashboard` | `Frontend/src/pages/Admin/AdminDashboard.jsx` | Unit (`dashboardLoading.test.mjs`, `pharmacyDashboardAuth.test.mjs`) + Browser E2E |
| **Admin — Notifications** | `/admin/notifications` | `Frontend/src/pages/Admin/Notifications.jsx` | Browser E2E (`adminNotificationsIntegration.test.mjs`) + Static |
| **Admin — Users / Pharmacists** | `/admin/users`, `/admin/users/add` | `Frontend/src/pages/Admin/Users.jsx` | Static Review |
| **Admin — Roles & Permissions** | `/admin/roles-permissions`, `/admin/roles` | `Frontend/src/pages/Admin/RolesPermissions.jsx` | Static Review |
| **Admin — Pharmacies** | `/admin/pharmacies` | `Frontend/src/pages/Admin/Pharmacies.jsx` | Static Review |
| **Admin — Branches** | `/admin/branches` | `Frontend/src/pages/Admin/Branches.jsx` | Static Review |
| **Admin — Medicines** | `/admin/medicines` | `Frontend/src/pages/Admin/Medicines.jsx` | Unit (`medicineAbortFix.test.mjs`) + Static |
| **Admin — Stock & Valuation** | `/admin/stock`, `/inventory`, `/low-stock`, `/near-expiry`, `/out-of-stock`, `/stock-summary`, `/transactions`, `/valuation`, `/expired` | `Frontend/src/pages/Admin/Stock.jsx` | Static Review |
| **Admin — Suppliers** | `/admin/suppliers` | `Frontend/src/pages/Admin/Suppliers.jsx` | Static Review |
| **Admin — Purchase Orders** | `/admin/purchase-orders` | `Frontend/src/pages/Admin/PurchaseOrders.jsx` | Static Review |
| **Admin — Stock Transfers** | `/admin/stock-transfers` | `Frontend/src/pages/Admin/StockTransfers.jsx` | Static Review |
| **Admin — Prescriptions** | `/admin/prescriptions` | `Frontend/src/pages/Admin/Prescriptions.jsx` | Static Review |
| **Admin — Dispensing** | `/admin/dispensing` | `Frontend/src/pages/Admin/Dispensing.jsx` | Static Review |
| **Admin — Expiry Alerts** | `/admin/expiry-alerts` | `Frontend/src/pages/Admin/ExpiryAlerts.jsx` | Static Review |
| **Admin — Reports** | `/admin/reports` | `Frontend/src/pages/Admin/Reports.jsx` | Static Review |
| **Admin — Settings & Cashfree/Bank** | `/admin/settings` | `Frontend/src/pages/Admin/Settings.jsx` | Browser E2E (Chrome & Edge, `pharmacistSettings.test.mjs`) + Static |
| **Admin — Profile & Password** | `/admin/profile`, `/admin/change-password` | `SuperAdminProfile.jsx` (`roleType="pharmacy-admin"`) | Static Review |
| **Admin — Unrouted Legacy/Missing** | _(not routed)_ | `CmsIntegration.jsx`, `AdminApiScreen.jsx` | Static Review |
| **Pharmacist — Dashboard** | `/pharmacist/dashboard` | `Frontend/src/pages/Pharmacist/Dashboard.jsx` | Unit (`pharmacistDashboard.test.mjs`, `pharmacistAudit.test.mjs`) + Static |
| **Pharmacist — Dispensing & History** | `/pharmacist/dispensing`, `/pharmacist/dispensing/history` | `Dispensing.jsx`, `PrescriptionWorkspace.jsx` | Browser E2E (`savedReferences.test.mjs`, `dispensingPatientSelection.test.mjs`) + Unit |
| **Pharmacist — Medicines** | `/pharmacist/medicines` | `Frontend/src/pages/Pharmacist/Medicines.jsx` | Unit (`pharmacistMedicines.test.mjs`) |
| **Pharmacist — Bills & Payments** | `/pharmacist/bills`, `/pharmacist/payments` (redirect) | `Frontend/src/pages/Pharmacist/Bills.jsx` (`Payments.jsx` unrouted) | Browser E2E (`pharmacistUiFixes.test.mjs`) + Static |
| **Pharmacist — Returns** | `/pharmacist/returns` | `Frontend/src/pages/Pharmacist/Returns.jsx` | Unit (`returnsWorkflow.test.mjs`, `returnsIntegration.test.mjs`) + Static |
| **Pharmacist — Reports** | `/pharmacist/reports` | `Frontend/src/pages/Pharmacist/Reports.jsx` | Unit (`pharmacistAudit.test.mjs`) |
| **Pharmacist — Notifications** | `/pharmacist/notifications` | `Frontend/src/pages/Pharmacist/Notifications.jsx` | Unit (`notifications.test.mjs`, `unreadNotificationFix.test.mjs`) |
| **Pharmacist — Settings (7 Subpages)** | `/pharmacist/settings/*` (`account`, `security`, `notifications`, `appearance`, `language`, `preferences`, `about`) | `Frontend/src/pages/Pharmacist/Settings/*.jsx` | Browser E2E (`pharmacistSettings.test.mjs`) |
| **Pharmacist — Profile & Password** | `/pharmacist/profile`, `/pharmacist/change-password` | `SuperAdminProfile.jsx` (`roleType="pharmacist"`) | Static Review |

---

## 2. Functionality Status Classification

### A. Passed Functionality (Verified by Automated Unit & Headless Browser E2E)
- **Route Guards & Unauthorized Direct URL Redirects:** `/super-admin/*`, `/admin/*`, `/pharmacist/*` redirect to `/login` when unauthenticated or when JWT is expired (verified in Google Chrome & Microsoft Edge).
- **Public Landing & Demo Request Validation:** `DemoRequest.jsx` work email rules (trimmed outer whitespace, mandatory check, spaces error, leading-digit rejection, regex check, paste/autofill/blur/submit prevention) pass all unit + Chrome E2E tests.
- **Public Subscription Checkout (`PlanInquiry.jsx`):** Sends `billingCycle: 'annual'` / `'monthly'`, parses `branchCount` to positive integer, and preserves `idempotencyKey` across retry submissions (verified in Chrome & Edge).
- **Subscription Invitation Acceptance (`AcceptInvitation.jsx`):** Extracts token from URL fragment (`#token=...`) or query string (`?token=...`) and enforces minimum 12-character password matching backend DTO (verified in Chrome & Edge).
- **Super Admin Dashboard, System Settings, Audit Logs & Revenue PDF XSS Escaping:**
  - `SuperAdminDashboard` renders without throwing on populated medicine rows.
  - `SystemSettings` strips sensitive SMTP/SMS secrets before browser persistence and surfaces backend `500` errors instead of fake success.
  - `Audit Logs` retains returned records when backend omits `branchId` metadata.
  - `getSuperAdminRevenueReport` unwraps `pharmacyRevenue`; `exportSuperAdminRevenuePdf` escapes HTML/XSS payloads.
- **Admin Cashfree Settings (`Admin/Settings.jsx`):** Retains typed secrets when bank-details validation fails, syncs `card` with `creditCard`/`debitCard`, prevents duplicate submits, and reveals bank account number with merchant secrets toggle (verified in Chrome & Edge).
- **Pharmacist Settings (7 Subpages), Navigation, Language Switching (`en`/`te`), Logo Upload/Rendering, Notifications Bell & Badge Isolation:** All verified across Chrome / Edge E2E and unit tests.
- **7-Viewport Responsiveness (Chrome & Edge):** Zero horizontal overflow (`scrollWidth <= innerWidth + 2`) verified at `360px`, `390px`, `768px`, `1024px`, `1280px`, `1440px`, `1920px` on `/`, `/login`, `/request-demo`, `/super-admin/dashboard`, and `/admin/dashboard`.

### B. Failed / Remaining Low-to-High Issues Found (Requires Follow-Up or Backend Alignment)

| Severity | Module / File | Issue Summary | Root Cause & Reproduction |
| --- | --- | --- | --- |
| **High (Security)** | `Login.jsx:221`, `api.js:421` | Pharmacy Admin plaintext password stored in `sessionStorage` (`__pms_admin_pending_auth`) for silent token re-login | Backend has no refresh token endpoint, so frontend stored credentials to re-call `/api/auth/login` on 401. |
| **High (Backend-Dependent)** | `ForgotPassword.jsx:27-35` | Forgot password loop sends all roles to `pharmacy-auth/forgot-password`; `PharmacyAuthController` only checks `Role == "Pharmacist"` and returns 200 OK even when absent | Backend lacks Super Admin / Pharmacy Admin forgot-password endpoints; `ForgotPassword.jsx` breaks on first 200 OK and marks role `'super-admin'`. |
| **High (API Contract)** | `Super Admin/Notifications`, `api.js:4866` | Targeted recipient lookup calls `GET /api/pharmacy-super-admin/notifications/recipients` -> **404** | Backend endpoint does not exist (`Backend/Controllers/`). Also `All Admins` and `All Pharmacists` send identical `{ recipientType: 'All' }`. |
| **High (Workflow)** | `Admin/Dispensing.jsx:226, 275, 301` | Direct dispense calls `dispensePrescription` without `PrescriptionId`/`PrescriptionItemId`; RowActions always wire Edit->Dispense and Delete->Invoice across all tabs | `api.js:2805` hardcodes `prescriptionId: 0` when absent; backend `/api/pharmacy/dispense` rejects without existing Rx item IDs. |
| **High (Workflow)** | `Admin/StockTransfers.jsx:1130-1135, 1430` | Transfer statuses in Edit modal (`Draft`, `Pending`, `Dispatched`, `Received`, `Cancelled`) mismatch backend `POST .../status` (`Approved` or `Cancelled`); `RowActions` lacks `Dispatch` / `Approve` wiring (`handleDispatch` unused) | Mismatched status enums and missing action trigger for intermediate transfer steps. |
| **Medium (API Contract)** | `Admin/Prescriptions.jsx:147, 206, 222, 236` | Create manual prescription passes `Number(medicineName)` as `medicineId`; Edit/Complete/Cancel call `DoctorPrescriptionController` (`[Authorize(Roles="Doctor")]`) causing **403** for Admin | `Admin/Prescriptions.jsx` lacks medicine selector for `medicineId` and calls Doctor-only endpoints. |
| **Medium (UI/Filter)** | `Pharmacist/Medicines.jsx:98-100, 240` | `categoryFilter`, `dosageFilter`, `statusFilter`, `branchDosageForms` are defined/computed without UI filter dropdowns | Removed/unwired filter bar controls during earlier table UI pass. |
| **Medium (Workflow)** | `Pharmacist/Bills.jsx:397, 976` | `"Simulate Customer Payment"` test button renders on UPI QR modal without dev gating; orphaned Cancel/Refund modals have no UI triggers; `createPaymentGatewayQr` omits `directUpi: true`; Bank Transfer tab doesn't fetch `/api/payments/bills/{billId}/bank-transfer-details` | Test simulator button left exposed in UI; Cancel/Refund table buttons removed earlier while state/modals stayed behind. |
| **Medium (Broken Page)** | `Super Admin/Medicines.jsx` | Routed at `/super-admin/medicines`, calls removed `/api/pharmacy-super-admin/medicines` and Pharmacist/Admin-only `DELETE /api/medicine/{id}` (403); `onMenu={() => {}}` dead | Page retained after backend endpoint removal. |
| **Medium (Broken Tab/API)** | `Admin/CmsIntegration.jsx`, `Super Admin/SystemSettings.jsx:579-580` | `CmsIntegration` calls unimplemented `pharmacy/settings/cms-*`; Super Admin `Email Settings` / `SMS Settings` tabs send fields ignored by `SuperAdminSettingsDto` | Unimplemented backend contracts. |
| **Medium (Permissions Fallback)** | `config/permissions.js:118-127`, `Admin/RolesPermissions.jsx:180` | `hasPermission(null, ...)` fails open (`true`); `RolesPermissions` falls back to `defaultFullPermissions()` on fetch error | Default-allow fallback if permission fetch fails before cache populates. |
| **Medium (Unwired Handlers)** | `Admin/Stock.jsx:1021, 1046`, `Admin/ExpiryAlerts.jsx:85`, `Admin/Users.jsx:672-717` | `handleQuarantine` (Stock), `handleAssign`/`openPermissions`/`handleResetPassword` (Users) are dead handlers; `disposeInventoryBatch` passes string `batchNo` and omits `quantity` | Incomplete UI refactor leaving unreachable functions/modals and string vs integer ID mismatch. |
| **Medium (Bundle & Lint)** | Repo-wide ESLint & `vite build` | `npm run lint` reports remaining non-runtime-crash warnings/errors (`react-hooks/set-state-in-effect`, `no-unused-vars`, `no-empty`); `index-*.js` main chunk is `328.63 kB` (`vendor-xlsx` is lazy at `424.21 kB`) | Pre-existing React 19 lint rules & unused helper leftovers; no `no-undef` errors remain in `src/`. |
| **Low (Legacy Test Files)** | `prescriptionBrowser.test.mjs`, `returnsBrowser.test.mjs`, `dispensingPatientSelection.test.mjs:390` | Pre-refactor browser tests fail (`prescriptionBrowser` expects free-text patient flow without ID selection; `returnsBrowser` expects initial `datalist` before Bill lookup; `dispensingPatientSelection` mocks `'Gateway timeout'` while asserting `'timed out'`) | Test fixtures not updated alongside subsequent production workflow changes (explicitly preserved rather than altering test expectations without authorization). |

### C. Blocked & Untested Functionality (Live Environment Dependencies)
- **Live Cashfree Checkout Execution & Settlement Webhooks:** Blocked from end-to-end execution because test runner executes against mocked APIs without live Cashfree sandbox credentials or ngrok tunnel backend (`fiddling-suitably-cusp.ngrok-free.dev` / `localhost:5001` not started in audit session).
- **Live Server-Side CRUD & Multi-Tenant DB Isolation:** Verified statically against `Backend/Controllers/*.cs` and `Backend/DTOs/*.cs` and verified at runtime using CDP `Fetch`/mock API harnesses; live database execution with real SQL Server persistence was not run (strictly frontend-only session).
- **Mozilla Firefox Compatibility:** Blocked / Untested — Firefox is not installed in the Windows test environment (`C:\Program Files\Mozilla Firefox\firefox.exe` missing).
- **CMS Clinical / Lab Modules (Doctor Consultation, Appointments, OP Billing, Lab Samples/Results):** Absent from this Pharmacy Management System codebase.

---

## 3. Confirmed Security Audit Findings

| Finding | File & Line | Status | Details |
| --- | --- | --- | --- |
| Missing Route Auth Guards (`/super-admin/*`, `/admin/*`, `/pharmacist/*`) | `Frontend/src/App.jsx` | **Fixed** | Added `SuperAdminProtectedRoute`, JWT checks inside `AdminPermissionRoute`, and `PharmacistProtectedRoute` across all role routes. |
| Role Token Confusion in Password Change | `Frontend/src/components/ChangePasswordForm.jsx:104-119` | **Fixed** | Prioritized explicit `roleType` prop over leftover tokens from other sessions in storage. |
| Stored/Reflected XSS in Revenue PDF Export | `Frontend/src/config/api.js` (`exportSuperAdminRevenuePdf`) | **Fixed** | Added `escapeHtml` sanitization on all dynamic HTML interpolations passed to `printWindow.document.write`. |
| Plaintext Secrets Cached in `localStorage`/`sessionStorage` (`SystemSettings`) | `Frontend/src/pages/Super Admin/SystemSettings.jsx` | **Fixed** | Stripped `smtpPassword`, `smsApiKey`, `smsApiSecret`, `secretKey`, `paymentApiKey` before writing `pms_system_settings`. |
| SVG Sanitization in Logo Storage | `Frontend/src/services/appLogoStorage.js` | **Verified Safe** | Strips `<script>`, `<foreignObject>`, and inline `on*` attributes; validates magic bytes. |
| Cashfree Secret Leakage Check | `Frontend/src/` | **Verified Clean (Static/Build)** | No hardcoded Cashfree secret keys or Razorpay references found anywhere in `Frontend/src/` or built `dist/`. |
| Plaintext Password in `sessionStorage` (`__pms_admin_pending_auth`) | `Login.jsx:221`, `api.js:421` | **Open Risk (Backend Auth Dependency)** | Used to silently re-login expired Pharmacy Admin JWTs because backend lacks refresh tokens. Documented in `BACKEND_ISSUES_REPORT.md`. |
| Persistent JWTs in `localStorage` on "Remember Me" | `Login.jsx:197, 218` | **Accepted Risk / Design Choice** | Persistent token in `localStorage` vs `sessionStorage` exposes session to any future XSS; standard trade-off with Remember Me checkbox. |
