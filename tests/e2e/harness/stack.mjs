// Boots a throwaway Jellyfin with a few short films, notes how it treats a stranger, then installs
// this repository's build of the plugin and restarts it.
//
// Both halves use one server and the same files, so a difference between them is the plugin's
// doing. Jellyfin is real because everything Lockdown relies on is behaviour nobody promises:
// that a plugin's filter sees every action, what PlaybackInfo returns, and what each client does
// with the answer.

import { execFile } from 'node:child_process';
import { copyFile, mkdir, rm, stat, utimes, writeFile } from 'node:fs/promises';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { promisify } from 'node:util';
import { answers } from './probes.mjs';

const exec = promisify(execFile);
export const sleep = ms => new Promise(done => setTimeout(done, ms));

export async function until(what, check, timeoutMs = 30_000, everyMs = 500) {
  const deadline = Date.now() + timeoutMs;
  let last;
  while (Date.now() < deadline) {
    try {
      const result = await check();
      if (result) {
        return result;
      }
    } catch (error) {
      last = error;
    }

    await sleep(everyMs);
  }

  throw new Error(`Gave up after ${timeoutMs / 1000}s waiting for ${what}${last ? ` (${last.message})` : ''}`);
}

const HERE = dirname(fileURLToPath(import.meta.url));
export const HARNESS_ROOT = resolve(HERE, '..');
export const REPO_ROOT = resolve(HARNESS_ROOT, '../..');

export const JELLYFIN_IMAGE = process.env.JELLYFIN_IMAGE ?? 'jellyfin/jellyfin:12.4';

// Where the published port listens, and where the tests reach it. Loopback suits a CI runner; a
// harness run from inside a container sets the Docker host's address on that container's network.
const BIND = process.env.HARNESS_BIND ?? '127.0.0.1';

export const PLUGIN_ID = '39ab642a-44c3-43b0-8352-a90a9394c4ae';
export const ADMIN = { name: 'admin', password: 'harness-admin-pw' };

const JELLYFIN = 'lockdown-e2e-jellyfin';
const FRESH = 'lockdown-e2e-fresh';
// Where a Jellyfin that is left running keeps what the harness knows about it.
const STACK_FILE = '/tmp/lockdown-e2e.json';
const clientAuth = (client, device) => `MediaBrowser Client="${client}", Device="harness", DeviceId="${device}", Version="1.0.0"`;

const PICTURE = '-f lavfi -i testsrc2=size=640x360:rate=25 -f lavfi -i sine=frequency=440:sample_rate=48000';
const LENGTH = '-t 120 -b:v 800k';
const VP9 = '-c:v libvpx-vp9 -deadline realtime -cpu-used 8 -pix_fmt yuv420p -g 50 -c:a libopus -ac 2';
const FONT = '/usr/share/fonts/truetype/dejavu/DejaVuSerif-Bold.ttf';
const SUBTITLES = `[Script Info]
ScriptType: v4.00+
PlayResX: 640
PlayResY: 360

[V4+ Styles]
Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
Style: Default,DejaVu Serif,40,&H0000FFFF,&H000000FF,&H00000000,&H00000000,1,0,0,0,100,100,0,0,1,2,0,2,10,10,30,1

[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
Dialogue: 0,0:00:00.00,0:02:00.00,Default,,0,0,0,,Styled harness subtitle
`;

// Jellyfin takes the first one's picture 15 seconds in, so the film has to be longer than that.
const CHAPTERS = `;FFMETADATA1
[CHAPTER]
TIMEBASE=1/1
START=0
END=12
title=One
[CHAPTER]
TIMEBASE=1/1
START=12
END=24
title=Two
`;

