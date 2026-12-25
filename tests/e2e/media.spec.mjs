// "Media, enforced" in section 10 of HANDOFF.md, asked of the server directly.

import { expect, test } from '@playwright/test';
import { MEDIA_ENFORCED, configure, jellyfin, newUser, playbackInfo, signIn, sleep, strangerGets, until } from './harness/stack.mjs';

const stack = JSON.parse(process.env.LOCKDOWN_E2E);
const { base, items, before, adminToken } = stack;
const TV = 'Jellyfin for Android TV';

const video = (item, query = '', path = 'stream') => `${base}/Videos/${item}/${path}?static=true${query && `&${query}`}`;
const audio = (query = '') => `${base}/Audio/${items.song}/stream?static=true${query && `&${query}`}`;
const subtitle = (item, query = '') => `${base}/Videos/${item}/${item}/Subtitles/2/0/Stream.ass?${query}`;
const font = (item, query = '') => `${base}/Videos/${item}/${item}/Attachments/3?${query}`;
const login = token => ({ Authorization: `MediaBrowser Token="${token}"` });

// The URL PlaybackManager.kt builds in Jellyfin for Android TV 0.20.3.
const tvUrl = (item, source, tag = source.ETag) => video(item, `container=${source.Container}&tag=${tag}&mediaSourceId=${source.Id}`);

let viewer;
let viewerToken;

test.beforeAll(async () => {
  viewer = await newUser(stack, 'viewer');
  viewerToken = (await signIn(base, viewer, { device: 'viewer' })).token;
});

test.beforeEach(() => configure(stack, MEDIA_ENFORCED));

test.describe('a stranger', () => {
  test('gets 401 from every module, by GET and HEAD', async () => {
    for (const url of [
      video(items.h264), video(items.h264, '', 'stream.mp4'), video(items.h264, '', 'stream.mkv'), `${base}/Videos/${items.h264}/stream`,
      audio(), `${base}/Audio/${items.song}/stream.flac?static=true`, `${base}/Audio/${items.song}/stream.mp3`
    ]) {
      expect(await strangerGets(url), url).toBe(401);
      expect(await strangerGets(url, 'HEAD'), url).toBe(401);
    }

    for (const url of [subtitle(items.styled), `${base}/Videos/${items.styled}/${items.styled}/Subtitles/2/Stream.vtt`, font(items.styled)]) {
      expect(await strangerGets(url), url).toBe(401);
    }
  });

  test('gets nothing however the URL is written', async () => {
    const id = items.h264;
    const dashed = id.replace(/^(.{8})(.{4})(.{4})(.{4})(.{12})$/, '$1-$2-$3-$4-$5');
    for (const path of [
      `/videos/${id}/STREAM`, `/Videos/${id.toUpperCase()}/stream`, `/Videos/${dashed}/stream`, `/Videos/{${dashed}}/stream`,
      `/%56ideos/${id}/%73tream`, `/Videos/${id}/stream/`, `//Videos/${id}/stream`, `/emby/Videos/${id}/stream`, `/mediabrowser/Videos/${id}/stream`,
      `/Audio/${id}/stream`
    ]) {
      for (const method of ['GET', 'HEAD']) {
        // 404 is Jellyfin having no such route, which serves nothing either.
        expect([401, 404], `${method} ${path}`).toContain(await strangerGets(`${base}${path}?static=true`, method));
      }
    }
  });

  test('gets nothing with made-up credentials', async () => {
    const zeros = '0'.repeat(32);
    for (const query of [`ApiKey=${zeros}`, `api_key=${zeros}`, `playSessionId=${zeros}`, `tag=${zeros}`, `lockdown=${zeros}`, 'playSessionId=', 'tag=', `tag=${before.source.h264.ETag}`]) {
      expect(await strangerGets(video(items.h264, query)), query).toBe(401);
      expect(await strangerGets(font(items.styled, query)), query).toBe(401);
    }
  });
});

