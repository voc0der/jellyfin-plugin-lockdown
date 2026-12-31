// Hiding plugins from strangers: what someone who is not signed in can tell from outside, with every plugin that
// Lockdown knows installed. Jellyfin is told that these tests are a proxy, and then believes the address they name.

import { expect, test } from '@playwright/test';
import { signIn as signInToWeb } from './harness/jellyfin-web.mjs';
import { otherPlugins } from './harness/plugins.mjs';
import { ADMIN, HOME, PLUGIN_ID, jellyfin, network, restartFresh, runWizard, setNetwork, signIn, startFresh, stopFresh } from './harness/stack.mjs';

const stock = JSON.parse(process.env.LOCKDOWN_E2E).base;
const at = address => ({ 'X-Forwarded-For': address });
const STRANGER = at('203.0.113.9');
const VISITOR = at('198.51.100.7');
const SSO_ID = '3c3b1a1d-7470-466f-a565-b3041e54724d';
const NAMES = /arr.?calendar|seerr|ytdl|seasonals|javascript.?injector|lockdown|sso|wholphin/i;

// Everything there is to see in an answer, but for what is different each time.
async function answer(base, path, method = 'GET', headers = STRANGER) {
  const response = await fetch(base + path, { method, headers, redirect: 'manual' });
  const own = [...response.headers].filter(([name]) => !['date', 'x-response-time-ms'].includes(name));
  return { status: response.status, headers: own, body: (await response.text()).replace(/"traceId":"[^"]*"/, '') };
}

let base;
let token;
test.beforeAll(async () => {
  test.setTimeout(180_000);
  base = await startFresh({}, await otherPlugins());
  await runWizard(base);
  ({ token } = await signIn(base, ADMIN));
  await setNetwork(base, token, { ...await network(base, token), KnownProxies: HOME });
  await restartFresh(base);
});

test.afterAll(stopFresh);

const hide = async (others = {}) => jellyfin(base, 'PUT', '/Lockdown/Settings', {
  token,
  body: { ...await jellyfin(base, 'GET', '/Lockdown/Settings', { token }), HidePlugins: true, ...others }
});

// Open ones, ones that ask for a login, and one that does either.
const ENDPOINTS = [
  '/Plugins/ArrCalendar/Client/arr-calendar.js', '/Plugins/ArrCalendar/Calendar', '/Plugins/ArrCalendar/Image/sonarr/1/poster',
  '/Plugins/SeerrIntegration/Client/seerr-integration.js', '/Plugins/SeerrIntegration/Hint',
  '/Plugins/SeerrProxy/Status', '/Plugins/SeerrProxy/api/v1/auth/me', '/Plugins/SeerrProxy/api/v1/nope',
  '/Plugins/YtdlMaterial/ClientScript', '/Plugins/YtdlMaterial/Status', '/Plugins/YtdlMaterial/Stream/x',
  '/JavaScriptInjector/public.js', '/JavaScriptInjector/private.js', '/JavaScriptInjector/Configuration/configPage.css', '/JavaScriptInjector/vendor/lint.min.js',
  '/Seasonals/Config', '/Seasonals/Resources/seasonals.js', '/wholphin/public', '/wholphin/homesettings',
  '/SSO/OID/GetNames', '/SSO/OID/Get', '/SSO/SAML/GetNames', '/Lockdown/Status', '/lockdown/%53ettings/'
];

test('nothing a stranger can ask for tells which plugins there are', async () => {
  const told = [];
  for (const path of ENDPOINTS) {
    told.push([path, (await answer(base, path)).status]);
  }

  // As it is without hiding: each of them says that it is there.
  const nothing = await answer(base, '/nope');
  expect(nothing).toMatchObject({ status: 404, body: '' });
  expect(told.filter(([, status]) => status === 200).length).toBeGreaterThan(5);
  expect(told.filter(([, status]) => status === 401).length).toBeGreaterThan(5);

  await hide();
  for (const method of ['GET', 'HEAD', 'POST', 'PUT', 'OPTIONS']) {
    const expected = await answer(base, '/nope', method);
    for (const path of [...ENDPOINTS, '/Plugins/Nope/Calendar', '/api-docs/openapi.json', '/api-docs/swagger/index.html', '//api-docs/redoc/index.html']) {
      expect(await answer(base, path, method), `${method} ${path}`).toEqual(expected);
    }
  }

  // Jellyfin itself answers for these, by name.
  for (const [there, not] of [
    ['/web/ConfigurationPage?name=Lockdown', '/web/ConfigurationPage?name=Nope'],
    [`/Plugins/${PLUGIN_ID}/1.0.0.0/Image`, `/Plugins/${crypto.randomUUID()}/1.0.0.0/Image`]
  ]) {
    expect(await answer(base, there), there).toEqual(await answer(base, not));
  }

  // An invalid login is no login.
  const invalid = { ...STRANGER, Authorization: `MediaBrowser Token="${'0'.repeat(32)}"` };
  expect(await answer(base, '/Lockdown/Status', 'GET', invalid)).toEqual(nothing);
  expect(await answer(base, '/Plugins/SeerrProxy/api/v1/auth/me', 'GET', { ...STRANGER, 'X-Api-Key': '0'.repeat(32) })).toEqual(nothing);
});

test('an admin can hide plugins from behind proxies that Jellyfin knows', async () => {
  const save = headers => jellyfin(base, 'GET', '/Lockdown/Settings', { token })
    .then(settings => jellyfin(base, 'PUT', '/Lockdown/Settings', { token, headers, body: { ...settings, HidePlugins: true } }));

  await expect(save(at('198.51.100.40, 198.51.100.41'))).rejects.toThrow(/400.*Jellyfin puts you at 198\.51\.100\.41, but .* add it to Known Proxies/);
  // One proxy, and two that both write down the caller.
  await save(at('198.51.100.40'));
  await save(at('198.51.100.40, 198.51.100.40'));
  expect(await jellyfin(base, 'GET', '/Lockdown/Status', { token, headers: at('198.51.100.40, 198.51.100.40') })).toMatchObject({ YourAddress: '198.51.100.40' });
});

test('a stranger gets Jellyfin Web\'s own page', async () => {
  await hide();
  const original = await (await fetch(`${stock}/web/index.html`)).text();
  expect(original).not.toMatch(NAMES);
  const end = original.indexOf('</head>');
  for (const path of ['/web/', '/web/index.html', '/web//index.html', '/web/%69ndex.html?x=1']) {
    const page = await answer(base, path, 'GET', { ...STRANGER, 'If-None-Match': '*', Range: 'bytes=0-9', 'Accept-Encoding': 'br' });
    expect(page.status, path).toBe(200);
    // With what loads it again after signing in, at the end of its head.
    const rest = end + page.body.length - original.length;
    expect(page.body.slice(0, end) + page.body.slice(rest), path).toBe(original);
    expect(page.body.slice(end, rest)).toMatch(/^<script>\(function/);
    expect(page.body).not.toMatch(NAMES);
    expect(Object.fromEntries(page.headers), path).toMatchObject({ 'content-type': 'text/html', 'cache-control': 'no-cache' });
    expect(page.headers.map(([name]) => name).filter(name => /etag|modified|encoding|range/.test(name)), path).toEqual([]);
  }

  // Someone at home gets what the plugins added.
  expect(await (await fetch(`${base}/web/index.html`)).text()).toContain('Seasonals');
});

test('people can still sign in, and whoever is signed in sees everything', async () => {
  const signInPaths = ['/SSO/OID/start/nope', '/SSO/OID/redirect/nope', '/SSOViews/apiClient.js', '/SSOViews/linking'];
  const before = await Promise.all(signInPaths.map(path => answer(base, path, 'GET', {})));
  await hide();
  expect(await Promise.all(signInPaths.map(path => answer(base, path)))).toEqual(before);

  // With the login each of them reads, from an address nobody was at.
  const login = { Authorization: `MediaBrowser Token="${token}"` };
  const open = await answer(base, '/Seasonals/Config', 'GET', {});
  expect(open.status).toBe(200);
  expect((await answer(base, '/Seasonals/Config', 'GET', { ...at('198.51.100.30'), 'X-Api-Key': token })).status).toBe(200);
  expect((await answer(base, '/Seasonals/Config?api_key=' + token, 'GET', at('198.51.100.30'))).status).toBe(200);
  expect((await answer(base, '/Seasonals/Config', 'GET', at('198.51.100.30'))).status).toBe(404);
  expect((await answer(base, '/Plugins/ArrCalendar/Calendar', 'GET', { ...at('198.51.100.30'), ...login })).status).not.toBe(404);

  // Then a browser there may load what it sends no login with.
  await jellyfin(base, 'GET', '/Users/Me', { token, headers: at('198.51.100.30') });
  expect(await answer(base, '/Seasonals/Config', 'GET', at('198.51.100.30'))).toEqual(open);
  expect((await answer(base, '/web/ConfigurationPage?name=Lockdown', 'GET', at('198.51.100.30'))).status).toBe(200);
  expect((await answer(base, '/Lockdown/Status', 'GET', at('198.51.100.30'))).status).toBe(401);
});

test('an admin can leave one visible', async () => {
  await hide({ ShownToStrangers: ['Jellyfin.Plugin.Seasonals/Seasonals.GetConfig'] });
  expect((await answer(base, '/Seasonals/Config')).status).toBe(200);
  expect((await answer(base, '/Seasonals/Resources/seasonals.js')).status).toBe(404);
  await hide({ ShownToStrangers: [] });
  expect((await answer(base, '/Seasonals/Config')).status).toBe(404);

  const activity = await jellyfin(base, 'GET', '/Lockdown/Activity', { token });
  expect(activity.map(({ Activity }) => Activity)).toContainEqual(expect.objectContaining({ Module: '/Seasonals/Config', Address: '203.0.113.9', Reason: 'Plugins are hidden from strangers', Outcome: 'Blocked' }));
});

test('automatic sign-in still sends people to their provider', async ({ browser }) => {
  await jellyfin(base, 'POST', '/sso/OID/Add/idp', { token, body: { OidEndpoint: 'https://idp.invalid', OidClientId: 'jellyfin', Enabled: true } });
  const settings = `/Plugins/${SSO_ID}/Configuration`;
  const original = await jellyfin(base, 'GET', settings, { token });
  const provider = { EnableAutoSignIn: true, AutoSignInProvider: 'idp', AutoSignInProtocol: 'OID' };
  await jellyfin(base, 'POST', settings, { token, body: { ...original, ...provider } });
  await hide();
  const context = await browser.newContext({ extraHTTPHeaders: STRANGER });
  try {
    // Ahead of everything else in the page, where SSO put it, and nothing of the others.
    const { body } = await answer(base, '/web/');
    const added = /<script src="\.\.\/SSOViews\/auto-sign-in\.js[^>]*><\/script>/;
    expect(body).toMatch(added);
    expect(body.search(added)).toBeLessThan(body.indexOf('<title'));
    expect(body.replace(added, '')).not.toMatch(NAMES);

    const page = await context.newPage();
    const asked = page.waitForRequest(/\/sso\/OID\/start\/idp/);
    await page.goto(`${base}/web/`, { waitUntil: 'commit' });
    await asked;
  } finally {
    await context.close();
    await jellyfin(base, 'POST', settings, { token, body: original });
  }
});

test('signing in from a new address brings the plugins back', async ({ browser }, info) => {
  await hide();
  const context = await browser.newContext({ extraHTTPHeaders: VISITOR });
  const page = await context.newPage();
  const asked = [];
  let loads = 0;
  page.on('request', request => asked.push(request.url()));
  page.on('load', () => loads++);
  await page.goto(`${base}/web/`);
  await expect(page.locator('#txtManualName')).toBeVisible();
  await page.screenshot({ path: info.outputPath('sign-in.png') });
  expect(asked.filter(url => NAMES.test(url))).toEqual([]);

  // Slow to leave the sign-in screen, which it must have done before the page may be loaded again.
  await page.route('**/DisplayPreferences/**', async route => {
    await page.waitForTimeout(loads < 2 ? 1500 : 0);
    await route.continue().catch(() => {});
  });
  await signInToWeb(page, ADMIN);
  await expect(page.locator('script[src*="JavaScriptInjector/public.js"]')).toBeAttached();
  await expect.poll(() => asked.filter(url => NAMES.test(url)).length).toBeGreaterThan(2);
  await expect(page.locator('.homePage, #indexPage').first()).toBeVisible();
  await page.waitForTimeout(2000);
  expect(loads).toBe(2);

  await page.goto(`${base}/web/#/configurationpage?name=Lockdown`);
  await expect(page.locator('#chkHidePlugins')).toBeChecked();
  await context.close();
});