// Two minutes each, so a client is still playing when its progress is read. Android plays H.264;
// Playwright's Chromium has no H.264 decoder, so Jellyfin Web gets VP9. With no internet metadata,
// Jellyfin names a film after its file. The dates put Film Two first among the recently added and
// Film One second, so that a remote control finds them in the same places every run.
//
// The styled film has ASS subtitles that name a font, and the font itself as an attachment. The
// secret one is a copy of it, with a poster, in a library that only administrators see, and so is a
// short one with chapters.
export const FILMS = {
  h264: {
    title: 'Harness Film One',
    library: 'films',
    added: new Date('2026-01-01T00:00:00Z'),
    extension: 'mp4',
    make: `${PICTURE} ${LENGTH} -c:v libx264 -preset ultrafast -profile:v baseline -level 3.0 -pix_fmt yuv420p -g 50 -c:a aac -ac 2 -movflags +faststart -f mp4`
  },
  vp9: {
    title: 'Harness Film Two',
    library: 'films',
    added: new Date('2026-01-02T00:00:00Z'),
    extension: 'webm',
    make: `${PICTURE} ${LENGTH} ${VP9} -f webm`
  },
  styled: {
    title: 'Harness Film Three',
    library: 'films',
    added: new Date('2025-01-03T00:00:00Z'),
    extension: 'mkv',
    make: `${PICTURE} -i /tmp/styled.ass -map 0:v -map 1:a -map 2:s ${LENGTH} ${VP9} -c:s copy -disposition:s:0 default `
      + `-attach ${FONT} -metadata:s:t mimetype=application/x-truetype-font -metadata:s:t filename=HarnessFont.ttf -f matroska`
  },
  secret: {
    title: 'Harness Secret',
    library: 'private',
    added: new Date('2025-01-04T00:00:00Z'),
    extension: 'mkv',
    copyOf: 'styled'
  },
  poster: {
    title: 'Harness Secret',
    library: 'private',
    added: new Date('2025-01-04T00:00:00Z'),
    extension: 'jpg',
    make: '-f lavfi -i testsrc2=size=200x300:rate=1 -frames:v 1 -f mjpeg'
  },
  chapters: {
    title: 'Harness Chapters',
    library: 'private',
    added: new Date('2025-01-04T00:00:00Z'),
    extension: 'mp4',
    make: '-f lavfi -i testsrc2=size=320x180:rate=10 -i /tmp/chapters.txt -map 0:v -map_chapters 1 -t 24 -c:v libx264 -preset ultrafast -pix_fmt yuv420p -f mp4'
  },
  song: {
    title: 'Harness Song',
    library: 'music',
    added: new Date('2025-01-05T00:00:00Z'),
    extension: 'flac',
    make: '-f lavfi -i sine=frequency=440:sample_rate=48000 -t 20 -ac 2 -metadata title="Harness Song" -metadata artist="Harness Artist" -metadata album="Harness Album" -c:a flac -f flac'
  }
};

export const NAMES = {
  artist: 'Harness Artist',
  genre: 'Harness Genre',
  musicGenre: 'Harness Music',
  person: 'Harness Person',
  studio: 'Harness Studio'
};

const LIBRARIES = {
  films: { name: 'Films', type: 'movies', item: 'Movie' },
  private: { name: 'Private', type: 'movies', item: 'Movie' },
  music: { name: 'Music', type: 'music', item: 'Audio' }
};

async function docker(...args) {
  const { stdout } = await exec('docker', args, { maxBuffer: 256 * 1024 * 1024 });
  return stdout.trim();
}

// Docker can briefly report a new container's filesystem busy, so copies into one are retried.
async function dockerCopy(source, target) {
  for (let attempt = 1; ; attempt++) {
    try {
      return await docker('cp', source, target);
    } catch (error) {
      if (attempt >= 5 || !/busy|failed to mount/i.test(String(error.stderr ?? error.message))) {
        throw error;
      }

      await sleep(1000 * attempt);
    }
  }
}

