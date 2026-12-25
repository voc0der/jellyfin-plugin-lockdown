// Live TV, and the old HLS addresses that its transcodes still use.

import { expect, test } from '@playwright/test';
import { play, signIn as signInPage, video } from './harness/jellyfin-web.mjs';
import { credentials, startRecorder } from './harness/recorder.mjs';
import { STRICT, addLiveTv, configure, inServer, jellyfin, neighbourGets, network, newUser, playbackInfo, setNetwork, signIn, strangerGets } from './harness/stack.mjs';

const stack = JSON.parse(process.env.LOCKDOWN_E2E);
const { base, items, adminToken } = stack;
const lines = async url => (await (await fetch(url)).text()).split('\n').filter(Boolean);
const firstIn = async url => new URL((await lines(url)).find(line => !line.startsWith('#')), url);

// A client that plays nothing as it is.
const TRANSCODE = {
  DeviceProfile: { TranscodingProfiles: [{ Type: 'Video', Container: 'ts', VideoCodec: 'h264', AudioCodec: 'aac', Protocol: 'hls', Context: 'Streaming' }] },
  AutoOpenLiveStream: true,
  EnableDirectPlay: false,
  EnableDirectStream: false
};

let channels;
let viewer;
let token;
test.beforeAll(async () => {
  channels = await addLiveTv(stack);
  viewer = await newUser(stack, 'tv', { tv: true });
  ({ token } = await signIn(base, viewer, { device: viewer.name }));
});

test.beforeEach(() => configure(stack, STRICT));

const stop = (session, device, as) => jellyfin(base, 'DELETE', `/Videos/ActiveEncodings?deviceId=${device}&playSessionId=${session}`, { token: as });

test('a channel plays, and its stream and segments open for nobody else', async () => {
  const { PlaySessionId, MediaSources: [source] } = await playbackInfo(base, token, channels.local, { device: viewer.name, body: TRANSCODE });
  try {
    // Jellyfin has read the stream from itself by now, to see what is in it. It says where.
    const file = new URL(source.Path).pathname;
    expect(file).toMatch(/^\/LiveTv\/LiveStreamFiles\/[0-9a-f]{32}\/stream\.ts$/);
    expect(await strangerGets(base + file)).toBe(401);
    expect(await strangerGets(base + file, 'GET', { Authorization: `MediaBrowser Token="${token}"` })).toBe(200);
    expect(await neighbourGets(file)).toBe(401);

    // The server itself, by loopback and by the address it gives ffmpeg, but not a proxy that runs there.
    const inside = async (host, header = 'X-Nothing: 1') => Number(await inServer(`curl -s -m 2 -o /dev/null -w '%{http_code}' -H '${header}' "http://${host}:8096${file}" || true`));
    expect(await Promise.all([
      inside('127.0.0.1'), inside(new URL(source.Path).hostname), inside('127.0.0.1', 'X-Forwarded-For: 203.0.113.9'), inside('127.0.0.1', 'X-Real-IP: 203.0.113.9')
    ])).toEqual([200, 200, 401, 401]);

    const variant = await firstIn(new URL(source.TranscodingUrl, base));
    expect(variant.pathname).toMatch(/\/live\.m3u8$/);
    const segment = await firstIn(variant);
    expect(segment.search).toBe('');
    expect(segment.pathname).toMatch(/\/hls\/([0-9a-f]{32})\/\1\d+\.ts$/);

    const response = await fetch(segment);
    expect(response.status).toBe(200);
    expect((await response.arrayBuffer()).byteLength).toBeGreaterThan(10_000);
    expect(await neighbourGets(segment.pathname)).toBe(401);
    expect(await strangerGets(segment.href, 'GET', { 'X-Forwarded-For': '203.0.113.9' })).toBe(401);
    // By login it opens anywhere.
    expect(await neighbourGets(`${segment.pathname}?ApiKey=${token}`)).toBe(200);
    // And opens no other kind of file in the folder.
    expect(await strangerGets(`${segment.href.replace(/([0-9a-f]{32})\d+\.ts$/, '$1.ts')}?ApiKey=${token}`)).toBe(404);

    await stop(PlaySessionId, viewer.name, token);
    expect(await strangerGets(segment.href)).toBe(404);
  } finally {
    await jellyfin(base, 'POST', `/LiveStreams/Close?liveStreamId=${source.LiveStreamId}`, { token: adminToken });
  }
});

