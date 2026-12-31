// What goes by address: the pre-login modules, and letting players in on a recent sign-in. Jellyfin
// is told that these tests are a proxy, and then believes whichever address they name.

import { expect, test } from '@playwright/test';
import { sendSignIn, signIn as signInPage } from './harness/jellyfin-web.mjs';
import { answers } from './harness/probes.mjs';
import { HOME, MEDIA_ENFORCED, configure, jellyfin, network, newUser, restart, setNetwork, signIn, strangerGets, until } from './harness/stack.mjs';

const stack = JSON.parse(process.env.LOCKDOWN_E2E);
const { base, items, before, adminToken } = stack;
const at = address => ({ 'X-Forwarded-For': address });
const OUTSIDE = at('203.0.113.9');

let original;
test.beforeAll(async () => {
  original = await network(base, adminToken);
  await setNetwork(base, adminToken, { ...original, KnownProxies: HOME });
  await restart(base);
});

test.afterAll(async () => {
  await setNetwork(base, adminToken, original);
  await restart(base);
});

for (const module of ['PasswordLogin', 'QuickConnect', 'PasswordReset', 'ServerInfo', 'Branding', 'PluginAssets']) {
  test(`${module} answers the allow list and nobody else`, async () => {
    await configure(stack, { [module]: 'RestrictToNetworks' }, { LoginNetworks: HOME });

    expect(await answers(stack)).toEqual(before.answers);
    const outside = await answers(stack, OUTSIDE);
    const statuses = all => Object.fromEntries(Object.entries(all).map(([name, list]) => [name, list.map(({ status }) => status)]));
    expect(statuses(outside)).toEqual({ ...statuses(before.answers), [module]: outside[module].map(() => 403) });
  });
}

test('someone signed in may be outside, and an admin can always open the settings', async ({ browser }, info) => {
  const user = await newUser(stack, 'away');
  const { token } = await signIn(base, user, { device: 'away' });
  await configure(stack, { PasswordLogin: 'RestrictToNetworks', PluginAssets: 'RestrictToNetworks' }, { LoginNetworks: HOME });

  await expect(jellyfin(base, 'POST', '/Users/AuthenticateByName', { headers: OUTSIDE, body: { Username: user.name, Pw: user.password } })).rejects.toThrow(/403/);
  await jellyfin(base, 'POST', '/Users/AuthenticateByName', { body: { Username: user.name, Pw: user.password } });
  expect(await jellyfin(base, 'GET', '/Users/Me', { token, headers: OUTSIDE })).toMatchObject({ Name: user.name });
  expect(await strangerGets(`${base}/web/ConfigurationPage?name=Lockdown`, 'GET', OUTSIDE)).toBe(200);

  const context = await browser.newContext({ extraHTTPHeaders: OUTSIDE });
  const page = await context.newPage();
  await page.goto(`${base}/web/`);
  await sendSignIn(page, user);
  await expect(page.getByText('You are not authorized to access the server')).toBeVisible();
  await page.screenshot({ path: info.outputPath('outside.png') });
  await context.close();
});

test('Jellyfin Web signs in from outside without Quick Connect or branding', async ({ browser }, info) => {
  const user = await newUser(stack, 'plain');
  await configure(stack, { QuickConnect: 'RestrictToNetworks', Branding: 'RestrictToNetworks', PasswordReset: 'RestrictToNetworks', PluginAssets: 'RestrictToNetworks' }, { LoginNetworks: HOME });

  const context = await browser.newContext({ extraHTTPHeaders: OUTSIDE });
  const page = await context.newPage();
  await page.goto(`${base}/web/`);
  await expect(page.locator('#txtManualName')).toBeVisible();
  await expect(page.locator('.btnQuick')).toBeHidden();
  await page.screenshot({ path: info.outputPath('sign-in.png') });
  await signInPage(page, user);
  await context.close();
});

test.describe('a recent sign-in', () => {
  // What Android TV and Wholphin hand to another player.
  const external = item => `${base}/Videos/${item}/stream?mediaSourceId=${item}&static=true`;
  const PHONE = at('198.51.100.20');
  const ELSEWHERE = at('198.51.100.21');
  const visit = (token, headers) => jellyfin(base, 'GET', '/Users/Me', { token, headers });

  test('lets in players that send nothing, only if an admin says so', async () => {
    test.setTimeout(60_000);
    const user = await newUser(stack, 'external');
    const { token } = await signIn(base, user, { device: 'external' });

    await configure(stack, MEDIA_ENFORCED);
    await visit(token, PHONE);
    expect(await strangerGets(external(items.h264), 'GET', PHONE)).toBe(401);

    await configure(stack, MEDIA_ENFORCED, { AllowRecentLogins: true });
    expect(await strangerGets(external(items.h264), 'GET', PHONE)).toBe(401);
    await visit(token, PHONE);
    expect(await strangerGets(external(items.h264), 'GET', PHONE)).toBe(206);
    expect(await strangerGets(external(items.h264), 'HEAD', PHONE)).toBe(206);
    expect(await strangerGets(`${base}/Videos/${items.styled}/${items.styled}/Subtitles/2/0/Stream.ass`, 'GET', PHONE)).toBe(200);

    // Only there, only what that user may see, and only instead of nothing.
    expect(await strangerGets(external(items.h264), 'GET', ELSEWHERE)).toBe(401);
    expect(await strangerGets(external(items.h264), 'GET', at('198.51.100.20, 198.51.100.21'))).toBe(401);
    expect(await strangerGets(external(items.secret), 'GET', PHONE)).toBe(401);
    expect(await strangerGets(`${external(items.h264)}&ApiKey=${'0'.repeat(32)}`, 'GET', PHONE)).toBe(401);
    expect(await strangerGets(`${base}/Items`, 'GET', PHONE)).toBe(401);

    // Through two proxies that both write down the caller, whatever the caller wrote first.
    expect(await strangerGets(external(items.h264), 'GET', at('198.51.100.20, 198.51.100.20'))).toBe(206);
    expect(await strangerGets(external(items.h264), 'GET', at('192.0.2.1, 198.51.100.20, 198.51.100.20'))).toBe(206);
    expect(await strangerGets(external(items.h264), 'GET', at('198.51.100.20, 198.51.100.21, 198.51.100.21'))).toBe(401);

    await jellyfin(base, 'POST', '/Sessions/Logout', { token, headers: PHONE });
    await until('the sign-out to count', async () => await strangerGets(external(items.h264), 'GET', PHONE) === 401, 30_000);
  });

  test('of an API key counts for nobody', async () => {
    await configure(stack, MEDIA_ENFORCED, { AllowRecentLogins: true });
    await jellyfin(base, 'POST', '/Auth/Keys?app=networks', { token: adminToken });
    const { AccessToken } = (await jellyfin(base, 'GET', '/Auth/Keys', { token: adminToken })).Items.find(key => key.AppName === 'networks');
    await jellyfin(base, 'GET', '/System/Info', { token: AccessToken, headers: ELSEWHERE });

    expect(await strangerGets(external(items.h264), 'GET', ELSEWHERE)).toBe(401);
    await jellyfin(base, 'DELETE', `/Auth/Keys/${AccessToken}`, { token: adminToken });
  });
});