// The plugin folder Jellyfin loads, staged inside the harness folder: rootless Docker cannot see
// this process's /tmp, so a staging folder there would arrive empty.
async function stagePlugin() {
  const build = join(HARNESS_ROOT, '.build');
  const own = join(build, 'plugins', 'Lockdown_1.0.0.0');
  await rm(build, { recursive: true, force: true });
  await exec('dotnet', [
    'build', join(REPO_ROOT, 'Jellyfin.Plugin.Lockdown.csproj'),
    '--configuration', 'Release', '--nologo', '--verbosity', 'quiet', '--output', join(build, 'plugin')
  ], { maxBuffer: 64 * 1024 * 1024 });
  await mkdir(own, { recursive: true });
  await exec('cp', [join(build, 'plugin', 'Jellyfin.Plugin.Lockdown.dll'), own]);
  return join(build, 'plugins');
}

// Made by Jellyfin's own ffmpeg, once, and kept in .cache.
async function makeFilms() {
  const media = join(HARNESS_ROOT, '.cache', 'media');
  const pathOf = ({ library, title, extension }) => join(media, library, title, `${title}.${extension}`);
  const isMade = async film => (await stat(pathOf(film)).catch(() => null))?.size > 0;
  await Promise.all(Object.values(FILMS).filter(film => film.make).map(async film => {
    if (await isMade(film)) {
      return;
    }

    await mkdir(dirname(pathOf(film)), { recursive: true });
    const command = `printf %s "$SUBTITLES" > /tmp/styled.ass && printf %s "$CHAPTERS" > /tmp/chapters.txt && /usr/lib/jellyfin-ffmpeg/ffmpeg -loglevel error ${film.make} /tmp/out && cat /tmp/out`;
    const { stdout } = await exec('docker', ['run', '--rm', '-e', `SUBTITLES=${SUBTITLES}`, '-e', `CHAPTERS=${CHAPTERS}`, '--entrypoint', '/bin/sh', JELLYFIN_IMAGE, '-c', command], {
      encoding: 'buffer',
      maxBuffer: 256 * 1024 * 1024
    });
    await writeFile(pathOf(film), stdout);
  }));

  for (const film of Object.values(FILMS)) {
    if (film.copyOf && !await isMade(film)) {
      await mkdir(dirname(pathOf(film)), { recursive: true });
      await copyFile(pathOf(FILMS[film.copyOf]), pathOf(film));
    }

    await utimes(pathOf(film), film.added, film.added);
  }

  return media;
}

async function waitForServer(base) {
  const deadline = Date.now() + 180_000;
  let last = 'never responded';
  while (Date.now() < deadline) {
    try {
      const response = await fetch(`${base}/System/Info/Public`);
      if (response.ok && (response.headers.get('content-type') ?? '').includes('json')) {
        const info = await response.json();
        if ('Version' in info) {
          return info;
        }
      }

      last = String(response.status);
    } catch (error) {
      last = error.cause?.message ?? error.message;
    }

    await sleep(1000);
  }

  throw new Error(`Jellyfin did not come up at ${base} (last: ${last}). From inside a container, set HARNESS_BIND; see README.md.`);
}

// Jellyfin rewrites its configuration between wizard steps and briefly answers 404 or 503.
async function retry(fn, attempts = 30) {
  for (let attempt = 1; ; attempt++) {
    try {
      return await fn();
    } catch (error) {
      if (attempt >= attempts) {
        throw error;
      }

      await sleep(1000);
    }
  }
}

export async function jellyfin(base, method, path, { token, body, client = 'Lockdown harness', device = 'lockdown-e2e', headers = {} } = {}) {
  const response = await fetch(base + path, {
    method,
    headers: {
      'Content-Type': 'application/json',
      Authorization: clientAuth(client, device) + (token ? `, Token="${token}"` : ''),
      ...headers
    },
    body: body === undefined ? undefined : JSON.stringify(body)
  });
  const text = await response.text();
  if (!response.ok) {
    throw new Error(`${method} ${path} -> ${response.status} ${text.slice(0, 1000)}`);
  }

  return text ? JSON.parse(text) : null;
}

