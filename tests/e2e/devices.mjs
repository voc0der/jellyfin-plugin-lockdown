// Jellyfin for Android, Jellyfin for Android TV and Wholphin: the released apps, in Android
// emulators, against the same throwaway Jellyfin the Playwright specs use.
//
// Local only: it needs KVM and the Android SDK. See README.md.
//
//   node devices.mjs                       every client
//   node devices.mjs android-tv wholphin   only these

import { rm } from 'node:fs/promises';
import { join } from 'node:path';
import { android } from './harness/android.mjs';
import { androidTv } from './harness/android-tv.mjs';
import { Device, stopAdb } from './harness/device.mjs';
import { startRecorder } from './harness/recorder.mjs';
import { HARNESS_ROOT, KEEP_HINT, STRICT, addLiveTv, configure, network, newUser, removeUser, setNetwork, startStack, stopStack } from './harness/stack.mjs';
import { wholphin } from './harness/wholphin.mjs';

const ALL = [android, androidTv, wholphin];
const names = process.argv.slice(2);
const unknown = names.filter(name => !ALL.some(client => client.name === name));
if (unknown.length > 0) {
  console.error(`No client called ${unknown.join(', ')}. There are: ${ALL.map(client => client.name).join(', ')}.`);
  process.exit(2);
}

const chosen = ALL.filter(client => names.length === 0 || names.includes(client.name));
const started = Date.now();
const log = message => console.log(`[${((Date.now() - started) / 1000).toFixed(0).padStart(3)}s] ${message}`);
const results = [];

async function runClient(client, device, stack) {
  const recorder = await startRecorder(stack.base);
  const user = await newUser(stack, client.name, { listed: true, tv: true });
  try {
    await device.install(client.apk, client.app, recorder.port);
    log(`${client.title}: installed`);
    const proofs = await client.run({ device, stack, recorder, user });
    results.push({ client, ok: true });
    proofs.forEach(proof => log(`${client.title}: PASS, ${proof}`));
  } catch (error) {
    results.push({ client, ok: false });
    log(`${client.title}: FAIL, ${error.message}`);
    log(`${client.title}: screen at ${await device.screenshot(`${client.name}-failed`).catch(() => 'none')}`);
  } finally {
    await device.shell('am', 'force-stop', client.app).catch(() => {});
    await removeUser(stack, user).catch(() => {});
    await recorder.close();
  }
}

// One device after its clients, so the phone and the television run side by side.
async function runDevice(kind, stack) {
  const clients = chosen.filter(client => client.device === kind);
  const device = new Device(kind);
  try {
    await device.start();
    log(`${kind.avd} emulator is up`);
    // What an earlier run left goes on asking for pictures it was told of then: Wholphin puts films on
    // the television's home screen, which fetches them itself.
    for (const { app } of ALL.filter(client => client.device === kind)) {
      await device.uninstall(app);
    }

    for (const client of clients) {
      await runClient(client, device, await stack);
    }
  } catch (error) {
    log(`${kind.avd} emulator: FAIL, ${error.message}`);
  } finally {
    if (!process.env.ANDROID_KEEP) {
      await device.stop();
    }
  }
}

await Promise.all(['devices', 'evidence'].map(folder => rm(join(HARNESS_ROOT, 'test-results', folder), { recursive: true, force: true })));
const reused = !!process.env.LOCKDOWN_E2E;
const stack = startStack().then(async started => {
  await configure(started, STRICT);
  // A device cannot reach the address that Jellyfin has in Docker's network, which it gives out otherwise.
  const { base, adminToken } = started;
  await setNetwork(base, adminToken, { ...await network(base, adminToken), EnablePublishedServerUriByRequest: true });
  return { ...started, channels: await addLiveTv(started) };
});
stack.then(({ jellyfinVersion }) => log(`Jellyfin ${jellyfinVersion} is up`), () => {});
try {
  await Promise.all([...new Set(chosen.map(client => client.device))].map(kind => runDevice(kind, stack)));
  await stack;
} finally {
  if (reused || process.env.HARNESS_KEEP) {
    console.log(KEEP_HINT);
  } else {
    await stopStack({ logDir: join(HARNESS_ROOT, 'test-results') });
  }

  if (!process.env.ANDROID_KEEP) {
    await stopAdb();
  }
}

const passed = results.filter(result => result.ok).length;
log(`${passed} of ${chosen.length} clients passed`);
process.exit(passed === chosen.length ? 0 : 1);