test('a segment belongs to its transcode, whatever item its address names', async () => {
  const session = 'livetv-spec-secret';
  const playlist = `${base}/Videos/${items.secret}/live.m3u8?videoCodec=h264&audioCodec=aac&segmentContainer=ts&minSegments=1&playSessionId=${session}&deviceId=lockdown-e2e&ApiKey=${adminToken}`;
  try {
    const { pathname } = await firstIn(new URL(playlist));
    const disguised = pathname.replace(new RegExp(items.secret, 'i'), items.h264);
    expect(disguised).not.toBe(pathname);

    // The trap is real: an administrator is served the secret film under the other one's name.
    expect(await strangerGets(`${base}${disguised}?ApiKey=${adminToken}`)).toBe(206);
    expect(await strangerGets(`${base}${disguised}?ApiKey=${token}`)).toBe(404);
    // Nor does the playlist open anything but what it was asked for.
    expect(await strangerGets(base + pathname)).toBe(206);
    expect(await strangerGets(base + disguised)).toBe(401);
  } finally {
    await stop(session, 'lockdown-e2e', adminToken);
  }
});

test('Jellyfin Web watches a channel, whose segments carry nothing', async ({ page }, info) => {
  const recorder = await startRecorder(base);
  try {
    await page.goto(`${recorder.url}/web/`);
    await signInPage(page, viewer);
    await page.goto(`${recorder.url}/web/#/details?id=${channels.local}`);
    await play(page);
    await expect.poll(async () => (await video(page))?.time ?? 0, { timeout: 40_000 }).toBeGreaterThan(5);
    await page.screenshot({ path: info.outputPath('channel.png') });

    const segments = recorder.requests.filter(({ path }) => /\/hls\/[0-9a-f]{32}\//i.test(path));
    expect(segments.length).toBeGreaterThanOrEqual(2);
    expect(segments.flatMap(credentials)).toEqual([]);
    expect(recorder.requests.filter(({ status }) => [401, 403, 503].includes(status)).map(({ path }) => path)).toEqual([]);
  } finally {
    await page.close();
    await recorder.close();
  }
});

test('a client that plays a stream straight from its address needs a recent sign-in', async () => {
  // What Android TV and Wholphin do with a channel whose tuner is on the internet. Without the setting,
  // Jellyfin gives them the address it has in its own network.
  const original = await network(base, adminToken);
  await setNetwork(base, adminToken, { ...original, EnablePublishedServerUriByRequest: true });
  try {
    const open = async () => (await playbackInfo(base, token, channels.internet, { device: viewer.name, body: { AutoOpenLiveStream: true } })).MediaSources[0];
    const source = await open();
    try {
      expect(source).toMatchObject({ IsRemote: true, SupportsDirectPlay: true });
      expect(new URL(source.Path).origin).toBe(new URL(base).origin);
      expect(await strangerGets(source.Path)).toBe(401);

      await configure(stack, STRICT, { AllowRecentLogins: true });
      await jellyfin(base, 'GET', '/Users/Me', { token });
      expect(await strangerGets(source.Path)).toBe(200);
      expect(await neighbourGets(new URL(source.Path).pathname)).toBe(401);

      // Off again, it ends at once for those it let in.
      await configure(stack, STRICT);
      expect(await strangerGets(source.Path)).toBe(401);
    } finally {
      await jellyfin(base, 'POST', `/LiveStreams/Close?liveStreamId=${source.LiveStreamId}`, { token: adminToken });
    }
  } finally {
    await setNetwork(base, adminToken, original);
  }
});
