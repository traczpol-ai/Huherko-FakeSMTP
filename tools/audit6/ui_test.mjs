// Stage 6 browser tests (Playwright, Chromium) against a LOCAL, ISOLATED instance with synthetic data.
// Usage: node ui_test.mjs <baseUrl> <adminUser> <adminPassword> <plainUser> <plainPassword> <outDir>
// Every check records id, module, status (PASS/FAIL/ERROR), seconds and evidence; a check that threw is ERROR (INCOMPLETE), never PASS.
import { chromium } from 'playwright';
import fs from 'node:fs';

const [base, adminUser, adminPw, plainUser, plainPw, outDir] = process.argv.slice(2);
if (!/^http:\/\/(127\.0\.0\.1|localhost)[:/]/.test(base)) { console.error('Refusing to test a non-loopback target.'); process.exit(2); }
fs.mkdirSync(outDir, { recursive: true });
const results = [];
const serverErrors = [];
const consoleErrors = [];

async function check(id, module, name, fn) {
  const t = Date.now();
  let status = 'PASS', evidence = '';
  try { const r = await fn(); status = r.ok ? 'PASS' : 'FAIL'; evidence = r.evidence ?? ''; }
  catch (e) { status = 'ERROR'; evidence = String(e).slice(0, 400); }
  const seconds = (Date.now() - t) / 1000;
  results.push({ id, module, name, status, seconds, evidence });
  console.log(`${status.padEnd(5)} ${id} [${module}] ${name} (${seconds}s)${status === 'PASS' ? '' : '  -> ' + evidence}`);
}

async function login(page, user, pw) {
  await page.goto(base + '/#/login');
  await page.fill('#login-username input, input#login-username', user);
  await page.fill('#login-password input, input#login-password', pw);
  await page.click('#login-submit');
}

const browser = await chromium.launch({ args: ['--no-sandbox'] });
function newContext(opts = {}) {
  return browser.newContext({ viewport: { width: 1366, height: 800 }, ...opts });
}
function watch(page) {
  page.on('response', r => { if (r.status() >= 500) serverErrors.push(`${r.status()} ${r.url()}`); });
  page.on('console', m => { if (m.type() === 'error' && !/srcdoc-polyfill|favicon|srcdoc-polyfill|Failed to load resource.*(401|403|404)|violates the following Content Security Policy/.test(m.text())) consoleErrors.push(m.text().slice(0, 200)); });
  page.on('pageerror', e => consoleErrors.push('pageerror: ' + String(e).slice(0, 200)));
}

const ctx = await newContext();
const page = await ctx.newPage();
watch(page);

{ // diagnostics (not a test): what does the first page load look like in the CI browser?
  const dp = await ctx.newPage();
  dp.on('console', m => console.log('  [diag console]', m.type(), m.text().slice(0, 300)));
  dp.on('requestfailed', r => console.log('  [diag requestfailed]', r.url(), r.failure()?.errorText));
  dp.on('response', r => { if (r.status() >= 400) console.log('  [diag response]', r.status(), r.url()); });
  dp.on('pageerror', e => console.log('  [diag pageerror]', String(e).slice(0, 300)));
  const r = await dp.goto(base + '/#/login', { waitUntil: 'networkidle' });
  console.log('  [diag] login status', r.status(), 'url', dp.url(), 'ua', await dp.evaluate(() => navigator.userAgent));
  console.log('  [diag] body html', (await dp.content()).slice(0, 600).replace(/\s+/g, ' '));
  console.log('  [diag] login input present:', await dp.locator('#login-username').count());
  await dp.screenshot({ path: `${outDir}/ui-diagnostic.png` });
  await dp.close();
}

await check('UI-LOGIN-BAD', 'ui-auth', 'Wrong password shows an error and stays on the login page', async () => {
  await login(page, adminUser, 'definitely-wrong');
  await page.waitForSelector('.login-error', { timeout: 10000 });
  return { ok: page.url().includes('/login'), evidence: page.url() };
});

await check('UI-LOGIN', 'ui-auth', 'Administrator signs in and sees the message list', async () => {
  await login(page, adminUser, adminPw);
  await page.waitForSelector('.messagelist', { timeout: 20000 });
  await page.waitForSelector('.el-table__row', { timeout: 20000 });
  await page.screenshot({ path: `${outDir}/ui-messages.png` });
  const rows = await page.locator('.el-table__row').count();
  return { ok: rows > 0, evidence: `${rows} rows` };
});