export async function signIn(base, user, { client = 'Lockdown harness', device = 'lockdown-e2e' } = {}) {
  const session = await jellyfin(base, 'POST', '/Users/AuthenticateByName', {
    client,
    device,
    body: { Username: user.name, Pw: user.password }
  });
  return { token: session.AccessToken, id: session.User.Id };
}

export async function runWizard(base) {
  await retry(() => jellyfin(base, 'POST', '/Startup/Configuration', {
    body: { UICulture: 'en-US', MetadataCountryCode: 'US', PreferredMetadataLanguage: 'en' }
  }));
  await retry(() => jellyfin(base, 'GET', '/Startup/User'));
  await retry(() => jellyfin(base, 'POST', '/Startup/User', { body: { Name: ADMIN.name, Password: ADMIN.password } }));
  await retry(() => jellyfin(base, 'POST', '/Startup/RemoteAccess', {
    body: { EnableRemoteAccess: true, EnableAutomaticPortMapping: false }
  }));
  await retry(() => jellyfin(base, 'POST', '/Startup/Complete'));
}

// Someone who has watched nothing. Watching a film moves it around an app's home screen, so every
// client signs in as a user of its own. They see the films and nothing else, unless they may watch
// live `tv` too. Jellyfin leaves a new user off its sign-in screen; one that is `listed` is on it, with
// a picture.
export async function newUser({ base, adminToken, libraries }, prefix, { listed = false, tv = false } = {}) {
  const user = { name: `${prefix}-${Date.now().toString(36)}`, password: `${prefix}-harness-pw` };
  const { Id, Policy } = await jellyfin(base, 'POST', '/Users/New', { token: adminToken, body: { Name: user.name, Password: user.password } });
  const policy = { ...Policy, IsHidden: !listed, EnableLiveTvAccess: tv, EnableAllFolders: false, EnabledFolders: [libraries.films] };
  await jellyfin(base, 'POST', `/Users/${Id}/Policy`, { token: adminToken, body: policy });
  if (listed) {
    await upload(base, adminToken, `/UserImage?userId=${Id}`);
  }

  return { ...user, id: Id, policy };
}

// Takes them off the sign-in screen again, which every client and test shares.
export const removeUser = ({ base, adminToken }, { id }) => jellyfin(base, 'DELETE', `/Users/${id}`, { token: adminToken });

// A small JPEG, as base64, which is how Jellyfin wants it.
const JPEG = [
  '/9j/4AAQSkZJRgABAgAAAQABAAD/2wBDAAgYGBwYHCEhISEhISckJygoKCcnJycoKCgrKyszMzMrKysoKCsrMDAzMzc5NzQ0MzQ5OTw8PEhIRU',
  'VUVFdnZ3z/xABWAAEBAQAAAAAAAAAAAAAAAAAABwUBAQEBAQAAAAAAAAAAAAAAAAAGBQcQAQAAAAAAAAAAAAAAAAAAAAARAQABBQEAAAAAAAAA',
  'AAAAAADhFKETYmGi/8AAEQgAYABAAwEiAAIRAAMRAP/aAAwDAQACEQMRAD8AwgGcwwAAAAAAAAWUTNXp6hq4e2lGhZQq9PUGHtpRoBTMoABZQH',
  'MlSAAjQDpqWAAWUBzJUgAI0A6algAFlEaEzSb+Zaubl4WURoKTfzJm5eABTMoAAAAAAAB//9k='
].join('');

// Gives something a picture. The same one will do for everything: tags come from the owner and the time.
export async function upload(base, token, path) {
  const response = await fetch(base + path, {
    method: 'POST',
    headers: { 'Content-Type': 'image/jpeg', Authorization: `${clientAuth('Lockdown harness', 'lockdown-e2e')}, Token="${token}"` },
    body: JPEG
  });
  if (!response.ok) {
    throw new Error(`POST ${path} -> ${response.status} ${(await response.text()).slice(0, 1000)}`);
  }
}