test.describe('a login', () => {
  test('works by header, ApiKey and api_key, whole or in part', async () => {
    const whole = await fetch(video(items.h264), { headers: login(viewerToken) });
    expect(whole.status).toBe(200);
    await whole.body.cancel();

    const part = await fetch(video(items.h264), { headers: { ...login(viewerToken), Range: 'bytes=0-1023' } });
    expect(part.status).toBe(206);
    expect((await part.arrayBuffer()).byteLength).toBe(1024);

    for (const name of ['ApiKey', 'api_key']) {
      expect(await strangerGets(video(items.h264, `${name}=${viewerToken}`)), name).toBe(206);
      expect(await strangerGets(video(items.h264, `${name}=${viewerToken}`), 'HEAD'), name).toBe(206);
      expect(await strangerGets(subtitle(items.styled, `${name}=${viewerToken}`)), name).toBe(200);
      expect(await strangerGets(font(items.styled, `${name}=${viewerToken}`)), name).toBe(200);
      expect(await strangerGets(audio(`${name}=${adminToken}`)), name).toBe(206);
    }

    for (const name of ['X-Emby-Token', 'X-MediaBrowser-Token']) {
      expect(await strangerGets(video(items.h264), 'GET', { [name]: viewerToken }), name).toBe(206);
    }
  });

  test('sent the old way opens nothing that Jellyfin protects itself', async () => {
    for (const query of [`api_key=${adminToken}`, `api_key=${viewerToken}`]) {
      expect(await strangerGets(`${base}/Items?${query}`)).toBe(401);
    }

    expect(await strangerGets(`${base}/Items`, 'GET', { 'X-Emby-Token': adminToken })).toBe(401);
  });

  test('does not have its device renamed by being sent the old way', async () => {
    const device = async () => (await jellyfin(base, 'GET', '/Devices/Info?id=viewer', { token: adminToken }));
    const known = await device();
    expect(await strangerGets(video(items.h264, `api_key=${viewerToken}`))).toBe(206);
    expect(await device()).toMatchObject({ Name: known.Name, AppName: known.AppName, AppVersion: known.AppVersion });
  });

  test('gets 404 for what its user may not see', async () => {
    for (const url of [video(items.secret), subtitle(items.secret), font(items.secret), audio()]) {
      expect(await strangerGets(url, 'GET', login(viewerToken)), url).toBe(404);
      expect(await strangerGets(url, 'GET', login(adminToken)), url).toBeLessThan(300);
    }
  });

  test('cannot fetch another item\'s subtitles with the query values that replace the path', async () => {
    const overrides = `itemId=${items.secret}&mediaSourceId=${items.secret}`;
    // The trap is real: an administrator is served the other item.
    expect(await strangerGets(subtitle(items.styled, `${overrides}&ApiKey=${adminToken}`))).toBe(200);
    expect(await strangerGets(subtitle(items.styled, `${overrides}&ApiKey=${viewerToken}`))).toBe(404);

    const { PlaySessionId, MediaSources: [source] } = await playbackInfo(base, viewerToken, items.styled, { client: TV, device: 'viewer' });
    expect(await strangerGets(subtitle(items.styled, `playSessionId=${PlaySessionId}`))).toBe(200);
    expect(await strangerGets(subtitle(items.styled, `${overrides}&playSessionId=${PlaySessionId}`))).toBe(401);
    expect(await strangerGets(subtitle(items.styled, `${overrides}&tag=${source.ETag}`))).toBe(401);
  });

  test('cannot fetch another item through someone else\'s running transcode', async () => {
    // Jellyfin serves a running transcode's source to anyone who names its session, whatever item they ask for.
    const { PlaySessionId } = await playbackInfo(base, adminToken, items.secret);
    const transcode = await fetch(`${base}/Videos/${items.secret}/stream.mkv?videoCodec=h264&audioCodec=aac&playSessionId=${PlaySessionId}&mediaSourceId=${items.secret}`, { headers: login(adminToken) });
    try {
      expect(transcode.status).toBe(200);
      await transcode.body.getReader().read();

      const secretSize = String(before.source.secret.Size);
      const range = async token => {
        const response = await fetch(video(items.h264, `playSessionId=${PlaySessionId}`), { headers: { ...login(token), Range: 'bytes=0-9' } });
        await response.body.cancel();
        return `${response.status} ${response.headers.get('content-range')?.split('/')[1] ?? ''}`.trim();
      };
      expect(await range(adminToken)).toBe(`206 ${secretSize}`);
      expect(await range(viewerToken)).toBe('404');
    } finally {
      await transcode.body.cancel().catch(() => {});
      await jellyfin(base, 'DELETE', `/Videos/ActiveEncodings?deviceId=lockdown-e2e&playSessionId=${PlaySessionId}`, { token: adminToken });
    }
  });

  test('is told an item that does not exist does not exist', async () => {
    expect(await strangerGets(video('00000000000000000000000000000001'), 'GET', login(viewerToken))).toBe(404);
  });
});

