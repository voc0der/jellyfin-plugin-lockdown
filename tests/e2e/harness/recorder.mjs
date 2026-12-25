// A proxy between a client and Jellyfin that writes down what the client sent and what it got.
//
// What a client puts on its stream requests is the whole question, so it is read off the wire
// here rather than asked of the plugin. The proxy adds no forwarding headers and changes nothing
// but Accept-Encoding, so that it can read the PlaybackInfo answers it passes on.

import http from 'node:http';
import net from 'node:net';

const STREAM = /^\/videos\/([0-9a-f-]{32,36})\/stream(\.\w+)?$/i;
const PLAYBACK_INFO = /^\/items\/([0-9a-f-]{32,36})\/playbackinfo$/i;

export const sameId = (a, b) => a.replaceAll('-', '').toLowerCase() === b.replaceAll('-', '').toLowerCase();

// Android TV writes its name with plus signs and the phone app with percent signs; Jellyfin
// decodes both.
function clientName(authorization) {
  const name = /Client="([^"]*)"/.exec(authorization)?.[1];
  return name === undefined ? null : decodeURIComponent(name.replaceAll('+', ' '));
}

function describe(request) {
  const url = new URL(request.url, 'http://jellyfin');
  // Jellyfin reads query names without regard to case.
  const query = Object.fromEntries([...url.searchParams].map(([name, value]) => [name.toLowerCase(), value]));
  const authorization = request.headers.authorization ?? '';
  return {
    method: request.method,
    url: request.url,
    path: url.pathname,
    query,
    client: clientName(authorization),
    loginHeader: /Token="[^"]+"/.test(authorization),
    legacyHeader: ['x-emby-token', 'x-mediabrowser-token', 'x-emby-authorization'].some(name => name in request.headers),
    cookie: 'cookie' in request.headers,
    userAgent: request.headers['user-agent'] ?? '',
    status: null,
    bytes: 0
  };
}

// Everything on a request that could identify its sender, by name.
export function credentials(request) {
  return [
    request.loginHeader && 'Authorization header',
    request.legacyHeader && 'legacy header',
    request.cookie && 'cookie',
    'apikey' in request.query && 'ApiKey',
    'api_key' in request.query && 'api_key',
    'playsessionid' in request.query && 'playSessionId',
    'tag' in request.query && 'tag'
  ].filter(Boolean);
}

export async function startRecorder(base) {
  const upstream = new URL(base);
  const requests = [];
  const answers = [];
  const sockets = new Set();

  const server = http.createServer((request, response) => {
    const entry = describe(request);
    requests.push(entry);
    const info = PLAYBACK_INFO.exec(entry.path);

    const forward = http.request({
      host: upstream.hostname,
      port: upstream.port,
      method: request.method,
      path: request.url,
      headers: { ...request.headers, 'accept-encoding': 'identity' }
    }, answer => {
      entry.status = answer.statusCode;
      response.writeHead(answer.statusCode, answer.rawHeaders);
      const chunks = [];
      answer.on('data', chunk => {
        entry.bytes += chunk.length;
        if (info) {
          chunks.push(chunk);
        }
      });
      answer.on('end', () => {
        if (info && answer.statusCode === 200) {
          const body = JSON.parse(Buffer.concat(chunks).toString('utf8'));
          // Clients may ask for camelCase.
          const sources = body.MediaSources ?? body.mediaSources ?? [];
          answers.push({
            itemId: info[1],
            client: entry.client,
            playSessionId: body.PlaySessionId ?? body.playSessionId,
            etags: sources.map(source => source.ETag ?? source.eTag ?? source.etag),
            directPlay: sources.map(source => source.SupportsDirectPlay ?? source.supportsDirectPlay)
          });
        }
      });
      answer.on('error', () => response.destroy());
      answer.pipe(response);
    });
    forward.on('error', () => response.destroy());
    response.on('close', () => forward.destroy());
    request.pipe(forward);
  });

  // WebSockets: passed through untouched.
  server.on('upgrade', (request, socket, head) => {
    const forward = net.connect(Number(upstream.port), upstream.hostname, () => {
      const headers = [];
      for (let i = 0; i < request.rawHeaders.length; i += 2) {
        headers.push(`${request.rawHeaders[i]}: ${request.rawHeaders[i + 1]}`);
      }

      forward.write(`${request.method} ${request.url} HTTP/1.1\r\n${headers.join('\r\n')}\r\n\r\n`);
      forward.write(head);
      forward.pipe(socket).pipe(forward);
    });
    // Either end closing closes the other; the server cannot close while one is left open.
    for (const [end, other] of [[forward, socket], [socket, forward]]) {
      sockets.add(end);
      end.on('error', () => other.destroy());
      end.on('close', () => {
        sockets.delete(end);
        other.destroy();
      });
    }
  });

  await new Promise(done => server.listen(0, '127.0.0.1', done));
  const { port } = server.address();

  return {
    port,
    url: `http://127.0.0.1:${port}`,
    requests,
    streams: itemId => requests.filter(request => {
      const match = STREAM.exec(request.path);
      return match && sameId(match[1], itemId);
    }),
    playbackInfos: itemId => answers.filter(answer => sameId(answer.itemId, itemId)),
    async close() {
      sockets.forEach(socket => socket.destroy());
      server.closeAllConnections();
      await new Promise(done => server.close(done));
    }
  };
}