await check('UI-RELOAD', 'ui-auth', 'Reload keeps the session (still signed in, list shown)', async () => {
  await page.reload();
  await page.waitForSelector('.el-table__row', { timeout: 20000 });
  return { ok: !page.url().includes('/login'), evidence: page.url() };
});

await check('UI-SEARCH', 'ui-messages', 'Search narrows the list (Polish term) and clearing restores it', async () => {
  const input = page.locator('input[placeholder="Search"]');
  await input.fill('gęślą');
  await page.waitForTimeout(1500);
  const n = await page.locator('.el-table__row').count();
  const txt = await page.locator('.el-table__body').first().innerText();
  await input.fill('');
  await page.waitForTimeout(1500);
  const all = await page.locator('.el-table__row').count();
  return { ok: n >= 1 && /Zażółć/.test(txt) && all >= n, evidence: `filtered=${n}, all=${all}` };
});

await check('UI-SORT', 'ui-messages', 'Clicking the Subject header sorts the list', async () => {
  await page.locator('th:has-text("Subject")').first().click();
  await page.waitForTimeout(1200);
  const subj = async () => (await page.locator('.el-table__body tr td:nth-child(5), .el-table__body tr').allInnerTexts()).slice(0, 8).join('|');
  const a = await subj();
  await page.locator('th:has-text("Subject")').first().click();
  await page.waitForTimeout(1200);
  const b = await subj();
  return { ok: a !== b, evidence: `first=${a.slice(0, 80)} second=${b.slice(0, 80)}` };
});

await check('UI-OPEN-MESSAGE', 'ui-messages', 'Opening a message shows its content pane', async () => {
  await page.locator('.el-table__row').first().click();
  await page.waitForTimeout(2000);
  const txt = await page.locator('body').innerText();
  await page.screenshot({ path: `${outDir}/ui-message-open.png` });
  return { ok: /From|Subject|Attachments|Headers|Plain|HTML/i.test(txt) && page.url().includes('/message/'), evidence: page.url() };
});

const adminRoutes = ['/users', '/user-groups', '/object-groups', '/listeners', '/tls-certificate', '/relay-rules', '/audit', '/message-reads', '/diagnostics', '/branding', '/entra', '/export-access', '/api-tokens', '/api-browser', '/sessions', '/serverlog', '/wiki/user', '/wiki/admin', '/passkeys'];
await check('UI-ADMIN-VIEWS', 'ui-admin', `All ${adminRoutes.length} administrator views render (no blank page, no 5xx, no uncaught error)`, async () => {
  const bad = [];
  for (const r of adminRoutes) {
    const before = serverErrors.length + consoleErrors.length;
    await page.goto(base + '/#' + r);
    await page.waitForLoadState('networkidle', { timeout: 20000 }).catch(() => {});
    await page.waitForTimeout(500);
    const len = (await page.locator('body').innerText()).trim().length;
    if (len < 20 || serverErrors.length + consoleErrors.length > before) bad.push(`${r}: text=${len}, new errors=${serverErrors.slice(-1)}${consoleErrors.slice(-1)}`);
  }
  await page.screenshot({ path: `${outDir}/ui-admin-last.png` });
  return { ok: bad.length === 0, evidence: bad.join(' ; ') || 'ok' };
});

await check('UI-API-BROWSER', 'ui-admin', 'API Browser page loads and lists operations', async () => {
  await page.goto(base + '/#/api-browser');
  await page.waitForLoadState('networkidle').catch(() => {});
  const t = await page.locator('body').innerText();
  await page.screenshot({ path: `${outDir}/ui-api-browser-admin.png` });
  return { ok: /api\/messages|GET|Messages/.test(t), evidence: t.slice(0, 120).replace(/\s+/g, ' ') };
});

await check('UI-LOGOUT', 'ui-auth', 'Logout ends the session (protected route redirects to login)', async () => {
  await page.request.get(base + '/api/account/me');
  const r = await page.request.post(base + '/api/account/logout', { headers: { 'Sec-Fetch-Site': 'same-origin', 'X-XSRF-TOKEN': (await ctx.cookies()).find(c => c.name === 'XSRF-TOKEN')?.value ?? '' } });
  await page.goto(base + '/#/users');
  await page.waitForTimeout(1500);
  return { ok: page.url().includes('/login'), evidence: `logout HTTP ${r.status()}, now at ${page.url()}` };
});