test.describe('a playback session', () => {
  test('opens its own item and no other', async () => {
    const { PlaySessionId } = await playbackInfo(base, viewerToken, items.h264, { device: 'viewer' });
    const query = `playSessionId=${PlaySessionId}`;
    expect(await strangerGets(video(items.h264, query))).toBe(206);
    expect(await strangerGets(video(items.h264, query, 'stream.mp4'), 'HEAD')).toBe(206);
    expect(await strangerGets(video(items.vp9, query))).toBe(401);
    expect(await strangerGets(video(items.secret, query))).toBe(401);
    expect(await strangerGets(video(items.h264, `${query}&liveStreamId=someone-elses`))).toBe(401);
    expect(await strangerGets(`${base}/Items/${items.h264}?${query}`)).toBe(401);
  });

  test('asked for on behalf of a user still belongs to whoever asked', async () => {
    const as = await jellyfin(base, 'POST', `/Items/${items.secret}/PlaybackInfo?userId=${stack.adminId}`, { token: adminToken, body: {} });
    expect(await strangerGets(video(items.secret, `playSessionId=${as.PlaySessionId}`))).toBe(206);

    const other = await jellyfin(base, 'POST', `/Items/${items.h264}/PlaybackInfo?userId=${viewer.id}`, { token: adminToken, body: {} });
    await jellyfin(base, 'POST', `/Users/${viewer.id}/Policy`, { token: adminToken, body: { ...viewer.policy, IsDisabled: true } });
    try {
      expect(await strangerGets(video(items.h264, `playSessionId=${other.PlaySessionId}`))).toBe(206);
    } finally {
      await jellyfin(base, 'POST', `/Users/${viewer.id}/Policy`, { token: adminToken, body: viewer.policy });
      viewerToken = (await signIn(base, viewer, { device: 'viewer' })).token;
    }
  });
});

test.describe('a signed tag', () => {
  test('opens its own item and no other, and not when altered', async () => {
    const { MediaSources: [source] } = await playbackInfo(base, viewerToken, items.h264, { client: TV, device: 'viewer' });
    expect(source.ETag).toMatch(/^[\w-]{131}$/);
    expect(await strangerGets(tvUrl(items.h264, source))).toBe(206);
    expect(await strangerGets(tvUrl(items.h264, source), 'HEAD')).toBe(206);

    expect(await strangerGets(tvUrl(items.vp9, source))).toBe(401);
    expect(await strangerGets(video(items.h264, `tag=${source.ETag}&mediaSourceId=${items.vp9}`))).toBe(401);
    expect(await strangerGets(`${tvUrl(items.h264, source)}&liveStreamId=someone-elses`)).toBe(401);
    for (const at of [0, 60, 130]) {
      const altered = source.ETag.slice(0, at) + (source.ETag[at] === 'A' ? 'Q' : 'A') + source.ETag.slice(at + 1);
      expect(await strangerGets(tvUrl(items.h264, source, altered)), `changed at ${at}`).toBe(401);
    }
  });

  test('goes only to the clients on the list, by GET and POST', async () => {
    const etag = async options => (await playbackInfo(base, viewerToken, items.h264, { device: 'viewer', ...options })).MediaSources[0].ETag;
    expect(await etag({ client: `${TV} (debug)` })).toHaveLength(131);
    expect(await etag({ client: 'Swiftfin' })).toBe(before.source.h264.ETag);

    const got = await jellyfin(base, 'GET', `/Items/${items.h264}/PlaybackInfo`, { token: viewerToken, client: TV, device: 'viewer' });
    expect(got.MediaSources[0].ETag).toHaveLength(131);
    // The server's own object is untouched.
    const { MediaSources: [listed] } = await jellyfin(base, 'GET', `/Items/${items.h264}?fields=MediaSources`, { token: adminToken });
    expect(listed.ETag).toBe(before.source.h264.ETag);
  });

  test('stops at once when the key is rotated', async () => {
    const tag = async () => (await playbackInfo(base, viewerToken, items.h264, { client: TV, device: 'viewer' })).MediaSources[0];
    const old = await tag();
    expect(await strangerGets(tvUrl(items.h264, old))).toBe(206);
    await jellyfin(base, 'POST', '/Lockdown/RotateKey', { token: adminToken });
    expect(await strangerGets(tvUrl(items.h264, old))).toBe(401);
    expect(await strangerGets(tvUrl(items.h264, await tag()))).toBe(206);
  });
});