// Pictures for the films that clients play, everything Jellyfin finds by name, and the admin.
async function addPictures(base, token, items) {
  const details = {
    h264: { Genres: [NAMES.genre], Studios: [{ Name: NAMES.studio }], People: [{ Name: NAMES.person, Type: 'Actor', Role: 'Lead' }] },
    vp9: { Genres: [NAMES.genre], Studios: [{ Name: NAMES.studio }], People: [{ Name: NAMES.person, Type: 'Actor', Role: 'Lead' }] },
    song: { Genres: [NAMES.musicGenre] }
  };
  for (const [key, changes] of Object.entries(details)) {
    const item = await jellyfin(base, 'GET', `/Items/${items[key]}`, { token });
    await jellyfin(base, 'POST', `/Items/${items[key]}`, { token, body: { ...item, ...changes } });
  }

  for (const film of [items.h264, items.vp9]) {
    // Two backdrops: only the second shows that clients' and Lockdown's idea of an index agree.
    for (const type of ['Primary', 'Backdrop', 'Backdrop']) {
      await upload(base, token, `/Items/${film}/Images/${type}`);
    }
  }

  for (const path of ['Artists/' + NAMES.artist, 'Genres/' + NAMES.genre, 'MusicGenres/' + NAMES.musicGenre, 'Persons/' + NAMES.person, 'Studios/' + NAMES.studio]) {
    const { Id } = await jellyfin(base, 'GET', '/' + encodeURI(path), { token });
    await upload(base, token, `/Items/${Id}/Images/Primary`);
  }
}

// Libraries with every internet lookup off, so a run depends on nothing outside it.
async function addLibraries(base, token) {
  for (const [folder, { name, type, item }] of Object.entries(LIBRARIES)) {
    await jellyfin(base, 'POST', `/Library/VirtualFolders?name=${name}&collectionType=${type}&refreshLibrary=false`, {
      token,
      body: {
        LibraryOptions: {
          PathInfos: [{ Path: `/media/${folder}` }],
          EnableRealtimeMonitor: false,
          SaveLocalMetadata: false,
          EnableChapterImageExtraction: folder === 'private',
          ExtractChapterImagesDuringLibraryScan: folder === 'private',
          TypeOptions: [{ Type: item, MetadataFetchers: [], ImageFetchers: [] }]
        }
      }
    });
  }

  const wanted = Object.entries(FILMS).filter(([, film]) => film.extension !== 'jpg');
  const deadline = Date.now() + 60_000;
  let found = [];
  while (Date.now() < deadline) {
    found = (await jellyfin(base, 'GET', '/Items?recursive=true&includeItemTypes=Movie,Audio&fields=MediaSources', { token })).Items;
    const named = Object.fromEntries(wanted.map(([key, film]) => [key, found.find(item => item.Name === film.title)]));
    // Probed as well as found: a client cannot direct play a file whose streams are unknown.
    if (Object.values(named).every(item => item?.MediaSources?.[0]?.MediaStreams?.length > 0)) {
      const folders = await jellyfin(base, 'GET', '/Library/VirtualFolders', { token });
      return {
        items: Object.fromEntries(Object.entries(named).map(([key, item]) => [key, item.Id])),
        libraries: Object.fromEntries(Object.entries(LIBRARIES).map(([key, { name }]) => [key, folders.find(folder => folder.Name === name).ItemId]))
      };
    }

    // Jellyfin forgets a scan asked for while the one after its first start is still finishing, so
    // ask again once nothing is scanning.
    const tasks = await jellyfin(base, 'GET', '/ScheduledTasks', { token });
    if (tasks.find(task => task.Key === 'RefreshLibrary')?.State === 'Idle') {
      await jellyfin(base, 'POST', '/Library/Refresh', { token });
    }

    await sleep(1000);
  }

  throw new Error(`The library scan did not find ${wanted.map(([, film]) => film.title).join(', ')}; it found: ${found.map(item => item.Name).join(', ') || 'nothing'}.`);
}