// ---- plain user: must not see or use administrator functions
const uctx = await newContext();
const upage = await uctx.newPage();
watch(upage);
await check('UI-USER-LOGIN', 'ui-auth', 'Plain user signs in', async () => {
  await login(upage, plainUser, plainPw);
  await upage.waitForSelector('.messagelist', { timeout: 20000 });
  return { ok: true, evidence: upage.url() };
});
await check('UI-USER-NO-ADMIN', 'ui-authz', 'Plain user gets no administrator content on admin routes and no admin API data', async () => {
  const leaks = [];
  for (const r of ['/users', '/audit', '/listeners', '/tls-certificate', '/relay-rules', '/entra', '/message-reads']) {
    await upage.goto(base + '/#' + r);
    await upage.waitForTimeout(1200);
    const t = await upage.locator('body').innerText();
    if (/Create user|New user|Add user|Relay rule|Private key|Tenant ID/i.test(t) && !upage.url().includes('login')) leaks.push(r);
  }
  const api = await upage.request.get(base + '/api/admin/users', { headers: { 'Sec-Fetch-Site': 'same-origin' } });
  await upage.screenshot({ path: `${outDir}/ui-user-admin-route.png` });
  return { ok: leaks.length === 0 && [401, 403].includes(api.status()), evidence: `leaks=${leaks}, /api/admin/users=${api.status()}` };
});
await check('UI-USER-API-BROWSER', 'ui-authz', 'Operations offered by the API Browser are refused by the server for a user without permissions (read-only account)', async () => {
  const c = await newContext();
  const p = await c.newPage();
  await p.goto(base + '/#/login');
  await p.waitForSelector('#login-submit');
  await login(p, 'u6ro', plainPw);
  await p.waitForSelector('.messagelist', { timeout: 20000 });
  const xsrf = (await c.cookies()).find(x => x.name === 'XSRF-TOKEN')?.value ?? '';
  const res = [];
  for (const [m, path] of [['GET', '/api/admin/users'], ['GET', '/api/admin/audit'], ['GET', '/api/admin/listeners'], ['DELETE', '/api/messages/*'], ['POST', '/api/messages/markAllRead']]) {
    const r = await p.request.fetch(base + path, { method: m, headers: { 'Sec-Fetch-Site': 'same-origin', 'X-XSRF-TOKEN': xsrf } });
    res.push(`${m} ${path}=${r.status()}`);
  }
  await c.close();
  return { ok: res.every(x => /=(401|403)$/.test(x)), evidence: res.join(', ') };
});

// ---- responsive layout
for (const [name, w, h] of [['phone', 375, 667], ['tablet', 768, 1024], ['laptop', 1280, 720]]) {
  await check('UI-RESPONSIVE-' + name.toUpperCase(), 'ui-responsive', `${name} ${w}x${h}: no horizontal page overflow on login and message list`, async () => {
    const c = await newContext({ viewport: { width: w, height: h } });
    const p = await c.newPage();
    watch(p);
    await p.goto(base + '/#/login');
    await p.waitForSelector('#login-submit', { timeout: 15000 });
    const o1 = await p.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    await login(p, plainUser, plainPw);
    await p.waitForSelector('.messagelist', { timeout: 20000 });
    await p.waitForTimeout(1000);
    const o2 = await p.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
    await p.screenshot({ path: `${outDir}/ui-${name}.png` });
    await c.close();
    return { ok: o1 <= 1 && o2 <= 1, evidence: `overflow px: login=${o1}, list=${o2}` };
  });
}

await check('UI-NO-5XX', 'ui-health', 'No HTTP 5xx and no uncaught browser errors seen during all UI tests', async () => ({
  ok: serverErrors.length === 0 && consoleErrors.length === 0, evidence: JSON.stringify({ serverErrors: serverErrors.slice(0, 5), consoleErrors: consoleErrors.slice(0, 5) }) }));

await browser.close();
fs.writeFileSync(`${outDir}/ui-results.json`, JSON.stringify({ tool: 'tools/audit6/ui_test.mjs', results }, null, 1));
process.exit(results.some(r => r.status === 'FAIL') ? 1 : results.some(r => r.status === 'ERROR') ? 2 : 0);
