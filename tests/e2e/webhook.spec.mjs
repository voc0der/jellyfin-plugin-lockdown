// Lockdown's events in the Webhook plugin: offered on its page, sent, and no trouble once Lockdown is gone.

import { expect, test } from '@playwright/test';
import { execFile } from 'node:child_process';
import { mkdir } from 'node:fs/promises';
import { join } from 'node:path';
import { promisify } from 'node:util';
import { download } from './harness/download.mjs';
import { signIn as signInToWeb } from './harness/jellyfin-web.mjs';
import { ADMIN, HARNESS_ROOT, PLUGIN_ID, RECEIVER, configure, jellyfin, received, restartFresh, runWizard, signIn, startFresh, startReceiver, stopFresh, strangerGets } from './harness/stack.mjs';

const WEBHOOK = {
  id: '71552a5a5c5c4350a2aeebe451a30173',
  url: 'https://repo.jellyfin.org/files/plugin/webhook/webhook_22.0.0.0.zip',
  sha256: '05d2cc60a3c702163bd4cdb87828f23f2597c449a497dd84de05954163631259'
};
// The one in the README.
const TEMPLATE = '{"title": "{{{Name}}}", "body": "{{{Description}}}", "type": "warning"}';
const EVENT = 'Plugin Alerts';

async function webhookPlugin() {
  const folder = join(HARNESS_ROOT, '.cache', 'Webhook_22.0.0.0');
  await mkdir(folder, { recursive: true });
  await promisify(execFile)('unzip', ['-qo', await download(WEBHOOK), '-d', folder]);
  return folder;
}

test.afterEach(stopFresh);

test('Webhook sends what Lockdown blocks, and goes on without it', async ({ page }, info) => {
  test.setTimeout(180_000);
  const base = await startFresh({ VideoStreams: 'Enforce' }, [await webhookPlugin()]);
  await runWizard(base);
  const { token } = await signIn(base, ADMIN);
  const plugins = async () => (await jellyfin(base, 'GET', '/Plugins', { token })).filter(({ Status }) => Status === 'Active').map(({ Id }) => Id);
  const saved = () => jellyfin(base, 'GET', `/Plugins/${WEBHOOK.id}/Configuration`, { token });
  const lockdown = PLUGIN_ID.replaceAll('-', '');
  expect(await plugins()).toEqual(expect.arrayContaining([lockdown, WEBHOOK.id]));
  await startReceiver();

  const types = page.locator('[data-name=notificationTypeContainer] label');
  const openPage = async () => {
    await page.goto(`${base}/web/#/configurationpage?name=Webhook`);
    await page.reload();
    // It empties the form when the saved settings arrive.
    await page.waitForLoadState('networkidle');
  };
  await page.goto(`${base}/web/`);
  await signInToWeb(page, ADMIN);

  await test.step('its page offers the event, and saves it', async () => {
    await openPage();
    await page.locator('#txtServerUrl').fill(base);
    await page.locator('#btnAddGeneric').click();
    await page.locator('[data-name=txtWebhookName]').fill('Harness');
    await page.locator('[data-name=txtWebhookUri]').fill(RECEIVER);
    await page.locator('[data-name=txtTemplate]').fill(TEMPLATE);
    await types.filter({ hasText: EVENT }).click();
    await types.filter({ hasText: 'User Created' }).click();
    await types.filter({ hasText: EVENT }).scrollIntoViewIfNeeded();
    await page.screenshot({ path: info.outputPath('webhook-page.png') });
    await page.locator('#saveConfig').click();
    await expect.poll(async () => (await saved()).GenericOptions.map(option => option.NotificationTypes.sort())).toEqual([['Generic', 'UserCreated']]);
  });

  await test.step('a blocked request is sent, whatever the client calls itself', async () => {
    const agent = 'Harness "TV" \\ https://evil.example @everyone';
    expect(await strangerGets(`${base}/Videos/${'1'.repeat(32)}/stream?static=true`, 'GET', { 'User-Agent': agent })).toBe(401);
    await expect.poll(received, { timeout: 30_000 }).toHaveLength(1);
    const message = JSON.parse((await received())[0]);
    expect(message).toEqual({ title: 'Blocked by Lockdown', body: expect.any(String), type: 'warning' });
    expect(message.body).toMatch(/^Harness TV {2}https\/\/evil\.example everyone at [\d.]+ was refused Unknown item \(Video streams\)\. [A-Z][^.]+\.$/);
  });

  await test.step('so is a player let in because someone is signed in at its address', async () => {
    await configure({ base, adminToken: token }, { VideoStreams: 'Enforce' }, { AllowRecentLogins: true });
    await jellyfin(base, 'GET', '/Users/Me', { token });
    // Past Lockdown, and on to Jellyfin, which has no such film.
    expect(await strangerGets(`${base}/Videos/${'1'.repeat(32)}/stream?static=true`, 'GET', { 'User-Agent': 'VLC/3.0.21' })).toBe(404);
    await expect.poll(received, { timeout: 30_000 }).toHaveLength(2);
    const message = JSON.parse((await received())[1]);
    expect(message).toEqual({ title: 'Let in by Lockdown', body: expect.any(String), type: 'warning' });
    expect(message.body).toMatch(new RegExp(`^VLC/3\\.0\\.21 at [\\d.]+ was given Unknown item \\(Video streams\\)\\. Nothing says who is asking, but ${ADMIN.name} was signed in at this address\\.$`));

    await page.goto(`${base}/web/#/configurationpage?name=Lockdown`);
    const row = page.locator('#lockdownActivity tr').filter({ hasText: 'VLC/3.0.21' });
    await expect(row.getByRole('cell', { name: 'Let in', exact: true })).toBeVisible();
    await row.scrollIntoViewIfNeeded();
    await page.screenshot({ path: info.outputPath('let-in.png') });
  });

  await test.step('removing Lockdown leaves the settings of Webhook as they were', async () => {
    const before = await saved();
    await jellyfin(base, 'DELETE', `/Plugins/${lockdown}/1.0.0.0`, { token });
    await restartFresh(base);
    const left = await plugins();
    expect(left).toContain(WEBHOOK.id);
    expect(left).not.toContain(lockdown);
    expect(await saved()).toEqual(before);
    expect(before.GenericOptions[0].NotificationTypes).toContain('Generic');
  });

  await test.step('it still sends its other events, and its page still saves', async () => {
    await startReceiver();
    await jellyfin(base, 'POST', '/Users/New', { token, body: { Name: 'someone', Password: 'someone-harness-pw' } });
    await expect.poll(received).toHaveLength(3);

    await openPage();
    await expect(types.filter({ hasText: 'User Created' }).locator('input')).toBeChecked();
    await expect(types.filter({ hasText: EVENT })).toHaveCount(0);
    await page.locator('#saveConfig').click();
    await expect.poll(async () => (await saved()).GenericOptions.map(option => option.NotificationTypes)).toEqual([['UserCreated']]);
  });
});