test('an attachment pass and a tag cannot stand in for each other', async () => {
  // A client's device profile is what makes Jellyfin give out attachment addresses.
  const { MediaSources: [source] } = await playbackInfo(base, viewerToken, items.styled, { client: TV, device: 'viewer', body: { DeviceProfile: {} } });
  const [{ DeliveryUrl }] = source.MediaAttachments;
  const pass = new URL(DeliveryUrl, base).searchParams.get('lockdown');
  expect(pass).toMatch(/^[\w-]{131}$/);

  const file = await fetch(base + DeliveryUrl);
  expect(file.status).toBe(200);
  expect((await file.arrayBuffer()).byteLength).toBe(356_668);

  expect(await strangerGets(font(items.styled, `tag=${source.ETag}&mediaSourceId=${source.Id}`))).toBe(200);
  expect(await strangerGets(font(items.styled, `tag=${pass}`))).toBe(401);
  expect(await strangerGets(font(items.styled, `lockdown=${source.ETag}`))).toBe(401);
  expect(await strangerGets(font(items.secret, `lockdown=${pass}`))).toBe(401);
  expect(await strangerGets(tvUrl(items.styled, source, pass))).toBe(401);
  expect(await strangerGets(video(items.styled, `lockdown=${pass}&mediaSourceId=${source.Id}`))).toBe(401);
});

// Together, because both are mostly waiting.
test('time passes', async () => {
  test.setTimeout(90_000);
  await Promise.all([endsWithTheLogin(), outlastsAPause()]);
});

// Grants and tags stop within 30 seconds of a sign-out, a disabled user, a new password or a hidden library.
async function endsWithTheLogin() {
  const endings = {
    'sign-out': (user, token) => jellyfin(base, 'POST', '/Sessions/Logout', { token }),
    disabled: user => jellyfin(base, 'POST', `/Users/${user.id}/Policy`, { token: adminToken, body: { ...user.policy, IsDisabled: true } }),
    password: user => jellyfin(base, 'POST', `/Users/Password?userId=${user.id}`, { token: adminToken, body: { NewPw: 'something-else' } }),
    'hidden library': user => jellyfin(base, 'POST', `/Users/${user.id}/Policy`, { token: adminToken, body: { ...user.policy, EnabledFolders: [] } })
  };

  await Promise.all(Object.entries(endings).map(async ([name, end]) => {
    const user = await newUser(stack, `ends-${name.replace(' ', '-')}`);
    const { token } = await signIn(base, user, { client: TV, device: user.name });
    const { PlaySessionId, MediaSources: [source] } = await playbackInfo(base, token, items.h264, { client: TV, device: user.name });
    const urls = [video(items.h264, `playSessionId=${PlaySessionId}`), tvUrl(items.h264, source), video(items.h264, `api_key=${token}`), video(items.h264, `ApiKey=${token}`)];
    // Asked for now, so that each has been let through a moment before.
    expect(await Promise.all(urls.map(url => strangerGets(url))), name).toEqual([206, 206, 206, 206]);

    await end(user, token);
    const ended = Date.now();
    await until(`${name} to end everything`, async () => (await Promise.all(urls.map(url => strangerGets(url)))).every(status => status === 401 || status === 404), 30_000);
    expect(Date.now() - ended, name).toBeLessThan(30_000);
  }));
}