export async function playbackInfo(base, token, itemId, { body = {}, ...as } = {}) {
  return jellyfin(base, 'POST', `/Items/${itemId}/PlaybackInfo`, { token, body, ...as });
}

// Every address a Docker network is likely to use, so wherever these tests seem to come from.
export const HOME = ['172.16.0.0/12', '192.168.0.0/16', '10.0.0.0/8'];

// Saves Lockdown's settings, as its page does. A module that is not named is off.
export async function configure({ base, adminToken }, modes, { headers, ...others } = {}) {
  const { Modules } = await jellyfin(base, 'GET', '/Lockdown/Status', { token: adminToken, headers });
  await jellyfin(base, 'PUT', '/Lockdown/Settings', {
    token: adminToken,
    headers,
    body: { ...others, Modules: Modules.map(({ Id }) => ({ Id, Mode: modes[Id] ?? 'Off' })) }
  });
}

export const MEDIA_ENFORCED = { VideoStreams: 'Enforce', AudioStreams: 'Enforce', Subtitles: 'Enforce', Attachments: 'Enforce', LegacyHls: 'Enforce', LiveTvFiles: 'Enforce' };

// As strict as every tested client can take.
export const STRICT = { ...MEDIA_ENFORCED, ItemImages: 'RequireTag', NamedImages: 'RequireTag', UserImages: 'RequireTag', PublicUsers: 'Trim' };

// The status a stranger gets: no login, no cookies, nothing but the URL. A redirect is an answer of
// its own, not whatever is at the other end.
export async function strangerGets(url, method = 'GET', headers = {}) {
  const response = await fetch(url, { method, redirect: 'manual', headers: { Range: 'bytes=0-1023', ...headers } });
  await response.body?.cancel();
  return response.status;
}

// Jellyfin's log at debug level, so that the tests can look for secrets in it.
async function debugLogging() {
  const folder = join(HARNESS_ROOT, '.build', 'config');
  await mkdir(folder, { recursive: true });
  await writeFile(join(folder, 'logging.json'), JSON.stringify({
    Serilog: { MinimumLevel: { Default: 'Debug', Override: { Microsoft: 'Warning', System: 'Warning' } } }
  }));
  return folder;
}

// Starts a container with some folders copied into it. Its port stays the same when Jellyfin
// restarts, which one Docker picks does not.
async function createServer(name, folders) {
  for (let attempt = 1; ; attempt++) {
    const port = 20_000 + Math.floor(Math.random() * 10_000);
    await docker('create', '--name', name, '--publish', `${BIND}:${port}:8096`, '-e', 'TZ=UTC', JELLYFIN_IMAGE);
    for (const [source, target] of folders) {
      await dockerCopy(source, `${name}:${target}`);
    }

    try {
      await docker('start', name);
      return `http://${BIND}:${port}`;
    } catch (error) {
      await remove(name);
      if (attempt >= 5 || !/port is already allocated|address already in use/i.test(String(error.stderr ?? error.message))) {
        throw error;
      }
    }
  }
}

const remove = name => docker('rm', '-f', '-v', name).catch(() => {});

// Jellyfin's networking settings. It reads the base URL and the known proxies only when it starts.
export const network = (base, token) => jellyfin(base, 'GET', '/System/Configuration/network', { token });
export const setNetwork = (base, token, settings) => jellyfin(base, 'POST', '/System/Configuration/network', { token, body: settings });

