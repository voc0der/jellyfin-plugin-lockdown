// Jellyfin Web, as the server serves it, in a real browser.

import { expect, test } from '@playwright/test';
import { openFilm, play, signIn, video } from './harness/jellyfin-web.mjs';
import { assertPlays } from './harness/playback.mjs';
import { credentials, startRecorder } from './harness/recorder.mjs';
import { ADMIN, FILMS, MEDIA_ENFORCED, configure, jellyfin, newUser, strangerGets } from './harness/stack.mjs';

const stack = JSON.parse(process.env.LOCKDOWN_E2E);
let recorder;

test.beforeEach(async () => {
  await configure(stack, MEDIA_ENFORCED);
  recorder = await startRecorder(stack.base);
});

test.afterEach(async ({ page }) => {
  await page.close();
  await recorder.close();
});

async function open(page, user, film) {
  await page.goto(`${recorder.url}/web/`);
  await signIn(page, user);
  await openFilm(page, FILMS[film].title);
  await play(page);
  await expect.poll(async () => (await video(page))?.time ?? 0).toBeGreaterThan(1);
  expect(await video(page)).toMatchObject({ paused: false, error: null });
}

test('Jellyfin Web plays a film with the login in its URL', async ({ page }) => {
  const user = await newUser(stack, 'web');
  await open(page, user, 'vp9');

  // The tag is Jellyfin's own: Jellyfin Web is not on the list of clients that get a signed one.
  await assertPlays({ name: 'jellyfin-web', stack, recorder, client: 'Jellyfin Web', user, film: 'vp9', carries: ['ApiKey', 'tag'] });
});

test('Jellyfin Web shows styled subtitles in the font the film brings', async ({ page }, info) => {
  await open(page, await newUser(stack, 'web-ass'), 'styled');

  const asked = pattern => recorder.requests.filter(request => pattern.test(request.path));
  await expect.poll(() => asked(/\/Attachments\/3$/i).map(request => request.status)).toEqual([200]);
  const [font] = asked(/\/Attachments\/3$/i);
  expect(credentials(font)).toEqual([]);
  expect(font.query.lockdown).toMatch(/^[\w-]{131}$/);
  expect(font.bytes).toBe(356_668);

  const subtitles = asked(/\/Subtitles\/2\/.*Stream\.ass$/i);
  expect(subtitles.map(request => request.status)).toEqual([200]);

  // Drawn, not only fetched: subtitle-coloured pixels on the canvas over the video.
  await expect.poll(() => page.evaluate(() => [...document.querySelectorAll('.libassjs-canvas-parent canvas, canvas')].some(canvas => {
    const copy = document.createElement('canvas');
    copy.width = canvas.width;
    copy.height = canvas.height;
    const context = copy.getContext('2d');
    if (!canvas.width) {
      return false;
    }

    context.drawImage(canvas, 0, 0);
    const { data } = context.getImageData(0, 0, copy.width, copy.height);
    let yellow = 0;
    for (let i = 0; i < data.length; i += 4) {
      yellow += data[i] > 200 && data[i + 1] > 200 && data[i + 2] < 60 && data[i + 3] > 200;
    }

    return yellow > 500;
  }))).toBe(true);
  await page.screenshot({ path: info.outputPath('styled-subtitles.png') });

  expect(await strangerGets(stack.base + font.path)).toBe(401);
});

