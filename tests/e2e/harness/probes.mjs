// A request for every module, made with no login, and what comes back.

import { createHash } from 'node:crypto';

// Different every time, whoever answers.
const VOLATILE = ['age', 'date', 'x-response-time-ms'];

// By module. Some ask for something that does not exist: Jellyfin still looks before it answers, so
// they show whether Lockdown was asked first.
export function probes({ items, adminId }) {
  const { h264, styled, secret, song, chapters } = items;
  return {
    VideoStreams: [`/Videos/${h264}/stream?static=true`, `/Videos/${h264}/stream.mp4?static=true`],
    AudioStreams: [`/Audio/${song}/stream?static=true`, `/Audio/${song}/stream.flac?static=true`],
    Subtitles: [`/Videos/${styled}/${styled}/Subtitles/2/Stream.ass`, `/Videos/${styled}/${styled}/Subtitles/2/0/Stream.vtt`],
    Attachments: [`/Videos/${styled}/${styled}/Attachments/3`],
    LegacyHls: [`/Videos/${h264}/hls/none/none.ts`, `/Audio/${song}/hls/none/stream.mp3`],
    LiveTvFiles: ['/LiveTv/LiveStreamFiles/none/stream.ts', '/LiveTv/LiveRecordings/none/stream'],
    ItemImages: [`/Items/${secret}/Images/Primary`, `/Items/${secret}/Images/Primary/0`, `/Items/${chapters}/Images/Chapter/1`],
    NamedImages: ['/Persons/Harness%20Person/Images/Primary', '/Studios/Harness%20Studio/Images/Primary/0'],
    UserImages: [`/UserImage?userId=${adminId}`, `/Users/${adminId}/Images/Primary`],
    PublicUsers: ['/Users/Public'],
    PasswordLogin: [['/Users/AuthenticateByName', { Username: 'nobody', Pw: 'wrong' }]],
    QuickConnect: ['/QuickConnect/Enabled', '/QuickConnect/Connect?secret=none'],
    PasswordReset: [['/Users/ForgotPassword/Pin', { Pin: '0000' }]],
    ServerInfo: ['/System/Info/Public', '/System/Ping'],
    Branding: ['/Branding/Configuration', '/Branding/Css', '/Branding/Splashscreen'],
    PluginAssets: ['/web/ConfigurationPage?name=none', '/Plugins/00000000000000000000000000000001/1.0.0.0/Image']
  };
}

export async function answer(base, probe, headers = {}) {
  const [path, body] = Array.isArray(probe) ? probe : [probe];
  const response = await fetch(base + path, body
    ? { method: 'POST', headers: { 'Content-Type': 'application/json', Authorization: 'MediaBrowser Client="Probe", Device="probe", DeviceId="probe", Version="1"', ...headers }, body: JSON.stringify(body) }
    : { headers: { Range: 'bytes=0-65535', ...headers } });
  const content = Buffer.from(await response.arrayBuffer()).toString('latin1')
    // A problem report has an ID of its own every time.
    .replace(/"traceId":"[^"]*"/, '')
    // Docker can give Jellyfin another address when it restarts.
    .replace(/(?<="LocalAddress":"http:\/\/)[\d.]+(?=:8096")/, '');
  return {
    status: response.status,
    headers: Object.fromEntries([...response.headers].filter(([name]) => !VOLATILE.includes(name))),
    body: createHash('sha256').update(content).digest('hex')
  };
}

// Every probe's answer, by module.
export async function answers(stack, headers) {
  const result = {};
  for (const [module, list] of Object.entries(probes(stack))) {
    result[module] = [];
    for (const probe of list) {
      result[module].push(await answer(stack.base, probe, headers));
    }
  }

  return result;
}