// A grant and a tag still work after a pause longer than decisions are remembered.
async function outlastsAPause() {
  const { PlaySessionId, MediaSources: [source] } = await playbackInfo(base, viewerToken, items.h264, { client: TV, device: 'viewer' });
  const urls = [video(items.h264, `playSessionId=${PlaySessionId}`), tvUrl(items.h264, source)];
  const read = (url, from) => fetch(url, { headers: { Range: `bytes=${from}-${from + 99}` } }).then(response => response.arrayBuffer().then(body => [response.status, body.byteLength]));
  for (const url of urls) {
    expect(await read(url, 0)).toEqual([206, 100]);
  }

  await sleep(22_000);
  for (const url of urls) {
    expect(await read(url, 5_000_000)).toEqual([206, 100]);
  }
}

test('transcoding works, with subtitles', async () => {
  // A client that plays nothing as it is, and takes subtitles as separate files.
  const DeviceProfile = {
    TranscodingProfiles: [{ Type: 'Video', Container: 'ts', VideoCodec: 'h264', AudioCodec: 'aac', Protocol: 'hls', Context: 'Streaming' }],
    SubtitleProfiles: [{ Format: 'ass', Method: 'External' }]
  };
  const { PlaySessionId, MediaSources: [source] } = await playbackInfo(base, viewerToken, items.styled, { device: 'viewer', body: { DeviceProfile, EnableDirectPlay: false, EnableDirectStream: false } });
  try {
    const main = new URL(source.TranscodingUrl, base);
    const variant = new URL((await (await fetch(main)).text()).split('\n').find(line => line && !line.startsWith('#')), main);
    const segment = new URL((await (await fetch(variant)).text()).split('\n').find(line => line && !line.startsWith('#')), variant);
    const response = await fetch(segment);
    expect(response.status).toBe(200);
    expect((await response.arrayBuffer()).byteLength).toBeGreaterThan(10_000);

    const { DeliveryUrl } = source.MediaStreams.find(entry => entry.Type === 'Subtitle');
    expect(await (await fetch(base + DeliveryUrl)).text()).toContain('Styled harness subtitle');
  } finally {
    await jellyfin(base, 'DELETE', `/Videos/ActiveEncodings?deviceId=viewer&playSessionId=${PlaySessionId}`, { token: viewerToken });
  }

  // And in one piece, by playback session alone.
  const progressive = await fetch(`${base}/Videos/${items.styled}/stream.mkv?videoCodec=h264&audioCodec=aac&playSessionId=${PlaySessionId}&mediaSourceId=${source.Id}`);
  expect(progressive.status).toBe(200);
  expect((await progressive.body.getReader().read()).value.byteLength).toBeGreaterThan(0);
  await jellyfin(base, 'DELETE', `/Videos/ActiveEncodings?deviceId=viewer&playSessionId=${PlaySessionId}`, { token: viewerToken });
});

test('an API key works like a login, until it is deleted', async () => {
  await jellyfin(base, 'POST', '/Auth/Keys?app=harness', { token: adminToken });
  const keys = async () => (await jellyfin(base, 'GET', '/Auth/Keys', { token: adminToken })).Items;
  const { AccessToken } = (await keys()).find(key => key.AppName === 'harness');

  const { PlaySessionId } = await playbackInfo(base, AccessToken, items.secret);
  const session = video(items.secret, `playSessionId=${PlaySessionId}`);
  expect(await strangerGets(video(items.secret, `ApiKey=${AccessToken}`))).toBe(206);
  expect(await strangerGets(video(items.secret, `api_key=${AccessToken}`))).toBe(206);
  await jellyfin(base, 'DELETE', `/Auth/Keys/${AccessToken}`, { token: adminToken });
  expect(await strangerGets(session)).toBe(401);
});