test.describe('the settings page', () => {
  const settings = () => jellyfin(stack.base, 'GET', '/Lockdown/Settings', { token: stack.adminToken });
  const modeOf = async id => (await settings()).Modules.find(module => module.Id === id).Mode;

  test('shows, checks and saves the settings', async ({ page }, info) => {
    await configure(stack, {});
    await page.goto(`${recorder.url}/web/`);
    await signIn(page, ADMIN);
    await page.goto(`${recorder.url}/web/#/configurationpage?name=Lockdown`);

    const modes = page.locator('#LockdownConfigPage select[data-module]');
    await expect(modes).toHaveCount(16);
    await expect(page.locator('#lockdownModeVideoStreams')).toHaveValue('Off');
    await expect(page.locator('#txtSignedTagClients')).toHaveValue('Jellyfin for Android TV');
    await expect(page.locator('#txtGrantHours')).toHaveValue('6');

    // A preset only fills in the form.
    await page.getByRole('button', { name: 'Recommended' }).click();
    await expect(page.locator('#lockdownModeVideoStreams')).toHaveValue('Enforce');
    await expect(page.locator('#lockdownModePublicUsers')).toHaveValue('Trim');
    await expect(page.locator('#lockdownModeItemImages')).toHaveValue('Off');
    await expect(page.locator('#lockdownPresetNote')).toContainText('Press Save');
    expect(await modeOf('VideoStreams')).toBe('Off');

    await page.locator('#txtMediaExemptNetworks').fill('somewhere');
    await page.getByRole('button', { name: 'Save' }).click();
    await expect(page.locator('.dialogContentInner').filter({ hasText: '"somewhere" is not a network' })).toBeVisible();
    await page.getByRole('button', { name: 'Got It' }).click();
    expect(await modeOf('VideoStreams')).toBe('Off');

    await page.locator('#txtMediaExemptNetworks').fill('10.9.8.0/24\n\nfd00::/8');
    await page.locator('#txtGrantHours').fill('12');
    await page.getByRole('button', { name: 'Save' }).click();
    await expect.poll(() => modeOf('VideoStreams')).toBe('Enforce');
    expect(await modeOf('PublicUsers')).toBe('Trim');
    expect(await settings()).toMatchObject({ GrantHours: 12, MediaExemptNetworks: ['10.9.8.0/24', 'fd00::/8'], SignedTagClients: ['Jellyfin for Android TV'] });
    await page.screenshot({ path: info.outputPath('settings.png'), fullPage: true });
  });

  test('warns before it fills in the strictest modes, and saves them only with an allow list', async ({ page }, info) => {
    await configure(stack, {});
    const { Modules } = await jellyfin(stack.base, 'GET', '/Lockdown/Status', { token: stack.adminToken });
    const strictest = Modules.map(module => module.Modes.at(-1));
    await page.goto(`${recorder.url}/web/`);
    await signIn(page, ADMIN);
    await page.goto(`${recorder.url}/web/#/configurationpage?name=Lockdown`);

    const modes = page.locator('#LockdownConfigPage select[data-module]');
    const chosen = () => modes.evaluateAll(list => list.map(select => select.value));
    const warning = page.locator('.dialog').filter({ hasText: 'the strictest mode of every module' });
    await expect(modes).toHaveCount(16);
    await page.getByRole('button', { name: 'Everything', exact: true }).click();
    await expect(warning).toContainText('nobody can connect at all');
    await page.screenshot({ path: info.outputPath('warning.png') });
    await warning.getByRole('button', { name: 'Cancel' }).click();
    await expect(warning).toHaveCount(0);
    expect(new Set(await chosen())).toEqual(new Set(['Off']));

    await page.getByRole('button', { name: 'Everything', exact: true }).click();
    await warning.getByRole('button', { name: 'OK' }).click();
    await expect.poll(chosen).toEqual(strictest);

    await page.getByRole('button', { name: 'Save' }).click();
    await expect(page.locator('.dialogContentInner').filter({ hasText: 'The pre-login allow list is empty' })).toBeVisible();
    await page.getByRole('button', { name: 'Got It' }).click();
    expect(await modeOf('PasswordLogin')).toBe('Off');

    const address = (await page.locator('#lockdownYourAddress').textContent()).match(/^You are at ([\d.]+)\.$/)[1];
    await page.locator('#txtLoginNetworks').fill(address);
    await page.locator('#chkAllowRecentLogins').locator('xpath=..').click();
    await page.locator('#txtRecentLoginMinutes').fill('30');
    await page.getByRole('button', { name: 'Save' }).click();
    await expect.poll(() => modeOf('PasswordLogin')).toBe('RestrictToNetworks');
    expect(await settings()).toMatchObject({ LoginNetworks: [address], AllowRecentLogins: true, RecentLoginMinutes: 30 });

    // The page still opens, and shows what was saved.
    await page.reload();
    await expect(page.locator('#txtRecentLoginMinutes')).toHaveValue('30');
    await expect(page.locator('#chkAllowRecentLogins')).toBeChecked();
    expect(await chosen()).toEqual(strictest);
    await page.screenshot({ path: info.outputPath('everything.png'), fullPage: true });
  });

  test('shows what a stranger sent as text, not as part of the page', async ({ page }, info) => {
    const url = `${stack.base}/Videos/${stack.items.vp9}/stream?static=true`;
    const agent = 'node <img src=x onerror="document.title=\'taken over\'">';
    expect(await strangerGets(url, 'GET', { 'User-Agent': agent })).toBe(401);

    await page.goto(`${recorder.url}/web/`);
    await signIn(page, ADMIN);
    await page.goto(`${recorder.url}/web/#/configurationpage?name=Lockdown`);
    const row = page.locator('#lockdownActivity tr').filter({ hasText: agent });
    await expect(row).toContainText('Harness Film Two');
    await expect(row).toContainText('Blocked');
    await expect(page.locator('#LockdownConfigPage img')).toHaveCount(0);
    await row.scrollIntoViewIfNeeded();
    await page.screenshot({ path: info.outputPath('activity.png') });
    await expect(page.locator('#lockdownOpen')).toHaveText('None.');
  });
});
