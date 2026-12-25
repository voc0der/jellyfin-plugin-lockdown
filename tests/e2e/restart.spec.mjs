// What can only be seen across a restart: a base URL, a known proxy, and what survives.

import { expect, test } from '@playwright/test';
import { HOME, MEDIA_ENFORCED, configure, jellyfin, network, newUser, playbackInfo, restart, serverLog, setNetwork, signIn, strangerGets } from './harness/stack.mjs';

const stack = JSON.parse(process.env.LOCKDOWN_E2E);
const { base, items, adminToken } = stack;
const TV = 'Jellyfin for Android TV';

test('a restart, a base URL and a known proxy', async () => {
  test.setTimeout(90_000);
  await configure(stack, MEDIA_ENFORCED, { MediaExemptNetworks: ['192.168.77.0/24'], SignedTagClients: [TV] });
  const user = await newUser(stack, 'restart');
  const { token } = await signIn(base, user, { client: TV, device: 'restart' });
  const { PlaySessionId, MediaSources: [source] } = await playbackInfo(base, token, items.styled, { client: TV, device: 'restart', body: { DeviceProfile: {} } });
  const pass = new URL(source.MediaAttachments[0].DeliveryUrl, base).searchParams.get('lockdown');

  const film = '/Videos/' + items.styled;
  const byTag = `${film}/stream?static=true&mediaSourceId=${source.Id}&tag=${source.ETag}`;
  const bySession = `${film}/stream?static=true&playSessionId=${PlaySessionId}`;
  const byPass = `${film}/${source.Id}/Attachments/3?lockdown=${pass}`;
  for (const path of [byTag, bySession, `${film}/stream?static=true&api_key=${token}`]) {
    expect(await strangerGets(base + path)).toBe(206);
  }

  expect(await strangerGets(base + byPass)).toBe(200);
  expect(await strangerGets(`${base}/Videos/${items.h264}/stream?static=true&tag=${source.ETag}&playSessionId=${PlaySessionId}&api_key=${'0'.repeat(32)}`)).toBe(401);

  const before = await network(base, adminToken);
  await setNetwork(base, adminToken, { ...before, BaseUrl: '/media', KnownProxies: HOME });
  const moved = `${base}/media`;
  await restart(moved);
  try {
    await test.step('strangers are refused under the base URL, however it is written', async () => {
      for (const path of [`/media${film}/stream`, `/MEDIA${film.toLowerCase()}/stream.mkv`, `/%6dedia${film}/%73tream`]) {
        expect([401, 404], path).toContain(await strangerGets(`${base}${path}?static=true`));
        expect([401, 404], path).toContain(await strangerGets(`${base}${path}?static=true`, 'HEAD'));
      }

      const without = await fetch(`${base}${film}/stream?static=true`, { redirect: 'manual' });
      expect([without.status, new URL(without.headers.get('location'), without.url).pathname]).toEqual([302, '/media/web/']);
    });

    await test.step('signed tags survive the restart, and playback sessions do not', async () => {
      expect(await strangerGets(moved + byTag)).toBe(206);
      expect(await strangerGets(moved + byPass)).toBe(200);
      expect(await strangerGets(moved + bySession)).toBe(401);
    });

    await test.step('attachment addresses still work', async () => {
      const { MediaSources: [again] } = await playbackInfo(moved, token, items.styled, { client: TV, device: 'restart', body: { DeviceProfile: {} } });
      // Jellyfin leaves the base URL out of the address, and clients put it back.
      const address = again.MediaAttachments[0].DeliveryUrl;
      expect(await strangerGets(address.startsWith('/media/') ? base + address : moved + address)).toBe(200);
    });

    await test.step('a known proxy is believed about the caller, but the caller is not', async () => {
      const from = forwarded => strangerGets(`${moved}${film}/stream?static=true`, 'GET', { 'X-Forwarded-For': forwarded });
      expect(await from('192.168.77.5')).toBe(206);
      expect(await from('203.0.113.9')).toBe(401);
      expect(await from('192.168.77.5, 203.0.113.9')).toBe(401);
      expect((await jellyfin(moved, 'GET', '/Lockdown/Status', { token: adminToken })).HasUnknownProxy).toBe(false);
    });

    await test.step('no secret is in the log, at debug level', async () => {
      const lines = (await serverLog()).split('\n');
      expect(lines.some(line => line.includes('[DBG]'))).toBe(true);
      expect(lines.some(line => line.includes('Jellyfin.Plugin.Lockdown.'))).toBe(true);
      // Nothing Lockdown makes is written down by anyone.
      for (const secret of [source.ETag, pass]) {
        expect(lines.filter(line => line.includes(secret))).toEqual([]);
      }

      for (const secret of [token, adminToken, PlaySessionId, 'Lockdown", Token']) {
        expect(lines.filter(line => line.includes('Lockdown') && line.includes(secret))).toEqual([]);
      }
    });
  } finally {
    await setNetwork(moved, adminToken, before);
    await restart(base);
  }
});
