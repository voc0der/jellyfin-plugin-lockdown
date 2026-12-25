// An Android emulator, and the few things a person can do to one: look, tap, press and type.
//
// Everything it needs of its own (virtual devices, adb key, adb server) stays in .cache, so it
// neither uses nor disturbs another project's emulators.

import { execFile, spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import { mkdir, readFile, rename, rm, writeFile } from 'node:fs/promises';
import { basename, join } from 'node:path';
import { promisify } from 'node:util';
import { HARNESS_ROOT, sleep, until } from './stack.mjs';

const exec = promisify(execFile);
const SDK = process.env.ANDROID_HOME ?? process.env.ANDROID_SDK_ROOT;
const HOME = join(HARNESS_ROOT, '.cache', 'android');
export const ADB_PORT = 5047;
const ENV = {
  ...process.env,
  // adb keeps its key in ~/.android and nowhere else, and works without any key if it cannot; the
  // TV image then refuses it. A home of its own keeps the harness out of yours as well.
  HOME,
  ANDROID_USER_HOME: join(HOME, '.android'),
  ANDROID_EMULATOR_HOME: join(HOME, '.android'),
  ANDROID_AVD_HOME: join(HOME, '.android', 'avd'),
  ANDROID_ADB_SERVER_PORT: String(ADB_PORT)
};

// Google APIs images rather than Google Play ones: they are debuggable, which is what lets a
// release app's WebView be inspected.
export const PHONE = { avd: 'phone', port: 5576, profile: 'pixel_5', image: 'system-images;android-36;google_apis;x86_64' };
export const TV = { avd: 'tv', port: 5578, profile: 'tv_1080p', image: 'system-images;android-36;android-tv;x86_64' };

function tool(...path) {
  if (!SDK) {
    throw new Error('Set ANDROID_HOME to the Android SDK.');
  }

  return join(SDK, ...path);
}

const sha256Of = bytes => createHash('sha256').update(bytes).digest('hex');

// A released app, pinned by checksum so that a replaced download fails the run.
export async function download({ url, sha256 }) {
  const target = join(HARNESS_ROOT, '.cache', basename(new URL(url).pathname));
  const cached = await readFile(target).catch(() => null);
  if (cached && sha256Of(cached) === sha256) {
    return target;
  }

  await mkdir(join(HARNESS_ROOT, '.cache'), { recursive: true });
  const partial = `${target}.partial`;
  await exec('curl', ['--fail', '--silent', '--show-error', '--location', '--output', partial, url]);
  const actual = sha256Of(await readFile(partial));
  if (actual !== sha256) {
    await rm(partial, { force: true });
    throw new Error(`${url} has SHA-256 ${actual}, not the pinned ${sha256}.`);
  }

  await rename(partial, target);
  return target;
}

// Where an app writes the name of what has the focus.
export const inside = ({ x, y }, [left, top, right, bottom]) => left <= x && x <= right && top <= y && y <= bottom;
export const under = ({ x, y }, [left, , right, bottom]) => left <= x && x <= right && y > bottom;
export const above = ({ y }, [, top]) => y < top;
export const beside = ({ x, y }, [left, top, , bottom]) => x < left && top <= y && y <= bottom;

export class Device {
  constructor(kind) {
    this.kind = kind;
    this.serial = `emulator-${kind.port}`;
    this.process = null;
  }

  async adb(...args) {
    const { stdout } = await exec(tool('platform-tools', 'adb'), ['-s', this.serial, ...args], {
      env: ENV,
      maxBuffer: 64 * 1024 * 1024,
      encoding: 'buffer'
    });
    return stdout;
  }

  async shell(...args) {
    return (await this.adb('shell', ...args)).toString('utf8').trim();
  }

  // Boots the emulator, or uses it if an ANDROID_KEEP run left it up.
  async start() {
    const adbServer = verb => exec(tool('platform-tools', 'adb'), [verb], { env: ENV });
    await mkdir(ENV.ANDROID_AVD_HOME, { recursive: true });
    await adbServer('start-server');
    if ((await this.adb('get-state').catch(() => '')).toString().trim() === 'device') {
      return;
    }

    const { avd, port, profile, image } = this.kind;
    const { stdout: avds } = await exec(tool('emulator', 'emulator'), ['-list-avds'], { env: ENV });
    if (!avds.split('\n').map(line => line.trim()).includes(avd)) {
      const create = spawn(tool('cmdline-tools', 'latest', 'bin', 'avdmanager'),
        ['create', 'avd', '-n', avd, '-k', image, '-d', profile], { env: ENV, stdio: ['pipe', 'ignore', 'ignore'] });
      create.stdin.end('no\n');
      await new Promise((done, fail) => create.on('exit', code => (code === 0 ? done() : fail(new Error(`avdmanager exited ${code}`)))));
    }

    this.process = spawn(tool('emulator', 'emulator'), [
      '-avd', avd, '-port', String(port), '-no-window', '-no-audio', '-no-boot-anim',
      '-gpu', 'swiftshader_indirect', '-no-snapshot', '-no-metrics'
    ], { env: ENV, stdio: 'ignore', detached: true });
    this.process.unref();

    await until(`${avd} to boot`, async () => await this.shell('getprop', 'sys.boot_completed') === '1', 240_000, 1000);
  }

  // Through its process group: the emulator's console needs a token adb may be unable to read.
  async stop() {
    if (!this.process || this.process.exitCode !== null) {
      return;
    }

    const gone = new Promise(done => this.process.once('exit', done));
    process.kill(-this.process.pid, 'SIGTERM');
    await Promise.race([gone, sleep(30_000)]);
  }

  // A fresh install, so the app starts with nothing remembered. The app finds the harness's
  // Jellyfin at 127.0.0.1:8096 on the device.
  async install(apk, app, serverPort) {
    await this.uninstall(app);
    await this.adb('install', await download(apk));
    await this.adb('reverse', 'tcp:8096', `tcp:${serverPort}`);
  }

  async uninstall(app) {
    await this.adb('uninstall', app).catch(() => {});
  }

  async launch(app) {
    const category = this.kind === TV ? 'android.intent.category.LEANBACK_LAUNCHER' : 'android.intent.category.LAUNCHER';
    await this.shell('am', 'force-stop', app);
    const resolved = await this.shell('cmd', 'package', 'resolve-activity', '--brief', '-c', category, app);
    await this.shell('am', 'start', '-n', resolved.split('\n').pop().trim());
  }

  // What is on the screen. On a busy computer Android may say, over the app, that a part of itself
  // is not responding: that is told to wait, or it would cover the app for good.
  async nodes() {
    const nodes = await this.dump();
    const wait = nodes.some(({ label }) => /\bisn['’]t responding$/.test(label)) && nodes.find(({ label }) => label === 'Wait');
    if (!wait) {
      return nodes;
    }

    await this.tap(wait);
    return this.dump();
  }

  // Android's own view of the screen.
  async dump() {
    await this.adb('shell', 'uiautomator', 'dump', '/sdcard/ui.xml');
    const xml = await this.shell('cat', '/sdcard/ui.xml');
    return [...xml.matchAll(/<node [^>]*>/g)].map(([node]) => {
      const read = name => (new RegExp(` ${name}="([^"]*)"`).exec(node) ?? [])[1] ?? '';
      const [x1, y1, x2, y2] = (read('bounds').match(/-?\d+/g) ?? [0, 0, 0, 0]).map(Number);
      return {
        label: (read('text') || read('content-desc')).replaceAll('&amp;', '&'),
        id: read('resource-id').split('/').pop(),
        type: read('class').split('.').pop(),
        focused: read('focused') === 'true',
        clickable: read('clickable') === 'true',
        box: [x1, y1, x2, y2],
        x: Math.round((x1 + x2) / 2),
        y: Math.round((y1 + y2) / 2)
      };
    });
  }

  // Waits for a node; `match` is its exact label, or a function over nodes.
  async see(match, timeoutMs = 30_000) {
    const test = typeof match === 'function' ? match : node => node.label === match;
    return until(typeof match === 'function' ? `something matching ${match}` : `"${match}"`,
      async () => (await this.nodes()).find(test), timeoutMs);
  }

  async tap(target, timeoutMs) {
    const { x, y } = 'x' in Object(target) ? target : await this.see(target, timeoutMs);
    await this.shell('input', 'tap', String(x), String(y));
  }

  // Taps a text field until it has the focus: a phone that has just booted can miss a tap.
  async tapField(label) {
    const focused = node => node.focused && node.type === 'EditText';
    await until(`the field "${label}" to take the focus`, async () => {
      const nodes = await this.nodes();
      if (nodes.some(focused)) {
        return true;
      }

      const field = nodes.find(node => node.label === label);
      if (field) {
        await this.tap(field);
      }

      return false;
    }, 60_000, 1000);
  }

  // Remote control keys, such as DPAD_DOWN, DPAD_CENTER and BACK.
  async press(...keys) {
    for (const key of keys) {
      await this.shell('input', 'keyevent', `KEYCODE_${key}`);
      await sleep(250);
    }
  }

  async type(text) {
    await this.shell('input', 'text', `'${text.replaceAll(' ', '%s')}'`);
  }

  // Types into the focused field and reads it back: a key pressed while the on-screen keyboard is
  // still opening can be lost, or land in the field. Passwords read back as dots, so count them.
  async fill(text) {
    const written = node => node.label === text || (/^[•●*]+$/.test(node.label) && node.label.length === text.length);
    for (let attempt = 1; ; attempt++) {
      const field = await this.see(node => node.focused && node.type === 'EditText', 15_000);
      if (attempt > 1) {
        await this.shell('input', 'keyevent', 'KEYCODE_MOVE_END', ...Array(field.label.length + 2).fill('KEYCODE_DEL'));
      }

      await this.type(text);
      try {
        await this.see(node => node.focused && node.type === 'EditText' && written(node), 5_000);
        return;
      } catch (error) {
        if (attempt === 4) {
          throw new Error(`Could not type ${text.length} characters into a field in ${attempt} attempts.`, { cause: error });
        }
      }
    }
  }

  // Presses a remote control key until the focus is on what `label` names. The label is often
  // inside the focused element rather than on it, and a caption beside it may repeat it. Where it is
  // neither, `named` says where to look.
  async moveTo(label, key, most = 10, named = inside) {
    for (let presses = 0; presses <= most; presses++) {
      const nodes = await this.nodes();
      const focused = nodes.find(node => node.focused);
      if (focused && nodes.some(node => node.label === label && named(node, focused.box))) {
        return;
      }

      await this.press(key);
    }

    throw new Error(`The focus never reached "${label}" in ${most} presses of ${key}`);
  }

  // A picture of the screen, and beside it what this class can see of it.
  async screenshot(name) {
    const folder = join(HARNESS_ROOT, 'test-results', 'devices');
    await mkdir(folder, { recursive: true });
    const target = join(folder, `${name}.png`);
    await writeFile(target, await this.adb('exec-out', 'screencap', '-p'));
    const nodes = (await this.nodes()).filter(node => node.label || node.focused);
    await writeFile(join(folder, `${name}.txt`), nodes.map(({ focused, type, label, box }) => `${focused ? '> ' : '  '}${type} "${label}" ${box}\n`).join(''));
    return target;
  }
}

export async function stopAdb() {
  await exec(tool('platform-tools', 'adb'), ['kill-server'], { env: ENV }).catch(() => {});
}
