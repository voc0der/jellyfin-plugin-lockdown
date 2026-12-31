// Asking a login for another plugin's open endpoints, from the settings page and across the plugin's removal.

import { expect, test } from '@playwright/test';
import { signIn as signInToWeb } from './harness/jellyfin-web.mjs';
import { otherPlugins } from './harness/plugins.mjs';
import { ADMIN, jellyfin, restartFresh, runWizard, signIn, startFresh, stopFresh, strangerGets } from './harness/stack.mjs';

const SSO_ID = '3c3b1a1d7470466fa565b3041e54724d';
const TICKED = ['Jellyfin.Plugin.SeerrProxy/SeerrProxy.ForwardApiRequest', 'Jellyfin.Plugin.Wholphin/Wholphin.Public'];
const NAMES = 'Jellyfin.Plugin.SsoAuthentication/SSO.OidProviderNames';

test.afterEach(stopFresh);

test('an open endpoint asks for a login once it is ticked, and the tick outlives its plugin', async ({ page }, info) => {
  test.setTimeout(180_000);
  const base = await startFresh({}, await otherPlugins());
  await runWizard(base);
  const { token } = await signIn(base, ADMIN);
  const names = `${base}/SSO/OID/GetNames`;
  const required = async () => (await jellyfin(base, 'GET', '/Lockdown/Settings', { token })).LoginRequired;
  expect(await strangerGets(names)).toBe(200);

  const row = path => page.locator('#lockdownOpen tr').filter({ hasText: path });
  const box = path => row(path).locator('input[data-endpoint]');
  const shown = path => row(path).locator('input[data-shown]');
  const save = async () => {
    // Once saved, the page draws its list again.
    const drawn = await page.locator('#lockdownOpen > *').elementHandle();
    await page.getByRole('button', { name: 'Save' }).click();
    await drawn.waitForElementState('hidden');
  };
  const openPage = async () => {
    await page.goto(`${base}/web/#/configurationpage?name=Lockdown`);
    await page.reload();
    await page.waitForLoadState('networkidle');
  };
  await page.goto(`${base}/web/`);
  await signInToWeb(page, ADMIN);
  await openPage();

  await test.step('every one of theirs is known by its name', async () => {
    const { OpenEndpoints } = await jellyfin(base, 'GET', '/Lockdown/Status', { token });
    expect(OpenEndpoints).toHaveLength(21);
    expect(OpenEndpoints.filter(({ Advice }) => Advice === 'Unknown')).toEqual([]);
    await expect(row('/SSO/OID/start/{provider}')).toContainText('Keep open. People sign in with it.');
    await expect(shown('/SSO/OID/start/{provider}')).toBeChecked();
    await expect(shown('/SSO/OID/start/{provider}')).toBeDisabled();
  });

  await test.step('nothing is ticked, and an action with two paths is one row', async () => {
    await expect(page.locator('#lockdownOpen input[data-endpoint]:checked')).toHaveCount(0);
    await expect(row('/SSO/OID/redirect/{provider}')).toContainText('/SSO/OID/r/{provider}');
  });

  await test.step('ticked, it answers only those who are signed in', async () => {
    await row('/SSO/OID/GetNames').locator('label').first().click();
    await expect(box('/SSO/OID/GetNames')).toBeChecked();
    expect(await strangerGets(names)).toBe(200);
    await save();
    await expect.poll(required).toEqual([NAMES]);

    expect(await strangerGets(names)).toBe(401);
    expect(await jellyfin(base, 'GET', '/SSO/OID/GetNames', { token })).toEqual([]);
    expect(await strangerGets(`${base}/SSO/SAML/GetNames`)).toBe(200);
    // Written another way, it is the same action.
    expect(await strangerGets(`${base}/sso/oid/%47etNames/`)).toBe(401);

    await openPage();
    await expect(box('/SSO/OID/GetNames')).toBeChecked();
    await expect(page.locator('#lockdownActivity tr').filter({ hasText: '/SSO/OID/GetNames' })).toContainText('Blocked');
    await row('/SSO/OID/GetNames').scrollIntoViewIfNeeded();
    await page.screenshot({ path: info.outputPath('ticked.png') });
  });

  await test.step('without its plugin it is still ticked, and shown as missing', async () => {
    await jellyfin(base, 'DELETE', `/Plugins/${SSO_ID}/1.0.0.6`, { token });
    await restartFresh(base);
    await openPage();

    await expect(page.locator('#lockdownNotices')).toContainText(`Not protecting: ${NAMES}`);
    await expect(row(NAMES)).toContainText('Not on this server');
    await row(NAMES).scrollIntoViewIfNeeded();
    await page.screenshot({ path: info.outputPath('missing.png') });
    await save();
    expect(await required()).toEqual([NAMES]);
  });

  await test.step('the presets tick what works with a login, and nothing else', async () => {
    const ticked = () => page.locator('#lockdownOpen input[data-endpoint]:checked').evaluateAll(boxes => boxes.map(box => box.dataset.endpoint));
    const press = name => page.getByRole('button', { name, exact: true }).click();
    await press('Recommended');
    expect(await ticked()).toEqual(TICKED);
    await expect(page.locator('#chkHidePlugins')).toBeChecked();
    await press('Log only');
    expect(await ticked()).toEqual([]);
    await expect(page.locator('#chkHidePlugins')).not.toBeChecked();
    await press('Everything');
    await page.locator('.dialog').filter({ hasText: 'the strictest mode of every module' }).getByRole('button', { name: 'OK' }).click();
    await expect.poll(ticked).toEqual(TICKED);
    await press('Everything off');
    expect(await ticked()).toEqual([]);

    // An admin can leave one visible to strangers.
    await expect(shown('/Seasonals/Config')).not.toBeChecked();
    await row('/Seasonals/Config').locator('label', { hasText: 'Visible' }).click();

    await press('Recommended');
    await save();
    await expect(shown('/Seasonals/Config')).toBeChecked();
    expect(await jellyfin(base, 'GET', '/Lockdown/Settings', { token })).toMatchObject({ HidePlugins: true, ShownToStrangers: ['Jellyfin.Plugin.Seasonals/Seasonals.GetConfig'] });
    await expect.poll(required).toEqual(TICKED);
    expect(await strangerGets(`${base}/wholphin/public`)).toBe(401);
    expect(await jellyfin(base, 'GET', '/wholphin/public', { token })).toBeNull();
    // Tall enough that nothing of the page's own lies over the list.
    await page.setViewportSize({ width: 1280, height: 5000 });
    await page.locator('#lockdownOpen').screenshot({ path: info.outputPath('recommended.png') });
  });
});