// A Jellyfin whose setup wizard has not run, with the plugin already in place and set to `modes`. Only
// these tests may use what the pre-login modules cover. `others` are folders of other plugins to install.
export async function startFresh(modes, others = []) {
  await remove(FRESH);
  await rm(join(HARNESS_ROOT, '.build', 'fresh'), { recursive: true, force: true });
  const settings = join(HARNESS_ROOT, '.build', 'fresh', 'plugins', 'configurations');
  await mkdir(settings, { recursive: true });
  await writeFile(join(settings, 'Jellyfin.Plugin.Lockdown.xml'), `<?xml version="1.0" encoding="utf-8"?>
<PluginConfiguration>
  <Modules>
${Object.entries(modes).map(([id, mode]) => `    <ModuleSetting><Id>${id}</Id><Mode>${mode}</Mode></ModuleSetting>`).join('\n')}
  </Modules>
  <LoginNetworks>
${HOME.map(entry => `    <string>${entry}</string>`).join('\n')}
  </LoginNetworks>
</PluginConfiguration>
`);
  await exec('cp', ['-r', join(HARNESS_ROOT, '.build', 'plugins', 'Lockdown_1.0.0.0'), ...others, join(HARNESS_ROOT, '.build', 'fresh', 'plugins')]);
  const base = await createServer(FRESH, [[join(HARNESS_ROOT, '.build', 'fresh', 'plugins'), '/config/']]);
  await waitForServer(base);
  return base;
}

export const stopFresh = () => remove(FRESH);

// `at` is where it will answer, if that is about to change.
export async function restart(at, name = JELLYFIN) {
  await docker('restart', name);
  await waitForServer(at);
}

export const restartFresh = at => restart(at, FRESH);

export const serverLog = async () => {
  const { stdout, stderr } = await exec('docker', ['logs', JELLYFIN], { maxBuffer: 256 * 1024 * 1024 });
  return stdout + stderr;
};

export const inServer = (command, name = JELLYFIN) => docker('exec', name, 'sh', '-c', command);

// Something in the fresh Jellyfin's container for it to send notifications to, at this address.
export const RECEIVER = 'http://127.0.0.1:9100/';
export async function startReceiver() {
  await dockerCopy(join(HERE, 'receiver.pl'), `${FRESH}:/tmp/receiver.pl`);
  await inServer('perl /tmp/receiver.pl', FRESH);
}

export const received = async () => (await inServer('cat /tmp/received', FRESH)).split('\n').filter(Boolean);

function writeInServer(path, text) {
  const running = exec('docker', ['exec', '-i', JELLYFIN, 'sh', '-c', `cat > ${path}`]);
  running.child.stdin.end(text);
  return running;
}

// The status that something else on Docker's network gets. It is a stranger at an address of its own.
export async function neighbourGets(path) {
  const address = (await inServer('hostname -i')).split(' ')[0];
  return Number(await docker('run', '--rm', '--entrypoint', 'curl', JELLYFIN_IMAGE, '-s', '-m', '5', '-o', '/dev/null', '-w', '%{http_code}', `http://${address}:8096${path}`));
}

