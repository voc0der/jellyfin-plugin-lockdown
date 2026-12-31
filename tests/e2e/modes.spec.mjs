// "Every module" and "Safety" in section 10 of HANDOFF.md, asked of the server directly.

import { expect, test } from '@playwright/test';
import { answers, probes } from './harness/probes.mjs';
import { HOME, MEDIA_ENFORCED, STRICT, configure, inServer, jellyfin, newUser, playbackInfo, signIn, strangerGets, until } from './harness/stack.mjs';

const stack = JSON.parse(process.env.LOCKDOWN_E2E);
const { base, items, before, adminToken } = stack;
const every = Object.keys(probes(stack));
const all = mode => Object.fromEntries(every.map(module => [module, mode]));
const stream = `${base}/Videos/${items.h264}/stream?static=true`;
const status = () => jellyfin(base, 'GET', '/Lockdown/Status', { token: adminToken });

// Made anew for every request.
const steady = ({ PlaySessionId, ...info }) => info;

test('every module covers actions this Jellyfin has, and nothing else is open', async () => {
  const { Modules, OpenEndpoints, SwitchedOffBy } = await status();
  expect(Modules.map(module => module.Id)).toEqual(every);
  expect(Modules.flatMap(module => module.MissingActions)).toEqual([]);
  expect(OpenEndpoints).toEqual([]);
  expect(SwitchedOffBy ?? null).toBeNull();
});

test('Off behaves exactly like stock Jellyfin', async () => {
  await configure(stack, {});

  expect(await answers(stack)).toEqual(before.answers);
  for (const [name, id] of Object.entries(items)) {
    // As the client whose tags are replaced when a module is on.
    const { MediaSources: [source] } = await playbackInfo(base, adminToken, id, { client: 'Jellyfin for Android TV', device: 'off' });
    expect(source, name).toEqual(before.source[name]);
  }
});

test('LogOnly answers the same, and records every module', async () => {
  await configure(stack, all('LogOnly'));

  expect(await answers(stack)).toEqual(before.answers);

  const entries = await jellyfin(base, 'GET', '/Lockdown/Activity', { token: adminToken });
  const { Modules } = await status();
  for (const { Name } of Modules) {
    expect(entries.filter(entry => entry.Activity.Module === Name && entry.Activity.Outcome === 'WouldBeBlocked'), Name).not.toEqual([]);
  }

  const film = entries.find(entry => entry.Activity.Module === 'Video streams');
  expect(film).toMatchObject({ Activity: { Item: 'Harness Film One', Reason: 'Nothing says who is asking' } });
  expect(film.Count).toBeGreaterThanOrEqual(2);
});

test('LogOnly changes PlaybackInfo only where a client needs it to be let through later', async () => {
  await configure(stack, { VideoStreams: 'LogOnly' });
  expect(steady(await playbackInfo(base, adminToken, items.styled)).MediaSources).toEqual([before.source.styled]);

  await configure(stack, all('LogOnly'));
  const { MediaSources: [tagged] } = await playbackInfo(base, adminToken, items.styled, { client: 'Jellyfin for Android TV', device: 'log' });
  expect({ ...tagged, ETag: null }).toEqual({ ...before.source.styled, ETag: null });
  expect(tagged.ETag).toMatch(/^[\w-]{131}$/);
});

for (const [module, mode] of Object.entries(STRICT)) {
  test(`${module} on its own changes nothing else`, async () => {
    await configure(stack, { [module]: mode });

    const now = await answers(stack);
    expect(now[module].map(answer => answer.status)).toEqual(now[module].map(() => module === 'PublicUsers' ? 200 : 401));
    expect({ ...now, [module]: null }).toEqual({ ...before.answers, [module]: null });
  });
}

test('only an administrator can use the plugin\'s own endpoints', async () => {
  const user = await newUser(stack, 'nosy');
  const { token } = await signIn(base, user, { device: 'nosy' });
  for (const [method, path] of [['GET', 'Status'], ['GET', 'Settings'], ['PUT', 'Settings'], ['GET', 'Activity'], ['POST', 'RotateKey']]) {
    const ask = headers => fetch(`${base}/Lockdown/${path}`, {
      method,
      headers: { 'Content-Type': 'application/json', ...headers },
      body: method === 'PUT' ? '{}' : undefined
    });
    expect((await ask({})).status, path).toBe(401);
    expect((await ask({ Authorization: `MediaBrowser Token="${token}"` })).status, path).toBe(403);
  }
});

