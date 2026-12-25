// The user list, on the server and on Jellyfin Web's sign-in screen, and the setup wizard of a new
// server that has the plugin from the start.

import { expect, test } from '@playwright/test';
import { openFilm, signIn, signInFromList } from './harness/jellyfin-web.mjs';
import { startRecorder } from './harness/recorder.mjs';
import { ADMIN, FILMS, NAMES, STRICT, configure, jellyfin, newUser, removeUser, startFresh, stopFresh, strangerGets } from './harness/stack.mjs';

const stack = JSON.parse(process.env.LOCKDOWN_E2E);
const { base, adminToken } = stack;
const list = async (at = base) => (await fetch(`${at}/Users/Public`)).json();

const listed = [];
const listedUser = async name => {
  listed.push(await newUser(stack, name, { listed: true }));
  return listed.at(-1);
};

test.afterEach(async () => {
  for (const user of listed.splice(0)) {
    await removeUser(stack, user);
  }
});

test('Trim sends what a sign-in screen shows, and Hide sends nobody', async () => {
  const user = await listedUser('listed');
  await jellyfin(base, 'POST', '/Users/AuthenticateByName', { body: { Username: user.name, Pw: user.password } });

  await configure(stack, {});
  const stock = (await list()).find(({ Id }) => Id === user.id);
  // What Trim is for.
  expect(stock).toMatchObject({ Policy: { IsAdministrator: false }, Configuration: {}, LastLoginDate: expect.any(String), LastActivityDate: expect.any(String) });

  await configure(stack, { PublicUsers: 'Trim' });
  const all = await list();
  const { Name, Id, ServerId, PrimaryImageTag, HasPassword, HasConfiguredPassword, HasConfiguredEasyPassword } = stock;
  expect(all.find(entry => entry.Id === user.id)).toEqual({ Name, Id, ServerId, PrimaryImageTag, HasPassword, HasConfiguredPassword, HasConfiguredEasyPassword });
  expect(new Set(all.flatMap(Object.keys)).size).toBe(7);

  await configure(stack, { PublicUsers: 'Hide' });
  expect(await list()).toEqual([]);
  // The names are not needed to sign in, and an administrator still sees everything.
  await jellyfin(base, 'POST', '/Users/AuthenticateByName', { body: { Username: user.name, Pw: user.password } });
  expect(await jellyfin(base, 'GET', `/Users/${user.id}`, { token: adminToken })).toMatchObject({ Policy: { IsAdministrator: false } });
});

test.describe('Jellyfin Web', () => {
  let recorder;
  test.beforeEach(async () => {
    recorder = await startRecorder(base);
  });

  test.afterEach(async ({ page }) => {
    await page.close();
    await recorder.close();
  });

  const pictures = () => recorder.requests.filter(({ path }) => /\/Images?(\/|$)|\/UserImage$/i.test(path));

  test('signs in from a trimmed list, and shows every picture by its tag', async ({ page }, info) => {
    const user = await listedUser('web-listed');
    await configure(stack, STRICT);

    await page.goto(`${recorder.url}/web/`);
    await expect(page.locator('#divUsers .card').filter({ hasText: user.name })).toBeVisible();
    await expect.poll(() => pictures().filter(({ query }) => query.tag).map(({ status }) => status)).toContain(200);
    await page.screenshot({ path: info.outputPath('sign-in.png') });

    await signInFromList(page, user);
    await openFilm(page, FILMS.h264.title);
    await expect(page.locator('#castCollapsible')).toContainText(NAMES.person);
    await page.locator('#castCollapsible').scrollIntoViewIfNeeded();
    await expect.poll(() => new Set(pictures().map(({ path }) => path.split('/')[2])).size).toBeGreaterThanOrEqual(4);
    await page.waitForLoadState('networkidle');
    await page.screenshot({ path: info.outputPath('details.png') });

    expect(pictures().filter(({ status }) => ![200, 304].includes(status)).map(({ url, status }) => [url, status])).toEqual([]);
    // Nothing but the tag: this is what RequireLogin would leave blank.
    expect(pictures().filter(({ loginHeader, legacyHeader, query }) => loginHeader || legacyHeader || query.apikey)).toEqual([]);
  });

  test('asks for a name when the list is hidden', async ({ page }) => {
    const user = await listedUser('web-hidden');
    await configure(stack, { PublicUsers: 'Hide' });

    await page.goto(`${recorder.url}/web/`);
    await signIn(page, user);
    await expect(page.locator('#divUsers .card')).toHaveCount(0);
  });
});

test('a new server can be set up with every module as strict as it goes', async ({ page }, info) => {
  test.setTimeout(120_000);
  const { Modules } = await jellyfin(base, 'GET', '/Lockdown/Status', { token: adminToken });
  const strictest = Object.fromEntries(Modules.map(module => [module.Id, module.Modes.at(-1)]));
  expect(strictest).toMatchObject({ VideoStreams: 'Enforce', LiveTvFiles: 'Enforce', ItemImages: 'RequireLogin', PublicUsers: 'Hide', ServerInfo: 'RestrictToNetworks' });

  const fresh = await startFresh(strictest);
  try {
    await page.goto(`${fresh}/web/`);
    // Each page is waited for by name: the one before it stays up, with a button of its own, until
    // Jellyfin has saved its answers.
    const next = async (heading, fill) => {
      const step = page.locator('.page:not(.hide)').filter({ has: page.getByRole('heading', { name: heading, level: 1 }) });
      await expect(step).toBeVisible();
      await fill?.();
      await step.locator('.button-submit, .btnWizardNext').first().click();
      await expect(step).toBeHidden();
    };
    await next('Welcome to Jellyfin');
    await next('Tell us about yourself', async () => {
      // Jellyfin's suggestion, which arrives late and empties the form.
      await expect(page.locator('#txtUsername')).not.toHaveValue('');
      await page.locator('#txtUsername').fill(ADMIN.name);
      await page.locator('#txtManualPassword').fill(ADMIN.password);
      await page.locator('#txtPasswordConfirm').fill(ADMIN.password);
    });
    await next('Set up your media libraries');
    await next('Preferred Metadata Language');
    await next('Set up Remote Access');
    await next("You're Done!", () => page.screenshot({ path: info.outputPath('finished.png') }));
    expect(await jellyfin(fresh, 'GET', '/System/Info/Public')).toMatchObject({ StartupWizardCompleted: true });

    await signIn(page, ADMIN);
    expect(await list(fresh)).toEqual([]);
    expect(await strangerGets(`${fresh}/UserImage?userId=${'1'.repeat(32)}`)).toBe(401);
    expect(await strangerGets(`${fresh}/Videos/${'1'.repeat(32)}/stream?static=true`)).toBe(401);
  } finally {
    await stopFresh();
  }
});
