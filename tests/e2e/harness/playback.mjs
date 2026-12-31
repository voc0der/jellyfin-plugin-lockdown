// What must be true of any client that plays a film with the plugin installed.
//
// Two witnesses, neither of them the plugin: Jellyfin's session list says that the film is really
// playing and how far it has got, and the recorder says what the client sent to get it.

import assert from 'node:assert/strict';
import { mkdir, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { credentials, sameId } from './recorder.mjs';
import { FILMS, HARNESS_ROOT, jellyfin, strangerGets, until } from './stack.mjs';

const CREDENTIALS = ['apikey', 'api_key', 'playsessionid', 'tag'];
const PICTURE = /\/Images\/\w+(\/|$)|\/UserImage$/i;

async function session({ base, adminToken }, client, user) {
  const sessions = await jellyfin(base, 'GET', '/Sessions', { token: adminToken });
  return sessions.find(entry => entry.Client === client && entry.UserName === user);
}

function without(url, names) {
  const copy = new URL(url, 'http://jellyfin');
  for (const name of [...copy.searchParams.keys()]) {
    if (names.includes(name.toLowerCase())) {
      copy.searchParams.delete(name);
    }
  }

  return copy.pathname + copy.search;
}

// What a client asked for, by the names of what each request carried and never the values.
async function writeEvidence(name, requests) {
  const folder = join(HARNESS_ROOT, 'test-results', 'evidence');
  await mkdir(folder, { recursive: true });
  await writeFile(join(folder, `${name}.json`), JSON.stringify(requests.map(request => ({
    request: `${request.method} ${without(request.url, CREDENTIALS)}`,
    carried: credentials(request),
    userAgent: request.userAgent,
    status: request.status,
    bytes: request.bytes
  })), null, 2));
}

// Waits until Jellyfin says that `client` is playing the item by `method`, and then that it has got further
// into it. A client that has to fall back on a transcode says at first that it plays the item as it is.
async function assertProgress({ stack, client, user, itemId, title, method }) {
  const position = async () => {
    const found = await session(stack, client, user.name);
    return found?.NowPlayingItem && sameId(found.NowPlayingItem.Id, itemId) && found.PlayState.PlayMethod === method
      ? { ticks: found.PlayState.PositionTicks ?? 0 }
      : null;
  };

  const first = await until(`Jellyfin to see ${client} playing ${title} by ${method}`, position, 45_000);
  // Past the position it was first seen at, so it is playing rather than loading.
  await until(`${client} to get further into ${title}`, async () => (await position())?.ticks > first.ticks + 20_000_000, 45_000);
}

// Checks that `client` was refused nothing but what `loses` matches, each of which must really have been.
async function assertRefused({ stack, recorder, client, loses }) {
  // Anything the client asked for: pictures, subtitles, fonts, other films it tried. The recorder sees
  // this client alone, but cannot tell Lockdown's 404 from Jellyfin's own, which the activity table can:
  // whoever gets one is signed in, and so listed by name.
  const refused = recorder.requests.filter(request => [401, 403, 503].includes(request.status)).map(request => request.path);
  assert.deepEqual(refused.filter(path => !loses.some(pattern => pattern.test(path))), [], `what ${client} was refused`);
  assert.deepEqual(loses.filter(pattern => !refused.some(path => pattern.test(path))), [], `what ${client} was expected to be refused, and was not`);
  const hidden = (await jellyfin(stack.base, 'GET', '/Lockdown/Activity', { token: stack.adminToken }))
    .map(entry => entry.Activity)
    .filter(activity => activity.Outcome === 'Blocked' && activity.Client === client);
  assert.deepEqual(hidden, [], `what Lockdown says it refused ${client}`);
}

// Checks that `client` is playing `film`, that its stream requests carried exactly `carries`, and that
// it was refused nothing but what `loses` matches, each of which must really have been refused.
// A tag is Jellyfin's own, which proves nothing, unless `signedTag` says that Lockdown made it.
export async function assertPlays({ name, stack, recorder, client, user, film, carries, signedTag = false, loses = [] }) {
  const itemId = stack.items[film];
  const title = FILMS[film].title;
  try {
    await assertProgress({ stack, client, user, itemId, title, method: 'DirectPlay' });
  } finally {
    await writeEvidence(name, recorder.streams(itemId));
  }

  const streams = recorder.streams(itemId);
  assert.ok(streams.length > 0, `${client} asked for no stream`);
  for (const request of streams) {
    // Null is a request still being answered.
    assert.ok([200, 206, null].includes(request.status), `${client} was answered ${request.status}`);
    assert.deepEqual(credentials(request), carries, `what ${client} sent with its stream request`);
  }

  assert.ok(streams.some(request => request.bytes > 100_000), `${client} received no film`);

  const answers = recorder.playbackInfos(itemId);
  if (carries.includes('tag')) {
    for (const request of streams) {
      assert.match(request.query.tag, signedTag ? /^[\w-]{131}$/ : /^[0-9a-f]{32}$/, `the tag ${client} sent`);
      assert.ok(answers.some(answer => answer.etags.includes(request.query.tag)),
        `the tag ${client} sent is not one PlaybackInfo gave it`);
    }
  }

  if (carries.includes('playSessionId')) {
    for (const request of streams) {
      assert.ok(answers.some(answer => answer.playSessionId === request.query.playsessionid),
        `the playSessionId ${client} sent is not one PlaybackInfo gave it`);
    }
  }

  await assertRefused({ stack, recorder, client, loses });

  // The same request without what identified its sender, and with only a tag Jellyfin made.
  const bare = stack.base + without(streams[0].url, CREDENTIALS);
  assert.equal(await strangerGets(bare), 401, `${client}'s request with nothing to identify it`);
  const own = stack.before.source[film].ETag;
  assert.equal(await strangerGets(`${bare}&tag=${own}`), 401, `${client}'s request with Jellyfin's own ETag`);

  return `${streams.length} stream requests, all carrying ${carries.join(' + ')}`;
}

// The address of an open stream, which Android TV and Wholphin use without a login if the channel's tuner is
// on the internet. Refused, they have the server transcode it.
export const FILE_REFUSED = [/^\/LiveTv\/LiveStreamFiles\//i];

// How a client can fetch a channel: the stream as it is, or the segments of a transcode of it.
const SEGMENT = /^\/videos\/[^/]+\/hls\/[0-9a-f]{32}\/[^/]+$/i;
const FETCHES = {
  DirectPlay: (recorder, channel) => recorder.streams(channel),
  Transcode: recorder => recorder.requests.filter(request => SEGMENT.test(request.path))
};

// Checks that `client` is watching the channel of this ID by `method`, and that all it fetched of it carried
// exactly `carries`. The recorder should have nothing in it from before.
export async function assertWatches({ name, stack, recorder, client, user, channel, method, carries, loses = [] }) {
  const fetched = () => FETCHES[method](recorder, channel);
  try {
    await assertProgress({ stack, client, user, itemId: channel, title: 'the channel', method });
  } finally {
    await writeEvidence(name, recorder.requests.filter(request => SEGMENT.test(request.path) || recorder.streams(channel).includes(request)));
  }

  assert.ok(fetched().some(request => request.bytes > 100_000), `${client} received nothing of the channel`);
  for (const request of fetched()) {
    assert.ok([200, 206, 304, null].includes(request.status), `${client} was answered ${request.status}`);
    assert.deepEqual(credentials(request), carries, `what ${client} sent for the channel`);
  }

  await assertRefused({ stack, recorder, client, loses });
  return `${method === 'Transcode' ? 'transcoded, segments' : 'as it is, stream'} carrying ${carries.join(' + ') || 'nothing'}`;
}

// Checks that `client` was sent every picture it asked for, other than those `loses` matches, and says
// what its requests carried. A client that signs them could also live with RequireLogin.
export async function assertPictures({ name, recorder, client, loses = [] }) {
  const pictures = recorder.requests.filter(request => PICTURE.test(request.path));
  await writeEvidence(`${name}-pictures`, pictures);
  const kept = pictures.filter(request => !loses.some(pattern => pattern.test(request.path)));
  assert.ok(kept.some(request => request.status === 200 && request.bytes > 0), `${client} received no picture`);
  for (const request of kept) {
    // Some ask for a picture they were not told of, and learn that there is none.
    const allowed = 'tag' in request.query ? [200, 304, null] : [200, 304, 404, null];
    assert.ok(allowed.includes(request.status), `${client} was answered ${request.status} for ${request.path}`);
  }

  const signed = kept.filter(request => credentials(request).some(credential => credential !== 'tag')).length;
  return `${kept.length} pictures, ${signed === kept.length ? 'all' : signed || 'none'} with a login`;
}