// Live TV with two channels, whose tuner Jellyfin takes to be in the local network and on the internet. It
// is the same one: Jellyfin counts as local what it can look up, and does not try that with this name.
export const CHANNELS = { local: 'Harness Channel', internet: 'Harness Internet Channel' };
export async function addLiveTv({ base, adminToken: token }) {
  const list = ['#EXTM3U', `#EXTINF:-1 tvg-chno="1",${CHANNELS.local}`, 'http://127.0.0.1:9000/live.ts',
    `#EXTINF:-1 tvg-chno="2",${CHANNELS.internet}`, 'http://internet_tuner:9000/live.ts'].join('\n');
  await inServer(`mkdir -p /tmp/tv && printf '%s\n' '${list}' > /tmp/tv/channels.m3u && (grep -q internet_tuner /etc/hosts || echo '127.0.0.1 internet_tuner' >> /etc/hosts)`);
  await docker('cp', join(HERE, 'tuner.pl'), `${JELLYFIN}:/tmp/tv/tuner.pl`);
  await inServer('perl /tmp/tv/tuner.pl');

  const found = async () => {
    const { Items } = await jellyfin(base, 'GET', '/LiveTv/Channels', { token });
    const ids = Object.fromEntries(Object.entries(CHANNELS).map(([tuner, name]) => [tuner, Items.find(({ Name }) => Name === name)?.Id]));
    return Object.values(ids).every(Boolean) ? ids : null;
  };
  if (await found()) {
    return found();
  }

  await jellyfin(base, 'POST', '/LiveTv/TunerHosts', { token, body: { Type: 'm3u', Url: '/tmp/tv/channels.m3u', AllowStreamSharing: true, IgnoreDts: true } });
  return until('Jellyfin to find the channels', async () => {
    const ids = await found();
    if (!ids) {
      const guide = (await jellyfin(base, 'GET', '/ScheduledTasks', { token })).find(task => task.Key === 'RefreshGuide');
      if (guide.State === 'Idle') {
        await jellyfin(base, 'POST', `/ScheduledTasks/Running/${guide.Id}`, { token });
      }
    }

    return ids;
  }, 45_000, 1000);
}

// Boots a stack, or uses the one a HARNESS_KEEP run left behind when LOCKDOWN_E2E names it.
export async function startStack() {
  if (process.env.LOCKDOWN_E2E) {
    return JSON.parse(process.env.LOCKDOWN_E2E);
  }

  const [plugins] = await Promise.all([stagePlugin(), makeFilms()]);
  await stopStack();

  const base = await createServer(JELLYFIN, [[await makeFilms(), '/'], [await debugLogging(), '/config/']]);
  const info = await waitForServer(base);
  await runWizard(base);
  const admin = await retry(() => signIn(base, ADMIN));
  const { items, libraries } = await addLibraries(base, admin.token);
  await addPictures(base, admin.token, items);
  await upload(base, admin.token, `/UserImage?userId=${admin.id}`);
  const stack = { base, jellyfinVersion: info.Version, adminToken: admin.token, adminId: admin.id, items, libraries };

  // Before the plugin: what everyone gets, and the media sources Jellyfin itself hands out.
  stack.before = { answers: await answers(stack), source: {} };
  for (const [key, id] of Object.entries(items)) {
    stack.before.source[key] = (await playbackInfo(base, admin.token, id)).MediaSources[0];
  }

  await dockerCopy(plugins, `${JELLYFIN}:/config/`);
  await restart(base);

  const loaded = await retry(() => jellyfin(base, 'GET', '/Plugins', { token: admin.token }));
  const plugin = loaded.find(entry => entry.Id.replaceAll('-', '') === PLUGIN_ID.replaceAll('-', ''));
  if (plugin?.Status !== 'Active') {
    throw new Error(`Lockdown did not load on Jellyfin ${info.Version} (status: ${plugin?.Status ?? 'not listed'}).\n${(await serverLog()).slice(-8000)}`);
  }

  if (process.env.HARNESS_KEEP) {
    await writeInServer(STACK_FILE, JSON.stringify(stack));
  }

  return stack;
}

export async function stopStack({ logDir } = {}) {
  if (logDir) {
    const logs = await serverLog().catch(() => '');
    if (logs) {
      await mkdir(logDir, { recursive: true });
      await writeFile(join(logDir, `${JELLYFIN}.log`), logs);
    }
  }

  await Promise.all([JELLYFIN, FRESH].map(remove));
}

export const KEEP_HINT = `HARNESS_KEEP set: left running (${ADMIN.name} / ${ADMIN.password}). Use it with: LOCKDOWN_E2E="$(docker exec ${JELLYFIN} cat ${STACK_FILE})". Remove it with: docker rm -f -v ${JELLYFIN}`;