test('settings that make no sense are refused, with a reason, and change nothing', async () => {
  await configure(stack, MEDIA_ENFORCED);
  const saved = await jellyfin(base, 'GET', '/Lockdown/Settings', { token: adminToken });
  const bad = {
    Modules: [{ Id: 'PublicUsers', Mode: 'Enforce' }, { Id: 'Nonsense', Mode: 'Off' }],
    GrantHours: 0,
    SignedTagClients: [' '],
    MediaExemptNetworks: ['everywhere']
  };

  await expect(jellyfin(base, 'PUT', '/Lockdown/Settings', { token: adminToken, body: bad })).rejects
    .toThrow(/400.*Public user list cannot be set to.*no module called.*between 1 and 168.*blank.*is not a network/s);
  // Jellyfin's own way in, which skips the page's check.
  await expect(jellyfin(base, 'POST', '/Plugins/39ab642a-44c3-43b0-8352-a90a9394c4ae/Configuration', { token: adminToken, body: bad })).rejects.toThrow(/400/);

  expect(await jellyfin(base, 'GET', '/Lockdown/Settings', { token: adminToken })).toEqual(saved);
  expect(await strangerGets(stream)).toBe(401);
});

test('nobody saves an allow list that keeps everyone out, or themselves', async () => {
  await configure(stack, {});
  const save = (modes, LoginNetworks, headers) => configure(stack, modes, { LoginNetworks, headers });

  for (const module of ['PasswordLogin', 'QuickConnect', 'PasswordReset', 'ServerInfo', 'Branding', 'PluginAssets']) {
    await expect(save({ [module]: 'RestrictToNetworks' }, []), module).rejects.toThrow(/400.*allow list is empty, so nobody could use/);
  }

  for (const module of ['PasswordLogin', 'ServerInfo']) {
    await expect(save({ [module]: 'RestrictToNetworks' }, ['203.0.113.0/24']), module).rejects.toThrow(/400.*Your own address, [\d.]+, is not on the pre-login allow list/);
    // The address of whoever sent this is anyone's guess, even though Docker's network is on the list.
    await expect(save({ [module]: 'RestrictToNetworks' }, HOME, { 'X-Forwarded-For': '10.0.0.1' }), module).rejects.toThrow(/400.*cannot tell your address/);
  }

  // Jellyfin's own way in.
  await expect(jellyfin(base, 'POST', '/Plugins/39ab642a-44c3-43b0-8352-a90a9394c4ae/Configuration', {
    token: adminToken,
    body: { Modules: [{ Id: 'PasswordLogin', Mode: 'RestrictToNetworks' }], LoginNetworks: ['203.0.113.0/24'] }
  })).rejects.toThrow(/400/);

  expect((await status()).Modules.filter(module => module.Mode !== 'Off')).toEqual([]);
  expect((await jellyfin(base, 'GET', '/Lockdown/Settings', { token: adminToken })).LoginNetworks).toEqual([]);
  await save({ PasswordLogin: 'RestrictToNetworks', ServerInfo: 'RestrictToNetworks' }, HOME);
  expect(await strangerGets(`${base}/System/Ping`)).toBe(200);
  expect(await strangerGets(`${base}/System/Ping`, 'GET', { 'X-Forwarded-For': '10.0.0.1' })).toBe(403);
});

test('an exempt network is let through, unless a proxy Jellyfin does not know is in the way', async () => {
  await configure(stack, MEDIA_ENFORCED, { MediaExemptNetworks: ['0.0.0.0/0', '::/0'] });

  expect(await strangerGets(stream)).toBe(206);
  expect(await strangerGets(stream, 'GET', { 'X-Forwarded-For': '192.168.1.20' })).toBe(401);
  expect((await status()).HasUnknownProxy).toBe(true);
});

test('the kill switch works without a restart, both ways', async () => {
  test.setTimeout(60_000);
  await configure(stack, MEDIA_ENFORCED);
  const own = await playbackInfo(base, adminToken, items.styled);
  expect(await strangerGets(stream)).toBe(401);

  await inServer('touch /config/data/lockdown/lockdown.disabled');
  try {
    await until('the switch to be noticed', async () => await strangerGets(stream) === 206, 12_000);
    expect((await status()).SwitchedOffBy).toBe('the file /config/data/lockdown/lockdown.disabled');
    const untouched = await playbackInfo(base, adminToken, items.styled, { client: 'Jellyfin for Android TV', device: 'off' });
    expect(untouched.MediaSources).toEqual([before.source.styled]);
    expect(own.MediaSources).toHaveLength(1);
  } finally {
    await inServer('rm /config/data/lockdown/lockdown.disabled');
  }

  await until('Lockdown to be back', async () => await strangerGets(stream) === 401, 12_000);
});
